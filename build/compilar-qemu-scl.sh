#!/bin/bash
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Compilación incremental sin red; el llamador aplica 0014 y restaura las fuentes.
set -euo pipefail
export PATH=/ucrt64/bin:/usr/bin:$PATH
src=/q/fuentes/qemu-lcgamboa
repo=$1
out=/q/qemu-esp32/modulo-scl
cd "$(cygpath -u "$(cygpath -aw "$src/build-rel")")"
preview=$(ninja -n -j2 qemu-system-xtensa.exe)
printf '%s\n' "$preview"
if echo "$preview" | grep -qiE 'regenerat|download|fetch|configure'; then
    echo 'PARADA: la compilación pide regenerar o descargar; no se ejecuta.' >&2
    exit 3
fi
ninja -j2 -d keeprsp qemu-system-xtensa.exe
# Reutilizar exactamente el enlace de QEMU, excluyendo el main del ejecutable.
cmd=$(ninja -t commands qemu-system-xtensa.exe | tail -1)
test -f qemu-system-xtensa.exe.rsp
sed 's#qemu-system-xtensa\.exe\.p/system_main\.c\.obj##; s#-o qemu-system-xtensa\.exe#-shared -o libqemu-scl.dll -Wl,--out-implib,libqemu-scl.dll.a#' qemu-system-xtensa.exe.rsp > qemu-scl.rsp
cmd=${cmd//@qemu-system-xtensa.exe.rsp/@qemu-scl.rsp}
eval "$cmd"
mkdir -p "$out"
cp libqemu-scl.dll "$out/libqemu-xtensa.dll"
strip "$out/libqemu-xtensa.dll"
modsrc="$repo/native/unicomp-mcu-esp32"
parches="$repo/native/qemu-esp32/parches"
huella=$(cat "$parches"/*.patch | sha256sum | cut -c1-16)
gcc -O2 -Wall -Wextra -Werror -DUNICOMP_PARCHES="\"$huella\"" -o "$out/unicomp-mcu-esp32.exe" "$modsrc/modulo.c" "$modsrc/json.c" -lm
cp "$src/pc-bios/esp32-v3-rom.bin" "$src/pc-bios/esp32-v3-rom-app.bin" "$out/"
cp "$modsrc/adc-esp32-vref1100.csv" "$out/"
ntldd -R "$out/libqemu-xtensa.dll" "$out/unicomp-mcu-esp32.exe" | grep -i ucrt64 | sed 's/.*=> //; s/ (0x.*//' | sort -u |
  while IFS= read -r f; do cp "$(cygpath -u "$f")" "$out/"; done
(cd "$parches" && sha256sum *.patch) > "$out/parches.txt"
cp "$src/COPYING" "$out/COPYING-QEMU.txt"
cp "$src/LICENSE" "$out/LICENSE-QEMU.txt"
cp "$src/COPYING.LIB" "$out/COPYING.LIB-QEMU.txt"
mkdir -p "$out/licencias" "$out/fuentes/parches" "$out/fuentes/unicomp-mcu-esp32"
for pkg in glib2 libgcrypt libgpg-error gettext-runtime libiconv libslirp pcre2 zlib winpthreads libwinpthread libgcc gcc; do
  if [ -d "/ucrt64/share/licenses/$pkg" ]; then cp -r "/ucrt64/share/licenses/$pkg" "$out/licencias/"; fi
done
pacman -Q $(for f in "$out"/*.dll; do pacman -Qqo "/ucrt64/bin/$(basename "$f")" 2>/dev/null || true; done | sort -u) > "$out/licencias/paquetes-msys2.txt"
cp "$parches"/*.patch "$out/fuentes/parches/"
cp "$modsrc"/*.c "$modsrc"/*.h "$out/fuentes/unicomp-mcu-esp32/"
cp "$repo/build/compilar-qemu-scl.sh" "$repo/build/compilar-qemu-scl.ps1" "$out/fuentes/"
printf 'QEMU 885a6e7061fb70fac78a074a719423810bc19a17 + parches 0001-0014.\nCompilación incremental sin red: build/compilar-qemu-scl.ps1.\nFuentes del módulo y parches en fuentes/. Licencias de QEMU y dependencias adjuntas.\n' > "$out/LEEME-FUENTES.txt"
echo "Módulo compilado en $out; huella $huella"
