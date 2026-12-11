# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# No hace checkout, clean, restauración de paquetes ni acceso a red.
param([string]$Entorno = 'D:/Proyectos/Programas de uso libre/Unicomp/.entorno')
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$source = Join-Path $Entorno 'fuentes/qemu-lcgamboa'
$patch = Join-Path $repo 'native/qemu-esp32/parches/0014-unicomp-i2c-scl.patch'
$files = @('hw/i2c/esp32_i2c.c', 'include/hw/i2c/esp32_i2c.h', 'hw/xtensa/esp32_picsimlab.c')
$saved = @{}
foreach ($file in $files) { $saved[$file] = [IO.File]::ReadAllBytes((Join-Path $source $file)) }
$before = @(git -C $source status --porcelain)
$head = git -C $source rev-parse HEAD
if ($head -ne '885a6e7061fb70fac78a074a719423810bc19a17') { throw 'El commit local de QEMU no es el esperado.' }
if (Test-Path 'Q:/') { throw 'Q: ya está ocupada; no se cambia su asignación.' }
subst Q: $Entorno
try {
    git -C $source apply --check $patch
    if ($LASTEXITCODE) { throw '0014 no aplica sobre las fuentes actuales.' }
    git -C $source apply $patch
    if ($LASTEXITCODE) { throw 'No se pudo aplicar 0014.' }
    $env:MSYSTEM = 'UCRT64'; $env:CHERE_INVOKING = '1'
    $env:TEMP = 'D:/tmp-integracion/codex-f9'; $env:TMP = $env:TEMP
    $bash = Join-Path $Entorno 'msys64/usr/bin/bash.exe'
    $cygpath = Join-Path $Entorno 'msys64/usr/bin/cygpath.exe'
    $script = & $cygpath -u (Join-Path $PSScriptRoot 'compilar-qemu-scl.sh')
    $unixRepo = & $cygpath -u $repo
    & $bash $script $unixRepo
    if ($LASTEXITCODE) { throw "Compilación SCL detenida (código $LASTEXITCODE)." }
} finally {
    foreach ($file in $files) { [IO.File]::WriteAllBytes((Join-Path $source $file), $saved[$file]) }
    subst Q: /D
    $after = @(git -C $source status --porcelain)
    if (($before -join "`n") -ne ($after -join "`n") -or (git -C $source rev-parse HEAD) -ne $head) {
        throw 'El estado de QEMU cambió fuera de los tres archivos restaurados; revisar antes de continuar.'
    }
    Write-Output 'Fuentes de QEMU restauradas byte por byte; HEAD y estado de git conservados.'
}
