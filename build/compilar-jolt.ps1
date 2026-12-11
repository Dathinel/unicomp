# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Compila con MSVC el motor de física (diseno-micros-fisica.md §5.1):
#   - Jolt Physics 5.7.0 (estático, en precisión simple y determinista entre plataformas)
#   - dentro del envoltorio propio native\unicomp_jolt (API en C, como unicomp_occt), como unicomp_jolt.dll.
# Deja unicomp_jolt.dll y la licencia de Jolt en native\bin\jolt (sin versionar). La DLL lleva el runtime de C++ estático: no pide msvcp140.
# F0.5 usó joltc (amerkoleci) con native\jolt\joltc-jolt-5.7.patch; desde F5 la API es propia (experimentos\JoltCubo es de F0 y pide joltc).
# Uso: powershell -NoProfile -ExecutionPolicy Bypass -File build\compilar-jolt.ps1 [-Hilos 6] [-Limpio]
param(
    [int]$Hilos = 6,
    [switch]$Limpio
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$Raiz = Split-Path -Parent $PSScriptRoot
if ($env:UNICOMP_ENTORNO) { $Entorno = $env:UNICOMP_ENTORNO } else { $Entorno = Join-Path $Raiz '.entorno' }
$Dir = Join-Path $Entorno 'jolt'

# Versión fijada: la etiqueta oficial y el SHA-256 del zip que da GitHub para ella.
$Jolt = @{
    Nombre = 'Jolt'; Version = 'v5.7.0'; Carpeta = 'JoltPhysics-5.7.0'
    Url = 'https://github.com/jrouwe/JoltPhysics/archive/refs/tags/v5.7.0.zip'
    Sha256 = 'e98f1c5b3e7227a96e7aef9c7ffc25fb35bb1cfe16c69207442bd4c1a447d924'
}

function Paso([string]$texto) { Write-Host "[compilar-jolt] $texto" }
function Falla([string]$texto) { Write-Host "[compilar-jolt] $texto" -ForegroundColor Red; exit 1 }
function Ejecutar([string]$exe, [string[]]$argumentos) {
    & $exe @argumentos | Out-Host
    if ($LASTEXITCODE -ne 0) { Falla "Falló: $exe $($argumentos -join ' ')" }
}

# Entorno de MSVC x64, como en compilar-occt.ps1.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { Falla 'No encuentro vswhere.exe: hace falta Visual Studio 2022 (o Build Tools) con "Desarrollo para el escritorio con C++".' }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$vcvars = if ($vs) { Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat' } else { '' }
if (-not $vcvars -or -not (Test-Path -LiteralPath $vcvars)) { Falla 'No encuentro vcvars64.bat: instala "Desarrollo para el escritorio con C++" en Visual Studio 2022.' }
$env:PATH = "$env:PATH;$(Split-Path $vswhere)"
cmd /c "`"$vcvars`" >nul && set" | ForEach-Object { if ($_ -match '^([^=]+)=(.*)$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] } }
$cmake = (Get-Command cmake -ErrorAction SilentlyContinue).Source
if (-not $cmake -or -not (Get-Command ninja -ErrorAction SilentlyContinue)) { Falla 'vcvars64 no dejó CMake ni Ninja en el PATH: añade "Herramientas de CMake de C++ para Windows" en el instalador de Visual Studio.' }

function Preparar-Fuente($dep) {
    $zip = Join-Path $Dir "descarga\$($dep.Carpeta).zip"
    $fuente = Join-Path $Dir "fuente\$($dep.Carpeta)"
    if (-not (Test-Path -LiteralPath $zip)) {
        New-Item -ItemType Directory -Force -Path (Split-Path $zip) | Out-Null
        Paso "Bajando $($dep.Nombre) $($dep.Version) de $($dep.Url)..."
        Invoke-WebRequest -Uri $dep.Url -OutFile "$zip.parcial" -UseBasicParsing
        Move-Item -LiteralPath "$zip.parcial" -Destination $zip -Force
    }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $dep.Sha256) { Remove-Item -LiteralPath $zip -Force; Falla "El zip de $($dep.Nombre) no es el fijado (SHA-256 $hash). Se borró; vuelve a correr el script." }
    if (-not (Test-Path -LiteralPath $fuente)) {
        Paso "Descomprimiendo $($dep.Nombre)..."
        $destino = Join-Path $Dir 'fuente'
        New-Item -ItemType Directory -Force -Path $destino | Out-Null
        Ejecutar (Join-Path $env:SystemRoot 'System32\tar.exe') @('-xf', $zip, '-C', $destino)
    }
    return $fuente
}

$fuenteJolt = Preparar-Fuente $Jolt
$obra = Join-Path $Dir 'obra-unicomp'
if ($Limpio) { Remove-Item -LiteralPath $obra -Recurse -Force -ErrorAction SilentlyContinue }

$nativo = Join-Path $Raiz 'native\unicomp_jolt'
Paso "Configurando native\unicomp_jolt con Jolt $($Jolt.Version)..."
Ejecutar $cmake @('-G', 'Ninja', '-S', $nativo, '-B', $obra, '-DCMAKE_BUILD_TYPE=Release', "-DJOLT_PHYSICS_ROOT=$($fuenteJolt.Replace('\', '/'))")
$reloj = [Diagnostics.Stopwatch]::StartNew()
Paso "Compilando con $Hilos hilos..."
Ejecutar $cmake @('--build', $obra, '--parallel', "$Hilos", '--target', 'unicomp_jolt')
Paso ("Compilado en {0:0.0} min." -f $reloj.Elapsed.TotalMinutes)

$dll = Join-Path $obra 'unicomp_jolt.dll'
if (-not (Test-Path -LiteralPath $dll)) { Falla "No encuentro $dll." }
$bin = Join-Path $Raiz 'native\bin\jolt'
Remove-Item -LiteralPath $bin -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $bin | Out-Null
Copy-Item -LiteralPath $dll -Destination $bin
# MIT pide el aviso de copyright con la copia (docs\legal.md).
Copy-Item -LiteralPath (Join-Path $fuenteJolt 'LICENSE') -Destination (Join-Path $bin 'LICENSE-jolt.txt')
Paso ("native\bin\jolt\unicomp_jolt.dll: {0:0.00} MB" -f ((Get-Item (Join-Path $bin 'unicomp_jolt.dll')).Length / 1MB))
Paso 'Listo.'
exit 0
