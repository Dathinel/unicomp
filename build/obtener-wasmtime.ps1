# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Baja la API en C publicada de Wasmtime (diseno-micros-fisica.md §4.3, ronda F0.5) para los comportamientos en WebAssembly.
# Deja wasmtime.dll y su licencia en native\bin\wasmtime (sin versionar). La descarga queda en <entorno>\wasmtime.
# Uso: powershell -NoProfile -ExecutionPolicy Bypass -File build\obtener-wasmtime.ps1
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$Raiz = Split-Path -Parent $PSScriptRoot
if ($env:UNICOMP_ENTORNO) { $Entorno = $env:UNICOMP_ENTORNO } else { $Entorno = Join-Path $Raiz '.entorno' }
$Dir = Join-Path $Entorno 'wasmtime'

# Versión fijada: el zip oficial de la versión y su SHA-256 (el que publica GitHub en la versión).
$Carpeta = 'wasmtime-v50.0.1-x86_64-windows-c-api'
$Url = "https://github.com/bytecodealliance/wasmtime/releases/download/v50.0.1/$Carpeta.zip"
$Sha256 = '8b461d9dc12b076d0414b1023433bbb2dc08d3b1c0f0a156853ede35f0147802'

function Paso([string]$texto) { Write-Host "[obtener-wasmtime] $texto" }
function Falla([string]$texto) { Write-Host "[obtener-wasmtime] $texto" -ForegroundColor Red; exit 1 }

$zip = Join-Path $Dir "descarga\$Carpeta.zip"
if (-not (Test-Path -LiteralPath $zip)) {
    New-Item -ItemType Directory -Force -Path (Split-Path $zip) | Out-Null
    Paso "Bajando $Url..."
    Invoke-WebRequest -Uri $Url -OutFile "$zip.parcial" -UseBasicParsing
    Move-Item -LiteralPath "$zip.parcial" -Destination $zip -Force
}
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
if ($hash -ne $Sha256) { Remove-Item -LiteralPath $zip -Force; Falla "El zip no es el fijado (SHA-256 $hash). Se borró; vuelve a correr el script." }
$fuente = Join-Path $Dir "fuente\$Carpeta"
if (-not (Test-Path -LiteralPath $fuente)) {
    Paso 'Descomprimiendo...'
    New-Item -ItemType Directory -Force -Path (Join-Path $Dir 'fuente') | Out-Null
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $zip -C (Join-Path $Dir 'fuente')
    if ($LASTEXITCODE -ne 0) { Falla 'No se pudo descomprimir.' }
}

# La DLL completa (con compilador Cranelift y wat2wasm); la de min\ solo carga módulos ya compilados.
$bin = Join-Path $Raiz 'native\bin\wasmtime'
Remove-Item -LiteralPath $bin -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $bin | Out-Null
Copy-Item -LiteralPath (Join-Path $fuente 'lib\wasmtime.dll') -Destination $bin
# Apache-2.0 §4: la licencia viaja con la DLL (docs\legal.md).
Copy-Item -LiteralPath (Join-Path $fuente 'LICENSE') -Destination (Join-Path $bin 'LICENSE-wasmtime.txt')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'licencias\THIRD-PARTY-wasmtime.txt') -Destination (Join-Path $bin 'THIRD-PARTY-wasmtime.txt')
Paso ("native\bin\wasmtime\wasmtime.dll: {0:0.00} MB" -f ((Get-Item (Join-Path $bin 'wasmtime.dll')).Length / 1MB))
Paso 'Listo.'
exit 0
