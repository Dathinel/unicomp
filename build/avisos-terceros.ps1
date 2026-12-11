# Compatible con Windows PowerShell 5.1. No publica ni compila.
param(
    [Parameter(Mandatory = $true)][string]$Dist,
    [string]$Entorno,
    [string]$Tabla
)
$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding $false
$raiz = Split-Path -Parent $PSScriptRoot
if (-not $Tabla) { $Tabla = Join-Path $PSScriptRoot 'avisos-terceros.json' }
if (-not $Entorno) {
    if ($env:UNICOMP_ENTORNO) { $Entorno = $env:UNICOMP_ENTORNO }
    else { $Entorno = Join-Path $raiz '.entorno' }
}
try {
    $Dist = (Get-Item -LiteralPath $Dist -ErrorAction Stop).FullName.TrimEnd('\')
    $tablaDatos = [IO.File]::ReadAllText($Tabla, [Text.Encoding]::UTF8) | ConvertFrom-Json
    $ficheros = @(Get-ChildItem -LiteralPath $Dist -Recurse -File | ForEach-Object {
        $_.FullName.Substring($Dist.Length + 1).Replace('\', '/')
    } | Sort-Object)
    $cubiertos = @{}
    $errores = New-Object 'Collections.Generic.List[string]'
    # Los comodines no atraviesan directorios; ** sí. Coincidencia sin distinguir mayúsculas.
    function Coincide([string]$glob) {
        $patron = [regex]::Escape($glob.Replace('\', '/')).Replace('\*\*', '.*').Replace('\*', '[^/]*').Replace('\?', '[^/]')
        @($ficheros | Where-Object { $_ -match ('^' + $patron + '$') })
    }
    foreach ($componente in $tablaDatos.componentes) {
        if (@($componente.textos).Count -eq 0 -and $componente.licencia -ne 'NOASSERTION') {
            $errores.Add("Componente sin textos: $($componente.id)")
        }
        foreach ($glob in $componente.archivos) {
            $coincidencias = @(Coincide $glob)
            if ($coincidencias.Count -eq 0 -and -not $componente.opcional) {
                $errores.Add("Glob sin archivos ($($componente.id)): $glob")
            }
            foreach ($archivo in $coincidencias) { $cubiertos[$archivo] = $true }
        }
    }
    foreach ($glob in $tablaDatos.propios) {
        $coincidencias = @(Coincide $glob)
        if ($coincidencias.Count -eq 0) { $errores.Add("Glob propio sin archivos: $glob") }
        foreach ($archivo in $coincidencias) { $cubiertos[$archivo] = $true }
    }
    $binarios = @($ficheros | Where-Object { $_ -match '\.(dll|exe|winmd|pri|repl|wasm)$' })
    foreach ($archivo in $binarios) {
        if (-not $cubiertos.ContainsKey($archivo)) { $errores.Add("Binario sin aviso: $archivo") }
    }
    $textos = @{}
    $referencias = @{}
    $contenido = New-Object 'Collections.Generic.List[string]'
    $contenido.Add($tablaDatos.cabecera)
    $contenido.Add("`r`nINDICE")
    $numero = 0
    foreach ($componente in $tablaDatos.componentes) {
        $numero++
        $contenido.Add("$numero. $($componente.nombre)")
    }
    $numero = 0
    foreach ($componente in $tablaDatos.componentes) {
        $numero++
        $contenido.Add("`r`n===== $numero. $($componente.nombre) =====")
        foreach ($campo in @('id', 'version', 'licencia', 'copyright', 'dondeVa', 'nota')) {
            if ($componente.$campo) { $contenido.Add("${campo}: $($componente.$campo)") }
        }
        foreach ($ruta in $componente.textos) {
            $rutaReal = $ruta.Replace('%ENTORNO%', $Entorno).Replace('%DIST%', $Dist)
            if (-not [IO.Path]::IsPathRooted($rutaReal)) { $rutaReal = Join-Path $raiz $rutaReal }
            if (-not [IO.File]::Exists($rutaReal)) { $errores.Add("Falta texto ($($componente.id)): $ruta"); continue }
            $texto = [IO.File]::ReadAllText($rutaReal, [Text.Encoding]::UTF8)
            if ([string]::IsNullOrWhiteSpace($texto)) { $errores.Add("Texto vacio ($($componente.id)): $ruta"); continue }
            # Deduplicar por contenido, incluso si dos paquetes tienen copias con saltos distintos.
            $clave = $texto.Replace("`r`n", "`n").Trim()
            if ($textos.ContainsKey($clave)) {
                $contenido.Add("Texto: $ruta (vease seccion $($referencias[$clave])).")
            } else {
                $textos[$clave] = $true
                $referencias[$clave] = $numero
                $contenido.Add("`r`nTexto: $ruta`r`n$texto")
            }
        }
    }
    $licencia = Join-Path $raiz 'LICENSE'
    if (-not [IO.File]::Exists($licencia)) { $errores.Add('Falta texto: LICENSE') }
    elseif ([string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($licencia, [Text.Encoding]::UTF8))) { $errores.Add('Texto vacio: LICENSE') }
    if ($errores.Count -gt 0) {
        $errores | ForEach-Object { Write-Output $_ }
        exit 1
    }
    [IO.File]::WriteAllText((Join-Path $Dist 'AVISOS-TERCEROS.txt'), ($contenido -join "`r`n") + "`r`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $Dist 'LICENSE.txt'), [IO.File]::ReadAllText($licencia, [Text.Encoding]::UTF8), $utf8)
    Write-Output ("Avisos: {0} componentes, {1} binarios cubiertos, {2} textos distintos." -f $tablaDatos.componentes.Count, $binarios.Count, $textos.Count)
    exit 0
} catch {
    Write-Output "No se pudieron generar los avisos: $_"
    exit 1
}
