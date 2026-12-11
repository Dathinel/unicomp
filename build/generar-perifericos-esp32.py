#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Genera el mapa del ESP32 desde las cabeceras locales, sin dependencias.

Uso: python build/generar-perifericos-esp32.py [--soc CARPETA]
CARPETA puede ser soc/esp32 o register/soc. La salida siempre se escribe
junto a este script. No se ejecuta código de las cabeceras. Los valores de
reinicio desconocidos se conservan como 'x'; 'unknown' indica metadatos que
la cabecera no documenta (incluido el campo de reserva de 32 bits).
"""

import argparse
import ast
import json
import operator
import os
from pathlib import Path
import re
import sys


PERIPHERALS = (
    ("GPIO", "GPIO (matriz y pines)", "gpio_reg.h", "DR_REG_GPIO_BASE", None),
    ("IO_MUX", "IO_MUX (función de cada pad)", "io_mux_reg.h", "DR_REG_IO_MUX_BASE", None),
    ("RTC_IO", "RTC_IO (pads del dominio RTC)", "rtc_io_reg.h", "DR_REG_RTCIO_BASE", None),
    ("SENS", "SENS (ADC SAR)", "sens_reg.h", "DR_REG_SENS_BASE", None),
    ("I2C0", "I2C0", "i2c_reg.h", "REG_I2C_BASE", 0),
    ("I2C1", "I2C1", "i2c_reg.h", "REG_I2C_BASE", 1),
    ("TIMG0", "Temporizadores TIMG0", "timer_group_reg.h", "REG_TIMG_BASE", 0),
    ("TIMG1", "Temporizadores TIMG1", "timer_group_reg.h", "REG_TIMG_BASE", 1),
    ("LEDC", "LEDC (PWM)", "ledc_reg.h", "DR_REG_LEDC_BASE", None),
)
DEFINE = re.compile(r"^\s*#define[ \t]+(\w+)(\([^\n)]*\))?[ \t]+([^\n]+)", re.M)
COMMENT = re.compile(r"/\*(.*?)\*/", re.S)
FIELD = re.compile(
    r"\s*(\w+)\s*:\s*([^;]+);\s*bitpos:\[(\d+)(?::(\d+))?\]"
    r"\s*;\s*default:\s*([^;]*);\s*", re.S
)


def clean(text):
    return " ".join(text.split())


def hex_value(value):
    return f"0x{value:X}"


def reset_value(text):
    text = text.strip()
    match = re.fullmatch(r"\d+'([hbd])([0-9a-fA-F]+)", text)
    if match:
        return hex_value(int(match[2], {"h": 16, "b": 2, "d": 10}[match[1]]))
    if re.fullmatch(r"(?:0[xX][0-9a-fA-F]+|[0-9]+)", text):
        return hex_value(int(text, 16 if text.lower().startswith("0x") else 10))
    return text or "unknown"


class Macros:
    """Evaluador limitado a constantes, alias, operaciones y macros con índice."""

    operations = {ast.Add: operator.add, ast.Sub: operator.sub,
                  ast.Mult: operator.mul, ast.LShift: operator.lshift,
                  ast.RShift: operator.rshift, ast.BitOr: operator.or_,
                  ast.BitAnd: operator.and_}

    def __init__(self, text):
        # Quitar comentarios sin cambiar los límites de línea de las macros.
        text = COMMENT.sub(lambda m: "\n" * m[0].count("\n"), text)
        self.definitions = {
            m[1]: (m[2][1:-1].strip() if m[2] else None, m[3].strip())
            for m in DEFINE.finditer(text.replace("\\\n", ""))
        }

    def value(self, name, index=None, stack=()):
        if name in stack:
            raise ValueError(f"Alias circular: {name}")
        parameter, expression = self.definitions[name]
        if parameter is not None and index is None:
            raise ValueError(f"Falta índice para {name}")
        return self.expression(expression, {parameter: index}, stack + (name,))

    def expression(self, expression, variables=None, stack=()):
        variables = variables or {}

        def visit(node):
            if isinstance(node, ast.Constant) and type(node.value) is int:
                return node.value
            if isinstance(node, ast.Name):
                return variables[node.id] if node.id in variables else self.value(node.id, stack=stack)
            if isinstance(node, ast.BinOp) and type(node.op) in self.operations:
                return self.operations[type(node.op)](visit(node.left), visit(node.right))
            if (isinstance(node, ast.Call) and isinstance(node.func, ast.Name)
                    and len(node.args) == 1 and not node.keywords):
                index = visit(node.args[0])
                if node.func.id == "BIT":
                    return 1 << index
                return self.value(node.func.id, index, stack)
            raise ValueError(f"Expresión de cabecera no admitida: {expression}")

        return visit(ast.parse(expression.strip(), mode="eval").body)


def find_header(folder, filename):
    for candidate in (folder / filename, folder / "register" / "soc" / filename):
        if candidate.is_file():
            return candidate
    matches = sorted(folder.rglob(filename))
    if len(matches) != 1:
        raise ValueError(f"Se esperaba una cabecera {filename} en {folder}; encontradas: {len(matches)}")
    return matches[0]


def default_soc():
    local = os.environ.get("LOCALAPPDATA")
    if not local:
        raise ValueError("LOCALAPPDATA no está definido; indique --soc CARPETA")
    root = Path(local) / "Arduino15/packages/esp32/tools/esp32-libs"
    candidates = [p for p in root.glob("*/include/soc/esp32")
                  if re.fullmatch(r"\d+(?:\.\d+)*", p.parents[2].name)]
    if not candidates:
        raise ValueError(f"No se encontraron cabeceras ESP32 en {root}; indique --soc CARPETA")
    return max(candidates, key=lambda p: tuple(int(n) for n in p.parents[2].name.split(".")))


def source_label(header):
    for parent in header.parents:
        if parent.parent.name == "esp32-libs":
            relative = header.parent.relative_to(parent / "include").as_posix()
            return f"esp32-libs {parent.name}, {relative}"
    return "soc/esp32/register/soc"


def documented_fields(block):
    comments = list(COMMENT.finditer(block))
    fields = []
    for i, comment in enumerate(comments):
        match = FIELD.fullmatch(comment[1])
        if not match:
            continue
        high, low = int(match[3]), int(match[4] or match[3])
        description = ""
        if i + 1 < len(comments):
            following = comments[i + 1][1].strip()
            if following.startswith("description:"):
                description = clean(following[len("description:"):])
        if not 0 <= low <= high < 32:
            raise ValueError(f"Campo fuera de 32 bits: {match[1]}")
        fields.append({"name": match[1], "lsb": low, "width": high - low + 1,
                       "access": match[2].strip(), "reset": reset_value(match[5]),
                       "description": description})
    return fields


def macro_fields(block, macros):
    """IO_MUX documenta los campos mediante _V/_S y comentarios comunes."""
    fields = []
    for match in DEFINE.finditer(block):
        if not match[1].endswith("_S"):
            continue
        name = match[1][:-2]
        if name + "_V" not in macros.definitions:
            continue
        mask = macros.value(name + "_V")
        lsb = macros.value(name + "_S")
        if mask <= 0 or mask & (mask + 1) or lsb + mask.bit_length() > 32:
            raise ValueError(f"Máscara de campo no contigua: {name}")
        definition = re.search(r"^#define[ \t]+" + re.escape(name) + r"\b", block, re.M)
        preceding = list(COMMENT.finditer(block[:definition.start()])) if definition else []
        description = clean(preceding[-1][1]) if preceding else ""
        fields.append({"name": name, "lsb": lsb, "width": mask.bit_length(),
                       "access": "unknown", "reset": "unknown", "description": description})
    return fields


def readable(name, fields):
    if re.search(r"I2C_(?:DATA_REG|RXFIFO_.*|FIFO_.*DATA.*)", name):
        return False
    for text in [name] + [f[key] for f in fields for key in ("name", "description")]:
        if re.search(r"read[\s_-]*clear|clear(?:ed)?\s+(?:on|by)\s+read", text, re.I):
            return False
        if re.search(r"\bfifo[\s_-]+(?:[rw]?data)\b|\b[rw]?data[\s_-]+fifo\b|"
                     r"I2C_(?:RXFIFO_.*DATA|FIFO_.*DATA)|"
                     r"data\s+read\s+from\s+(?:the\s+)?[rt]xfifo", text, re.I):
            return False
    return True


def registers(text, macros, index, io_mux=False):
    definitions = list(DEFINE.finditer(text))
    # GPIO_REG(io_num) es un ayudante; los GPIO_PINn_REG ya están enumerados.
    selected = [m for m in definitions if m[1].endswith("_REG")
                and (not m[2] or (index is not None and m[2] == "(i)"))]
    if io_mux:
        selected += [m for m in definitions if m[1] == "PIN_CTRL"]
    selected.sort(key=lambda m: m.start())
    common = macro_fields(text[:text.index("#define PIN_CTRL")], macros) if io_mux else []
    result = []
    for i, match in enumerate(selected):
        end = selected[i + 1].start() if i + 1 < len(selected) else len(text)
        block = text[match.end():end]
        fields = documented_fields(block)
        if io_mux:
            fields = macro_fields(block, macros) if match[1] == "PIN_CTRL" else list(common)
        if not fields:
            fields = [{"name": match[1], "lsb": 0, "width": 32, "access": "unknown",
                       "reset": "unknown", "description": ""}]
        result.append({"name": match[1], "address": hex_value(macros.value(match[1], index)),
                       "readable": readable(match[1], fields),
                       "fields": sorted(fields, key=lambda f: (f["lsb"], f["name"]))})
    if not result:
        raise ValueError("La cabecera no contiene registros")
    return sorted(result, key=lambda r: (int(r["address"], 16), r["name"]))


def generate(folder):
    base_text = find_header(folder, "reg_base.h").read_text(encoding="utf-8")
    peripherals = []
    for name, title, filename, base, index in PERIPHERALS:
        header = find_header(folder, filename)
        # Las cabeceras de Espressif traen comillas tipográficas de MacRoman mal pasadas a UTF-8 («Ò1Ó»).
        text = header.read_text(encoding="utf-8").replace("Ò", "\"").replace("Ó", "\"")
        macros = Macros(base_text + "\n" + text)
        peripherals.append({"name": name, "title": title,
                            "base": hex_value(macros.value(base, index)),
                            "registers": registers(text, macros, index, name == "IO_MUX")})
    return {"chip": "esp32", "source": source_label(find_header(folder, "gpio_reg.h")),
            "peripherals": peripherals}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--soc", type=Path, help="Carpeta de cabeceras soc/esp32 o register/soc")
    args = parser.parse_args()
    try:
        data = generate(args.soc if args.soc is not None else default_soc())
        output = Path(__file__).resolve().with_name("perifericos-esp32.json")
        output.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n",
                          encoding="utf-8", newline="\n")
    except (OSError, ValueError, KeyError, SyntaxError) as error:
        parser.exit(1, f"Error: {error}\n")
    count = sum(len(p["registers"]) for p in data["peripherals"])
    print(f"Generado {output.name}: {len(data['peripherals'])} periféricos, {count} registros.")


if __name__ == "__main__":
    sys.exit(main())
