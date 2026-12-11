# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Compila el dispositivo real con dobles mínimos de QEMU; no descarga ni modifica el fork."""
import pathlib
import subprocess
import sys

root, compiler, output = map(pathlib.Path, sys.argv[1:])
output.mkdir(parents=True, exist_ok=True)
source = (root / 'hw/i2c/esp32_i2c.c').read_text()
header = (root / 'include/hw/i2c/esp32_i2c.h').read_text()
def without_includes(text):
    return '\n'.join(line for line in text.splitlines() if not line.startswith('#include'))
(output / 'device.h').write_text(without_includes(header))
(output / 'device.c').write_text(without_includes(source))
# Ejercita el puente real: el doble sustituye solo la llamada al mundo.
bridge = pathlib.Path(__file__).resolve().parents[2] / 'unicomp-mcu-esp32/modulo.c'
bridge = bridge.read_text(encoding='utf-8').split('static int cb_i2c(', 1)[1].split('\n}', 1)[0]
(output / 'bridge.c').write_text('static int cb_i2c(' + bridge + '\n}\n', encoding='utf-8')
test = pathlib.Path(__file__).with_name('scl.c').resolve()
exe = output / 'probar-scl.exe'
args = [str(compiler), '-std=gnu11', '-O0', '-Wall', '-Wextra', '-Werror', '-Wno-unused-parameter',
        '-Wno-unused-function', '-Wno-sign-compare', '-I' + str(output.resolve()), str(test), '-o', str(exe.resolve())]
if 'qemu_unicomp_i2c_stretch' in source:
    args.insert(1, '-DSCL_PATCH')
subprocess.run(args, check=True)
subprocess.run([str(exe.resolve())], check=True)
