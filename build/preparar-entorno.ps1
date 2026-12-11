# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Instala en .entorno\ el SDK de .NET fijado y la caché NuGet, sin tocar nada global.
# Uso: powershell -NoProfile -ExecutionPolicy Bypass -File build\preparar-entorno.ps1 [-Forzar]
#
# Si Rodaje ya tiene el mismo SDK en su .entorno\dotnet (con su marca .sdk-<versión>), se copia de ahí en vez de
# descargar 280 MB. Si no, descarga a .zip.part, verifica la huella SHA-512, descomprime en una carpeta temporal
# que ya trae la marca y la renombra (atómico). Los demás scripts miran esa marca.

param([switch]$Forzar)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# Fuente: https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json
# Se actualiza junto con global.json, que es lo que leen los demás scripts.
$SdkVersion = '10.0.403'
$SdkUrl     = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$SdkVersion/dotnet-sdk-$SdkVersion-win-x64.zip"
$SdkSha512  = '7a114c318fa7f1d9822991b534b2814d0e78386ceda816b371f5141acefe741d87ccb606ede06cadac8f9ac5070e32b708a67bbd1619ff5e5a7858a27874ef48'

function Paso([string]$texto) { Write-Host "[entorno] $texto" }

$Raiz    = Split-Path -Parent $PSScriptRoot
$Entorno = if ($env:UNICOMP_ENTORNO) { $env:UNICOMP_ENTORNO } else { Join-Path $Raiz '.entorno' }
$Marca   = ".sdk-$SdkVersion"
$Destino = Join-Path $Entorno 'dotnet'
$RodajeDotnet = Join-Path (Split-Path -Parent $Raiz) 'Rodaje\.entorno\dotnet'

try {
    $VersionGlobal = (Get-Content -LiteralPath (Join-Path $Raiz 'global.json') -Raw -Encoding UTF8 | ConvertFrom-Json).sdk.version
} catch { $VersionGlobal = $null }
if ($VersionGlobal -ne $SdkVersion) {
    Write-Host "global.json pide el SDK '$VersionGlobal', pero este script instala el $SdkVersion. Cambia los dos a la vez."
    exit 1
}

function Completo([string]$carpeta) {
    (Test-Path -LiteralPath (Join-Path $carpeta $Marca)) -and (Test-Path -LiteralPath (Join-Path $carpeta 'dotnet.exe')) -and
        (Test-Path -LiteralPath (Join-Path $carpeta "sdk\$SdkVersion"))
}

if (Test-Path -LiteralPath $Entorno) {
    Get-ChildItem -LiteralPath $Entorno -Directory | Where-Object { $_.Name -like 'dotnet.tmp-*' } | ForEach-Object {
        Paso "Borrando restos de una instalación anterior que no terminó: $($_.Name)"
        Remove-Item -LiteralPath $_.FullName -Recurse -Force
    }
}

if ((Completo $Destino) -and -not $Forzar) {
    Paso "Ya está el SDK de .NET $SdkVersion en .entorno\dotnet"
} else {
    New-Item -ItemType Directory -Force -Path $Entorno | Out-Null
    $temporal = Join-Path $Entorno ('dotnet.tmp-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))

    if (Completo $RodajeDotnet) {
        Paso "Copiando el SDK $SdkVersion desde $RodajeDotnet (misma versión y marca; así no se descargan 280 MB)..."
        Copy-Item -LiteralPath $RodajeDotnet -Destination $temporal -Recurse
    } else {
        $zip = Join-Path $Entorno "dotnet-sdk-$SdkVersion-win-x64.zip"
        if (-not (Test-Path -LiteralPath $zip)) {
            Paso "Descargando el SDK de .NET $SdkVersion (unos 280 MB, solo la primera vez)..."
            try {
                Invoke-WebRequest -Uri $SdkUrl -OutFile "$zip.part" -UseBasicParsing
            } catch {
                Write-Host "No se pudo descargar el SDK. Revisa la conexión a internet. Detalle: $($_.Exception.Message)"
                exit 1
            }
            Move-Item -LiteralPath "$zip.part" -Destination $zip -Force
        }
        Paso "Comprobando la huella SHA-512 del archivo descargado..."
        $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA512).Hash.ToLowerInvariant()
        if ($hash -ne $SdkSha512) {
            Remove-Item -LiteralPath $zip -Force
            Write-Host "El archivo descargado no coincide con la huella esperada, así que se borró. Vuelve a ejecutar el script."
            exit 1
        }
        Paso "Descomprimiendo en una carpeta temporal..."
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        try {
            [System.IO.Compression.ZipFile]::ExtractToDirectory($zip, $temporal)
            [System.IO.File]::WriteAllText((Join-Path $temporal $Marca), $SdkVersion)
        } catch {
            if (Test-Path -LiteralPath $temporal) { Remove-Item -LiteralPath $temporal -Recurse -Force -ErrorAction SilentlyContinue }
            Write-Host "No se pudo descomprimir el SDK. Puede faltar espacio en el disco. Detalle: $($_.Exception.Message)"
            exit 1
        }
        Remove-Item -LiteralPath $zip -Force
    }

    if (-not (Completo $temporal)) {
        Remove-Item -LiteralPath $temporal -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "La copia del SDK quedó incompleta (falta dotnet.exe, sdk\$SdkVersion o la marca $Marca)."
        exit 1
    }
    if (Test-Path -LiteralPath $Destino) {
        Paso "Quitando la versión anterior de .entorno\dotnet..."
        try { Remove-Item -LiteralPath $Destino -Recurse -Force } catch {
            Remove-Item -LiteralPath $temporal -Recurse -Force -ErrorAction SilentlyContinue
            Write-Host "No se pudo borrar .entorno\dotnet: cierra las compilaciones abiertas y vuelve a intentarlo. Detalle: $($_.Exception.Message)"
            exit 1
        }
    }
    [System.IO.Directory]::Move($temporal, $Destino)
    Paso "Listo: SDK de .NET $SdkVersion en .entorno\dotnet."
}

New-Item -ItemType Directory -Force -Path (Join-Path $Entorno 'nuget') | Out-Null
Paso "Entorno listo dentro del proyecto."
