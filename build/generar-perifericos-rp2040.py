# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Saca build\\perifericos-rp2040.json (el mapa del panel Periféricos del depurador para el RP2040, F10) del RP2040.svd del pico-sdk que
trae el núcleo rp2040:rp2040 de Arduino-Pico (BSD-3-Clause): los periféricos que se emulan, cada registro con sus campos, acceso y
valor de reinicio. No legibles (leerlos tiene efecto): las FIFO de datos (UARTDR, SSPDR, IC_DATA_CMD, RXFn, FIFO del ADC, FIFO_RD),
los cerrojos del SIO, TIMELR/TIMEHR (retienen) y los IC_CLR_* (borran al leerse), además de lo que el SVD marca con readAction.
Uso: python build\\generar-perifericos-rp2040.py [ruta de RP2040.svd]"""
import json, os, re, sys
import xml.etree.ElementTree as ET

def svd_por_omision():
    base = os.path.join(os.environ.get("LOCALAPPDATA", ""), "Arduino15", "packages", "rp2040", "hardware", "rp2040")
    for v in sorted(os.listdir(base), reverse=True) if os.path.isdir(base) else []:
        p = os.path.join(base, v, "pico-sdk", "src", "rp2040", "hardware_regs", "RP2040.svd")
        if os.path.exists(p): return p
    sys.exit("No encuentro RP2040.svd (núcleo rp2040:rp2040 de Arduino15): pásalo como argumento")

SVD = sys.argv[1] if len(sys.argv) > 1 else svd_por_omision()
SALIDA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "perifericos-rp2040.json")
TITULOS = {
    "SIO": "SIO (GPIO del programa, buzones, divisor)", "IO_BANK0": "Funciones de los GPIO", "PADS_BANK0": "Pads de los GPIO",
    "TIMER": "Temporizador de 1 µs", "UART0": "UART0", "UART1": "UART1", "SPI0": "SPI0", "SPI1": "SPI1", "I2C0": "I2C0", "I2C1": "I2C1",
    "ADC": "ADC", "PWM": "PWM", "PIO0": "PIO0", "PIO1": "PIO1", "RESETS": "Reinicio de bloques", "CLOCKS": "Relojes",
    "PLL_SYS": "PLL del sistema", "WATCHDOG": "Perro guardián", "USBCTRL_REGS": "USB", "DMA": "DMA", "RTC": "RTC",
    "PPB": "NVIC, SysTick y SCB del núcleo",
}
CON_EFECTO = re.compile(r"^(UARTDR|SSPDR|IC_DATA_CMD|IC_CLR_.*|RXF\d|FIFO|FIFO_RD|SPINLOCK\d+|TIMELR|TIMEHR|DIV_QUOTIENT|SOF_RD|RANDOMBIT|INTERP\d_POP_.*)$")

def texto(e, k, d=""):
    x = e.find(k)
    return x.text.strip() if x is not None and x.text else d

root = ET.parse(SVD).getroot()
por_nombre = {texto(p, "name"): p for p in root.iter("peripheral")}
perifericos = []
for nombre, titulo in TITULOS.items():
    p = por_nombre.get(nombre)
    if p is None: continue
    origen = por_nombre[p.get("derivedFrom")] if p.get("derivedFrom") else p
    base = int(texto(p, "baseAddress"), 0)
    registros = []
    for r in origen.iter("register"):
        rn = texto(r, "name")
        offset = int(texto(r, "addressOffset"), 0)
        reset = int(texto(r, "resetValue", "0"), 0)
        campos, efecto = [], CON_EFECTO.match(rn) is not None
        for f in r.iter("field"):
            lsb, ancho = int(texto(f, "bitOffset", "0"), 0), int(texto(f, "bitWidth", "1"), 0)
            acceso = texto(f, "access", texto(r, "access", "read-write"))
            if f.find("readAction") is not None: efecto = True
            campos.append({"name": texto(f, "name"), "lsb": lsb, "width": ancho,
                           "access": {"read-only": "R", "write-only": "W", "read-write": "R/W"}.get(acceso, acceso),
                           "reset": hex(reset >> lsb & ((1 << ancho) - 1)), "description": ""})
        if not campos:
            campos = [{"name": rn, "lsb": 0, "width": 32, "access": "R/W", "reset": hex(reset), "description": ""}]
        registros.append({"name": rn, "address": hex(base + offset), "readable": not efecto, "fields": sorted(campos, key=lambda c: c["lsb"])})
    registros.sort(key=lambda r: int(r["address"], 16))
    perifericos.append({"name": nombre, "title": titulo, "base": hex(base), "registers": registros})

with open(SALIDA, "w", encoding="utf-8", newline="\n") as out:
    json.dump({"chip": "rp2040", "source": "pico-sdk, src/rp2040/hardware_regs/RP2040.svd (BSD-3-Clause)", "peripherals": perifericos}, out, ensure_ascii=False, indent=2)
print(SALIDA, len(perifericos), "periféricos,", sum(len(p["registers"]) for p in perifericos), "registros")
