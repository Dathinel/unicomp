#!/bin/bash
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# F1.2: velocidad de la estación con el corte del cuanto en el hilo de la vCPU (parche 0001), con el módulo y mundo-prueba.
#   medir-f1.sh <carpeta qemu-esp32> <caso>...
#   caso = cuanto:NS             corridas de NS (1 000 000 = el cuanto normal), ventana de 5 a 8 s virtuales
#          sinparada             una sola corrida hasta el final (solo las paradas internas de las entradas), 5 a 8 s
#          f0                    el anfitrión de F0 con la misma DLL y sin ganchos (referencia), 5 a 8 s
#          fino:NS[:spin]        arranque a 1 ms y la ventana de 5 a 5,5 s con corridas de NS (con espera activa si :spin)
#          finoref               la misma ventana corta (5 a 5,5 s) a 1 ms, para restar
#          paradas:NS            la ventana corta a 1 ms con una entrada cada NS: paradas internas sin barrera (el corte solo)
# N corridas por caso (N=3 por omisión; con N=1 y los casos repetidos y alternados, la carga del equipo se reparte);
# cada línea: caso corrida MEDIDA …

base=$1; shift
cd "$base" || exit 1
est=firmware/estacion_meteo/estacion_meteo.ino.merged.bin
entradas=(--adc 32=1350 --adc 33=1673 --adc 34=223 --adc 35=1650 --pulsos 27,50 --i2c 38,77)
for caso in "$@"; do
  IFS=: read -r modo ns extra <<< "$caso"
  for r in $(seq 1 "${N:-3}"); do
    case $modo in
      cuanto) l=$(bin-rel/mundo-prueba.exe --modulo modulo/unicomp-mcu-esp32.exe --flash $est --segundos 8.01 --cuanto "$ns" --medir 5000,8000 "${entradas[@]}" 2>&1 >/dev/null | grep MEDIDA) ;;
      sinparada) l=$(bin-rel/mundo-prueba.exe --modulo modulo/unicomp-mcu-esp32.exe --flash $est --segundos 8.01 --cuanto 1000000 --cuanto-ventana 3000000000 --medir 5000,8000 "${entradas[@]}" 2>&1 >/dev/null | grep MEDIDA) ;;
      fino) sp=(); [ "$extra" = spin ] && sp=(--spin)
            l=$(bin-rel/mundo-prueba.exe --modulo modulo/unicomp-mcu-esp32.exe --flash $est --segundos 5.51 --cuanto 1000000 --cuanto-ventana "$ns" "${sp[@]}" --medir 5000,5500 "${entradas[@]}" 2>&1 >/dev/null | grep MEDIDA) ;;
      paradas) l=$(bin-rel/mundo-prueba.exe --modulo modulo/unicomp-mcu-esp32.exe --flash $est --segundos 5.51 --cuanto 1000000 --paradas-ventana "$ns" --medir 5000,5500 "${entradas[@]}" 2>&1 >/dev/null | grep MEDIDA) ;;
      finoref) l=$(bin-rel/mundo-prueba.exe --modulo modulo/unicomp-mcu-esp32.exe --flash $est --segundos 5.51 --cuanto 1000000 --medir 5000,5500 "${entradas[@]}" 2>&1 >/dev/null | grep MEDIDA) ;;
      f0) cp $est corridas/m-f0.bin
          a=$(sed 's#corridas/estacion.bin#corridas/m-f0.bin#; s#hostfwd=tcp:127.0.0.1:13333#hostfwd=tcp:127.0.0.1:0#' corridas/args-estacion.txt)
          l=$(bin-rel/anfitrion.exe --i2c 38,77 --adc 4=1500 --adc 5=2000 --adc 6=100 --adc 7=1900 --pulsos 27,50 --medir 5000,8000 -- $a -icount shift=2,sleep=off 2>&1 >/dev/null | grep MEDIDA)
          rm -f corridas/m-f0.bin ;;
    esac
    echo "$caso $r $l"
  done
done
