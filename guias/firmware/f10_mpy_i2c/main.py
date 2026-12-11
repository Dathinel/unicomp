# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# I2C en la Pico (F10): busca los dispositivos del bus (I2C0 en GP0/GP1) y lee el AHT20 (0x38) cada segundo.
from machine import I2C, Pin
import time

i2c = I2C(0, scl=Pin(1), sda=Pin(0), freq=100000)
print("dispositivos:", [hex(d) for d in i2c.scan()])
i2c.writeto(0x38, b"\xbe\x08\x00")
time.sleep_ms(10)
while True:
    i2c.writeto(0x38, b"\xac\x33\x00")
    time.sleep_ms(80)
    d = i2c.readfrom(0x38, 7)
    h = (d[1] << 12) | (d[2] << 4) | (d[3] >> 4)
    t = ((d[3] & 0x0F) << 16) | (d[4] << 8) | d[5]
    print("{:.2f} % HR  {:.2f} °C".format(h * 100 / 1048576, t * 200 / 1048576 - 50))
    time.sleep(1)
