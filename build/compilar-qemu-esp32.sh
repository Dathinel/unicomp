#!/bin/bash
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Parte MSYS2 (UCRT64) de compilar-qemu-esp32.ps1:
#   compilar-qemu-esp32.sh <rel|dbg> <commit> <tools/qemu-anfitrion> <native/qemu-esp32/parches> <native/unicomp-mcu-esp32> [carpeta del módulo]
set -e
variante=$1 commit=$2 herr=$3 parches=$4 modsrc=$5 modname=${6:-modulo}
anf=$herr/anfitrion.c
src=/q/fuentes/qemu-lcgamboa
out=/q/qemu-esp32/bin-$variante

if [ ! -d $src/.git ]; then git init -q $src && git -C $src remote add origin https://github.com/lcgamboa/qemu.git; fi
cd $src
git cat-file -e $commit 2>/dev/null || git fetch -q --depth 1 origin $commit
git -c advice.detachedHead=false checkout -q -f $commit
# El checkout no quita los archivos nuevos de los parches: fuera lo no versionado de las carpetas de fuentes
# (build-* está en la raíz y no se toca).
git clean -fdq -- accel hw include system
# Parches de Unicomp, en orden de nombre; si uno no aplica, se para con su nombre.
for p in "$parches"/*.patch; do
  git apply --check "$p" || { echo "el parche $(basename "$p") no aplica sobre $commit" >&2; exit 1; }
  git apply "$p"
done
# MSYS2 y meson resuelven la unidad de subst a la ruta real, que lleva espacios («Programas de uso libre»): meson no
# entrecomilla el script de postconfiguración (solo crea el árbol de enlaces para «make install», que aquí no se usa).
sed -i '/symlink-install-tree/d' meson.build
# El fork pide slirp estático (para su compilación cruzada de PICSimLab); con MSYS2 eso arrastra libglib-2.0.a junto a la
# glib dinámica y el enlace falla por símbolos duplicados: aquí slirp va dinámica como el resto.
sed -i '/slirp_dep = dependency/,/static: true/ s/static: true/static: false/' meson.build

# Mismas opciones que build_libqemu-esp32.sh del fork (todo desactivado salvo TCG, sistema, gcrypt y slirp), solo xtensa;
# --enable-debug --enable-debug-info solo en la variante dbg (la rel es la que vale para medir velocidad).
flags="$(./configure --help | perl -ne 'print if s/^  ([a-z][\w-]*) .*/\1/' | tail -n +2 | awk '{print "--disable-"$1}' ORS=' ')"
dbg=""; [ $variante = dbg ] && dbg="--enable-debug --enable-debug-info"
# windres lanza su preprocesador por cmd sin comillas: se le llama por Q: para que su carpeta no tenga espacios.
export WINDRES=Q:/msys64/ucrt64/bin/windres.exe
mkdir -p build-$variante && cd build-$variante
[ -f build.ninja ] || ../configure --target-list=xtensa-softmmu --extra-cflags=-fPIC $flags --enable-tcg --enable-system \
  --disable-werror --enable-gcrypt --enable-slirp $dbg
# meson guardó la ruta real (D:\…\Programas de uso libre\…): ninja corre desde ahí, o tracetool mezcla Q: y D: en relpath.
cd "$(cygpath -u "$(python3 -c 'import os; print(os.path.realpath("."))')")"
# UNICOMP_TRABAJOS limita los trabajos de ninja (con otra sesión compilando a la vez, 2).
ninja -j"${UNICOMP_TRABAJOS:-$(nproc)}" qemu-system-xtensa.exe

# La DLL: la misma orden de enlace del exe, sin system_main.c.o y con -shared (como hace el fork en Linux).
rm -f qemu-system-xtensa.exe
ninja -v -d keeprsp qemu-system-xtensa.exe > enlace.log
cmd=$(tail -1 enlace.log | sed 's/^\[[0-9/]*\] //')
dll='s#qemu-system-xtensa\.exe\.p/system_main\.c\.obj##; s#-o qemu-system-xtensa\.exe#-shared -o libqemu-xtensa.dll -Wl,--out-implib,libqemu-xtensa.dll.a#'
cmd=$(echo "$cmd" | sed "$dll")
if [ -f qemu-system-xtensa.exe.rsp ]; then sed -i "$dll" qemu-system-xtensa.exe.rsp; fi
eval "$cmd"

mkdir -p $out
cp qemu-system-xtensa.exe libqemu-xtensa.dll $out/
cp ../pc-bios/esp32-v3-rom.bin ../pc-bios/esp32-v3-rom-app.bin $out/
ntldd -R $out/libqemu-xtensa.dll $out/qemu-system-xtensa.exe | grep -i ucrt64 | sed 's/.*=> //; s/ (0x.*//' | sort -u |
  while IFS= read -r f; do cp "$(cygpath -u "$f")" $out/; done
ntldd -R $out/libqemu-xtensa.dll | grep -v -i -e "not found" -e system32 > $out/dependencias.txt
gcc -O2 -Wall -Wextra -Werror -o $out/anfitrion.exe "$anf"

# El módulo y su mundo de prueba; la huella de los parches (16 hex del SHA-256 de todos seguidos) va en el «open».
huella=$(cat "$parches"/*.patch | sha256sum | cut -c1-16)
mod=/q/qemu-esp32/$modname
rm -rf $mod && mkdir -p $mod
( cd "$parches" && sha256sum *.patch ) > $mod/parches.txt
gcc -O2 -Wall -Wextra -Werror -DUNICOMP_PARCHES="\"$huella\"" -o $mod/unicomp-mcu-esp32.exe "$modsrc"/modulo.c "$modsrc"/json.c -lm
gcc -O2 -Wall -Wextra -Werror -I"$modsrc" -o $out/mundo-prueba.exe "$herr"/mundo-prueba.c -lbcrypt -lws2_32
cp $out/libqemu-xtensa.dll $mod/ && strip $mod/libqemu-xtensa.dll
cp ../pc-bios/esp32-v3-rom.bin ../pc-bios/esp32-v3-rom-app.bin $mod/
# La tabla del ADC medida con barrido_adc (build\medir-tabla-adc.ps1); sin ella el módulo usa el ajuste lineal del IDF.
if [ -f "$modsrc/adc-esp32-vref1100.csv" ]; then cp "$modsrc/adc-esp32-vref1100.csv" $mod/; fi
ntldd -R $mod/libqemu-xtensa.dll $mod/unicomp-mcu-esp32.exe | grep -i ucrt64 | sed 's/.*=> //; s/ (0x.*//' | sort -u |
  while IFS= read -r f; do cp "$(cygpath -u "$f")" $mod/; done
cp ../COPYING $mod/COPYING-QEMU.txt
cp ../LICENSE $mod/LICENSE-QEMU.txt
cp ../COPYING.LIB $mod/COPYING.LIB-QEMU.txt
# Licencias de lo que se distribuye en la carpeta (aparte de Unicomp): las DLL de MSYS2 (LGPL: glib, libgcrypt, libgpg-error,
# libintl, libiconv; BSD: libslirp, pcre2; zlib; winpthreads; libgcc con su excepción), y las fuentes de lo GPL (los parches
# y el módulo) con el commit del fork, para la oferta de código fuente de la GPL-2.0.
lic=$mod/licencias
mkdir -p $lic
for pkg in glib2 libgcrypt libgpg-error gettext-runtime libiconv libslirp pcre2 zlib winpthreads libwinpthread libgcc gcc; do
  [ -d /ucrt64/share/licenses/$pkg ] && cp -r /ucrt64/share/licenses/$pkg $lic/
done
# Las versiones exactas de los paquetes de MSYS2 de esas DLL: su fuente es el *.src.tar.zst de esa versión en repo.msys2.org.
pacman -Q $(for f in $mod/*.dll; do pacman -Qqo /ucrt64/bin/$(basename $f) 2>/dev/null; done | sort -u) > $lic/paquetes-msys2.txt
mkdir -p $mod/fuentes/parches $mod/fuentes/unicomp-mcu-esp32
cp "$parches"/*.patch $mod/fuentes/parches/
cp "$modsrc"/*.c "$modsrc"/*.h $mod/fuentes/unicomp-mcu-esp32/
cat > $mod/LEEME-FUENTES.txt <<FIN
unicomp-mcu-esp32 (el ESP32 emulado de Unicomp) se distribuye aparte de Unicomp y corre en su propio proceso.

- libqemu-xtensa.dll es QEMU (GPL-2.0, COPYING-QEMU.txt) del fork de lcgamboa
  https://github.com/lcgamboa/qemu, commit $commit (rama picsimlab-esp32), con los parches de fuentes/parches
  aplicados en orden de nombre (huella $huella). Se compila con build/compilar-qemu-esp32.ps1 de Unicomp.
- unicomp-mcu-esp32.exe es GPL-2.0-or-later; sus fuentes van en fuentes/unicomp-mcu-esp32 (region.h es MIT).
- Las DLL de MSYS2 llevan su licencia en licencias/<paquete> (LGPL, BSD, zlib, MIT y GPL con la excepción de GCC) y su
  versión exacta en licencias/paquetes-msys2.txt (la fuente de cada una: su *.src.tar.zst en https://repo.msys2.org/mingw/sources/).
- esp32-v3-rom.bin y esp32-v3-rom-app.bin son las ROM de Espressif que trae el fork en pc-bios; el fork no declara su
  licencia (Espressif publica las mismas ROM en ELF bajo Apache-2.0 en espressif/esp-rom-elfs): ver docs/legal.md.

Oferta de código fuente (GPL-2.0, cláusula 3; LGPL-2.1, cláusula 6): quien reciba esta carpeta puede pedir a quien se la
dio (el titular de Unicomp, repositorio Dathinel/unicomp), durante tres años y al coste del soporte, el código fuente
completo de QEMU con los parches (el commit de arriba más fuentes/parches) y el de las DLL de MSYS2 de las versiones listadas.
FIN
echo "módulo en $mod (parches $huella)"
