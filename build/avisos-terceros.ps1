# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Compatible con Windows PowerShell 5.1. No publica ni compila.
param(
    [Parameter(Mandatory = $true)][string]$Dist,
    [string]$Entorno,
    [string]$Tabla,
    [string]$AssetsFile,
    [switch]$Publicar
)
$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding $false
$raiz = Split-Path -Parent $PSScriptRoot
if (-not $Tabla) { $Tabla = Join-Path $PSScriptRoot 'avisos-terceros.json' }
if (-not $AssetsFile) { $AssetsFile = Join-Path $raiz 'src\Unicomp.App\obj\project.assets.json' }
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
    $licenseCopies = [ordered]@{}
    $microsoftNotice = $null
    $sdkComponent = $tablaDatos.componentes | Where-Object id -eq 'windows-app-sdk'
    $webviewComponent = $tablaDatos.componentes | Where-Object id -eq 'webview2'
    $hasWebview = @($ficheros | Where-Object { $_ -match '(^|/)(Microsoft\.Web\.WebView2\.[^/]+|WebView2Loader)\.(dll|winmd)$' }).Count -gt 0
    if ($webviewComponent -and -not $hasWebview) {
        $tablaDatos.componentes = @($tablaDatos.componentes | Where-Object id -ne 'webview2')
    }
    if ($sdkComponent -or $hasWebview) {
        if (-not [IO.File]::Exists($AssetsFile)) { throw "Falta project.assets.json: $AssetsFile. Compila Unicomp.App antes de generar los avisos." }
        $assets = [IO.File]::ReadAllText($AssetsFile) | ConvertFrom-Json
        $packages = @{}
        foreach ($library in $assets.libraries.PSObject.Properties) {
            if ($library.Value.type -eq 'package') {
                $id, $version = $library.Name -split '/', 2
                $packages[$id] = $version
            }
        }
        function Get-PackageDirectory([string]$id) {
            if (-not $packages.ContainsKey($id)) { throw "Falta el paquete $id en $AssetsFile." }
            Join-Path $Entorno ('nuget\' + $id.ToLowerInvariant() + '\' + $packages[$id])
        }
        function Add-PackageLicense([string]$id, [string]$name, [string]$file) {
            $source = Join-Path (Get-PackageDirectory $id) $file
            $licenseCopies["$name-$($packages[$id])-$file"] = $source
            $source
        }
        if ($sdkComponent) {
            $sdkTexts = @()
            $componentVersions = @()
            foreach ($name in 'WinUI', 'Foundation', 'InteractiveExperiences', 'Base') {
                $id = "Microsoft.WindowsAppSDK.$name"
                $packageDirectory = Get-PackageDirectory $id
                $componentVersions += $(if ($name -eq 'WinUI') { "$id $($packages[$id])" } else { ".$name $($packages[$id])" })
                $hasLicense = [IO.File]::Exists((Join-Path $packageDirectory 'license.txt'))
                if ($name -eq 'Base' -and -not $hasLicense) {
                    $nuspecPath = Join-Path $packageDirectory ($id.ToLowerInvariant() + '.nuspec')
                    [xml]$nuspec = [IO.File]::ReadAllText($nuspecPath)
                    $hasLicense = $nuspec.package.metadata.license.type -eq 'file'
                }
                if ($name -ne 'Base' -or $hasLicense) {
                    $sdkTexts += Add-PackageLicense $id "WindowsAppSDK.$name" 'license.txt'
                }
                if ($name -eq 'WinUI' -or [IO.File]::Exists((Join-Path $packageDirectory 'NOTICE.txt'))) {
                    $sdkTexts += Add-PackageLicense $id "WindowsAppSDK.$name" 'NOTICE.txt'
                }
            }
            $sdkVersion = '(component packages ' + ($componentVersions[0..2] -join ', ') + ' and ' + $componentVersions[3] + ')'
            if ($packages.ContainsKey('Microsoft.WindowsAppSDK')) { $sdkVersion = $packages['Microsoft.WindowsAppSDK'] + ' ' + $sdkVersion }
            $sdkComponent.version = $sdkVersion
            $sdkComponent.textos = $sdkTexts
            $template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'licencias\MICROSOFT-COMPONENTS.txt'))
            $microsoftNotice = $template.Replace('[exact version]', $sdkVersion)
        }
        if ($hasWebview) {
            if (-not $webviewComponent) { throw 'Hay binarios de WebView2 pero falta su entrada en la tabla de avisos.' }
            $id = 'Microsoft.Web.WebView2'
            $webviewComponent.textos = @(
                Add-PackageLicense $id 'WebView2' 'LICENSE.txt'
                Add-PackageLicense $id 'WebView2' 'NOTICE.txt'
            )
            $webviewComponent.version = $packages[$id]
            $webviewComponent | Add-Member -NotePropertyName opcional -NotePropertyValue $true -Force
        }
    }
    $runtimeLicense = Join-Path $PSScriptRoot 'licencias\MSVC-runtime.txt'
    if ([IO.File]::Exists($runtimeLicense)) { $licenseCopies['MSVC-runtime.txt'] = $runtimeLicense }
    $windowsSdkLicense = Join-Path $PSScriptRoot 'licencias\Microsoft-Windows-SDK.txt'
    if ($sdkComponent) { $licenseCopies['Microsoft-Windows-SDK.txt'] = $windowsSdkLicense }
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
    $exception = Join-Path $raiz 'LICENSE-EXCEPTION'
    if ([IO.File]::Exists($exception)) {
        if ([string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($exception))) { $errores.Add('Texto vacio: LICENSE-EXCEPTION') }
    } elseif ($Publicar) { $errores.Add('Falta texto: LICENSE-EXCEPTION (obligatorio al publicar).') }
    foreach ($source in $licenseCopies.Values) {
        if (-not [IO.File]::Exists($source)) { $errores.Add("Falta licencia de Microsoft: $source") }
        elseif ([string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($source))) { $errores.Add("Texto vacio: $source") }
    }
    if ($errores.Count -gt 0) {
        $errores | ForEach-Object { Write-Output $_ }
        exit 1
    }
    [IO.File]::WriteAllText((Join-Path $Dist 'AVISOS-TERCEROS.txt'), ($contenido -join "`r`n") + "`r`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $Dist 'LICENSE.txt'), [IO.File]::ReadAllText($licencia, [Text.Encoding]::UTF8), $utf8)
    if ([IO.File]::Exists($exception)) { Copy-Item -LiteralPath $exception -Destination (Join-Path $Dist 'LICENSE-EXCEPTION.txt') -Force }
    $licenseDirectory = Join-Path $Dist 'licenses'
    [IO.Directory]::CreateDirectory($licenseDirectory) | Out-Null
    foreach ($entry in $licenseCopies.GetEnumerator()) {
        Copy-Item -LiteralPath $entry.Value -Destination (Join-Path $licenseDirectory $entry.Key) -Force
    }
    if ($microsoftNotice) { [IO.File]::WriteAllText((Join-Path $licenseDirectory 'MICROSOFT-COMPONENTS.txt'), $microsoftNotice, $utf8) }
    Write-Output ("Avisos: {0} componentes, {1} binarios cubiertos, {2} textos distintos." -f $tablaDatos.componentes.Count, $binarios.Count, $textos.Count)
    exit 0
} catch {
    Write-Output "No se pudieron generar los avisos: $_"
    exit 1
}
