# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Modo caos (docs\caos.md): corre el exe publicado con --caos <semilla> <minutos> --proyecto <proyecto> (de fondo, la ventana no se
# ve) para cada semilla, una tras otra, y resume qué semillas fallaron (excepción, cuelgue, aviso en inglés, deshacer que no vuelve,
# guardado distinto, proyecto ilegible, memoria o procesos hijos sin tope, hijos huérfanos al cerrar, rastro fuera de su carpeta).
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File build\caos.ps1 [-Semillas 1,2,3 | -Desde 1 -Hasta 3] [-Minutos 10]
#       [-Proyecto estacion|ruta.unicomp|ruta.unicompdir] [-SinPublicar] [-GuardarRegistros] [-Resultados carpeta]
# Cada semilla trabaja en %TEMP%\unicomp-caos\<semilla> (datos, temporales, caché de arduino-cli, copia del proyecto, corpus hostil,
# guardados y exportaciones) y la carpeta se borra al terminar. El proyecto nunca se toca: la app trabaja sobre una copia. De una
# semilla que falla se guardan caos.log (cada paso con su número), fallos\ (informes y minivolcado) y unicomp-error.txt en
# -Resultados (por defecto %TEMP%\unicomp-caos-resultados). Sin red (proxy a un puerto cerrado) ni portapapeles, diálogos ni
# programas externos (los simula la app). Al final compara antes y después %LOCALAPPDATA%\Unicomp, Documentos, Escritorio, %TEMP%,
# la caché de arduino-cli y las claves de Unicomp en HKCU, y falla si quedó algo. Sale con 0 si ninguna semilla falló y no quedó rastro.
[CmdletBinding(PositionalBinding = $false)]
param(
    # Con -File, «10,12» llega como un solo texto: se separa aquí.
    [string[]]$Semillas = @(),
    [int]$Desde = 1,
    [int]$Hasta = 3,
    [double]$Minutos = 10,
    [string]$Proyecto = 'estacion',
    [string]$Resultados = (Join-Path ([IO.Path]::GetTempPath()) 'unicomp-caos-resultados'),
    [switch]$SinPublicar,
    # Guarda también el caos.log de las semillas que pasan (para ver qué hizo).
    [switch]$GuardarRegistros,
    # Otro exe (uno publicado con sus PDB, para leer con cdb el minivolcado de un cuelgue); implica -SinPublicar.
    [string]$Exe = ''
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$Raiz = Split-Path -Parent $PSScriptRoot
if ($Exe) { $SinPublicar = $true; $Exe = (Resolve-Path -LiteralPath $Exe).Path } else { $Exe = Join-Path $Raiz 'dist\Unicomp\Unicomp.exe' }
$ErrorTxt = Join-Path (Split-Path -Parent $Exe) 'unicomp-error.txt'
$Base = Join-Path ([IO.Path]::GetTempPath()) 'unicomp-caos'
# El archivo con el que se reparten el PC las sesiones de la carpeta de arriba.
$Coordinacion = 'D:\Programas de uso libre\medicion-en-curso.txt'
$Semillas = @($Semillas -split '[,; ]+' | Where-Object { $_ } | ForEach-Object { [int]$_ })
if ($Semillas.Count -eq 0) { $Semillas = @($Desde..$Hasta) }
if ($Proyecto -ne 'estacion') { $Proyecto = (Resolve-Path -LiteralPath $Proyecto).Path }

function Titulo([string]$texto) { Write-Host ''; Write-Host "  $texto" -ForegroundColor Cyan }
function Bien([string]$texto) { Write-Host "    $texto" -ForegroundColor Green }
function Mal([string]$texto) { Write-Host "    $texto" -ForegroundColor Red }
function Nota([string]$texto) { Write-Host "    $texto" }

# Lo que el modo caos no puede tocar: lista de archivos con su fecha, para comparar al final.
function Foto-Rastro {
    $foto = @{}
    $carpetas = @(
        (Join-Path $env:LOCALAPPDATA 'Unicomp'),
        [Environment]::GetFolderPath('MyDocuments'),
        [Environment]::GetFolderPath('Desktop')
    )
    foreach ($c in $carpetas) {
        if (-not $c -or -not (Test-Path -LiteralPath $c)) { continue }
        # Hasta 3 niveles: lo que guarda la app cae arriba; recorrer Documentos entero tarda minutos.
        Get-ChildItem -LiteralPath $c -Recurse -Depth 3 -File -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\(node_modules|\.git)\\' } |
            ForEach-Object { $foto[$_.FullName] = $_.LastWriteTimeUtc.Ticks }
    }
    # La caché de compilación de arduino-cli: una carpeta por sketch compilado.
    $sketches = Join-Path $env:LOCALAPPDATA 'arduino\sketches'
    # Solo las de sketches del caos: las pruebas de otra tanda compilan a la vez y dejan las suyas.
    if (Test-Path -LiteralPath $sketches) {
        Get-ChildItem -LiteralPath $sketches -Force -ErrorAction SilentlyContinue | Where-Object {
            $opciones = Join-Path $_.FullName 'build.options.json'
            -not (Test-Path -LiteralPath $opciones) -or (Get-Content -LiteralPath $opciones -Raw -ErrorAction SilentlyContinue) -match 'unicomp-caos'
        } | ForEach-Object { $foto[$_.FullName] = 'carpeta' }
    }
    # De %TEMP% solo lo de arriba (otras apps lo cambian sin parar) y por nombre.
    @([IO.Path]::GetTempPath(), (Join-Path $env:LOCALAPPDATA 'Temp')) | Select-Object -Unique | ForEach-Object { Get-ChildItem -LiteralPath $_ -Force -ErrorAction SilentlyContinue } |
        Where-Object { $_.Name -notmatch '^unicomp-caos' -and $_.Name -match '(?i)unicomp|caos|openscad|renode|qemu' } |
        ForEach-Object { $foto[$_.FullName] = $_.LastWriteTimeUtc.Ticks }
    foreach ($clave in 'HKCU:\Software\Unicomp', 'HKCU:\Software\Classes\.unicomp', 'HKCU:\Software\Classes\unicomp', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs\.unicomp', 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\ComDlg32\OpenSavePidlMRU\unicomp') {
        if (Test-Path -LiteralPath $clave) { $foto[$clave] = (Get-ItemProperty -LiteralPath $clave -ErrorAction SilentlyContinue | Out-String).GetHashCode() }
    }
    return $foto
}

function Comparar-Rastro($antes, $despues) {
    $cambios = @()
    foreach ($k in $despues.Keys) {
        if (-not $antes.ContainsKey($k)) { $cambios += "nuevo: $k" }
        elseif ($antes[$k] -ne $despues[$k]) { $cambios += "cambiado: $k" }
    }
    return $cambios
}

# Si Rodaje tiene línea, se espera a que quede como mucho otra tanda; después se pone la propia.
function Coordinar([string]$linea) {
    for ($i = 0; $i -lt 240; $i++) {
        $lineas = @(Get-Content -LiteralPath $Coordinacion -Encoding UTF8 -ErrorAction SilentlyContinue | Where-Object { $_.Trim() })
        if (-not ($lineas -match '(?i)rodaje') -or $lineas.Count -le 1) { break }
        Nota "Hay $($lineas.Count) tandas con Rodaje en $Coordinacion; espero un minuto."
        Start-Sleep -Seconds 60
    }
    Add-Content -LiteralPath $Coordinacion -Value $linea -Encoding UTF8
}

function Descoordinar([string]$linea) {
    if (-not (Test-Path -LiteralPath $Coordinacion)) { return }
    $resto = @(Get-Content -LiteralPath $Coordinacion -Encoding UTF8 | Where-Object { $_ -ne $linea -and $_.Trim() })
    if ($resto.Count -eq 0) { Remove-Item -LiteralPath $Coordinacion -Force } else { Set-Content -LiteralPath $Coordinacion -Value $resto -Encoding UTF8 }
}

function Causa([string]$registro, [int]$codigo) {
    $log = if (Test-Path -LiteralPath $registro) { @(Get-Content -LiteralPath $registro -Encoding UTF8) } else { @() }
    $fallo = $log | Where-Object { $_ -match "^\d+`t[A-ZÁÉÍÓÚÑ]{4,}`t" } | Select-Object -First 1
    if ($fallo) { return $fallo }
    if ($codigo -ne 0) { return ('código 0x{0:X8}' -f $codigo) }
    return 'sin causa en caos.log'
}

# Los procesos que siguen vivos con el padre ya muerto (huérfanos) o de la lista «hijos al cerrar».
function Huerfanos([int]$padre, [string]$registro) {
    $todos = @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue)
    $ids = @{}
    foreach ($p in $todos) { if ($p.ParentProcessId -eq $padre) { $ids[[int]$p.ProcessId] = $p.Name } }
    $linea = if (Test-Path -LiteralPath $registro) { Select-String -LiteralPath $registro -Pattern '^caos: hijos al cerrar' -Encoding UTF8 | Select-Object -Last 1 } else { $null }
    if ($linea) {
        foreach ($par in ($linea.Line -split "`t")[1] -split ' ' | Where-Object { $_ -match '^\d+:' }) {
            $id, $nombre = $par -split ':', 2
            $vivo = $todos | Where-Object { $_.ProcessId -eq [int]$id -and $_.Name -eq $nombre }
            if ($vivo) { $ids[[int]$id] = $nombre }
        }
    }
    # Y sus descendientes.
    $cambio = $true
    while ($cambio) {
        $cambio = $false
        foreach ($p in $todos) { if ($ids.ContainsKey([int]$p.ParentProcessId) -and -not $ids.ContainsKey([int]$p.ProcessId)) { $ids[[int]$p.ProcessId] = $p.Name; $cambio = $true } }
    }
    return $ids
}

Titulo 'Modo caos de Unicomp'
if (-not $SinPublicar) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'app.ps1') -SoloPublicar
    if ($LASTEXITCODE -ne 0) { Mal 'No se pudo publicar.'; exit 1 }
}
if (-not (Test-Path -LiteralPath $Exe)) { Mal "Falta $Exe."; exit 1 }
Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue

$linea = "Claude-Unicomp caos $(Get-Date -Format 'HH:mm')"
$antes = Foto-Rastro
Coordinar $linea
$fallos = @()
$reloj = [Diagnostics.Stopwatch]::StartNew()
$variables = 'UNICOMP_DATOS', 'TEMP', 'TMP', 'ARDUINO_BUILD_CACHE_PATH', 'HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY'
$guardadas = @{}
foreach ($v in $variables) { $guardadas[$v] = [Environment]::GetEnvironmentVariable($v) }
try {
    foreach ($semilla in $Semillas) {
        $carpeta = Join-Path $Base $semilla
        if (Test-Path -LiteralPath $carpeta) { Remove-Item -LiteralPath $carpeta -Recurse -Force }
        $datos = Join-Path $carpeta 'datos'
        $tmp = Join-Path $carpeta 'tmp'
        # La carpeta de trabajo del proceso: lo que la app escriba con una ruta relativa cae aquí y se cuenta como fallo.
        $actual = Join-Path $carpeta 'actual'
        New-Item -ItemType Directory -Force -Path $datos, $tmp, $actual | Out-Null
        Remove-Item -LiteralPath $ErrorTxt -ErrorAction SilentlyContinue
        $env:UNICOMP_DATOS = $datos
        $env:TEMP = $tmp; $env:TMP = $tmp
        $env:ARDUINO_BUILD_CACHE_PATH = Join-Path $carpeta 'arduino'
        # Sin red: todo lo que use el proxy va a un puerto cerrado.
        $env:HTTP_PROXY = 'http://127.0.0.1:9'; $env:HTTPS_PROXY = 'http://127.0.0.1:9'; $env:ALL_PROXY = 'http://127.0.0.1:9'; $env:NO_PROXY = ''
        $argumentos = @('--caos', $semilla, $Minutos.ToString([Globalization.CultureInfo]::InvariantCulture), '--proyecto', ('"' + $Proyecto + '"'))
        $inicio = Get-Date
        $p = Start-Process -FilePath $Exe -ArgumentList $argumentos -WorkingDirectory $actual -PassThru
        foreach ($v in $variables) { [Environment]::SetEnvironmentVariable($v, $guardadas[$v]) }
        $null = $p.Handle
        $id = $p.Id
        # Preparar la estación (compilar en frío) y cerrar con lo pendiente cuentan aparte de los minutos.
        $limite = [int](($Minutos * 60 + 300) * 1000)
        $termino = $p.WaitForExit($limite)
        if (-not $termino) { try { $p.Kill() } catch { }; $p.WaitForExit(10000) | Out-Null }
        $p.Refresh()
        $codigo = if ($termino) { $p.ExitCode } else { -2 }
        $p.Dispose()
        $registro = Join-Path $datos 'caos.log'
        Start-Sleep -Seconds 2
        $huerfanos = Huerfanos $id $registro
        foreach ($h in $huerfanos.Keys) { try { Stop-Process -Id $h -Force -ErrorAction Stop } catch { } }
        $pasos = if (Test-Path -LiteralPath $registro) { @(Select-String -LiteralPath $registro -Pattern "^\d+`t[a-zñ]" -Encoding UTF8 -CaseSensitive).Count } else { 0 }
        $relativos = @(Get-ChildItem -LiteralPath $actual -Recurse -File -Force -ErrorAction SilentlyContinue)
        # Lo que la app deja en su TEMP al cerrar bien es lo que dejaría en el de la persona.
        $basura = @(Get-ChildItem -LiteralPath $tmp -Force -ErrorAction SilentlyContinue)
        $mal = -not $termino -or $codigo -ne 0 -or $huerfanos.Count -gt 0 -or (Test-Path -LiteralPath $ErrorTxt) -or $relativos.Count -gt 0 -or $basura.Count -gt 0
        $segundos = [int]((Get-Date) - $inicio).TotalSeconds
        if ($mal -or $GuardarRegistros) {
            $guardar = Join-Path $Resultados "semilla-$semilla"
            if (Test-Path -LiteralPath $guardar) { Remove-Item -LiteralPath $guardar -Recurse -Force }
            New-Item -ItemType Directory -Force -Path $guardar | Out-Null
            if (Test-Path -LiteralPath $registro) { Copy-Item -LiteralPath $registro -Destination $guardar }
            Get-ChildItem -LiteralPath (Join-Path $datos 'fallos') -File -ErrorAction SilentlyContinue | Copy-Item -Destination $guardar
            if (Test-Path -LiteralPath $ErrorTxt) { Move-Item -LiteralPath $ErrorTxt -Destination $guardar -Force }
        }
        if ($mal) {
            $causa = if (-not $termino) { 'no terminó a tiempo (cuelgue sin vigilante o cierre trabado)' }
                elseif ($codigo -ne 0) { Causa $registro $codigo }
                elseif ($huerfanos.Count -gt 0) { 'hijos huérfanos al cerrar: ' + (($huerfanos.GetEnumerator() | ForEach-Object { "$($_.Value) ($($_.Key))" }) -join ', ') }
                elseif ($relativos.Count -gt 0) { "escribió con ruta relativa: $($relativos[0].FullName.Substring($actual.Length))" }
                elseif ($basura.Count -gt 0) { 'dejó en TEMP: ' + (($basura | Select-Object -First 5 | ForEach-Object Name) -join ', ') }
                else { 'unicomp-error.txt' }
            $fallos += [pscustomobject]@{ Semilla = $semilla; Codigo = ('0x{0:X8}' -f $codigo); Pasos = $pasos; Causa = $causa; Carpeta = (Join-Path $Resultados "semilla-$semilla") }
            Mal ("Semilla {0}: falló tras {1} pasos y {2} s: {3}" -f $semilla, $pasos, $segundos, $causa)
        } else {
            Bien ("Semilla {0}: {1} pasos en {2} s sin fallos." -f $semilla, $pasos, $segundos)
        }
        for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $carpeta); $i++) {
            try { Remove-Item -LiteralPath $carpeta -Recurse -Force -ErrorAction Stop } catch { Start-Sleep -Seconds 2 }
        }
    }
}
finally {
    foreach ($v in $variables) { [Environment]::SetEnvironmentVariable($v, $guardadas[$v]) }
    Descoordinar $linea
    if ((Test-Path -LiteralPath $Base) -and @(Get-ChildItem -LiteralPath $Base -Force).Count -eq 0) { Remove-Item -LiteralPath $Base -Force }
}

$rastro = Comparar-Rastro $antes (Foto-Rastro)
Titulo ("Resumen: {0} semillas × {1} min sobre «{2}» en {3:0} min" -f $Semillas.Count, $Minutos, (Split-Path -Leaf $Proyecto), $reloj.Elapsed.TotalMinutes)
if ($fallos.Count -gt 0) {
    $fallos | Format-Table -AutoSize -Wrap | Out-String -Width 220 | ForEach-Object { Nota $_ }
    Nota "Registros e informes en $Resultados"
} else {
    Bien 'Ninguna semilla falló.'
}
if ($rastro.Count -gt 0) {
    Mal 'Quedó rastro fuera de la carpeta del caos (puede ser de otra tanda que corre a la vez; revísalo):'
    $rastro | Select-Object -First 30 | ForEach-Object { Nota "  $_" }
} else {
    Bien 'Sin rastro en LOCALAPPDATA\Unicomp, Documentos, Escritorio, la caché de arduino-cli, %TEMP% ni HKCU.'
}
if ($fallos.Count -gt 0 -or $rastro.Count -gt 0) { exit 1 }
exit 0
