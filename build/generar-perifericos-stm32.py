# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

r"""Saca build\perifericos-stm32f103.json y build\perifericos-stm32f401.json (los mapas del panel Periféricos del depurador para la Blue
Pill y la Nucleo F401RE, F11) de las cabeceras CMSIS de dispositivo que trae el núcleo STM32 de Arduino (system\Drivers\CMSIS\Device\ST,
Apache-2.0): las estructuras *_TypeDef dan los registros y su desplazamiento, las *_BASE la dirección de cada periférico y las
<TIPO>_<REG>_<CAMPO>_Pos/_Msk los campos. No se usan los SVD de la herramienta STM32_SVD: su licencia (SLA0048 de ST) no admite que
pasen a un programa con licencia libre. Las cabeceras no dicen el acceso ni el reinicio: todo «R/W» y 0. No legibles (leerlos tiene
efecto): los DR de las USART, el I²C, el SPI y el ADC, y SR1/SR2 del I²C (leer SR1 y luego SR2 borra ADDR).
Uso: python build\generar-perifericos-stm32.py [carpeta del núcleo STMicroelectronics\hardware\stm32\<versión>]"""
import json, os, re, sys

def nucleo_por_omision():
    base = os.path.join(os.environ.get("UNICOMP_ARDUINO15") or os.path.join(os.environ.get("LOCALAPPDATA", ""), "Arduino15"),
                        "packages", "STMicroelectronics", "hardware", "stm32")
    for v in sorted(os.listdir(base), reverse=True) if os.path.isdir(base) else []:
        return os.path.join(base, v)
    sys.exit("No encuentro el núcleo STMicroelectronics:stm32 en Arduino15: pasa su carpeta como argumento")

NUCLEO = sys.argv[1] if len(sys.argv) > 1 else nucleo_por_omision()
CMSIS = os.path.join(NUCLEO, "system", "Drivers", "CMSIS", "Device", "ST")
CHIPS = {
    "stm32f103": (os.path.join("STM32F1xx", "Include", "stm32f103xb.h"),
                  ["GPIOA", "GPIOB", "GPIOC", "GPIOD", "AFIO", "EXTI", "RCC", "FLASH", "USART1", "USART2", "USART3",
                   "I2C1", "I2C2", "SPI1", "SPI2", "ADC1", "TIM1", "TIM2", "TIM3", "TIM4"]),
    "stm32f401": (os.path.join("STM32F4xx", "Include", "stm32f401xe.h"),
                  ["GPIOA", "GPIOB", "GPIOC", "GPIOD", "SYSCFG", "EXTI", "RCC", "FLASH", "USART1", "USART2", "USART6",
                   "I2C1", "I2C2", "I2C3", "SPI1", "SPI2", "SPI3", "ADC1", "ADC1_COMMON", "TIM1", "TIM2", "TIM3", "TIM4", "TIM5",
                   "TIM9", "TIM10", "TIM11"]),
}
TITULOS = {"AFIO": "Funciones alternativas (AFIO)", "SYSCFG": "SYSCFG (puerto de cada EXTI)", "EXTI": "Interrupciones externas (EXTI)",
           "RCC": "Relojes y reinicio (RCC)", "FLASH": "Interfaz de la flash", "ADC1_COMMON": "ADC (común)"}
TAM = {"uint32_t": 4, "uint16_t": 2, "uint8_t": 1}


def estructuras(texto):
    """{tipo: [(registro, desplazamiento, bytes)]} de los typedef struct {...} X_TypeDef."""
    out = {}
    for cuerpo, nombre in re.findall(r"typedef struct\s*\{(.*?)\}\s*(\w+_TypeDef)\s*;", texto, re.S):
        regs, off = [], 0
        for tipo, reg, n in re.findall(r"(?:__IO|__I|__O)?\s*(uint32_t|uint16_t|uint8_t)\s+(\w+)\s*(?:\[\s*(\w+)\s*\])?\s*;", re.sub(r"/\*.*?\*/", "", cuerpo, flags=re.S)):
            t = TAM[tipo]
            off = (off + t - 1) // t * t
            cuenta = int(n, 0) if n else 1
            if not reg.upper().startswith("RESERVED"):
                for k in range(cuenta): regs.append((reg if cuenta == 1 else f"{reg}{k}", off + k * t, t))
            off += t * cuenta
        out[nombre] = regs
    return out


def direcciones(texto):
    """Las #define X_BASE resueltas a número."""
    defs = dict(re.findall(r"#define\s+(\w+_BASE)\s+(.+?)(?:/\*.*)?$", texto, re.M))
    hechas = {}
    def valor(n):
        if n in hechas: return hechas[n]
        e = re.sub(r"(0x[0-9A-Fa-f]+|\d+)U?L?", lambda m: str(int(m.group(1), 0)), defs[n])
        e = re.sub(r"\b(\w+_BASE)\b", lambda m: str(valor(m.group(1))), e)
        hechas[n] = eval(e, {"__builtins__": {}})
        return hechas[n]
    return valor


def campos(texto, prefijo, registro):
    """Los campos <prefijo>_<registro>_<campo>_Pos/_Msk."""
    out = []
    pat = re.compile(rf"#define\s+{prefijo}_{registro}_(\w+?)_Pos\s+\((\d+)U?\)")
    for campo, pos in pat.findall(texto):
        m = re.search(rf"#define\s+{prefijo}_{registro}_{campo}_Msk\s+\((0x[0-9A-Fa-f]+)U?L?\s*<<", texto)
        if not m: continue
        ancho = bin(int(m.group(1), 16)).count("1")
        out.append({"name": campo, "lsb": int(pos), "width": ancho, "access": "R/W", "reset": "0x0", "description": ""})
    # Sin repetir un campo (algunas cabeceras dan alias con el mismo bit).
    vistos, unicos = set(), []
    for c in sorted(out, key=lambda c: (c["lsb"], -c["width"])):
        if c["lsb"] in vistos: continue
        vistos.add(c["lsb"])
        unicos.append(c)
    return unicos


for chip, (cabecera, nombres) in CHIPS.items():
    texto = open(os.path.join(CMSIS, cabecera), encoding="utf-8", errors="replace").read()
    tipos, base_de = estructuras(texto), direcciones(texto)
    instancias = dict(re.findall(r"#define\s+(\w+)\s+\(\((\w+_TypeDef)\s*\*\)\s*\w+_BASE\)", texto))
    bases = dict(re.findall(r"#define\s+(\w+)\s+\(\(\w+_TypeDef\s*\*\)\s*(\w+_BASE)\)", texto))
    perifericos = []
    for nombre in nombres:
        if nombre not in instancias: continue
        tipo = instancias[nombre]
        prefijo = tipo[: -len("_TypeDef")]
        base = base_de(bases[nombre])
        efectos = re.match(r"^(USART|I2C|SPI|ADC\d$)", nombre) is not None
        registros = []
        for reg, off, n in tipos[tipo]:
            efecto = (efectos and reg == "DR") or (nombre.startswith("I2C") and reg in ("SR1", "SR2"))
            cs = campos(texto, prefijo, reg) or [{"name": reg, "lsb": 0, "width": 8 * n, "access": "R/W", "reset": "0x0", "description": ""}]
            registros.append({"name": reg, "address": hex(base + off), "readable": not efecto, "fields": cs})
        perifericos.append({"name": nombre, "title": TITULOS.get(nombre, nombre), "base": hex(base), "registers": registros})
    salida = os.path.join(os.path.dirname(os.path.abspath(__file__)), f"perifericos-{chip}.json")
    with open(salida, "w", encoding="utf-8", newline="\n") as out:
        json.dump({"chip": chip, "source": f"núcleo STM32 de Arduino, cabecera CMSIS {cabecera.replace(os.sep, '/')} (Apache-2.0, © STMicroelectronics)",
                   "peripherals": perifericos}, out, ensure_ascii=False, indent=2)
    print(salida, len(perifericos), "periféricos,", sum(len(p["registers"]) for p in perifericos), "registros")
