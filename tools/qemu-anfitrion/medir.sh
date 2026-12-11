#!/bin/bash
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# F0.3: velocidad del ESP32 emulado con el firmware de la estación (tres corridas por caso; la mediana va a experimentos.md).
#   medir.sh <carpeta qemu-esp32> <caso>...   caso = libre | icount:N | cuanto:N:NS | sincuanto:N:NS (temporizador sin barrera)
# Cada línea: caso corrida MEDIDA virtual_s pared_s factor cpu_s cuantos
set -e
base=$1; shift
cd "$base"
args=$(cat corridas/args-estacion.txt)
for caso in "$@"; do
  IFS=: read -r modo n ns <<< "$caso"
  extra=(); medir=5000,8000
  case $modo in
    libre) ;;
    icount) extra=(-icount "shift=$n,sleep=off") ;;
    cuanto) extra=(-icount "shift=$n,sleep=off"); anf=(--cuanto "$ns") ;;
    sincuanto) extra=(-icount "shift=$n,sleep=off"); anf=(--cuanto "$ns" --sinbarrera) ;;
  esac
  [ "$modo" = cuanto ] || [ "$modo" = sincuanto ] || anf=()
  [ "${ns:-0}" -lt 100000 ] 2>/dev/null && [ -n "$ns" ] && medir=5000,5500   # cuanto fino: medio segundo virtual basta
  f=${caso//:/_}
  for r in 1 2 3; do
    cp firmware/estacion_meteo/estacion_meteo.ino.merged.bin "corridas/m-$f-$r.bin"
    a=${args/estacion.bin/m-$f-$r.bin}
    a=${a/hostfwd=tcp:127.0.0.1:13333/hostfwd=tcp:127.0.0.1:0}
    bin-rel/anfitrion.exe --i2c 38,77 --adc 4=1500 --adc 5=2000 --adc 6=100 --adc 7=1900 --pulsos 27,50 \
      --medir $medir "${anf[@]}" -- $a "${extra[@]}" > /dev/null 2> "corridas/m-$f-$r.err" || true
    echo "$caso $r $(grep MEDIDA "corridas/m-$f-$r.err")"
    rm -f "corridas/m-$f-$r.bin"
  done
done
