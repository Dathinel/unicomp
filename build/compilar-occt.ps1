# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Compila con MSVC el kernel del CAD (diseno-cad.md §2.3, ronda C0):
#   - Open CASCADE (OCCT) 8.0.1, solo los toolkits de modelado, STEP y líneas ocultas, en <entorno>\occt;
#   - Manifold 3.5.5 con su API en C (manifoldc), en <entorno>\manifold;
#   - el envoltorio propio native\unicomp_occt (unicomp_occt.dll).
# Deja las DLL de ejecución en native\bin\occt y native\bin\manifold (sin versionar); Unicomp.Core las copia a su salida,
# a la de las pruebas y a dist\Unicomp. OCCT y Manifold se compilan una sola vez por entorno (marca .listo-*); el envoltorio, siempre.
# Uso: powershell -NoProfile -ExecutionPolicy Bypass -File build\compilar-occt.ps1 [-Hilos 6] [-Limpio]
param(
    [int]$Hilos = 6,
    [switch]$Limpio
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$Raiz = Split-Path -Parent $PSScriptRoot
if ($env:UNICOMP_ENTORNO) { $Entorno = $env:UNICOMP_ENTORNO } else { $Entorno = Join-Path $Raiz '.entorno' }

# Versiones fijadas: la etiqueta oficial y el SHA-256 del zip que da GitHub para ella.
$Occt = @{
    Nombre = 'OCCT'; Version = 'V8_0_1'; Carpeta = 'OCCT-8_0_1'
    Url = 'https://github.com/Open-Cascade-SAS/OCCT/archive/refs/tags/V8_0_1.zip'
    Sha256 = '7c033d917ee8f040c0512d289dcc5f02c148889d5bac17c3e25639accb44f0da'
    Dir = Join-Path $Entorno 'occt'
}
$Manifold = @{
    Nombre = 'Manifold'; Version = 'v3.5.5'; Carpeta = 'manifold-3.5.5'
    Url = 'https://github.com/elalish/manifold/archive/refs/tags/v3.5.5.zip'
    Sha256 = '2b1116dcb6bf78835cf1beee804e741a6b36118dbde47f414cc035e7b91a11ca'
    Dir = Join-Path $Entorno 'manifold'
}

# Los toolkits que pide el CAD; CMake añade sus dependencias (TKXCAF arrastra TKService, TKV3d y TKVCAF, sin OpenGL ni FreeType).
$Toolkits = 'TKPrim;TKBO;TKBool;TKFillet;TKOffset;TKFeat;TKShHealing;TKMesh;TKHLR;TKDESTEP'
$OpcionesOcct = @(
    '-DINSTALL_DIR_LAYOUT=Unix', '-DBUILD_LIBRARY_TYPE=Shared', '-DBUILD_CPP_STANDARD=C++17',
    '-DBUILD_MODULE_FoundationClasses=OFF', '-DBUILD_MODULE_ModelingData=OFF', '-DBUILD_MODULE_ModelingAlgorithms=OFF',
    '-DBUILD_MODULE_Visualization=OFF', '-DBUILD_MODULE_ApplicationFramework=OFF', '-DBUILD_MODULE_DataExchange=OFF',
    '-DBUILD_MODULE_Draw=OFF', "-DBUILD_ADDITIONAL_TOOLKITS=$Toolkits",
    '-DUSE_FREETYPE=OFF', '-DUSE_OPENGL=OFF', '-DUSE_GLES2=OFF', '-DUSE_D3D=OFF', '-DUSE_TK=OFF', '-DUSE_TBB=OFF',
    '-DUSE_RAPIDJSON=OFF', '-DUSE_DRACO=OFF', '-DUSE_EIGEN=OFF', '-DUSE_FREEIMAGE=OFF', '-DUSE_FFMPEG=OFF', '-DUSE_OPENVR=OFF',
    # Con No_Exception (lo de serie en Release) OCCT no comprueba rangos ni nulos y un error acaba en acceso indebido: aquí se quieren las excepciones.
    '-DBUILD_RELEASE_DISABLE_EXCEPTIONS=OFF',
    '-DBUILD_DOC_Overview=OFF', '-DBUILD_DOC_RefMan=OFF', '-DBUILD_GTEST=OFF', '-DBUILD_RESOURCES=OFF'
)
$OpcionesManifold = @(
    '-DBUILD_SHARED_LIBS=ON', '-DMANIFOLD_CBIND=ON', '-DMANIFOLD_CROSS_SECTION=ON', '-DMANIFOLD_PAR=OFF',
    '-DMANIFOLD_TEST=OFF', '-DMANIFOLD_PYBIND=OFF', '-DMANIFOLD_USE_BUILTIN_CLIPPER2=ON'
)

function Paso([string]$texto) { Write-Host "[compilar-occt] $texto" }
function Falla([string]$texto) { Write-Host "[compilar-occt] $texto" -ForegroundColor Red; exit 1 }
function Ejecutar([string]$exe, [string[]]$argumentos) {
    # A la consola: si saliera por la tubería, se mezclaría con lo que devuelven las funciones que llaman.
    & $exe @argumentos | Out-Host
    if ($LASTEXITCODE -ne 0) { Falla "Falló: $exe $($argumentos -join ' ')" }
}

# Entorno de MSVC x64 (vcvars64.bat de Visual Studio 2022, que también pone en el PATH el CMake y el Ninja que trae).
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { Falla 'No encuentro vswhere.exe: hace falta Visual Studio 2022 (o Build Tools) con "Desarrollo para el escritorio con C++".' }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
$vcvars = if ($vs) { Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat' } else { '' }
if (-not $vcvars -or -not (Test-Path -LiteralPath $vcvars)) { Falla 'No encuentro vcvars64.bat: instala "Desarrollo para el escritorio con C++" en Visual Studio 2022.' }
Paso "MSVC: $vcvars"
# vcvars64 corre vswhere.exe por nombre; con su carpeta en el PATH no se queja.
$env:PATH = "$env:PATH;$(Split-Path $vswhere)"
cmd /c "`"$vcvars`" >nul && set" | ForEach-Object { if ($_ -match '^([^=]+)=(.*)$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] } }
$cmake = (Get-Command cmake -ErrorAction SilentlyContinue).Source
if (-not $cmake -or -not (Get-Command ninja -ErrorAction SilentlyContinue)) { Falla 'vcvars64 no dejó CMake ni Ninja en el PATH: añade "Herramientas de CMake de C++ para Windows" en el instalador de Visual Studio.' }
Paso "CMake: $cmake"

function Preparar-Fuente($dep) {
    $zip = Join-Path $dep.Dir "descarga\$($dep.Carpeta).zip"
    $fuente = Join-Path $dep.Dir "fuente\$($dep.Carpeta)"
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
        $destino = Join-Path $dep.Dir 'fuente'
        New-Item -ItemType Directory -Force -Path $destino | Out-Null
        Ejecutar (Join-Path $env:SystemRoot 'System32\tar.exe') @('-xf', $zip, '-C', $destino)
    }
    return $fuente
}

function Compilar-Dependencia($dep, [string[]]$opciones) {
    $instalado = Join-Path $dep.Dir 'instalado'
    $obra = Join-Path $dep.Dir 'obra'
    $huella = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes(($opciones -join ';') + $dep.Sha256))).Replace('-', '').Substring(0, 12)
    $marca = Join-Path $dep.Dir ".listo-$($dep.Version)-$huella"
    if ($Limpio) { Remove-Item -LiteralPath $obra, $instalado -Recurse -Force -ErrorAction SilentlyContinue; Remove-Item (Join-Path $dep.Dir '.listo-*') -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $marca) { Paso "$($dep.Nombre) $($dep.Version) ya está compilado ($instalado)."; return $instalado }
    $fuente = Preparar-Fuente $dep
    Paso "Configurando $($dep.Nombre) $($dep.Version)..."
    Ejecutar $cmake (@('-G', 'Ninja', '-S', $fuente, '-B', $obra, '-DCMAKE_BUILD_TYPE=Release', "-DCMAKE_INSTALL_PREFIX=$instalado", "-DINSTALL_DIR=$instalado") + $opciones)
    $reloj = [Diagnostics.Stopwatch]::StartNew()
    Paso "Compilando $($dep.Nombre) con $Hilos hilos..."
    Ejecutar $cmake @('--build', $obra, '--parallel', "$Hilos")
    Ejecutar $cmake @('--install', $obra)
    Paso ("$($dep.Nombre) compilado en {0:0.0} min." -f $reloj.Elapsed.TotalMinutes)
    Set-Content -LiteralPath $marca -Value (Get-Date -Format o) -Encoding ASCII
    return $instalado
}

$occtInstalado = Compilar-Dependencia $Occt $OpcionesOcct
$manifoldInstalado = Compilar-Dependencia $Manifold $OpcionesManifold

# El envoltorio se compila siempre (es código del repositorio); Ninja solo rehace lo que cambió.
$nativo = Join-Path $Raiz 'native\unicomp_occt'
$obraNativo = Join-Path $nativo 'obj'
Paso 'Compilando native\unicomp_occt...'
Ejecutar $cmake @('-G', 'Ninja', '-S', $nativo, '-B', $obraNativo, '-DCMAKE_BUILD_TYPE=Release', "-DOpenCASCADE_DIR=$occtInstalado\lib\cmake\opencascade")
Ejecutar $cmake @('--build', $obraNativo, '--parallel', "$Hilos")

# Solo lo que se carga en ejecución: las DLL, sin .lib, .pdb ni cabeceras.
$binOcct = Join-Path $Raiz 'native\bin\occt'
$binManifold = Join-Path $Raiz 'native\bin\manifold'
Remove-Item -LiteralPath $binOcct, $binManifold -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $binOcct, $binManifold | Out-Null
Copy-Item -Path (Join-Path $occtInstalado 'bin\TK*.dll') -Destination $binOcct
Copy-Item -LiteralPath (Join-Path $obraNativo 'unicomp_occt.dll') -Destination $binOcct
Copy-Item -Path (Join-Path $manifoldInstalado 'bin\*.dll') -Destination $binManifold
# El runtime de C++ que piden esas DLL no viene garantizado en Windows: se despliega junto a ellas (despliegue local del
# redistribuible de Visual C++, permitido como «código distribuible»). Windows lo busca primero en la carpeta de la DLL que lo pide.
$crt = Get-ChildItem -Path (Join-Path $vs 'VC\Redist\MSVC\*\x64\Microsoft.VC14*.CRT') -Directory | Sort-Object FullName | Select-Object -Last 1
if (-not $crt) { Falla 'No encuentro VC\Redist\MSVC\<versión>\x64\Microsoft.VC14x.CRT en Visual Studio.' }
foreach ($carpeta in @($binOcct, $binManifold)) {
    foreach ($dll in @('msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll')) { Copy-Item -LiteralPath (Join-Path $crt.FullName $dll) -Destination $carpeta }
}
# Los textos de licencia viajan con las DLL (LGPL 2.1 §6 y excepción OCCT; Apache-2.0 §4): ver docs\legal.md.
$fuenteOcct = Preparar-Fuente $Occt
$fuenteManifold = Preparar-Fuente $Manifold
Copy-Item -LiteralPath (Join-Path $fuenteOcct 'LICENSE_LGPL_21.txt'), (Join-Path $fuenteOcct 'OCCT_LGPL_EXCEPTION.txt') -Destination $binOcct
Copy-Item -LiteralPath (Join-Path $fuenteManifold 'LICENSE') -Destination (Join-Path $binManifold 'LICENSE-manifold.txt')

foreach ($carpeta in @($binOcct, $binManifold)) {
    $dlls = @(Get-ChildItem -LiteralPath $carpeta -Filter *.dll)
    Paso ("{0}: {1} DLL, {2:0.0} MB" -f $carpeta.Replace($Raiz + '\', ''), $dlls.Count, (($dlls | Measure-Object Length -Sum).Sum / 1MB))
    $dlls | Sort-Object Length -Descending | ForEach-Object { Write-Host ("    {0,-24} {1,8:0.00} MB" -f $_.Name, ($_.Length / 1MB)) }
}
Paso 'Listo.'
exit 0
