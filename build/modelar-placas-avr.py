# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Modela las placas compatibles con Uno R3, Nano y Mega 2560 y el conversor de nivel BSS138 de 4 canales (ronda F9) con los helpers de la biblioteca y los deja como componentes de la
categoria micros en una carpeta con la forma de «Modelado 3D» (componentes\\micros\\*.blend e INDICE.json), lista para
build\\exportar-biblioteca.py --origen <carpeta> --solo Placa_Uno_R3 Placa_Nano Placa_Mega_2560 Conversor_Nivel_BSS138_4ch. Se corre con Blender en lote:
  "C:\\Program Files\\Blender Foundation\\Blender 5.1\\blender.exe" -b --python build\\modelar-placas-avr.py -- --salida <carpeta> [--helpers <blender_helpers.py>]
Medidas: los planos de referencia publicados (Uno Rev3: placa de 2,7 x 2,1 pulgadas, cabeceras a 0,1 in y el salto de 0,16 in entre
D7 y D8; Nano 3.x: 0,7 x 1,7 in, dos filas de 15 pines a 0,6 in). Metros, z arriba, origen en la cara de abajo del circuito impreso
(el Uno descansa en la mesa) o en la punta de los pines (el Nano entra en la protoboard). Pines = pin_<PIN> con tipo hembra (Uno,
el cable entra desde arriba: dir +z) o macho (Nano, dir -z)."""
import bpy, json, os, sys, time

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SALIDA = args[args.index("--salida") + 1] if "--salida" in args else sys.exit("falta --salida <carpeta>")
HELPERS = args[args.index("--helpers") + 1] if "--helpers" in args else os.path.join(os.environ.get("UNICOMP_MODELADO", r"D:\cosas uni\Modelado 3D"), "blender_helpers.py")
IN = 0.0254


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
    # Las dos vistas del catálogo, después de guardar (el render cambia la escena y el mundo, que no van al .blend).
    vistas = H["vistas_componente"](cn, os.path.join(carpeta, "vistas"))
    print("guardado", ruta, list(cc["medidas_mm"]), len(vistas), "vistas")
    return {"nombre": cn, "archivo": f"{categoria}/{cn}.blend", "categoria": categoria, "colecciones": [cn],
            "vistas": [f"{categoria}/vistas/{os.path.basename(v)}" for v in vistas]}


def uno():
    H = nuevo(); cn = "Placa_Uno_R3"
    cc, raiz = H["raiz_componente"](cn); c = cc.name
    pcb = H["mat"]("Mat_Uno_PCB", (0.0, 0.42, 0.55), rough=0.6)
    negro = H["mat"]("Mat_Uno_Negro", (0.03, 0.03, 0.03), rough=0.6)
    metal = H["mat"]("Mat_Uno_Metal", (0.75, 0.75, 0.76), metal=1.0, rough=0.3)
    blanco = H["mat"]("Mat_Uno_Serigrafia", (0.95, 0.95, 0.95), rough=0.8)
    t = 1.6e-3
    # El circuito impreso, de la esquina (0,0) del plano a (2,7; 2,1) in, centrado en el origen.
    ox, oy = 2.7 * IN / 2, 2.1 * IN / 2
    P = lambda x, y, z=0.0: (x * IN - ox, y * IN - oy, z)
    H["box"](f"{cn}_PCB", P(1.35, 1.05, t / 2), (2.7 * IN, 2.1 * IN, t), pcb, c)
    # USB-B y conector de alimentación (sobresalen por x = 0).
    H["box"](f"{cn}_USB", P(0.25, 1.5, t + 0.0055), (0.0163, 0.012, 0.011), metal, c)
    H["box"](f"{cn}_Jack", P(0.2, 0.4, t + 0.0055), (0.0143, 0.009, 0.011), negro, c)
    # ATmega328P en DIP-28 y su zócalo.
    H["box"](f"{cn}_ATmega328P", P(1.95, 0.75, t + 0.0035), (0.0356, 0.0075, 0.004), negro, c)
    H["box"](f"{cn}_Cristal", P(1.5, 1.2, t + 0.0018), (0.011, 0.0045, 0.0035), metal, c)
    H["box"](f"{cn}_Reset", P(0.2, 1.95, t + 0.0015), (0.006, 0.006, 0.003), metal, c)
    pines = []
    hdr_h = 0.0085
    def cabecera(nombre, xs, y):
        x0, x1 = min(xs) - 0.05, max(xs) + 0.05
        H["box"](nombre, P((x0 + x1) / 2, y, t + hdr_h / 2), ((x1 - x0) * IN, 0.1 * IN, hdr_h), negro, c)
    digital = [(f"D{i}", 2.6 - 0.1 * i) for i in range(8)]
    altos = [("D8", 1.74), ("D9", 1.64), ("D10", 1.54), ("D11", 1.44), ("D12", 1.34), ("D13", 1.24), ("GND_3", 1.14), ("AREF", 1.04), ("SDA", 0.94), ("SCL", 0.84)]
    potencia = [("NC", 1.1), ("IOREF", 1.2), ("RESET", 1.3), ("3V3", 1.4), ("5V", 1.5), ("GND", 1.6), ("GND_2", 1.7), ("VIN", 1.8)]
    analog = [(f"A{i}", 2.0 + 0.1 * i) for i in range(6)]
    cabecera(f"{cn}_Cabecera_D0_D7", [x for _, x in digital], 2.0)
    cabecera(f"{cn}_Cabecera_D8_SCL", [x for _, x in altos], 2.0)
    cabecera(f"{cn}_Cabecera_Potencia", [x for _, x in potencia], 0.1)
    cabecera(f"{cn}_Cabecera_Analogica", [x for _, x in analog], 0.1)
    for grupo, y in ((digital, 2.0), (altos, 2.0), (potencia, 0.1), (analog, 0.1)):
        for nombre, x in grupo:
            if nombre == "NC": continue
            H["pin_empty"](nombre, P(x, y, t + hdr_h), dir=(0, 0, 1), tipo="hembra", c=c)
            pines.append(nombre)
    # LED de D13 («L») y los de alimentación y serie.
    led = H["mat"]("Mat_Uno_LED", (1.0, 0.75, 0.1), emit=(1.0, 0.6, 0.1))
    H["box"](f"{cn}_LED_L", P(1.2, 1.7, t + 0.0004), (0.0016, 0.0008, 0.0008), led, c)
    H["text"](f"{cn}_Rotulo", "UNO", P(1.2, 1.2, t + 0.0001), 0.006, blanco, c)
    H["colgar_de"](c, raiz)
    return guardar(H, cn, cc, "Placa compatible con Uno R3 (ATmega328P a 16 MHz, USB-B, cabeceras hembra). Corriente por pin: 20 mA recomendados (40 mA máximo absoluto).",
                   "plano de referencia publicado de la placa Uno Rev3 (medidas de las cabeceras); detalle de componentes inferido",
                   {"numeracion": "pines por su nombre en la placa (D0–D13, A0–A5); SDA y SCL de la cabecera R3 son los mismos que A4 y A5; GND, GND_2 y GND_3 son la misma masa"})


def nano():
    H = nuevo(); cn = "Placa_Nano"
    cc, raiz = H["raiz_componente"](cn); c = cc.name
    pcb = H["mat"]("Mat_Nano_PCB", (0.0, 0.42, 0.55), rough=0.6)
    negro = H["mat"]("Mat_Nano_Negro", (0.03, 0.03, 0.03), rough=0.6)
    metal = H["mat"]("Mat_Nano_Metal", (0.75, 0.75, 0.76), metal=1.0, rough=0.3)
    oro = H["mat"]("Mat_Nano_Pin", (0.85, 0.7, 0.3), metal=1.0, rough=0.3)
    t = 1.6e-3
    largo = 0.006          # lo que sale el pin por debajo de la placa de plástico
    plastico = 0.0025
    z_pcb = largo + plastico
    # Dos filas de 15 a 0,6 in, a lo largo de x; la fila 1 (TX…D12) en y = +0,3 in.
    fila1 = ["D1", "D0", "RESET", "GND", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9", "D10", "D11", "D12"]
    fila2 = ["D13", "3V3", "AREF", "A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7", "5V", "RESET_2", "GND_2", "VIN"]
    paso = 0.1 * IN
    x0 = -7 * paso
    H["box"](f"{cn}_PCB", (0, 0, z_pcb + t / 2), (1.7 * IN, 0.7 * IN, t), pcb, c)
    for y, fila in ((0.3 * IN, fila1), (-0.3 * IN, fila2[::-1])):
        H["box"](f"{cn}_Plastico_{'1' if y > 0 else '2'}", (0, y, largo + plastico / 2), (15 * paso, paso, plastico), negro, c)
        for i, nombre in enumerate(fila):
            x = x0 + i * paso
            H["box"](f"{cn}_Pin_{nombre}", (x, y, (z_pcb + t) / 2), (0.00064, 0.00064, z_pcb + t + 0.002), oro, c)
            H["pin_empty"](nombre, (x, y, 0.0), dir=(0, 0, -1), tipo="macho", c=c)
    # El USB mini-B en el extremo de D12/D13 (x positivo) y el ATmega328P en TQFP-32.
    H["box"](f"{cn}_USB", (0.75 * IN, 0, z_pcb + t + 0.002), (0.009, 0.0077, 0.004), metal, c)
    H["box"](f"{cn}_ATmega328P", (-0.1 * IN, 0, z_pcb + t + 0.0005), (0.007, 0.007, 0.001), negro, c)
    H["box"](f"{cn}_Reset", (0.15 * IN, 0, z_pcb + t + 0.001), (0.004, 0.003, 0.002), metal, c)
    # LED de D13 («L»), junto al botón de reinicio.
    led = H["mat"]("Mat_Nano_LED", (1.0, 0.75, 0.1), emit=(1.0, 0.6, 0.1))
    H["box"](f"{cn}_LED_L", (0.35 * IN, -0.12 * IN, z_pcb + t + 0.0004), (0.0016, 0.0008, 0.0008), led, c)
    H["colgar_de"](c, raiz)
    return guardar(H, cn, cc, "Placa compatible con Nano 3.x (ATmega328P a 16 MHz, mini-USB, 30 pines machos para protoboard). Corriente por pin: 20 mA recomendados (40 mA máximo absoluto).",
                   "plano de referencia publicado de la placa Nano 3.x (paso y separación de filas); detalle inferido",
                   {"asiento_mm": largo * 1000, "numeracion": "fila 1 de D1 (TX) a D12, fila 2 de D13 a VIN; RESET_2 y GND_2 repiten RESET y GND"})


def mega():
    H = nuevo(); cn = "Placa_Mega_2560"
    cc, raiz = H["raiz_componente"](cn); c = cc.name
    pcb = H["mat"]("Mat_Mega_PCB", (0.0, 0.42, 0.55), rough=0.6)
    negro = H["mat"]("Mat_Mega_Negro", (0.03, 0.03, 0.03), rough=0.6)
    metal = H["mat"]("Mat_Mega_Metal", (0.75, 0.75, 0.76), metal=1.0, rough=0.3)
    blanco = H["mat"]("Mat_Mega_Serigrafia", (0.95, 0.95, 0.95), rough=0.8)
    t = 1.6e-3
    ox, oy = 4.0 * IN / 2, 2.1 * IN / 2
    P = lambda x, y, z=0.0: (x * IN - ox, y * IN - oy, z)
    H["box"](f"{cn}_PCB", P(2.0, 1.05, t / 2), (4.0 * IN, 2.1 * IN, t), pcb, c)
    H["box"](f"{cn}_USB", P(0.25, 1.5, t + 0.0055), (0.0163, 0.012, 0.011), metal, c)
    H["box"](f"{cn}_Jack", P(0.2, 0.4, t + 0.0055), (0.0143, 0.009, 0.011), negro, c)
    H["box"](f"{cn}_ATmega2560", P(2.2, 1.0, t + 0.0007), (0.014, 0.014, 0.0012), negro, c)
    hdr_h = 0.0085
    def cabecera(nombre, xs, ys):
        x0, x1, y0, y1 = min(xs) - 0.05, max(xs) + 0.05, min(ys) - 0.05, max(ys) + 0.05
        H["box"](nombre, P((x0 + x1) / 2, (y0 + y1) / 2, t + hdr_h / 2), ((x1 - x0) * IN, (y1 - y0) * IN, hdr_h), negro, c)
    grupos = {
        "D0_D7": [(f"D{i}", 2.6 - 0.1 * i, 2.0) for i in range(8)],
        "D8_SCL": [(n, x, 2.0) for n, x in (("D8", 1.74), ("D9", 1.64), ("D10", 1.54), ("D11", 1.44), ("D12", 1.34), ("D13", 1.24), ("GND_3", 1.14), ("AREF", 1.04), ("SDA", 0.94), ("SCL", 0.84))],
        "D14_D21": [(f"D{14 + i}", 2.74 + 0.1 * i, 2.0) for i in range(8)],
        "Potencia": [(n, 1.1 + 0.1 * i, 0.1) for i, n in enumerate(("NC", "IOREF", "RESET", "3V3", "5V", "GND", "GND_2", "VIN"))],
        "A0_A7": [(f"A{i}", 2.0 + 0.1 * i, 0.1) for i in range(8)],
        "A8_A15": [(f"A{8 + i}", 2.9 + 0.1 * i, 0.1) for i in range(8)],
        # La doble fila del extremo: 5V arriba, D22–D53 por parejas y GND abajo [posición inferida de fotos].
        "Doble": [(n, 3.8 + 0.1 * k, 1.95 - 0.1 * fila) for fila, par in enumerate([("5V_2", "5V_3")] + [(f"D{22 + 2 * j}", f"D{23 + 2 * j}") for j in range(16)] + [("GND_4", "GND_5")]) for k, n in enumerate(par)],
    }
    for nombre, pines in grupos.items():
        cabecera(f"{cn}_Cabecera_{nombre}", [x for _, x, _ in pines], [y for _, _, y in pines])
        for pin, x, y in pines:
            if pin == "NC": continue
            H["pin_empty"](pin, P(x, y, t + hdr_h), dir=(0, 0, 1), tipo="hembra", c=c)
    H["text"](f"{cn}_Rotulo", "MEGA", P(1.2, 1.2, t + 0.0001), 0.006, blanco, c)
    # LED de D13 («L»), en el mismo sitio que en el Uno.
    led = H["mat"]("Mat_Mega_LED", (1.0, 0.75, 0.1), emit=(1.0, 0.6, 0.1))
    H["box"](f"{cn}_LED_L", P(1.2, 1.7, t + 0.0004), (0.0016, 0.0008, 0.0008), led, c)
    H["colgar_de"](c, raiz)
    return guardar(H, cn, cc, "Placa compatible con Mega 2560 (ATmega2560 a 16 MHz, USB-B, 54 pines digitales y 16 analógicos en cabeceras hembra). Corriente por pin: 20 mA recomendados (40 mA máximo absoluto).",
                   "plano de referencia publicado de la placa Mega 2560 (cabeceras de la parte común con el Uno); la doble fila del extremo, inferida",
                   {"numeracion": "pines por su nombre en la placa (D0–D53, A0–A15); SDA y SCL son D20 y D21; 5V_2 y 5V_3 repiten 5V; GND a GND_5 son la misma masa"})


def conversor():
    H = nuevo(); cn = "Conversor_Nivel_BSS138_4ch"
    cc, raiz = H["raiz_componente"](cn); c = cc.name
    pcb = H["mat"]("Mat_Conv_PCB", (0.05, 0.25, 0.6), rough=0.6)
    negro = H["mat"]("Mat_Conv_Negro", (0.03, 0.03, 0.03), rough=0.6)
    oro = H["mat"]("Mat_Conv_Pin", (0.85, 0.7, 0.3), metal=1.0, rough=0.3)
    t, largo, plastico = 1.6e-3, 0.006, 0.0025
    z = largo + plastico
    paso = 0.1 * IN
    H["box"](f"{cn}_PCB", (0, 0, z + t / 2), (0.6 * IN, 0.55 * IN, t), pcb, c)
    for k in range(4):
        H["box"](f"{cn}_BSS138_{k + 1}", ((k - 1.5) * paso, 0, z + t + 0.0006), (0.0029, 0.0013, 0.0011), negro, c)
    # Dos filas de 6 a 0,5 in: lado bajo (LV) y lado alto (HV), como el módulo de 4 canales más común.
    for y, fila in ((0.25 * IN, ["LV1", "LV2", "LV", "GND", "LV3", "LV4"]), (-0.25 * IN, ["HV1", "HV2", "HV", "GND_2", "HV3", "HV4"])):
        H["box"](f"{cn}_Plastico_{fila[0]}", (0, y, largo + plastico / 2), (6 * paso, paso, plastico), negro, c)
        for i, nombre in enumerate(fila):
            x = (i - 2.5) * paso
            H["box"](f"{cn}_Pin_{nombre}", (x, y, (z + t) / 2), (0.00064, 0.00064, z + t + 0.002), oro, c)
            H["pin_empty"](nombre, (x, y, 0.0), dir=(0, 0, -1), tipo="macho", c=c)
    H["colgar_de"](c, raiz)
    return guardar(H, cn, cc, "Conversor de nivel lógico bidireccional de 4 canales (BSS138 con pull-ups de 10 kΩ a LV y a HV): pasa I²C y señales entre 3,3 V y 5 V.",
                   "hoja del BSS138 y nota de aplicación AN10441 de NXP (el circuito); medidas del módulo inferidas",
                   {"asiento_mm": largo * 1000, "numeracion": "fila LV (LV1, LV2, LV, GND, LV3, LV4) y fila HV (HV1, HV2, HV, GND_2, HV3, HV4)"}, categoria="modulos")


def main():
    t0 = time.time()
    entradas = [uno(), nano(), mega(), conversor()]
    # El índice se completa, no se reescribe: si la carpeta es la biblioteca de verdad, conserva sus demás piezas.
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
