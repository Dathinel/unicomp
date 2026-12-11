# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# machine.Pin en la Pico (F10): el LED de la placa (GP25) parpadea y un pulsador en GP14 (a masa, con el pull-up interno) lo para.
from machine import Pin
import time

led = Pin(25, Pin.OUT)
boton = Pin(14, Pin.IN, Pin.PULL_UP)
while True:
    if boton.value():
        led.toggle()
    time.sleep_ms(500)
