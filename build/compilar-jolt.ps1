# Compila con MSVC el motor de física (diseno-micros-fisica.md §5.1, ronda F0.5):
#   - Jolt Physics 5.7.0 (estático, en precisión simple y determinista entre plataformas)
#   - dentro de la API en C joltc (amerkoleci/joltc, sin etiquetas: fijada por commit), como joltc.dll.
# Deja joltc.dll y las licencias en native\bin\jolt (sin versionar). joltc.dll lleva el runtime de C++ estático: no pide msvcp140.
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

# Versiones fijadas: la etiqueta o el commit oficial y el SHA-256 del zip que da GitHub para ellos.
$Jolt = @{
    Nombre = 'Jolt'; Version = 'v5.7.0'; Carpeta = 'JoltPhysics-5.7.0'
    Url = 'https://github.com/jrouwe/JoltPhysics/archive/refs/tags/v5.7.0.zip'
    Sha256 = 'e98f1c5b3e7227a96e7aef9c7ffc25fb35bb1cfe16c69207442bd4c1a447d924'
}
# joltc 2bbcf73 (15-oct-2026) trae Jolt 5.6.0 por FetchContent; JOLT_PHYSICS_ROOT lo cambia por el 5.7.0 de arriba, y
# native\jolt\joltc-jolt-5.7.patch adapta joltc.cpp a la API de 5.7 sin tocar joltc.h (CreateJobs, determinismo fijo, EstimateCollisionResponse).
$Joltc = @{
    Nombre = 'joltc'; Version = '2bbcf73b1bec261e0351814662922f1b4784454c'; Carpeta = 'joltc-2bbcf73b1bec261e0351814662922f1b4784454c'
    Url = 'https://github.com/amerkoleci/joltc/archive/2bbcf73b1bec261e0351814662922f1b4784454c.zip'
    Sha256 = '0c268ffdaaf32757fea96c06c555cf9822fd0714b887aa380f10402512772d30'
    Parche = Join-Path $Raiz 'native\jolt\joltc-jolt-5.7.patch'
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
        if ($dep.Parche) {
            Paso "Parcheando $($dep.Nombre)..."
            # .entorno puede estar dentro del repositorio: el techo hace que git apply trate la fuente como carpeta suelta.
            $env:GIT_CEILING_DIRECTORIES = $destino
            Ejecutar git @('-C', $fuente, 'apply', '--whitespace=nowarn', $dep.Parche)
            Remove-Item Env:GIT_CEILING_DIRECTORIES
        }
    }
    return $fuente
}

$fuenteJolt = Preparar-Fuente $Jolt
$fuenteJoltc = Preparar-Fuente $Joltc
$obra = Join-Path $Dir 'obra'
if ($Limpio) { Remove-Item -LiteralPath $obra -Recurse -Force -ErrorAction SilentlyContinue }

$opciones = @(
    "-DJOLT_PHYSICS_ROOT=$($fuenteJolt.Replace('\', '/'))",'-DJPH_BUILD_SHARED=ON', '-DJPH_SAMPLES=OFF', '-DJPH_TESTS=OFF', '-DJPH_INSTALL=OFF',
    '-DDOUBLE_PRECISION=OFF', '-DOBJECT_LAYER_BITS=32', '-DCROSS_PLATFORM_DETERMINISTIC=ON', '-DGENERATE_DEBUG_SYMBOLS=OFF', '-DENABLE_ALL_WARNINGS=OFF',
    # El cómputo en GPU de 5.6+ (pelo y tela) no hace falta y pediría compilar sombreadores.
    '-DJPH_USE_DX12=OFF', '-DJPH_USE_VK=OFF', '-DJPH_USE_MTL=OFF',
    '-DUSE_STATIC_MSVC_RUNTIME_LIBRARY=ON', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded'
)
Paso "Configurando joltc $($Joltc.Version.Substring(0, 7)) con Jolt $($Jolt.Version)..."
Ejecutar $cmake (@('-G', 'Ninja', '-S', $fuenteJoltc, '-B', $obra, '-DCMAKE_BUILD_TYPE=Release') + $opciones)
$reloj = [Diagnostics.Stopwatch]::StartNew()
Paso "Compilando con $Hilos hilos..."
Ejecutar $cmake @('--build', $obra, '--parallel', "$Hilos", '--target', 'joltc')
Paso ("Compilado en {0:0.0} min." -f $reloj.Elapsed.TotalMinutes)

$dll = Get-ChildItem -LiteralPath $obra -Filter joltc.dll -Recurse | Select-Object -First 1
if (-not $dll) { Falla "No encuentro joltc.dll en $obra." }
$bin = Join-Path $Raiz 'native\bin\jolt'
Remove-Item -LiteralPath $bin -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $bin | Out-Null
Copy-Item -LiteralPath $dll.FullName -Destination $bin
# MIT pide el aviso de copyright con la copia (docs\legal.md).
Copy-Item -LiteralPath (Join-Path $fuenteJolt 'LICENSE') -Destination (Join-Path $bin 'LICENSE-jolt.txt')
Copy-Item -LiteralPath (Join-Path $fuenteJoltc 'LICENSE') -Destination (Join-Path $bin 'LICENSE-joltc.txt')
Paso ("native\bin\jolt\joltc.dll: {0:0.00} MB" -f ((Get-Item (Join-Path $bin 'joltc.dll')).Length / 1MB))
Paso 'Listo.'
exit 0
