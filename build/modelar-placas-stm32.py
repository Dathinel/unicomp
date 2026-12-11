# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Modela las placas Blue Pill (STM32F103C8) y Nucleo-64 con el STM32F401RE (ronda F11) con los helpers de la biblioteca y las deja
como componentes de la categoria micros en una carpeta con la forma de «Modelado 3D» (componentes\\micros\\*.blend, sus vistas e
INDICE.json completado), lista para build\\exportar-biblioteca.py --origen <carpeta>. Se corre con Blender en lote, como build\\modelar-placas-rp2040.py:
  "C:\\Program Files\\Blender Foundation\\Blender 5.1\\blender.exe" -b --python build\\modelar-placas-stm32.py -- --salida <carpeta> [--helpers <blender_helpers.py>]
Medidas: Blue Pill, 53,0 x 22,6 mm y 1,6 mm, dos filas de 20 pines a 0,1 in con 0,6 in entre filas (medidas habituales publicadas
de la placa); Nucleo-64, el plano mecánico del manual de usuario UM1724 (70 x 82,5 mm con la parte del programador, cabeceras de la
disposición Uno R3 y los dos morpho de 2 x 19 a 0,1 in). Metros, z arriba. La Blue Pill tiene el origen en la punta de los pines
(entra en la protoboard, como la Pico; pines macho, dir -z, y los de SWD hacia arriba, dir +z); la Nucleo, en la cara de abajo del
circuito impreso (descansa en la mesa, como el Uno; hembras y machos con el cable entrando desde arriba, dir +z)."""
import bpy, json, math, os, sys, time

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
SALIDA = args[args.index("--salida") + 1] if "--salida" in args else sys.exit("falta --salida <carpeta>")
HELPERS = args[args.index("--helpers") + 1] if "--helpers" in args else os.path.join(os.environ.get("UNICOMP_MODELADO", r"D:\cosas uni\Modelado 3D"), "blender_helpers.py")
IN = 0.0254
PASO = 0.1 * IN

# Blue Pill, desde el extremo del USB. La fila 2 se numera desde el otro extremo (VBAT junto a la SWD): el chip
# (VBAT es su pata 1, PB11 la 22 y PB12 la 25) da la vuelta en U, de modo que GND_3/GND_2/3V3_2/RESET quedan junto al USB.
BP_FILA1 = ["PB12", "PB13", "PB14", "PB15", "PA8", "PA9", "PA10", "PA11", "PA12", "PA15", "PB3", "PB4", "PB5", "PB6", "PB7", "PB8", "PB9", "5V", "GND", "3V3"]
BP_FILA2 = ["VBAT", "PC13", "PC14", "PC15", "PA0", "PA1", "PA2", "PA3", "PA4", "PA5", "PA6", "PA7", "PB0", "PB1", "PB10", "PB11", "RESET", "3V3_2", "GND_2", "GND_3"]
BP_SWD = ["3V3_3", "PA13", "PA14", "GND_4"]

# Nucleo: None = pin visual sin pin_empty (NC, o el mismo pin que ya sale en una hembra).
CN8 = ["PA0", "PA1", "PA4", "PB0", "PC1", "PC0"]                                              # A0–A5
CN9 = ["PA3", "PA2", "PA10", "PB3", "PB5", "PB4", "PB10", "PA8"]                              # D0–D7
CN5 = ["PA9", "PC7", "PB6", "PA7", "PA6", "PA5", "GND_5", "AVDD", "PB9", "PB8"]               # D8–D13, GND, AREF, D14, D15
CN6 = [None, "IOREF", "RESET", "3V3", "5V", "GND", "GND_2", "VIN"]
CN7 = ["PC10", "PC11", "PC12", "PD2", "VDD", "E5V", "BOOT0", "GND_3", None, None, None, "IOREF_2", "PA13", "RESET_2", "PA14", "3V3_2",
       "PA15", "5V_2", "GND_4", "GND_6", "PB7", "GND_7", "PC13", "VIN_2", "PC14", None, "PC15", None, "PH0", None, "PH1", None,
       "VBAT", None, "PC2", None, "PC3", None]
CN10 = ["PC9", "PC8", None, "PC6", None, "PC5", "AVDD_2", "U5V", "GND_8", None, None, "PA12", None, "PA11", None, "PB12", None, None,
        None, "GND_9", None, "PB2", None, "PB1", None, "PB15", None, "PB14", None, "PB13", None, "AGND", None, "PC4", None, None, None, None]


def nuevo():
    bpy.ops.wm.read_homefile(use_empty=True)
    exec(open(HELPERS, encoding="utf-8").read(), {})
    return bpy.app.driver_namespace["H"]


def guardar(H, cn, cc, descripcion, fuente, extra, categoria="micros"):
    for k, v in extra.items(): cc[k] = v
    cc["descripcion"] = descripcion; cc["fuente"] = fuente
    cc["medidas_mm"], cc["min_mm"] = H["caja_coleccion"](cn)
    pines = [o["pin"] for o in cc.all_objects if o.get("pin") is not None]
    assert len(pines) == len(set(pines)), f"{cn}: pines repetidos"
    assert [o.name for o in cc.all_objects if "led" in o.name.lower() and "power" not in o.name.lower()] == [f"{cn}_LED_{extra['_led']}"], f"{cn}: LED"
    del cc["_led"]
    cc["pines"] = json.dumps(pines, ensure_ascii=False)
    carpeta = os.path.join(SALIDA, "componentes", categoria)
    os.makedirs(carpeta, exist_ok=True)
    ruta = os.path.join(carpeta, cn + ".blend")
    bpy.ops.wm.save_as_mainfile(filepath=ruta, compress=True)
    vistas = H["vistas_componente"](cn, os.path.join(carpeta, "vistas"))
    print("guardado", ruta, list(cc["medidas_mm"]), len(pines), "pines", len(vistas), "vistas")
    return {"nombre": cn, "archivo": f"{categoria}/{cn}.blend", "categoria": categoria, "colecciones": [cn],
            "vistas": [f"{categoria}/vistas/{os.path.basename(v)}" for v in vistas]}


def blue_pill():
    H = nuevo(); cn = "Placa_Blue_Pill"
    cc, raiz = H["raiz_componente"](cn); c = cc.name
    pcb = H["mat"](f"Mat_{cn}_PCB", (0.03, 0.15, 0.55), rough=0.6)
    negro = H["mat"](f"Mat_{cn}_Negro", (0.03, 0.03, 0.03), rough=0.6)
    metal = H["mat"](f"Mat_{cn}_Metal", (0.75, 0.75, 0.76), metal=1.0, rough=0.3)
    oro = H["mat"](f"Mat_{cn}_Pin", (0.85, 0.7, 0.3), metal=1.0, rough=0.3)
    blanco = H["mat"](f"Mat_{cn}_Boton", (0.92, 0.92, 0.9), rough=0.5)
    amarillo = H["mat"](f"Mat_{cn}_Puente", (0.95, 0.8, 0.1), rough=0.5)
    t, largo, plastico = 1.6e-3, 0.006, 0.0025
    z = largo + plastico
    arriba = z + t
    fila = 0.6 * IN / 2
    x0 = -9.5 * PASO
    H["box"](f"{cn}_PCB", (0, 0, z + t / 2), (0.053, 0.0226, t), pcb, c)
    for y, nombres in ((fila, BP_FILA1), (-fila, BP_FILA2[::-1])):
        H["box"](f"{cn}_Plastico_{'1' if y > 0 else '2'}", (0, y, largo + plastico / 2), (20 * PASO, PASO, plastico), negro, c)
        for i, nombre in enumerate(nombres):
            x = x0 + i * PASO
            H["box"](f"{cn}_Pin_{nombre}", (x, y, (z + t) / 2), (0.00064, 0.00064, z + t + 0.002), oro, c)
            H["pin_empty"](nombre, (x, y, 0.0), dir=(0, 0, -1), tipo="macho", c=c)
    # Cabecera SWD recta en el extremo opuesto al USB, hacia arriba; 3V3_3 del lado de la fila 1 (la que acaba en 3V3).
    xs = 0.0248
    H["box"](f"{cn}_Plastico_SWD", (xs, 0, arriba + plastico / 2), (PASO, 4 * PASO, plastico), negro, c)
    for k, nombre in enumerate(BP_SWD):
        y = (1.5 - k) * PASO
        H["box"](f"{cn}_Pin_{nombre}", (xs, y, arriba + 0.003), (0.00064, 0.00064, 0.0085), oro, c)
        H["pin_empty"](nombre, (xs, y, arriba + plastico + 0.006), dir=(0, 0, 1), tipo="macho", c=c)
    # USB micro-B, LQFP-48 de 7 mm girado 45°, cristales de 8 MHz y 32,768 kHz, pulsador de reset y los puentes BOOT0/BOOT1.
    H["box"](f"{cn}_USB", (-0.0245, 0, arriba + 0.0013), (0.0058, 0.0078, 0.0026), metal, c)
    H["box"](f"{cn}_STM32F103C8", (-0.002, 0, arriba + 0.0007), (0.007, 0.007, 0.0014), negro, c, rot=(0, 0, math.pi / 4))
    H["box"](f"{cn}_Cristal_8MHz", (-0.0125, -0.002, arriba + 0.0009), (0.005, 0.0032, 0.0018), metal, c)
    H["cyl"](f"{cn}_Cristal_32k", (0.006, 0.0045, arriba + 0.001), 0.001, 0.006, metal, c, rot=(0, math.pi / 2, 0))
    H["box"](f"{cn}_Reset", (0.009, -0.0035, arriba + 0.00125), (0.006, 0.0035, 0.0025), blanco, c)
    H["box"](f"{cn}_Reset_Boton", (0.009, -0.0035, arriba + 0.0029), (0.0025, 0.0015, 0.0008), negro, c)
    H["box"](f"{cn}_Plastico_BOOT", (0.0165, 0, arriba + plastico / 2), (3 * PASO, 2 * PASO, plastico), negro, c)
    for k, y in enumerate((PASO / 2, -PASO / 2)):
        for i in range(3):
            H["box"](f"{cn}_Pin_BOOT{k}_{i}", (0.0165 + (i - 1) * PASO, y, arriba + 0.003), (0.00064, 0.00064, 0.006), oro, c)
        H["box"](f"{cn}_Puente_BOOT{k}", (0.0165 - PASO / 2, y, arriba + plastico + 0.003), (2 * PASO, 0.0024, 0.006), amarillo, c)
    rojo = H["mat"](f"Mat_{cn}_Rojo", (1.0, 0.1, 0.05), rough=0.4)
    verde = H["mat"](f"Mat_{cn}_Verde", (0.2, 1.0, 0.2), emit=(0.1, 0.9, 0.1))
    H["box"](f"{cn}_LED_Power", (-0.0185, 0.0045, arriba + 0.0004), (0.0016, 0.0008, 0.0008), rojo, c)
    H["box"](f"{cn}_LED_PC13", (-0.0185, -0.0045, arriba + 0.0004), (0.0016, 0.0008, 0.0008), verde, c)
    H["colgar_de"](c, raiz)
    return guardar(H, cn, cc,
                   "Placa Blue Pill (STM32F103C8, Cortex-M3 a 72 MHz, 20 KiB de SRAM y 64 KiB de flash, cristales de 8 MHz y 32,768 kHz, USB micro-B, "
                   "40 pines machos para protoboard y cabecera SWD de 4 pines, LED en PC13 que se enciende con nivel bajo). GPIO a 3,3 V "
                   "(los marcados FT en la hoja del chip toleran 5 V; PA0–PA7, PB0, PB1 y PC13–PC15 no); 25 mA como mucho por pin y PC13–PC15 solo 3 mA.",
                   "medidas habituales publicadas de la placa Blue Pill (53,0 x 22,6 mm, paso de 0,1 in y 15,24 mm entre filas); pinout por las patas "
                   "del LQFP-48 de la hoja del STM32F103C8; detalle de componentes inferido",
                   {"_led": "PC13", "asiento_mm": largo * 1000,
                    "numeracion": "fila 1 desde el USB: PB12 … PB9, 5V, GND, 3V3; fila 2 desde el USB: GND_3, GND_2, 3V3_2, RESET, PB11 … PC13, VBAT "
                                  "(VBAT junto a la cabecera SWD); SWD en el otro extremo: 3V3_3, PA13 (SWDIO), PA14 (SWCLK), GND_4. "
                                  "GND a GND_4 son la misma masa y 3V3 a 3V3_3 la misma alimentación"})


def nucleo():
    H = nuevo(); cn = "Placa_Nucleo_F401RE"
    cc, raiz = H["raiz_componente"](cn); c = cc.name
    pcb = H["mat"](f"Mat_{cn}_PCB", (0.92, 0.92, 0.9), rough=0.6)
    negro = H["mat"](f"Mat_{cn}_Negro", (0.03, 0.03, 0.03), rough=0.6)
    metal = H["mat"](f"Mat_{cn}_Metal", (0.75, 0.75, 0.76), metal=1.0, rough=0.3)
    oro = H["mat"](f"Mat_{cn}_Pin", (0.85, 0.7, 0.3), metal=1.0, rough=0.3)
    azul = H["mat"](f"Mat_{cn}_Azul", (0.05, 0.25, 0.85), rough=0.5)
    t, hdr_h, plastico, sale = 1.6e-3, 0.0085, 0.0025, 0.006
    ancho, alto = 0.070, 0.0825
    # u = la coordenada del plano del Uno (pulgadas desde su extremo del USB), que aquí corre de arriba (programador) abajo;
    # el borde de abajo de la placa coincide con el del Uno (u = 2,7 in).
    Y = lambda u: alto / 2 - (alto - 2.7 * IN) - u * IN
    H["box"](f"{cn}_PCB", (0, 0, t / 2), (ancho, alto, t), pcb, c)
    # La línea de corte de la parte del programador (agujeros alargados del panel).
    for k in range(4):
        H["box"](f"{cn}_Corte_{k}", ((k - 1.5) * 0.016, 0.0200, t / 2), (0.012, 0.0008, t + 0.0002), negro, c)
    pines = []
    def hembra(nombre, lista, x, us):
        H["box"](f"{cn}_{nombre}", (x, (Y(us[0]) + Y(us[-1])) / 2, t + hdr_h / 2), (PASO, len(lista) * PASO, hdr_h), negro, c)
        for p, u in zip(lista, us):
            if p: H["pin_empty"](p, (x, Y(u), t + hdr_h), dir=(0, 0, 1), tipo="hembra", c=c); pines.append(p)
    xa = 0.95 * IN    # las hembras, a 1,9 in como en el Uno: analógicas y alimentación a la izquierda, digitales a la derecha
    hembra("CN6", CN6, -xa, [1.1 + 0.1 * i for i in range(8)])
    hembra("CN8", CN8, -xa, [2.0 + 0.1 * i for i in range(6)])
    hembra("CN9", CN9, xa, [2.6 - 0.1 * i for i in range(8)])
    hembra("CN5", CN5, xa, [1.74 - 0.1 * i for i in range(10)])
    # Morpho de 2 x 19, pin 1 arriba a la izquierda (impares a la izquierda en los dos); fila r en u = 0,6 + 0,1·r, la de la hembra de alimentación.
    def morpho(nombre, lista, x_impar):
        xm = x_impar + PASO / 2
        H["box"](f"{cn}_{nombre}", (xm, (Y(0.7) + Y(2.5)) / 2, t + plastico / 2), (2 * PASO, 19 * PASO, plastico), negro, c)
        for n, p in enumerate(lista, 1):
            x, y = x_impar + (0 if n % 2 else PASO), Y(0.6 + 0.1 * ((n + 1) // 2))
            H["box"](f"{cn}_{nombre}_Pin_{n}", (x, y, t + (plastico + sale) / 2), (0.00064, 0.00064, plastico + sale), oro, c)
            if p: H["pin_empty"](p, (x, y, t + plastico + sale), dir=(0, 0, 1), tipo="macho", c=c); pines.append(p)
    morpho("CN7", CN7, -xa - 1.5 * PASO - PASO)
    morpho("CN10", CN10, xa + 1.5 * PASO)
    assert len(pines) == 77, len(pines)
    # Parte del programador: USB mini-B en el borde de arriba, su micro LQFP-48 y los puentes CN2.
    H["box"](f"{cn}_USB", (-0.004, alto / 2 - 0.0035, t + 0.002), (0.0077, 0.009, 0.004), metal, c)
    H["box"](f"{cn}_Programador", (0.012, 0.031, t + 0.0007), (0.007, 0.007, 0.0014), negro, c, rot=(0, 0, math.pi / 4))
    H["box"](f"{cn}_Plastico_CN2", (-0.018, 0.030, t + plastico / 2), (2 * PASO, 2 * PASO, plastico), negro, c)
    for k in range(2):
        H["box"](f"{cn}_Puente_CN2_{k}", (-0.018 + (k - 0.5) * PASO, 0.030, t + plastico + 0.003), (0.0024, 2 * PASO, 0.006), negro, c)
    # Parte del micro: STM32F401RE en LQFP-64 de 10 mm, el cristal de 32,768 kHz y los pulsadores B1 (azul, usuario) y B2 (negro, reset).
    H["box"](f"{cn}_STM32F401RE", (0, -0.008, t + 0.0007), (0.010, 0.010, 0.0014), negro, c, rot=(0, 0, math.pi / 4))
    H["box"](f"{cn}_Cristal_32k", (-0.010, 0.0, t + 0.0005), (0.0032, 0.0015, 0.001), metal, c)
    for nombre, x, tapa in (("B1", -0.008, azul), ("B2", 0.008, negro)):
        H["box"](f"{cn}_{nombre}", (x, 0.0145, t + 0.0015), (0.006, 0.006, 0.003), metal, c)
        H["cyl"](f"{cn}_{nombre}_Boton", (x, 0.0145, t + 0.0035), 0.0017, 0.0015, tapa, c)
    rojo = H["mat"](f"Mat_{cn}_Rojo", (1.0, 0.1, 0.05), rough=0.4)
    verde = H["mat"](f"Mat_{cn}_Verde", (0.2, 1.0, 0.2), emit=(0.1, 0.9, 0.1))
    H["box"](f"{cn}_Com", (0.004, alto / 2 - 0.010, t + 0.0004), (0.0016, 0.0016, 0.0008), rojo, c)
    H["box"](f"{cn}_LED_Power", (-0.027, 0.024, t + 0.0004), (0.0016, 0.0008, 0.0008), rojo, c)
    H["box"](f"{cn}_LED_LD2", (0.017, Y(1.3), t + 0.0004), (0.0016, 0.0008, 0.0008), verde, c)
    H["colgar_de"](c, raiz)
    return guardar(H, cn, cc,
                   "Placa de desarrollo de 64 pines con el STM32F401RE (Cortex-M4 con FPU a 84 MHz, 96 KiB de SRAM, 512 KiB de flash), programador y depurador "
                   "integrado por USB mini-B, cabeceras hembra con la disposición del Uno R3 y los dos conectores morpho de 2 x 19 con todos los pines del micro, "
                   "pulsadores B1 (usuario, PC13) y B2 (reset), LED de usuario LD2 en PA5. GPIO a 3,3 V (casi todos toleran 5 V; PA0, PA4 y los analógicos "
                   "en modo analógico no); 25 mA como mucho por pin.",
                   "plano mecánico del manual de usuario UM1724 de las placas de 64 pines (70 x 82,5 mm, paso de 0,1 in, cabeceras y morpho CN7/CN10 "
                   "y su tabla de pines para el F401RE); posición exacta del morpho y detalle de componentes inferidos",
                   {"_led": "LD2",
                    "numeracion": "hembras con el nombre del pin del micro: CN8 A0–A5 (PA0, PA1, PA4, PB0, PC1, PC0), CN9 D0–D7, CN5 D8–D15 con GND_5 y AVDD (AREF), "
                                  "CN6 de alimentación (su pin 1 no está conectado); morpho CN7 y CN10 de 2 x 19 con el pin 1 arriba a la izquierda (impares a la "
                                  "izquierda): sus pines que ya salen en una hembra y los no conectados no son pines aparte. GND a GND_9 y AGND son la misma masa; "
                                  "PC14/PC15 y PH0/PH1 van por defecto a los cristales"})


def main():
    t0 = time.time()
    entradas = [blue_pill(), nucleo()]
    ruta = os.path.join(SALIDA, "componentes", "INDICE.json")
    indice = {"generado": "", "componentes": []}
    if os.path.exists(ruta):
        with open(ruta, encoding="utf-8") as f: indice = json.load(f)
    antes = len(indice["componentes"])
    nombres = {e["nombre"] for e in entradas}
    indice["componentes"] = [e for e in indice["componentes"] if e["nombre"] not in nombres] + entradas
    indice["generado"] = time.strftime("%Y-%m-%d %H:%M")
    with open(ruta, "w", encoding="utf-8") as f:
        json.dump(indice, f, ensure_ascii=False, indent=1)
    print(f"{len(entradas)} piezas en {time.time() - t0:.1f} s; INDICE.json: {antes} -> {len(indice['componentes'])} entradas")


main()
