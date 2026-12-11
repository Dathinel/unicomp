# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Publica Unicomp (src\Unicomp.App: WinUI 3 sin empaquetar, autocontenido, Native AOT) en dist\Unicomp y lo abre.
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File build\app.ps1
#   ... -SinPublicar     abre el exe ya publicado sin recompilar
#   ... -Publicar        recompila aunque src\ no haya cambiado
#   ... -SoloPublicar    recompila si hace falta y no abre la app
#   ... -Autoprueba      abre el exe con --autoprueba: arma LED + resistencia + fuente en la protoboard, simula, deja dist\autoprueba.png,
#                        dist\autoprueba-alfa.png (render fuera de pantalla, fondo transparente), dist\autoprueba-cenital.png y
#                        dist\autoprueba-fc51.png (protoboard con rótulos y FC-51 apoyado), dist\autoprueba-claro.png (la ventana
#                        tras pasar al tema Claro en caliente), dist\autoprueba-preferencias.png (el diálogo de Preferencias),
#                        dist\autoprueba-inspector.png (el inspector tras cambiar 220 → 4,7k),
#                        dist\autoprueba-cables.png (ESP32 con cables en arco, puente y recto), dist\autoprueba-patas.png
#                        (dos resistencias con las patas a 3 y a 7 huecos), dist\autoprueba-sin-banco.png (la ventana con el
#                        banco cerrado del todo), dist\autoprueba-humo.png (C3: LED quemado con humo, resistencia al rojo
#                        y altavoz sobre el zumbador), dist\autoprueba-informe.html (D1: informe HTML autocontenido
#                        del montaje de autoprueba, < 2 MB) y
#                        dist\autoprueba.txt (GPU, cuadros, triángulos, ms) y se cierra solo. El exe admite además --tema claro|grafito
#                        para arrancar la autoprueba con ese tema
#   ... -Medir           abre el exe con --medir: monta 20 piezas y 30 cables, mide fps, ediciones, pulsador y primer cuadro, deja
#                        dist\medir.txt (cifras de docs\experimentos.md §5) y se cierra solo
# Solo recompila si el exe falta o algún fuente de src\ es más nuevo que él. Sale con 0 si todo fue bien.
param(
    [switch]$SinPublicar,
    [switch]$Publicar,
    [switch]$SoloPublicar,
    [switch]$Autoprueba,
    [switch]$Medir
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$Raiz = Split-Path -Parent $PSScriptRoot
if ($env:UNICOMP_ENTORNO) { $Entorno = $env:UNICOMP_ENTORNO } else { $Entorno = Join-Path $Raiz '.entorno' }
$DotnetDir = Join-Path $Entorno 'dotnet'
$Dotnet = Join-Path $DotnetDir 'dotnet.exe'
$Sdk = (Get-Content -LiteralPath (Join-Path $Raiz 'global.json') -Raw -Encoding UTF8 | ConvertFrom-Json).sdk.version
$Proyecto = Join-Path $Raiz 'src\Unicomp.App\Unicomp.App.csproj'
$Salida = Join-Path $Raiz 'dist\Unicomp'
$Exe = Join-Path $Salida 'Unicomp.exe'

function Titulo([string]$texto) { Write-Host ''; Write-Host "  $texto" -ForegroundColor Cyan }
function Bien([string]$texto) { Write-Host "    $texto" -ForegroundColor Green }
function Mal([string]$texto) { Write-Host "    $texto" -ForegroundColor Red }
function Nota([string]$texto) { Write-Host "    $texto" }
function Corto([string]$texto) { return $texto.Replace($Raiz + '\', '') }

function Publicar {
    & (Join-Path $PSScriptRoot 'empaquetar.ps1') | Out-Host
    if ($LASTEXITCODE -ne 0) { Mal 'No se pudo preparar la biblioteca de paquetes.'; return $false }
    Titulo 'Compilando Unicomp a código nativo (Native AOT, puede tardar unos minutos)...'
    if (-not (Test-Path -LiteralPath $Dotnet) -or -not (Test-Path -LiteralPath (Join-Path $DotnetDir ".sdk-$Sdk"))) {
        Mal "No encuentro el SDK de .NET del proyecto en $DotnetDir. Haz doble clic en Probar.bat, que lo prepara solo."
        return $false
    }

    # Las mismas variables que build\dotnet-local.cmd.
    $env:DOTNET_ROOT = $DotnetDir
    $env:NUGET_PACKAGES = Join-Path $Entorno 'nuget'
    $env:DOTNET_CLI_HOME = $Entorno
    $env:DOTNET_MULTILEVEL_LOOKUP = '0'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_CLI_FORCE_UTF8_ENCODING = '1'
    $env:PATH = "$DotnetDir;$env:PATH"
    # VsDevCmd.bat corre vswhere.exe desde la carpeta actual; con ella en el PATH no falla al buscar link.exe.
    $instaladorVs = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
    if (Test-Path -LiteralPath (Join-Path $instaladorVs 'vswhere.exe')) { $env:PATH = "$env:PATH;$instaladorVs" }

    & $Dotnet restore $Proyecto --locked-mode -p:Configuration=Release --nologo -m:2 -nodeReuse:false | Out-Host
    if ($LASTEXITCODE -ne 0) { Mal 'No se pudo restaurar con los lockfiles.'; return $false }

    $resultados = Join-Path $Raiz 'TestResults'
    New-Item -ItemType Directory -Force -Path $resultados | Out-Null
    $log = Join-Path $resultados 'app-publicar.log'
    if (Test-Path -LiteralPath $Salida) { Remove-Item -LiteralPath $Salida -Recurse -Force }

    $lineas = New-Object System.Collections.Generic.List[string]
    $anterior = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Dotnet publish $Proyecto -c Release -o $Salida --no-restore --nologo -m:$(if ($env:UNICOMP_MSBUILD_NODOS) { $env:UNICOMP_MSBUILD_NODOS } else { 4 }) 2>&1 | ForEach-Object { $lineas.Add("$_") }
        $codigo = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $anterior
    }
    [System.IO.File]::WriteAllLines($log, $lineas, (New-Object System.Text.UTF8Encoding($false)))
    # MSBuild imprime cada diagnóstico dos veces (al momento y en el resumen); la palabra puede venir traducida.
    $avisos = @($lineas | Where-Object { $_ -match '(?i)\b(error|warning|advertencia)\s+[A-Z]{2,}\d+\s*:' } |
        ForEach-Object { ($_ -replace '\s+\[[^\]]+\.csproj[^\]]*\]\s*$', '').Trim() } | Select-Object -Unique)
    if ($codigo -ne 0 -or -not (Test-Path -LiteralPath $Exe)) {
        Mal 'No se pudo publicar Unicomp.'
        if (($lineas -join "`n") -match '(?i)link\.exe|vswhere|Platform linker|desktop development with C\+\+|Desarrollo para el escritorio') {
            Nota 'Native AOT necesita el enlazador de C++ de Microsoft. Instala Visual Studio Build Tools 2022 con'
            Nota '"Desarrollo para el escritorio con C++":'
            Nota '  winget install Microsoft.VisualStudio.2022.BuildTools --override "--add Microsoft.VisualStudio.Workload.VCTools --includeRecommended --passive"'
        }
        @($avisos | Select-Object -First 15) | ForEach-Object { Nota ('  ' + (Corto $_)) }
        Nota "Registro completo: $(Corto $log)"
        return $false
    }
    if ($avisos.Count -gt 0) {
        Mal "La publicación dejó $($avisos.Count) advertencia(s), y el proyecto exige cero:"
        $avisos | Select-Object -First 15 | ForEach-Object { Nota ('  ' + (Corto $_)) }
        return $false
    }

    Get-ChildItem -LiteralPath $Salida -Filter '*.pdb' -Recurse | Remove-Item -Force
    Get-ChildItem -LiteralPath $Salida -File | Where-Object { $_.Name -like 'Unicomp.*.xml' -or $_.Name -like 'Rodaje.*.xml' } | Remove-Item -Force
    & (Join-Path $PSScriptRoot 'avisos-terceros.ps1') -Dist $Salida -Entorno $Entorno -Publicar | ForEach-Object { Nota $_ }
    if ($LASTEXITCODE -ne 0) { Mal 'Faltan avisos de terceros.'; return $false }
    $archivos = Get-ChildItem -LiteralPath $Salida -File -Recurse
    Bien 'Publicado sin advertencias (ni de recorte ni de AOT).'
    Nota ("Ejecutable: {0} ({1:0.0} MB)" -f (Corto $Exe), ((Get-Item -LiteralPath $Exe).Length / 1MB))
    Nota ("Carpeta completa: {0:0.0} MB en {1} archivos. Se puede copiar a otro PC tal cual." -f (($archivos | Measure-Object -Property Length -Sum).Sum / 1MB), $archivos.Count)
    # Las guías de serie se copian a dist\guias: el exe las busca junto a dist\Unicomp (EditorServices.GuidesDirectory).
    $guiasDestino = Join-Path $Raiz 'dist\guias'
    if (Test-Path -LiteralPath $guiasDestino) { Remove-Item -LiteralPath $guiasDestino -Recurse -Force }
    Copy-Item -LiteralPath (Join-Path $Raiz 'guias') -Destination $guiasDestino -Recurse
    Nota ("Guías: {0} copiadas a {1}." -f (@(Get-ChildItem -LiteralPath $guiasDestino -Filter '*.json').Count), (Corto $guiasDestino))
    # La guía de usuario viaja igual: docs\guia se copia a dist\guia-de-usuario, que el exe busca junto a dist\Unicomp (Services\UserGuide).
    $guiaDestino = Join-Path $Raiz 'dist\guia-de-usuario'
    if (Test-Path -LiteralPath $guiaDestino) { Remove-Item -LiteralPath $guiaDestino -Recurse -Force }
    Copy-Item -LiteralPath (Join-Path $Raiz 'docs\guia') -Destination $guiaDestino -Recurse
    Nota ("Guía de usuario: {0} archivos copiados a {1}." -f (@(Get-ChildItem -LiteralPath $guiaDestino -Recurse -File).Count), (Corto $guiaDestino))
    return $true
}

Titulo 'Unicomp'
$hayCambios = $Publicar -or -not (Test-Path -LiteralPath $Exe)
if (-not $hayCambios) {
    $fechaExe = (Get-Item -LiteralPath $Exe).LastWriteTimeUtc
    $hayCambios = [bool](Get-ChildItem -LiteralPath (Join-Path $Raiz 'src') -Recurse -File -Include *.cs, *.csproj, *.xaml, *.hlsl, *.manifest |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.LastWriteTimeUtc -gt $fechaExe } | Select-Object -First 1)
}
if (($hayCambios -and -not $SinPublicar) -or -not (Test-Path -LiteralPath $Exe)) {
    if (-not (Publicar)) { Write-Host ''; exit 1 }
}
if ($SoloPublicar) { Bien 'Unicomp está compilado y listo para abrir.'; exit 0 }

# Sin DOTNET_ROOT: un exe de Native AOT no debe necesitar nada de .NET para arrancar.
Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue
# Ajustes y fallos del exe en dist\autoprueba-datos (AppDataPaths lee UNICOMP_DATOS): no toca los datos de la persona.
$env:UNICOMP_DATOS = Join-Path $Raiz 'dist\autoprueba-datos'
$fallos = Join-Path $env:UNICOMP_DATOS 'fallos'
# Cada autoprueba o medición parte de los ajustes de fábrica: lo que dejó la anterior (la proporción del banco al tope) la hacía fallar.
if ($Autoprueba -or $Medir) { Remove-Item -LiteralPath (Join-Path $env:UNICOMP_DATOS 'ajustes.json') -ErrorAction SilentlyContinue }
function Informe { return Get-ChildItem -LiteralPath $fallos -Filter *.txt -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -Last 1 }

if ($Autoprueba) {
    Titulo 'Autoprueba del exe publicado (la ventana se abre y se cierra sola)...'
    $png = Join-Path $Raiz 'dist\autoprueba.png'
    $alfa = Join-Path $Raiz 'dist\autoprueba-alfa.png'
    $cenital = Join-Path $Raiz 'dist\autoprueba-cenital.png'
    $fc51 = Join-Path $Raiz 'dist\autoprueba-fc51.png'
    $catalogo = Join-Path $Raiz 'dist\autoprueba-catalogo.png'
    $inicio = Join-Path $Raiz 'dist\autoprueba-inicio.png'
    $claro = Join-Path $Raiz 'dist\autoprueba-claro.png'
    $preferencias = Join-Path $Raiz 'dist\autoprueba-preferencias.png'
    $inspector = Join-Path $Raiz 'dist\autoprueba-inspector.png'
    $cables = Join-Path $Raiz 'dist\autoprueba-cables.png'
    $patas = Join-Path $Raiz 'dist\autoprueba-patas.png'
    $sinBanco = Join-Path $Raiz 'dist\autoprueba-sin-banco.png'
    $humo = Join-Path $Raiz 'dist\autoprueba-humo.png'
    $pieza = Join-Path $Raiz 'dist\autoprueba-pieza.png'
    $informe = Join-Path $Raiz 'dist\autoprueba-informe.html'
    $codigoPng = Join-Path $Raiz 'dist\autoprueba-codigo.png'
    $txt = Join-Path $Raiz 'dist\autoprueba.txt'
    Remove-Item -LiteralPath $png, $alfa, $cenital, $fc51, $catalogo, $inicio, $claro, $preferencias, $inspector, $cables, $patas, $sinBanco, $humo, $pieza, $informe, $codigoPng, $txt -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $fallos -Recurse -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $Exe -ArgumentList '--autoprueba' -PassThru
    $null = $p.Handle
    # 300 s: con C4 (el estudio de movimiento buscando choques, unos 8 s, y las interferencias de la estación y del organizador) pasa de 60;
    # la línea micro (F1.8) añade la compilación de la estación (de 0 a 90 s según la caché de arduino-cli) y 10 s simulados a ~0,2×;
    # la línea codigo (F2) compila dos veces una copia de la estación (con el error y sin él: ~20 s cada una con la caché, 60 s en frío);
    # la línea fisica (F5) arma Jolt con la estación y la corre un segundo.
    # la línea depurador (F3) rearma la estación con su gdbstub y la corre hasta el cuarto pulso del viento (≈ 1,6 s simulados a ~0,15×).
    # 900 s: con cuatro rondas compilando y probando a la vez la autoprueba pasó de 10 min (17-nov, E0+A0).
    # 1500 s: la línea stm32 (F11) compila dos sketches con el núcleo STM32 (de 1 a 2 min en frío) y arranca Renode tres veces.
    if (-not $p.WaitForExit(1500000)) { $p.Kill(); Mal 'Unicomp no terminó la autoprueba en 1500 s.'; exit 1 }
    $p.Refresh()
    if ($p.ExitCode -ne 0 -or (Informe)) {
        Mal "Unicomp terminó con código $($p.ExitCode)."
        if (Informe) { Get-Content -LiteralPath (Informe).FullName -Encoding UTF8 | ForEach-Object { Nota $_ } }
        exit 1
    }
    $faltan = @($png, $alfa, $cenital, $fc51, $catalogo, $inicio, $claro, $preferencias, $inspector, $cables, $patas, $sinBanco, $humo, $pieza, $informe, $codigoPng, $txt | Where-Object { -not (Test-Path -LiteralPath $_) })
    if ($faltan.Count -gt 0) { Mal ('Faltan: ' + (($faltan | ForEach-Object { Corto $_ }) -join ', ') + '.'); exit 1 }
    Bien 'Autoprueba correcta:'
    Get-Content -LiteralPath $txt -Encoding UTF8 | ForEach-Object { Nota $_ }
    Nota "Imagen: $(Corto $png); con fondo transparente (1920x1080): $(Corto $alfa); cenital: $(Corto $cenital); FC-51: $(Corto $fc51); catálogo: $(Corto $catalogo); Inicio: $(Corto $inicio); Claro: $(Corto $claro); Preferencias: $(Corto $preferencias); Inspector: $(Corto $inspector); cables: $(Corto $cables); patas: $(Corto $patas); sin banco: $(Corto $sinBanco); humo: $(Corto $humo); pieza: $(Corto $pieza); informe: $(Corto $informe); código: $(Corto $codigoPng)"
    exit 0
}

if ($Medir) {
    Titulo 'Medición del exe publicado (20 piezas y 30 cables; la ventana se abre, orbita unos segundos y se cierra sola)...'
    $txt = Join-Path $Raiz 'dist\medir.txt'
    Remove-Item -LiteralPath $txt -ErrorAction SilentlyContinue; Remove-Item -LiteralPath $fallos -Recurse -ErrorAction SilentlyContinue
    $p = Start-Process -FilePath $Exe -ArgumentList '--medir' -PassThru
    $null = $p.Handle
    if (-not $p.WaitForExit(120000)) { $p.Kill(); Mal 'Unicomp no terminó la medición en 120 s.'; exit 1 }
    $p.Refresh()
    if ($p.ExitCode -ne 0 -or (Informe) -or -not (Test-Path -LiteralPath $txt)) {
        Mal "Unicomp terminó con código $($p.ExitCode)."
        if (Informe) { Get-Content -LiteralPath (Informe).FullName -Encoding UTF8 | ForEach-Object { Nota $_ } }
        exit 1
    }
    Bien 'Medición correcta:'
    Get-Content -LiteralPath $txt -Encoding UTF8 | ForEach-Object { Nota $_ }
    exit 0
}

Start-Process -FilePath $Exe
Bien 'Unicomp abierto.'
exit 0
