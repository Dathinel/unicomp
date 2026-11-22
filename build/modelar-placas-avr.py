"""Modela las placas compatibles con Uno R3 y con Nano (ronda F9) con los helpers de la biblioteca y los deja como componentes de la
categoria micros en una carpeta con la forma de «Modelado 3D» (componentes\\micros\\*.blend e INDICE.json), lista para
build\\exportar-biblioteca.py --origen <carpeta> --solo Placa_Uno_R3 Placa_Nano. Se corre con Blender en lote:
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
CARPETA = os.path.join(SALIDA, "componentes", "micros")


def nuevo():
    bpy.ops.wm.read_homefile(use_empty=True)
    exec(open(HELPERS, encoding="utf-8").read(), {})
    return bpy.app.driver_namespace["H"]


def guardar(H, cn, cc, descripcion, fuente, extra):
    for k, v in extra.items(): cc[k] = v
    cc["descripcion"] = descripcion; cc["fuente"] = fuente
    cc["medidas_mm"], cc["min_mm"] = H["caja_coleccion"](cn)
    cc["pines"] = json.dumps([o["pin"] for o in cc.all_objects if o.get("pin") is not None], ensure_ascii=False)
    os.makedirs(CARPETA, exist_ok=True)
    ruta = os.path.join(CARPETA, cn + ".blend")
    bpy.ops.wm.save_as_mainfile(filepath=ruta, compress=True)
    print("guardado", ruta, list(cc["medidas_mm"]))
    return {"nombre": cn, "archivo": f"micros/{cn}.blend", "categoria": "micros", "colecciones": [cn]}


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
    H["colgar_de"](c, raiz)
    return guardar(H, cn, cc, "Placa compatible con Nano 3.x (ATmega328P a 16 MHz, mini-USB, 30 pines machos para protoboard). Corriente por pin: 20 mA recomendados (40 mA máximo absoluto).",
                   "plano de referencia publicado de la placa Nano 3.x (paso y separación de filas); detalle inferido",
                   {"asiento_mm": largo * 1000, "numeracion": "fila 1 de D1 (TX) a D12, fila 2 de D13 a VIN; RESET_2 y GND_2 repiten RESET y GND"})


def main():
    t0 = time.time()
    entradas = [uno(), nano()]
    with open(os.path.join(SALIDA, "componentes", "INDICE.json"), "w", encoding="utf-8") as f:
        json.dump({"generado": time.strftime("%Y-%m-%d %H:%M"), "componentes": entradas}, f, ensure_ascii=False, indent=1)
    print(f"{len(entradas)} placas en {time.time() - t0:.1f} s")


main()
