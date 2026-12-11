# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Compila libqemu-xtensa.dll y qemu-system-xtensa.exe del fork de lcgamboa (rama picsimlab-esp32, commit fijado) con
# los parches de native\qemu-esp32\parches, con MSYS2 UCRT64; después el módulo unicomp-mcu-esp32 (native\unicomp-mcu-esp32)
# y, de tools\qemu-anfitrion, el anfitrión mínimo y el mundo de prueba. Todo queda fuera de git, en .entorno\ del árbol
# principal; el módulo listo para usar, en .entorno\qemu-esp32\modulo.
#   build\compilar-qemu-esp32.ps1              # sin depuración (-O2): la que vale para medir velocidad
#   build\compilar-qemu-esp32.ps1 -Depuracion  # como build_libqemu-esp32.sh del fork: --enable-debug --enable-debug-info
# Salida: .entorno\qemu-esp32\bin-rel (o bin-dbg). QEMU es GPL-2.0: estos binarios van siempre en un proceso aparte,
# nunca enlazados en Unicomp.exe (docs/legal.md).
# -Modulo <nombre>: la carpeta del módulo dentro de .entorno\qemu-esp32 (por omisión «modulo»; una rama que prueba parches
# nuevos usa otra para no pisar el de las demás mientras corren sus pruebas).
param([switch]$Depuracion, [string]$Modulo = 'modulo')
$ErrorActionPreference = 'Stop'

$commit = '885a6e7061fb70fac78a074a719423810bc19a17'
$repo = Split-Path -Parent $PSScriptRoot
$principal = (git -C $repo worktree list --porcelain | Select-Object -First 1) -replace '^worktree ', ''
# MSYS2 y el configure de QEMU no admiten espacios en la ruta, y MSYS2 resuelve las uniones (junction) a la ruta real:
# se trabaja por una unidad de subst (Q:) apuntada a .entorno, que se quita al terminar si la puso este script.
$corto = 'Q:'
$puesta = -not (Test-Path "$corto\")
if ($puesta) { subst $corto (Resolve-Path (Join-Path $principal '.entorno')).Path }
try {
    $msys = "$corto\msys64"
    $env:MSYSTEM = 'UCRT64'; $env:CHERE_INVOKING = '1'
    function Msys([string]$cmd) { $ErrorActionPreference = 'Continue'; & "$msys\usr\bin\bash.exe" -lc $cmd; if ($LASTEXITCODE) { throw "falló: $cmd" } }
    if (-not (Test-Path "$msys\usr\bin\bash.exe")) {
        New-Item -ItemType Directory -Force "$corto\descargas" | Out-Null
        curl.exe -sSLf -o "$corto\descargas\msys2-base.sfx.exe" https://repo.msys2.org/distrib/msys2-x86_64-latest.sfx.exe
        & "$corto\descargas\msys2-base.sfx.exe" -y "-o$corto\" | Out-Null
        Msys 'pacman -Syu --noconfirm'
        Msys 'pacman -Syu --noconfirm'
    }

    Msys ('pacman -S --noconfirm --needed git make diffutils sed perl python bison flex ' + ((@(
        'toolchain', 'meson', 'ninja', 'glib2', 'pixman', 'libgcrypt', 'libslirp', 'python', 'pkgconf', 'ntldd',
        'python-distlib', 'python-setuptools', 'python-pip') | ForEach-Object { "mingw-w64-ucrt-x86_64-$_" }) -join ' '))

    $variante = if ($Depuracion) { 'dbg' } else { 'rel' }
    $sh = & "$msys\usr\bin\cygpath.exe" -u (Join-Path $PSScriptRoot 'compilar-qemu-esp32.sh')
    $u = { param($p) & "$msys\usr\bin\cygpath.exe" -u (Join-Path $repo $p) }
    $herr = & $u 'tools\qemu-anfitrion'; $par = & $u 'native\qemu-esp32\parches'; $mod = & $u 'native\unicomp-mcu-esp32'
    Msys "bash '$sh' $variante $commit '$herr' '$par' '$mod' '$Modulo'"
    Get-ChildItem "$corto\qemu-esp32\bin-$variante", "$corto\qemu-esp32\$Modulo" -Include *.exe, *.dll -Recurse | Select-Object Name, Length | Format-Table -AutoSize
} finally {
    if ($puesta) { subst $corto /D }
}
