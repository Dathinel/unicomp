# Exporta la biblioteca de Blender (D:\cosas uni\Modelado 3D\componentes) a GLB, una coleccion por archivo,
# y genera dist\biblioteca\catalogo.json (formato en docs\biblioteca.md). Se corre con Blender en lote:
#   "C:\Program Files\Blender Foundation\Blender 5.1\blender.exe" -b --python build\exportar-biblioteca.py
#       [-- --solo FC-51 Resistencia_axial] [--salida D:\otra\carpeta]
# Excluye la categoria mecanica (no entra en v1). Al final imprime cifras (componentes, peso, los mas pesados, tiempo).
import bpy, json, os, re, sys, time

RAIZ_BIB = r"D:\cosas uni\Modelado 3D\componentes"
SALIDA = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "dist", "biblioteca"))
PROPS_ESTANDAR = {"descripcion", "medidas_mm", "min_mm", "fuente", "pines", "plantilla", "id_defecto", "opciones"}

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
solo = set()
if "--salida" in args:
    i = args.index("--salida"); SALIDA = args[i + 1]; del args[i:i + 2]
if "--solo" in args:
    solo = set(args[args.index("--solo") + 1:])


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


def pin_json(o, aj):
    d = o.get("dir") or [0, 0, 1]
    p = {"nombre": aj.get("renombrar", o["pin"]), "tipo": aj.get("tipo", o["tipo"]),
         "pos": gltf(o.matrix_world.translation), "dir": gltf(aj.get("dir", plano(d)))}
    for k in ("alias", "interno"):
        if aj.get(k, o.get(k)) is not None: p[k] = plano(aj.get(k, o.get(k)))
    if "dir" not in aj and o.get("dir_inferido"): p["inferido"] = True
    return p


def aligerar_textos(cc):
    """Los rotulos son objetos de texto con curvas a resolucion 12 (cientos de vertices por letra): basta 3."""
    for o in cc.all_objects:
        if o.type == 'FONT': o.data.resolution_u = o.data.render_resolution_u = 3


def usa_texturas(cc):
    return any(n.type == 'TEX_IMAGE' for o in cc.all_objects if o.type == 'MESH' for m in o.data.materials
               if m and m.use_nodes for n in m.node_tree.nodes)


def exportar_coleccion(comp, nombre_col, categoria, ajustes):
    cc = bpy.data.collections.get(nombre_col)
    if cc is None: print("  SIN COLECCION", nombre_col); return None
    aligerar_textos(cc)
    carpeta = os.path.join(SALIDA, categoria); os.makedirs(carpeta, exist_ok=True)
    ruta = os.path.join(carpeta, nombre_col + ".glb")
    t = time.time()
    bpy.ops.export_scene.gltf(filepath=ruta, export_format='GLB', collection=nombre_col, export_extras=True,
                              export_cameras=False, export_lights=False, export_apply=False, export_yup=True, export_texcoords=usa_texturas(cc))
    aj = ajustes.get(comp["nombre"], {})
    aj_pines = aj.get("pines", {})
    renombrar = aj.get("renombrar", {})
    pines, anclas, pivotes = [], [], []
    for o in cc.all_objects:
        if o.type != 'EMPTY' or o.name.endswith("_Origen"): continue
        if o.get("pin") is not None:
            a = ajuste_pin(aj_pines, o["pin"])
            if o["pin"] in renombrar: a["renombrar"] = renombrar[o["pin"]]
            pines.append(pin_json(o, a))
        elif o.name.startswith("ancla_"):
            anclas.append({"nombre": o.name[6:], "pos": gltf(o.matrix_world.translation)})
        else:
            pivotes.append({"nombre": o.get("nodo") or o.name, "pos": gltf(o.matrix_world.translation)})
    descripcion = str(cc.get("descripcion") or "")
    entrada = {"id": nombre_col, "nombre": nombre_col.replace("_", " "), "categoria": categoria,
               "archivo": f"{categoria}/{nombre_col}.glb", "descripcion": descripcion,
               "inferido": bool(re.search(r"\[[^\]]*inferid", descripcion, re.I)),
               "medidas_mm": plano(cc.get("medidas_mm")) or [0, 0, 0], "min_mm": plano(cc.get("min_mm")) or [0, 0, 0],
               "pines": sorted(pines, key=lambda p: p["nombre"]), "anclas": anclas, "pivotes": pivotes,
               "propiedades": {k: plano(v) for k, v in cc.items() if k not in PROPS_ESTANDAR},
               "objetos": len(cc.all_objects), "bytes": os.path.getsize(ruta)}
    print(f"  {nombre_col}: {len(cc.all_objects)} objetos, {len(pines)} pines, {entrada['bytes'] // 1024} KB, {time.time() - t:.1f} s")
    return entrada


def main():
    t0 = time.time()
    with open(os.path.join(RAIZ_BIB, "INDICE.json"), encoding="utf-8") as f:
        indice = json.load(f)
    entradas = []
    for comp in indice["componentes"]:
        categoria = comp["categoria"]
        if categoria.startswith("mecanica") or (solo and comp["nombre"] not in solo): continue
        print(comp["archivo"])
        bpy.ops.wm.open_mainfile(filepath=os.path.join(RAIZ_BIB, comp["archivo"]))
        ajustes = ajustes_de(categoria)
        for nombre_col in comp["colecciones"]:
            e = exportar_coleccion(comp, nombre_col, categoria, ajustes)
            if e: entradas.append(e)
    os.makedirs(SALIDA, exist_ok=True)
    catalogo = {"version": 1, "generado": time.strftime("%Y-%m-%d %H:%M"), "origen": "Blender " + bpy.app.version_string,
                "ejes": "glTF y-arriba (pos y dir ya convertidos de Blender con (x,y,z)->(x,z,-y)); pos en metros",
                "componentes": entradas}
    with open(os.path.join(SALIDA, "catalogo.json"), "w", encoding="utf-8") as f:
        json.dump(catalogo, f, ensure_ascii=False, indent=1)
    total = sum(e["bytes"] for e in entradas)
    print(f"\n{len(entradas)} componentes, {total / 1024 / 1024:.1f} MB en total, {time.time() - t0:.0f} s")
    print("los mas pesados:")
    for e in sorted(entradas, key=lambda e: -e["bytes"])[:10]:
        print(f"  {e['id']}: {e['bytes'] // 1024} KB ({e['objetos']} objetos)")


main()
