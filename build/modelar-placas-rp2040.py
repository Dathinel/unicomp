# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Modela las placas Pico y Pico W (RP2040, ronda F10) con los helpers de la biblioteca y las deja como componentes de la categoria
micros en una carpeta con la forma de «Modelado 3D» (componentes\\micros\\*.blend, sus vistas e INDICE.json completado), lista para
build\\exportar-biblioteca.py --origen <carpeta>. Se corre con Blender en lote, como build\\modelar-placas-avr.py:
  "C:\\Program Files\\Blender Foundation\\Blender 5.1\\blender.exe" -b --python build\\modelar-placas-rp2040.py -- --salida <carpeta> [--helpers <blender_helpers.py>]
Medidas: el plano mecánico de la hoja de la placa Pico (§2.1: 51 x 21 mm, 1 mm de grosor, dos filas de 20 pines a 0,1 in con
17,78 mm entre filas, USB micro-B en un extremo y los tres de depuración en el otro). La W es la misma placa con el módulo de radio.
Metros, z arriba, origen en la punta de los pines (entra en la protoboard, como la Nano). Pines = pin_<PIN> macho, dir -z."""
import bpy, json, os, sys, time

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SALIDA = args[args.index("--salida") + 1] if "--salida" in args else sys.exit("falta --salida <carpeta>")
HELPERS = args[args.index("--helpers") + 1] if "--helpers" in args else os.path.join(os.environ.get("UNICOMP_MODELADO", r"D:\cosas uni\Modelado 3D"), "blender_helpers.py")
IN = 0.0254

# Los 40 pines de la hoja: del 1 al 20 por un lado desde el USB y del 21 al 40 por el otro de vuelta.
IZQUIERDA = ["GP0", "GP1", "GND", "GP2", "GP3", "GP4", "GP5", "GND_2", "GP6", "GP7", "GP8", "GP9", "GND_3", "GP10", "GP11", "GP12", "GP13", "GND_4", "GP14", "GP15"]
DERECHA = ["GP16", "GP17", "GND_5", "GP18", "GP19", "GP20", "GP21", "GND_6", "GP22", "RUN", "GP26", "GP27", "GND_7", "GP28", "ADC_VREF", "3V3", "3V3_EN", "GND_8", "VSYS", "VBUS"]


def nuevo():
    bpy.ops.wm.read_homefile(use_empty=True)
    exec(open(HELPERS, encoding="utf-8").read(), {})
    return bpy.app.driver_namespace["H"]


def guardar(H, cn, cc, descripcion, fuente, extra, categoria="micros"):
    for k, v in extra.items(): cc[k] = v
    cc["descripcion"] = descripcion; cc["fuente"] = fuente
    cc["medidas_mm"], cc["min_mm"] = H["caja_coleccion"](cn)
    cc["pines"] = json.dumps([o["pin"] for o in cc.all_objects if o.get("pin") is not None], ensure_ascii=False)
    carpeta = os.path.join(SALIDA, "componentes", categoria)
    os.makedirs(carpeta, exist_ok=True)
    ruta = os.path.join(carpeta, cn + ".blend")
    bpy.ops.wm.save_as_mainfile(filepath=ruta, compress=True)
    vistas = H["vistas_componente"](cn, os.path.join(carpeta, "vistas"))
    print("guardado", ruta, list(cc["medidas_mm"]), len(vistas), "vistas")
    return {"nombre": cn, "archivo": f"{categoria}/{cn}.blend", "categoria": categoria, "colecciones": [cn],
            "vistas": [f"{categoria}/vistas/{os.path.basename(v)}" for v in vistas]}


def pico(cn, radio):
    H = nuevo()
    cc, raiz = H["raiz_componente"](cn); c = cc.name
    pcb = H["mat"](f"Mat_{cn}_PCB", (0.02, 0.32, 0.12), rough=0.6)
    negro = H["mat"](f"Mat_{cn}_Negro", (0.03, 0.03, 0.03), rough=0.6)
    metal = H["mat"](f"Mat_{cn}_Metal", (0.75, 0.75, 0.76), metal=1.0, rough=0.3)
    oro = H["mat"](f"Mat_{cn}_Pin", (0.85, 0.7, 0.3), metal=1.0, rough=0.3)
    blanco = H["mat"](f"Mat_{cn}_Boton", (0.92, 0.92, 0.9), rough=0.5)
    t, largo, plastico = 1.0e-3, 0.006, 0.0025
    z = largo + plastico
    paso = 0.1 * IN
    fila = 0.7 * IN / 2
    x0 = -9.5 * paso
    H["box"](f"{cn}_PCB", (0, 0, z + t / 2), (0.051, 0.021, t), pcb, c)
    for y, nombres in ((fila, IZQUIERDA), (-fila, DERECHA[::-1])):
        H["box"](f"{cn}_Plastico_{'1' if y > 0 else '2'}", (0, y, largo + plastico / 2), (20 * paso, paso, plastico), negro, c)
        for i, nombre in enumerate(nombres):
            x = x0 + i * paso
            H["box"](f"{cn}_Pin_{nombre}", (x, y, (z + t) / 2), (0.00064, 0.00064, z + t + 0.002), oro, c)
            H["pin_empty"](nombre, (x, y, 0.0), dir=(0, 0, -1), tipo="macho", c=c)
    # El USB micro-B sobresale por el extremo de los pines 1 y 40; RP2040 en QFN-56 de 7 mm, la flash de 2 MiB, el cristal y BOOTSEL.
    H["box"](f"{cn}_USB", (-0.0245, 0, z + t + 0.0013), (0.0058, 0.0078, 0.0026), metal, c)
    H["box"](f"{cn}_RP2040", (0.003, 0, z + t + 0.00045), (0.007, 0.007, 0.0009), negro, c)
    H["box"](f"{cn}_Flash", (0.012, 0.004, z + t + 0.0006), (0.005, 0.004, 0.0012), negro, c)
    H["box"](f"{cn}_Cristal", (0.0125, -0.005, z + t + 0.0004), (0.0032, 0.0025, 0.0008), metal, c)
    H["box"](f"{cn}_BOOTSEL", (-0.016, -0.004, z + t + 0.0009), (0.0045, 0.0035, 0.0018), blanco, c)
    # El LED verde junto al USB: en la Pico va a GP25; en la Pico W, a WL_GPIO0 del CYW43439.
    led = H["mat"](f"Mat_{cn}_LED", (0.2, 1.0, 0.2), emit=(0.1, 0.9, 0.1))
    H["box"](f"{cn}_LED_{'WL_GPIO0' if radio else 'GP25'}", (-0.0215, 0.0068, z + t + 0.0004), (0.0016, 0.0008, 0.0008), led, c)
    if radio:
        H["box"](f"{cn}_Radio", (0.0185, 0, z + t + 0.0007), (0.010, 0.010, 0.0014), metal, c)
        H["box"](f"{cn}_Antena", (0.0235, 0, z + t + 0.0002), (0.003, 0.016, 0.0004), negro, c)
    # Los tres de depuración (SWCLK, GND, SWDIO) del extremo, como pads sin cabecera.
    for k in range(3):
        H["box"](f"{cn}_SWD_{k}", (0.0245, (k - 1) * paso, z + t + 0.0001), (0.0012, 0.0012, 0.0002), oro, c)
    H["colgar_de"](c, raiz)
    nombre = "Pico W" if radio else "Pico"
    return guardar(H, cn, cc,
                   f"Placa {nombre} (RP2040 de dos núcleos Cortex-M0+ a 133 MHz, 264 KiB de SRAM, 2 MiB de flash, USB micro-B, 40 pines machos para protoboard"
                   + (", Wi-Fi y Bluetooth con el CYW43439, que también lleva el LED" if radio else ", LED en GP25") + "). GPIO a 3,3 V (no admiten 5 V); 12 mA como mucho por pin.",
                   f"plano mecánico de la hoja de la placa {nombre} (§2.1: 51 x 21 mm, paso de 0,1 in y 17,78 mm entre filas); detalle de componentes inferido",
                   {"asiento_mm": largo * 1000,
                    "numeracion": "fila 1 del pin 1 (GP0, junto al USB) al 20 (GP15), fila 2 del 21 (GP16) al 40 (VBUS); GND a GND_8 son la misma masa; GP23, GP24, GP25 y GP29 son internos de la placa"})


def main():
    t0 = time.time()
    entradas = [pico("Placa_Pico", False), pico("Placa_Pico_W", True)]
    ruta = os.path.join(SALIDA, "componentes", "INDICE.json")
    indice = {"generado": "", "componentes": []}
    if os.path.exists(ruta):
        with open(ruta, encoding="utf-8") as f: indice = json.load(f)
    nombres = {e["nombre"] for e in entradas}
    indice["componentes"] = [e for e in indice["componentes"] if e["nombre"] not in nombres] + entradas
    indice["generado"] = time.strftime("%Y-%m-%d %H:%M")
    with open(ruta, "w", encoding="utf-8") as f:
        json.dump(indice, f, ensure_ascii=False, indent=1)
    print(f"{len(entradas)} piezas en {time.time() - t0:.1f} s")


main()
