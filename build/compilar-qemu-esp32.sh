#!/bin/bash
# Parte MSYS2 (UCRT64) de compilar-qemu-esp32.ps1: compilar-qemu-esp32.sh <rel|dbg> <commit> <anfitrion.c>
set -e
variante=$1 commit=$2 anf=$3
src=/q/fuentes/qemu-lcgamboa
out=/q/qemu-esp32/bin-$variante

if [ ! -d $src/.git ]; then git init -q $src && git -C $src remote add origin https://github.com/lcgamboa/qemu.git; fi
cd $src
git cat-file -e $commit 2>/dev/null || git fetch -q --depth 1 origin $commit
git -c advice.detachedHead=false checkout -q -f $commit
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
ninja -j"$(nproc)" qemu-system-xtensa.exe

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
