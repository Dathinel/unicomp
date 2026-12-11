# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# No compila ni publica. Todos los temporales quedan dentro del worktree.
$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding $false
$raiz = Split-Path -Parent $PSScriptRoot
$temporal = Join-Path $raiz ('TestResults\avisos-prueba-' + [guid]::NewGuid().ToString('N'))
$script = Join-Path $PSScriptRoot 'avisos-terceros.ps1'
$powershell = Join-Path $PSHOME 'powershell.exe'
function Afirmar($condicion, $mensaje) { if (-not $condicion) { throw $mensaje } }
try {
    $null = New-Item -ItemType Directory -Path $temporal -Force
    $dist = Join-Path $temporal 'salida con espacios'
    $null = New-Item -ItemType Directory -Path $dist
    [IO.File]::WriteAllText((Join-Path $dist 'Propio.exe'), '', $utf8)
    [IO.File]::WriteAllText((Join-Path $dist 'Inventada.dll'), '', $utf8)
    $texto = Join-Path $temporal 'licencia.txt'
    [IO.File]::WriteAllText($texto, 'Licencia de prueba unica', $utf8)
    $tabla = Join-Path $temporal 'tabla.json'
    $datos = @{ cabecera='Cabecera de prueba'; propios=@('Propio.exe'); componentes=@() }
    function Guardar { [IO.File]::WriteAllText($tabla, ($datos | ConvertTo-Json -Depth 6), $utf8) }
    $testEnvironment = Join-Path $temporal 'entorno'
    $testAssets = Join-Path $temporal 'project.assets.json'
    function Ejecutar { & $powershell -NoProfile -ExecutionPolicy Bypass -File $script -Dist $dist -Tabla $tabla -Entorno $testEnvironment -AssetsFile $testAssets @args }
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'Inventada.dll') 'No detecto Inventada.dll sin aviso.'
    Write-Output 'OK: Inventada.dll sin entrada sale 1 y la nombra.'
    $componente = @{ id='inventada'; nombre='Inventada'; version='1'; licencia='MIT'; copyright='Prueba'; dondeVa='raiz'; archivos=@('Inventada.dll'); textos=@($texto) }
    $datos.componentes = @($componente)
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 0) ($salida -join "`n")
    foreach ($nombre in 'AVISOS-TERCEROS.txt','LICENSE.txt') {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $dist $nombre))
        Afirmar ($bytes.Length -gt 0 -and -not ($bytes.Length -ge 3 -and $bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191)) "Salida vacia o con BOM: $nombre"
    }
    Write-Output 'OK: al anadir la entrada sale 0 y genera ambos textos sin BOM.'
    $componente.archivos = @('Inventada.dll','NoExiste.dll')
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'NoExiste.dll') 'No rechaza un glob obsoleto.'
    $componente.archivos = @('Inventada.dll')
    $componente.textos = @((Join-Path $temporal 'falta.txt'))
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'falta.txt') 'No rechaza texto ausente.'
    [IO.File]::WriteAllText($texto, '', $utf8)
    $componente.textos = @($texto)
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'vacio') 'No rechaza texto vacio.'
    [IO.File]::WriteAllText($texto, 'Licencia de prueba unica', $utf8)
    $otro = $componente.Clone()
    $otro.id = 'opcional'; $otro.nombre = 'Opcional'; $otro.archivos = @('agx\AgX_Base_sRGB.cube'); $otro.opcional = $true
    $datos.componentes = @($componente, $otro)
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 0) ($salida -join "`n")
    $aviso = [IO.File]::ReadAllText((Join-Path $dist 'AVISOS-TERCEROS.txt'), [Text.Encoding]::UTF8)
    Afirmar ([regex]::Matches($aviso, 'Licencia de prueba unica').Count -eq 1) 'Repite un texto compartido.'
    Write-Output 'OK: glob obsoleto, texto ausente/vacio, componente opcional y deduplicacion.'

    $packages = [ordered]@{
        'Microsoft.WindowsAppSDK' = '9.0.0'
        'Microsoft.WindowsAppSDK.WinUI' = '7.1.2'
        'Microsoft.WindowsAppSDK.Foundation' = '7.2.3'
        'Microsoft.WindowsAppSDK.InteractiveExperiences' = '7.3.4'
        'Microsoft.WindowsAppSDK.Base' = '7.4.5'
        'Microsoft.Web.WebView2' = '8.1.2'
    }
    $libraries = @{}
    foreach ($entry in $packages.GetEnumerator()) {
        $libraries["$($entry.Key)/$($entry.Value)"] = @{ type = 'package' }
        $directory = Join-Path $testEnvironment ("nuget\$($entry.Key.ToLowerInvariant())\$($entry.Value)")
        [IO.Directory]::CreateDirectory($directory) | Out-Null
        foreach ($file in 'license.txt', 'NOTICE.txt') {
            [IO.File]::WriteAllText((Join-Path $directory $file), "$($entry.Key) $($entry.Value) $file", $utf8)
        }
    }
    [IO.File]::WriteAllText($testAssets, (@{ libraries = $libraries } | ConvertTo-Json -Depth 5), $utf8)
    $sdk = @{ id='windows-app-sdk'; nombre='Windows App SDK'; version='obsoleta'; licencia='Microsoft'; archivos=@('Microsoft.UI.Xaml.dll'); textos=@('obsoleto') }
    $webview = @{ id='webview2'; nombre='WebView2'; version='obsoleta'; licencia='BSD'; archivos=@('WebView2Loader.dll','Microsoft.Web.WebView2.Core.dll'); textos=@('obsoleto') }
    $datos.componentes = @($componente, $sdk, $webview)
    [IO.File]::WriteAllText((Join-Path $dist 'Microsoft.UI.Xaml.dll'), '', $utf8)
    Guardar
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 0) ($salida -join "`n")
    $licenses = Join-Path $dist 'licenses'
    foreach ($name in 'WinUI','Foundation','InteractiveExperiences','Base') {
        $version = $packages["Microsoft.WindowsAppSDK.$name"]
        foreach ($file in 'license.txt', 'NOTICE.txt') {
            $copy = Join-Path $licenses "WindowsAppSDK.$name-$version-$file"
            $original = Join-Path $testEnvironment "nuget\microsoft.windowsappsdk.$($name.ToLowerInvariant())\$version\$file"
            Afirmar ((Get-FileHash -LiteralPath $copy).Hash -eq (Get-FileHash -LiteralPath $original).Hash) "Copia alterada: $copy"
        }
    }
    $notice = [IO.File]::ReadAllText((Join-Path $licenses 'MICROSOFT-COMPONENTS.txt'))
    $expectedVersion = '9.0.0 (component packages Microsoft.WindowsAppSDK.WinUI 7.1.2, .Foundation 7.2.3, .InteractiveExperiences 7.3.4 and .Base 7.4.5)'
    $template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'licencias\MICROSOFT-COMPONENTS.txt'))
    Afirmar ($notice -ceq $template.Replace('[exact version]', $expectedVersion)) 'Aviso de Microsoft o versiones incorrectos.'
    Afirmar (-not (Test-Path -LiteralPath (Join-Path $licenses 'WebView2-8.1.2-LICENSE.txt'))) 'Copia WebView2 sin binarios.'
    Afirmar (Test-Path -LiteralPath (Join-Path $licenses 'MSVC-runtime.txt')) 'No copia los terminos de Visual C++.'
    Write-Output 'OK: licenses conserva bytes, versiones de assets, aviso exacto, Visual C++; omite WebView2 sin binarios.'

    $missingLicense = Join-Path $testEnvironment 'nuget\microsoft.windowsappsdk.winui\7.1.2\license.txt'
    $savedLicense = [IO.File]::ReadAllBytes($missingLicense)
    Remove-Item -LiteralPath $missingLicense
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'winui.*license.txt') 'No rechaza license.txt de Microsoft ausente.'
    [IO.File]::WriteAllBytes($missingLicense, $savedLicense)
    Write-Output 'OK: falta license.txt de Microsoft y sale 1, incluso con una copia anterior en licenses.'

    [IO.File]::WriteAllText((Join-Path $dist 'WebView2Loader.dll'), '', $utf8)
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 0) ($salida -join "`n")
    foreach ($file in 'LICENSE.txt','NOTICE.txt') {
        Afirmar (Test-Path -LiteralPath (Join-Path $licenses "WebView2-8.1.2-$file")) "No copia WebView2 $file."
    }
    $webviewNotice = Join-Path $testEnvironment 'nuget\microsoft.web.webview2\8.1.2\NOTICE.txt'
    Remove-Item -LiteralPath $webviewNotice
    $salida = @(Ejecutar)
    Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'webview2.*NOTICE.txt') 'No rechaza NOTICE de WebView2 ausente.'
    [IO.File]::WriteAllText($webviewNotice, 'Aviso WebView2', $utf8)
    Write-Output 'OK: WebView2 solo con binarios; exige LICENSE y NOTICE.'

    $salida = @(Ejecutar -Publicar)
    $exception = Join-Path $raiz 'LICENSE-EXCEPTION'
    if ([IO.File]::Exists($exception)) {
        Afirmar ($LASTEXITCODE -eq 0) ($salida -join "`n")
        Afirmar ((Get-FileHash -LiteralPath $exception).Hash -eq (Get-FileHash -LiteralPath (Join-Path $dist 'LICENSE-EXCEPTION.txt')).Hash) 'No copia LICENSE-EXCEPTION exactamente.'
    } else {
        Afirmar ($LASTEXITCODE -eq 1 -and ($salida -join "`n") -match 'LICENSE-EXCEPTION') 'Publicar permite LICENSE-EXCEPTION ausente.'
    }
    Write-Output 'OK: LICENSE-EXCEPTION se copia si existe y es obligatoria con -Publicar.'
} finally {
    $resuelto = [IO.Path]::GetFullPath($temporal)
    if (-not $resuelto.StartsWith($raiz.TrimEnd('\') + '\TestResults\avisos-prueba-', [StringComparison]::OrdinalIgnoreCase)) { throw 'Temporal fuera del worktree.' }
    if (Test-Path -LiteralPath $resuelto) { Remove-Item -LiteralPath $resuelto -Recurse -Force }
}
exit 0
