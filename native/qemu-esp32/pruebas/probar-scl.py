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
test = pathlib.Path(__file__).with_name('scl.c').resolve()
exe = output / 'probar-scl.exe'
args = [str(compiler), '-std=gnu11', '-O0', '-Wall', '-Wextra', '-Werror', '-Wno-unused-parameter',
        '-Wno-unused-function', '-Wno-sign-compare', '-I' + str(output.resolve()), str(test), '-o', str(exe.resolve())]
if 'qemu_unicomp_i2c_stretch' in source:
    args.insert(1, '-DSCL_PATCH')
subprocess.run(args, check=True)
subprocess.run([str(exe.resolve())], check=True)
