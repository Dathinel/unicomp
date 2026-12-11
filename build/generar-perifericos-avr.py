#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Genera los mapas de registros del ATmega328P y del ATmega2560 desde las cabeceras de avr-libc, sin dependencias.

Uso: python build/generar-perifericos-avr.py [--include CARPETA]
CARPETA es avr/include/avr de avr-gcc (por defecto, el de UNICOMP_ENTORNO\\avr-gcc). Escribe perifericos-avr328p.json y
perifericos-avr2560.json junto a este script. Las direcciones van en el espacio de datos de avr-gdb (0x800000 + dirección
de datos), los registros son de un byte y cada bit nombrado es un campo. No lee las de 16 bits (ya están sus mitades L y H).
Los que tienen efectos al leerse (UDRn, SPDR, SPSR) van como no legibles, igual que en el gdbstub (AvrChip.SideEffectRegisters).
"""

import argparse
import glob
import json
import os
from pathlib import Path
import re
import sys

# Chip, cabecera, su marca, sufijo del JSON y lo que el compilador define para él (avr/common.h lo mira: arquitectura y fin de la RAM).
CHIPS = (
    ("atmega328p", "iom328p.h", "__AVR_ATmega328P__", "avr328p", {"__AVR_ARCH__": 5, "XRAMEND": 0x8FF}),
    ("atmega2560", "iom2560.h", "__AVR_ATmega2560__", "avr2560", {"__AVR_ARCH__": 6, "XRAMEND": 0x21FF}),
)
SRAM = 0x800000
REG = re.compile(r"^#\s*define\s+(\w+)\s+_SFR_(IO|MEM)8\s*\(\s*(0[xX][0-9A-Fa-f]+|\d+)\s*\)")
BIT = re.compile(r"^#\s*define\s+(\w+)\s+\(?\s*([0-7])\s*\)?\s*(?:/\*.*)?$")
INCLUDE = re.compile(r'^#\s*include\s+[<"]avr/(\w+\.h)[>"]')

# Periférico de cada registro: (nombre, título, patrón). El primero que encaja; lo demás va a «CPU».
GROUPS = (
    ("PORT{0}", "Puerto {0}", r"(?:PIN|DDR|PORT)([A-L])"),
    ("TC{0}", "Temporizador {0}", r"(?:TCCR|TCNT|OCR|TIMSK|TIFR|ICR)([0-5])[A-C]?[LH]?"),
    ("USART{0}", "USART{0}", r"(?:UDR|UCSR|UBRR)([0-3])[A-C]?[LH]?"),
    ("ADC", "ADC", r"ADC[LH]|ADCSR[AB]|ADMUX|DIDR[0-2]"),
    ("AC", "Comparador analógico", r"ACSR"),
    ("SPI", "SPI", r"SP(?:CR|SR|DR)"),
    ("TWI", "TWI (I²C)", r"TW\w+"),
    ("EEPROM", "EEPROM", r"EE\w+"),
    ("EXINT", "Interrupciones externas y de cambio de pin", r"EICR[AB]|EIMSK|EIFR|PCICR|PCIFR|PCMSK\d"),
)
EFFECTS = re.compile(r"UDR[0-3]|SPDR|SPSR")


def preprocess(folder, name, defined, out, values):
    """Las líneas del archivo con sus #if resueltos para el chip (defined(X) solo de X en «defined»; __ASSEMBLER__ no)."""
    stack = []   # (activo, ya tomado)
    for raw in (folder / name).read_text(encoding="latin-1").splitlines():
        line = raw.strip()
        active = all(a for a, _ in stack)
        m = re.match(r"#\s*(if|ifdef|ifndef|elif|else|endif)\b(.*)", line)
        if m:
            kind, expr = m.group(1), m.group(2).strip()
            if kind in ("if", "ifdef", "ifndef"):
                v = expr in defined if kind == "ifdef" else expr not in defined if kind == "ifndef" else evaluate(expr, defined, values)
                stack.append((v, v))
            elif kind == "elif":
                _, taken = stack[-1]
                v = not taken and evaluate(expr, defined, values)
                stack[-1] = (v, taken or v)
            elif kind == "else":
                _, taken = stack[-1]
                stack[-1] = (not taken, True)
            else:
                stack.pop()
            continue
        if not active:
            continue
        if d := re.match(r"#\s*define\s+(\w+)", line):
            defined.add(d.group(1))   # __ATmegaxx0__ y las demás marcas que la cabecera define para sus #if
        inc = INCLUDE.match(line)
        if inc and (folder / inc.group(1)).exists() and inc.group(1).startswith("iom"):
            preprocess(folder, inc.group(1), defined, out, values)
            continue
        out.append(line)


def evaluate(expr, defined, values):
    expr = re.sub(r"/\*.*?\*/", "", expr)
    expr = re.sub(r"defined\s*\(\s*(\w+)\s*\)|defined\s+(\w+)", lambda m: "1" if (m.group(1) or m.group(2)) in defined else "0", expr)
    expr = re.sub(r"\b(\w+)\b", lambda m: str(values[m.group(1)]) if m.group(1) in values else m.group(1), expr)
    expr = expr.replace("||", " or ").replace("&&", " and ")
    expr = re.sub(r"!(?!=)", " not ", expr)
    if not re.fullmatch(r"[\s0-9()<>=!]*", re.sub(r"\b(?:and|or|not)\b", "", expr)):
        return False   # una macro que no sabemos: esa rama no es de los registros
    return bool(eval(expr, {"__builtins__": {}}))


def group_of(name):
    for key, title, pattern in GROUPS:
        m = re.fullmatch(pattern, name)
        if m:
            return key.format(*m.groups()), title.format(*m.groups())
    return "CPU", "CPU y sistema"


def build(folder, header, macro, values):
    lines = []
    # avr/io.h incluye avr/common.h (SREG, SPL, SPH) antes que la cabecera del chip.
    defined = {macro, "__AVR_HAVE_SPH__"}
    preprocess(folder, "common.h", defined, lines, values)
    preprocess(folder, header, defined, lines, values)
    regs, seen, current = [], set(), None
    for line in lines:
        m = REG.match(line)
        if m:
            addr = int(m.group(3), 0) + (0x20 if m.group(2) == "IO" else 0)
            current = None if m.group(1) in seen else {"name": m.group(1), "addr": addr, "fields": []}
            if current:
                seen.add(m.group(1))
                regs.append(current)
            continue
        b = BIT.match(line)
        if b and "_vect" in b.group(1):
            b = None   # INT0_vect_num 0 y los demás números de vector no son bits del registro de antes
        if b and current is not None and all(f["lsb"] != int(b.group(2)) for f in current["fields"]):
            current["fields"].append({"name": b.group(1), "lsb": int(b.group(2)), "width": 1, "access": "R/W", "reset": "x", "description": ""})
        elif re.match(r"#\s*define", line):
            current = None   # otra definición (un registro de 16 bits, un vector…): los bits que siguen ya no son de este
    peripherals = {}
    for r in sorted(regs, key=lambda r: r["addr"]):
        key, title = group_of(r["name"])
        p = peripherals.setdefault(key, {"name": key, "title": title, "base": None, "registers": []})
        fields = r["fields"] or [{"name": r["name"], "lsb": 0, "width": 8, "access": "R/W", "reset": "x", "description": ""}]
        p["registers"].append({"name": r["name"], "address": f"0x{SRAM + r['addr']:06X}", "readable": not EFFECTS.fullmatch(r["name"]),
                               "fields": sorted(fields, key=lambda f: f["lsb"]), "bytes": 1})
    for p in peripherals.values():
        p["base"] = p["registers"][0]["address"]
    return sorted(peripherals.values(), key=lambda p: int(p["base"], 16))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--include")
    a = ap.parse_args()
    folder = a.include
    if not folder:
        env = os.environ.get("UNICOMP_ENTORNO") or str(Path(__file__).resolve().parents[1] / ".entorno")
        found = glob.glob(os.path.join(env, "avr-gcc", "*", "avr", "include", "avr"))
        if not found:
            sys.exit("Falta avr/include/avr de avr-gcc: pasa --include.")
        folder = found[0]
    folder = Path(folder)
    for chip, header, macro, suffix, values in CHIPS:
        data = {"chip": chip, "source": f"avr-libc, avr/common.h y avr/{header}", "peripherals": build(folder, header, macro, values)}
        out = Path(__file__).resolve().with_name(f"perifericos-{suffix}.json")
        out.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(out.name, len(data["peripherals"]), "periféricos,", sum(len(p["registers"]) for p in data["peripherals"]), "registros")


if __name__ == "__main__":
    main()
