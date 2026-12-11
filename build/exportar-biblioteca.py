# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Exporta la biblioteca de Blender (<Modelado 3D>\\componentes) a GLB, una coleccion por archivo,
y genera dist\\biblioteca\\catalogo.json (formato en docs\\biblioteca.md: el ComponentCatalog de Unicomp.Core, en ingles),
fusionando el modelo electrico escrito a mano en build\\electrico.json. Se corre con Blender en lote:
  "C:\\Program Files\\Blender Foundation\\Blender 5.1\\blender.exe" -b --python build\\exportar-biblioteca.py
      [-- --origen "D:\\cosas uni\\Modelado 3D"] [--solo FC-51 Resistencia_axial] [--salida D:\\otra\\carpeta]
El origen sale de --origen o de la variable UNICOMP_MODELADO; sin ninguno falla. Excluye slider_capacitivo
(montaje de laboratorio). Las piezas de mecanica/* salen a dist\\biblioteca\\mecanica\\<grupo> con un
bloque mechanical (diseno-mecanica.md §2.1, con build\\mecanica-biblioteca.json), y build\\materiales.json y build\\comerciales.json se copian tal cual. Al final imprime cifras y corre build\\revisar-biblioteca.py (diseno-cad.md §7.6): si hay rutas, nombres o marcas, la exportacion falla."""
import json, os, re, shutil, sys, time

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else sys.argv[1:]
if "--help" in args or "-h" in args:
    print(__doc__.strip()); sys.exit(0)
try:
    import bpy
except ImportError:
    sys.exit("exportar-biblioteca.py corre dentro de Blender: blender.exe -b --python build\\exportar-biblioteca.py [-- --origen <Modelado 3D> --solo ... --salida ...]")

SALIDA = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "dist", "biblioteca"))
PROPS_ESTANDAR = {"descripcion", "medidas_mm", "min_mm", "fuente", "pines", "plantilla", "id_defecto", "opciones"}
ELECTRICO = os.path.join(os.path.dirname(os.path.abspath(__file__)), "electrico.json")
TABLAS_MECANICAS = ("materiales.json", "comerciales.json")
TIPO_PIN = {"macho": "Male", "hembra": "Female", "pata": "Leg", "borne": "Terminal", "borne_din": "Terminal", "jst": "Jst", "pad": "Pad",
            "cable": "Wire", "usb": "Usb", "jack": "Jack"}
PREFIJO = {"Resistor": "R", "Capacitor": "C", "Inductor": "L", "Supply": "V", "Diode": "D", "Led": "D", "Bjt": "Q", "Mosfet": "Q",
           "Switch": "S", "Potentiometer": "RV", "Relay": "K", "Motor": "M", "Fuse": "F", "Wire": "W"}
SIMBOLO = {"Resistor": "Resistor", "Capacitor": "Capacitor", "Led": "Led", "Diode": "Diode", "Switch": "Switch", "Supply": "Source", "Potentiometer": "Potentiometer"}
PASO_MM = 2.54
# z de las filas a..j (a-e en +z, f-j en -z), la misma tabla que Breadboard.RowDepth en Core.
FILA_Z_MM = [13.97, 11.43, 8.89, 6.35, 3.81, -3.81, -6.35, -8.89, -11.43, -13.97]
# Lo que puede alejarse un pin de su hueco: los machos son rigidos; las patas se doblan hasta medio paso.
TOLERANCIA_MM = {"Male": 0.5, "Leg": PASO_MM / 2}

solo = set()
if "--salida" in args:
    i = args.index("--salida")
    if i + 1 >= len(args): sys.exit("--salida necesita una carpeta")
    SALIDA = args[i + 1]; del args[i:i + 2]
if "--solo" in args:
    solo = set(args[args.index("--solo") + 1:])
origen = os.environ.get("UNICOMP_MODELADO")
if "--origen" in args:
    i = args.index("--origen")
    if i + 1 >= len(args): sys.exit("--origen necesita la carpeta «Modelado 3D»")
    origen = args[i + 1]; del args[i:i + 2]
if not origen:
    sys.exit("La biblioteca de Blender ya no esta fija: pasa --origen <...\\Modelado 3D> o define UNICOMP_MODELADO")
RAIZ_BIB = origen if os.path.isfile(os.path.join(origen, "INDICE.json")) else os.path.join(origen, "componentes")
import runpy
INTERFACES = runpy.run_path(os.path.join(os.path.dirname(os.path.abspath(__file__)), "puertos-biblioteca.py"))


def gltf(v):
    """Blender z-arriba -> glTF y-arriba: (x, y, z) -> (x, z, -y)."""
    return [round(float(v[0]), 5) + 0.0, round(float(v[2]), 5) + 0.0, round(-float(v[1]), 5) + 0.0]


def plano(v):
    """Prop de Blender (id property array, str, numero) a JSON."""
    if hasattr(v, "to_list"): return v.to_list()
    if hasattr(v, "to_dict"): return v.to_dict()
    return v


def ajustes_de(categoria):
    ruta = os.path.join(RAIZ_BIB, categoria, "ajustes.json")
    if not os.path.exists(ruta): return {}
    with open(ruta, encoding="utf-8") as f: return json.load(f)


def ajuste_pin(ajustes_pines, nombre):
    """Fusiona las claves "*", "re:<regex>" y el nombre exacto de pines de ajustes.json (la mas concreta gana)."""
    out = {}
    for clave, aj in ajustes_pines.items():
        if clave == "*" or (clave.startswith("re:") and re.search(clave[3:], nombre)) or clave == nombre:
            for k, v in aj.items():
                if k == "props": out.update(v)
                elif k != "offset_mm": out[k] = v
    return out


def vec(v):
    return {"x": v[0], "y": v[1], "z": v[2]}


def pin_json(o, aj):
    d = o.get("dir") or [0, 0, 1]
    tipo = aj.get("tipo", o["tipo"])
    p = {"name": aj.get("renombrar", o["pin"]), "kind": TIPO_PIN[tipo],
         "position": vec(gltf(o.matrix_world.translation)), "direction": vec(gltf(aj.get("dir", plano(d))))}
    alias = plano(aj.get("alias", o.get("alias")))
    if alias: p["aliases"] = alias if isinstance(alias, list) else [alias]
    if aj.get("interno", o.get("interno")): p["internal"] = True
    return p


def coincide(clave, nombre):
    return clave == "*" or (clave.startswith("re:") and re.search(clave[3:], nombre)) or clave == nombre


def electrico_de(electrico, id_comp):
    """Fusiona las entradas de electrico.json que casan con el id (exacto o re:<regex>), en orden del archivo: la ultima gana."""
    out = {"pins": {}}
    for clave, e in electrico.items():
        if not coincide(clave, id_comp): continue
        for k, v in e.items():
            if k == "pins": out["pins"].update(v)
            else: out[k] = v
    return out


def con_nota(descripcion, nota):
    """La descripcion con la frase note de electrico.json al final, como una frase mas."""
    if not nota: return descripcion
    return f"{descripcion.rstrip('. ')}. {nota}" if descripcion else nota


def rol_pin(reglas, nombre):
    r"""Fusiona las reglas de pins que casan con el nombre. En una regla re:, los aliases admiten los grupos de la regex:
    "re:^G(\d+)$" con ["GPIO\1", "\1"] da GPIO32 y 32 al pin G32. Un valor null borra el campo (el maxVoltage que pone "*")."""
    out = {}
    for clave, r in reglas.items():
        if not coincide(clave, nombre): continue
        out.update(r)
        if "aliases" in r and clave.startswith("re:"):
            out["aliases"] = [re.sub(clave[3:], a, nombre) for a in r["aliases"]]
    return out


UNIDAD = {"p": 1e-12, "n": 1e-9, "u": 1e-6, "µ": 1e-6, "m": 1e-3, "k": 1e3, "K": 1e3, "M": 1e6, "": 1}


def valor_del_id(id_comp):
    """330 -> 330, 4k7 -> 4700, 1M -> 1e6, 100nF -> 1e-7, 10uF -> 1e-5; busca de derecha a izquierda entre los trozos del id."""
    for trozo in reversed(id_comp.split("_")):
        m = re.fullmatch(r"(\d+)([pnuµmkKM]?)(\d*)F?", trozo)
        if m and (m.group(2) or not m.group(3)):
            entero, unidad, decimal = m.groups()
            return float(f"{float(entero + ('.' + decimal if decimal else '')) * UNIDAD[unidad]:.6g}")
    return None


def huella(pines, nombre):
    """Hueco de cada pin respecto al primero, para patas y machos: columnas a paso 2,54 (o 1,27 si asi se separan sin
    chocar: patas que se abren, como el TO-92) y filas buscando un ancla en la que todos los pines caigan sobre filas
    reales de Breadboard (el canal mide 3 pasos); None si no cabe."""
    if len(pines) < 2 or any(p["kind"] not in TOLERANCIA_MM for p in pines): return None
    tol = [TOLERANCIA_MM[p["kind"]] for p in pines]
    xs = [p["position"]["x"] * 1000 - pines[0]["position"]["x"] * 1000 for p in pines]
    zs = [p["position"]["z"] * 1000 - pines[0]["position"]["z"] * 1000 for p in pines]
    if max(zs) - min(zs) < 1.5: filas = [0] * len(pines)
    else:
        for f0 in range(10):
            objetivo = [FILA_Z_MM[f0] + z for z in zs]
            filas = [min(range(10), key=lambda k: abs(FILA_Z_MM[k] - o)) for o in objetivo]
            if all(abs(FILA_Z_MM[f] - o) <= t for f, o, t in zip(filas, objetivo, tol)): break
        else:
            print("  SIN HUELLA (los pines no caen en filas de protoboard)", nombre); return None
    for paso in (PASO_MM, PASO_MM / 2):
        cols = [round(x / paso) for x in xs]
        if len(set(zip(cols, filas))) == len(pines) and all(abs(x - c * paso) <= t for x, c, t in zip(xs, cols, tol)): break
    else:
        print("  SIN HUELLA (los pines no caen en columnas de protoboard)", nombre); return None
    return {"pitchMeters": 0.00254, "pins": [{"pin": p["name"], "columnOffset": c, "rowOffset": f - filas[0]} for p, c, f in zip(pines, cols, filas)]}


def aligerar_textos(cc):
    """Los rotulos son objetos de texto con curvas a resolucion 12 (cientos de vertices por letra): basta 3."""
    for o in cc.all_objects:
        if o.type == 'FONT': o.data.resolution_u = o.data.render_resolution_u = 3


def usa_texturas(cc):
    return any(n.type == 'TEX_IMAGE' for o in cc.all_objects if o.type == 'MESH' for m in o.data.materials
               if m and m.use_nodes for n in m.node_tree.nodes)


MECANICA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "mecanica-biblioteca.json")


def comercial(tablas, cid):
    """La fila de comerciales.json de un id (rodamiento, articulo o separador): (masa en g, material, nombre, fuente)."""
    for b in tablas["bearings"]:
        if b["designation"] == cid: return b["massGrams"], b.get("materialId", "acero-100cr6"), "Rodamiento rígido de bolas " + cid, b["source"]
    for i in tablas.get("items", []):
        if i["id"] == cid: return i["massGrams"], i["materialId"], i["name"], i["source"]
    so = tablas.get("standoffs") or {"sizes": []}
    for x in so["sizes"]:
        if x["designation"] == cid: return None, so["materialId"], "Separador hexagonal " + cid, so["source"]
    raise KeyError(f"comerciales.json no tiene {cid}")


def mecanica_de(categoria, el, nombre_col, propios, tablas):
    """Bloque mechanical: las piezas de mecanica/<grupo> llevan lo de mecanica-biblioteca.json (Commercial con su fila de comerciales.json,
    Fabricated con material y proceso, Stock); las demas de mecanica son Fabricated de la familia <grupo> (impresas en PLA en las lineas y
    el carro); las piezas electronicas, Body con la masa de electrico.json."""
    if categoria.startswith("mecanica"):
        grupo = categoria.split("/", 1)[1] if "/" in categoria else "mecanica"
        m = {"kind": "Fabricated", "family": grupo}
        if grupo in ("linea_monedas", "linea_vasos", "carro"): m.update(materialId="pla-fdm", process="Fdm")
        p = propios.get(nombre_col)
        if p:
            m = {"kind": p["kind"], "family": p.get("family", grupo)}
            for k in ("standard", "designation", "materialId", "process", "commercialId", "massGrams", "massSource"):
                if k in p: m[k] = p[k]
            if "commercialId" in p:
                masa, mat, nombre, fuente = comercial(tablas, p["commercialId"])
                m.setdefault("designation", nombre)
                m.setdefault("materialId", mat)
                if masa is not None: m.setdefault("massGrams", masa); m.setdefault("massSource", fuente)
        return m
    elif el.get("massGrams") is not None:
        m = {"kind": "Body"}
    else:
        return None
    for campo in ("massGrams", "massSource"):
        if el.get(campo) is not None: m[campo] = el[campo]
    return m


def exportar_coleccion(comp, nombre_col, categoria, ajustes, electrico, propios, tablas):
    cc = bpy.data.collections.get(nombre_col)
    if cc is None: print("  SIN COLECCION", nombre_col); return None
    aligerar_textos(cc)
    carpeta = os.path.join(SALIDA, categoria); os.makedirs(carpeta, exist_ok=True)
    ruta = os.path.join(carpeta, nombre_col + ".glb")
    t = time.time()
    aj = ajustes.get(comp["nombre"], {})
    aj_pines = aj.get("pines", {})
    renombrar = aj.get("renombrar", {})
    pines, anclas, pivotes = [], [], []
    for o in cc.all_objects:
        if o.type != 'EMPTY' or o.name.endswith("_Origen"): continue
        if o.name.startswith(("puerto_", "fijacion_", "zona_")): continue
        if o.get("pin") is not None:
            a = ajuste_pin(aj_pines, o["pin"])
            if o["pin"] in renombrar: a["renombrar"] = renombrar[o["pin"]]
            pines.append(pin_json(o, a))
        elif o.name.startswith("ancla_"):
            anclas.append({"nombre": o.name[6:], "pos": gltf(o.matrix_world.translation)})
        else:
            pivotes.append({"nombre": o.get("nodo") or o.name, "pos": gltf(o.matrix_world.translation)})
    descripcion = str(cc.get("descripcion") or "")
    el = electrico_de(electrico, nombre_col)
    modelo = el.get("model", "None")
    pines.sort(key=lambda p: p["name"])
    for p in pines:
        p.update(rol_pin(el["pins"], p["name"]))
        for k in [k for k, v in p.items() if v is None]: del p[k]
    valor = el.get("value")
    if valor is None and modelo in ("Resistor", "Capacitor", "Inductor"):
        valor = valor_del_id(nombre_col)
        if valor is None: print("  SIN VALOR", nombre_col)
    entrada = {"id": nombre_col, "name": el.get("name", nombre_col.replace("_", " ")), "category": categoria,
               "referencePrefix": el.get("prefix", "P" if categoria.startswith("mecanica") else PREFIJO.get(modelo, "U")), "pins": pines,
               "electrical": {"model": modelo, "value": valor or 0, "maxVoltage": el.get("maxVoltage", 0),
                              "maxCurrent": el.get("maxCurrent", 0), "polarized": el.get("polarized", False),
                              "pnp": el.get("pnp", False), "zener": el.get("zener", False)},
               "symbol": {"kind": el.get("symbol", SIMBOLO.get(modelo, "Ic" if modelo == "None" else "Module"))},
               # footprintSkip: los pines que no entran en la protoboard (la cabecera SWD de la Blue Pill, hacia arriba).
               "footprint": el["footprint"] if "footprint" in el else huella([p for p in pines if p["name"] not in el.get("footprintSkip", [])], nombre_col),
               "file": f"{categoria}/{nombre_col}.glb", "description": con_nota(el.get("description", descripcion), el.get("note")),
               "inferred": bool(re.search(r"\[[^\]]*inferid", descripcion, re.I)),
               "sizeMm": plano(cc.get("medidas_mm")) or [0, 0, 0], "minMm": plano(cc.get("min_mm")) or [0, 0, 0],
               "anchors": [{"name": a["nombre"], "position": vec(a["pos"])} for a in anclas],
               "pivots": [{"name": a["nombre"], "position": vec(a["pos"])} for a in pivotes],
               "properties": {k: plano(v) for k, v in cc.items() if k not in PROPS_ESTANDAR},
               "bonds": el.get("bonds"), "package": el.get("package", "Other"), "bytes": 0,
               "aliases": el.get("aliases")}
    # behavior, params (numeros del modelo de esa pieza), sensor (magnitud que se cambia simulando), mcu (tarjeta de la placa) y camera (lente y sensor de una webcam) solo salen si la pieza los trae.
    for campo in ("behavior", "params", "sensor", "mcu", "camera", "changeover"):
        if el.get(campo) is not None: entrada["electrical"][campo] = el[campo]
    mecanico = mecanica_de(categoria, el, nombre_col, propios, tablas)
    if mecanico: entrada["mechanical"] = mecanico
    for detail in comp.get("detalle", []):
        if detail["coleccion"] == nombre_col:
            for field in ("ports", "mountingHoles", "keepouts"):
                if field in detail: entrada[field] = detail[field]
    INTERFACES["read_blender"](cc, entrada)
    INTERFACES["interfaces"](entrada)
    INTERFACES["blender_empties"](cc, entrada)
    bpy.ops.export_scene.gltf(filepath=ruta, export_format="GLB", collection=nombre_col, export_extras=True,
                              export_cameras=False, export_lights=False, export_apply=False, export_yup=True, export_texcoords=usa_texturas(cc))
    entrada["bytes"] = os.path.getsize(ruta)
    print(f"  {nombre_col}: {len(cc.all_objects)} objetos, {len(pines)} pines, {modelo}, {entrada['bytes'] // 1024} KB, {time.time() - t:.1f} s")
    return entrada


def main():
    t0 = time.time()
    with open(os.path.join(RAIZ_BIB, "INDICE.json"), encoding="utf-8") as f:
        indice = json.load(f)
    with open(ELECTRICO, encoding="utf-8") as f:
        electrico = json.load(f)
    with open(MECANICA, encoding="utf-8") as f:
        propios = json.load(f)
    with open(os.path.join(os.path.dirname(ELECTRICO), "comerciales.json"), encoding="utf-8") as f:
        tablas = json.load(f)
    entradas = []
    for comp in indice["componentes"]:
        categoria = comp["categoria"]
        if categoria.startswith("slider_capacitivo") or (solo and comp["nombre"] not in solo): continue
        print(comp["archivo"])
        bpy.ops.wm.open_mainfile(filepath=os.path.join(RAIZ_BIB, comp["archivo"]))
        ajustes = ajustes_de(categoria)
        for nombre_col in comp["colecciones"]:
            e = exportar_coleccion(comp, nombre_col, categoria, ajustes, electrico, propios, tablas)
            if e: entradas.append(e)
    os.makedirs(SALIDA, exist_ok=True)
    for tabla in TABLAS_MECANICAS:
        shutil.copyfile(os.path.join(os.path.dirname(ELECTRICO), tabla), os.path.join(SALIDA, tabla))
    # La licencia viaja con la biblioteca (legal.md, lista de comprobación).
    shutil.copyfile(os.path.join(os.path.dirname(os.path.abspath(__file__)), "licencias", "LICENCIA-biblioteca.md"), os.path.join(SALIDA, "LICENCIA.md"))
    catalogo = {"version": 3, "generated": time.strftime("%Y-%m-%d %H:%M"), "origin": "Blender " + bpy.app.version_string,
                "components": entradas}
    with open(os.path.join(SALIDA, "catalogo.json"), "w", encoding="utf-8") as f:
        json.dump(catalogo, f, ensure_ascii=False, indent=1)
    total = sum(e["bytes"] for e in entradas)
    sin_modelo = sum(e["electrical"]["model"] == "None" for e in entradas)
    print(f"\n{len(entradas)} componentes ({sin_modelo} sin modelo electrico), {total / 1024 / 1024:.1f} MB en total, {time.time() - t0:.0f} s")
    print("los mas pesados:")
    for e in sorted(entradas, key=lambda e: -e["bytes"])[:10]:
        print(f"  {e['id']}: {e['bytes'] // 1024} KB")
    import runpy
    rev = runpy.run_path(os.path.join(os.path.dirname(os.path.abspath(__file__)), "revisar-biblioteca.py"))
    if rev["main"]([SALIDA]):
        sys.exit("revisar-biblioteca.py encontro rutas, nombres o marcas (la lista esta arriba): corregir antes de publicar")


main()
