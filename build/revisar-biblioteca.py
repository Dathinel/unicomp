# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Revisa la biblioteca exportada antes de publicarla (diseno-cad.md §7.6): falla si catalogo.json o
los GLB (extras, nombres de nodo y de malla) traen una ruta absoluta, un nombre propio de
build\\privado.txt (no se versiona) o una marca de build\\marcas.txt (palabra entera, sin distinguir
mayusculas; el _ no cuenta como letra, asi que TUF casa en Equipo_TUF_1). catalogo.anterior.json
no se mira. Lo corre exportar-biblioteca.py al final y tambien solo:
  python build\\revisar-biblioteca.py [carpeta]     (por defecto dist\\biblioteca)
Codigo de salida 1 = hay cosas que corregir (la lista sale por pantalla: pieza -> campo -> hallazgo)."""
import json, os, re, struct, sys

BUILD = os.path.dirname(os.path.abspath(__file__))
RAIZ = os.path.dirname(BUILD)
RUTA = re.compile(r"(?<![0-9A-Za-z])[A-Za-z]:[\\/]|[\\/]Users[\\/]|[\\/]home[\\/]")


def nombres(ruta):
    """Un nombre por linea; fuera las vacias y los comentarios (#). Lista vacia si el archivo no esta."""
    if not os.path.exists(ruta): return []
    with open(ruta, encoding="utf-8") as f:
        return [l.strip() for l in f if l.strip() and not l.startswith("#")]


def palabra(n):
    """Palabra entera sin distinguir mayusculas, donde palabra = letras y cifras (el _ separa)."""
    return re.compile(r"(?<![0-9A-Za-z])" + re.escape(n) + r"(?![0-9A-Za-z])", re.I)


def ventana(texto, m, ancho=110):
    """El trozo del valor alrededor del hallazgo, recortado con puntos suspensivos."""
    a, b = max(0, m.start() - 45), m.end() + ancho - 45
    return ("..." if a else "") + texto[a:b] + ("..." if b < len(texto) else "")


def revisar_texto(pieza, campo, texto, patrones, hallazgos):
    """Un hallazgo por patron y campo (el primero basta para senalarlo)."""
    # Las citas de fuente (massSource, source…) nombran al fabricante como bibliografía: ahí solo cuentan rutas y nombres privados.
    es_fuente = campo.rsplit(".", 1)[-1].lower().endswith("source")
    for etiqueta, p in patrones:
        if es_fuente and etiqueta.startswith("marca"): continue
        m = p.search(texto)
        if m: hallazgos.append((pieza, campo, etiqueta, ventana(texto, m)))


def pasear(nodo, pieza, camino, patrones, hallazgos):
    """Cada cadena del JSON con su pieza (el id de la entrada del catalogo) y su camino de claves."""
    if isinstance(nodo, str):
        revisar_texto(pieza, camino, nodo, patrones, hallazgos)
    elif isinstance(nodo, list):
        for i, v in enumerate(nodo): pasear(v, pieza, f"{camino}[{i}]", patrones, hallazgos)
    elif isinstance(nodo, dict):
        if isinstance(nodo.get("id"), str) and "category" in nodo: pieza = nodo["id"]
        for k, v in nodo.items(): pasear(v, pieza, f"{camino}.{k}" if camino else k, patrones, hallazgos)


def json_glb(ruta):
    """El primer chunk (JSON) de un GLB: cabecera de 12 bytes y luego trozos de largo+tipo."""
    with open(ruta, "rb") as f:
        if f.read(4) != b"glTF" or len(f.read(8)) < 8: return None
        largo, tipo = struct.unpack("<II", f.read(8))
        if tipo != 0x4E4F534A: return None   # "JSON"
        return json.loads(f.read(largo))


def revisar_glb(ruta, pieza, patrones, hallazgos):
    """Los extras de todo el JSON del GLB (la descripcion viaja en scenes[0].extras) y los nombres."""
    try: j = json_glb(ruta)
    except Exception: j = None
    if not isinstance(j, dict):
        hallazgos.append((pieza, "GLB", "archivo ilegible", "No se pudo leer el JSON del modelo")); return
    def extras(n, camino):
        if isinstance(n, dict):
            for k, v in n.items():
                if k == "extras": pasear(v, pieza, camino + ".extras", patrones, hallazgos)
                else: extras(v, f"{camino}.{k}" if camino else k)
        elif isinstance(n, list):
            for i, v in enumerate(n): extras(v, f"{camino}[{i}]")
    extras(j, "")
    for seccion in ("nodes", "meshes"):
        for i, e in enumerate(j.get(seccion) or []):
            if isinstance(e, dict) and isinstance(e.get("name"), str):
                revisar_texto(pieza, f"{seccion}[{i}].name", e["name"], patrones, hallazgos)


def revisar(carpeta, marcas, privados):
    """Hallazgos (pieza, campo, etiqueta, trozo) del catalogo.json y de todos los GLB de la carpeta."""
    patrones = [("ruta absoluta", RUTA)]
    patrones += [(f"nombre privado «{n}»", palabra(n)) for n in privados]
    patrones += [(f"marca «{n}»", palabra(n)) for n in marcas]
    hallazgos = []
    cat = os.path.join(carpeta, "catalogo.json")
    if os.path.exists(cat):
        with open(cat, encoding="utf-8") as f: c = json.load(f)
        for e in c.get("components", []): pasear(e, e.get("id", "?"), "", patrones, hallazgos)
        for k, v in c.items():
            if k != "components": pasear(v, "catalogo", k, patrones, hallazgos)
    for base, _, archivos in os.walk(carpeta):
        for a in sorted(archivos):
            if a.lower().endswith(".glb"):
                ruta = os.path.join(base, a)
                revisar_glb(ruta, os.path.relpath(ruta, carpeta).replace(os.sep, "/"), patrones, hallazgos)
    return hallazgos


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if argv and argv[0] in ("-h", "--help"):
        print(__doc__.strip()); return 0
    carpeta = os.path.abspath(argv[0]) if argv else os.path.join(RAIZ, "dist", "biblioteca")
    if not os.path.isdir(carpeta):
        print("No esta la biblioteca:", carpeta); return 2
    try: sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    except Exception: pass
    hallazgos = revisar(carpeta, nombres(os.path.join(BUILD, "marcas.txt")),
                        nombres(os.path.join(BUILD, "privado.txt")))
    if not hallazgos:
        print("revisar-biblioteca:", carpeta, "limpio (sin rutas, nombres ni marcas)"); return 0
    print(f"revisar-biblioteca: {len(hallazgos)} cosas que corregir antes de publicar ({carpeta}):")
    vistos, orden = {}, []
    for pieza, campo, etiqueta, trozo in hallazgos:
        clave = (pieza, re.sub(r"\[\d+\]", "[*]", campo), etiqueta)
        if clave not in vistos:
            vistos[clave] = [trozo, 0]; orden.append(clave)
        vistos[clave][1] += 1
    for pieza, campo, etiqueta in orden:
        trozo, n = vistos[(pieza, campo, etiqueta)]
        print(f"  {pieza} -> {campo}{f' (x{n})' if n > 1 else ''} -> {etiqueta}: «{trozo}»")
    return 1


if __name__ == "__main__": sys.exit(main())
