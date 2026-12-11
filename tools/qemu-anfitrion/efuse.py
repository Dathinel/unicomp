# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# eFuse del ESP32 para la máquina esp32-picsimlab (124 B, BLK0..BLK3): solo la MAC de fábrica con su CRC8,
# en los bytes 0x4-0x9 y 0xA como dice el README de lcgamboa, y ADC_VREF = 1100 mV. El resto en cero.
#   python efuse.py salida.efuse [24:0A:C4:00:00:01]
import sys


def crc8(datos):   # Dallas/Maxim, reflejado (0x8C), como esp_rom_efuse_mac_address_crc8
    c = 0
    for b in datos:
        c ^= b
        for _ in range(8):
            c = (c >> 1) ^ 0x8C if c & 1 else c >> 1
    return c


mac = bytes.fromhex((sys.argv[2] if len(sys.argv) > 2 else "24:0A:C4:00:00:01").replace(":", ""))
e = bytearray(124)
e[4:10] = mac[::-1]   # la palabra 1 guarda MAC[5..2] y la 2, MAC[1..0], en little endian
e[10] = crc8(mac)   # sobre la MAC en su orden normal (comprobado: el IDF calcula 0xBE para 24:0A:C4:00:00:01)
assert crc8(bytes.fromhex("240ac4000001")) == 0xBE
# ADC_VREF (BLK0 palabra 4, bits 12:8) en signo y magnitud de 7 mV: 0b10000 = «-0» = 1100 mV exactos, pero distinto de cero,
# así que el IDF lo da por grabado. Sin él, analogReadMilliVolts falla («default vref didn't set»), devuelve 0 y pierde memoria.
e[17] = 0x10
open(sys.argv[1], "wb").write(e)
