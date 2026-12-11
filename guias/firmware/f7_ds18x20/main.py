# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Unicomp F7: el canal de temperatura del monitor de estres en MicroPython.
# DS18B20 en G4 (DQ con 4,7 kOhm a 3V3; VDD a 3V3; GND), con los modulos onewire y ds18x20 que trae el firmware, sin cambios.
# Escribe «T_C=...» cada segundo, igual que f4_ds18b20 en Arduino. El mismo archivo corre en la placa real.
import time

import ds18x20
import machine
import onewire

PIN_DQ = 4

ow = onewire.OneWire(machine.Pin(PIN_DQ))
ds = ds18x20.DS18X20(ow)
print("# con MicroPython: onewire + ds18x20")

while True:
    roms = ds.scan()
    if not roms:
        print("# sin sensor en G%d" % PIN_DQ)
        time.sleep_ms(1000)
        continue
    ds.convert_temp()
    time.sleep_ms(750)
    print("T_C=%.4f" % ds.read_temp(roms[0]))
    time.sleep_ms(250)
