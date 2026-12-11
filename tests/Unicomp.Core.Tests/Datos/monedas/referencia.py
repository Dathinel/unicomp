# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Referencia del montaje de ejemplo de las monedas (ronda M2.7 de Unicomp): lo que dicen los scripts del proyecto, para que la prueba
de Unicomp lo compare sin depender de esa carpeta. Sale referencia.json junto a este archivo.

  - carro: las piezas impresas de chasis_impreso/salida/piezas.json (las de materiales.py: sin la tanda 0) con cantidad, tanda,
    capa, paredes, relleno, gramos y minutos, y la ferretería de materiales.ferreteria() (la tabla del README);
  - maqueta: las piezas de maqueta_impresa/salida/piezas.json (exportar.py) con su grupo, cantidad, parámetros, gramos y minutos,
    el brim y la separación con que exportar.py las acomoda (primera_capa.BRIM_DEF y BRIM_OBJETO; los remaches, sin brim y a 3 mm),
    el total de gramos y cuántas piezas lleva cada cama.

Uso: python -I referencia.py [carpeta del proyecto final]
"""
import ast
import json
import sys
from pathlib import Path

RAIZ = Path(sys.argv[1] if len(sys.argv) > 1 else r"D:\cosas uni\Micros\Micros teoria\github\Sensores-Teoria\proyecto-final")
sys.path.insert(0, str(RAIZ / "chasis_impreso"))
import materiales  # noqa: E402  (lee el README del chasis)

carro = json.loads((RAIZ / "chasis_impreso" / "salida" / "piezas.json").read_text(encoding="utf-8"))["piezas"]
maqueta = json.loads((RAIZ / "maqueta_impresa" / "salida" / "piezas.json").read_text(encoding="utf-8"))
grupos = {t["tanda"].rsplit("_", 1)[0]: t["grupo"] for t in maqueta["tandas"]}
# Solo las constantes de brim de primera_capa.py (importarlo trae revisar.py y OpenSCAD).
pc = {}
for nodo in ast.parse((RAIZ / "maqueta_impresa" / "primera_capa.py").read_text(encoding="utf-8")).body:
    if isinstance(nodo, ast.Assign) and any(isinstance(t, (ast.Name, ast.Subscript)) and "BRIM" in ast.unparse(t) for t in nodo.targets):
        exec(compile(ast.Module([nodo], []), "primera_capa", "exec"), {}, pc)


def brim(p):
    return 0.0 if p["grupo"] == "rem" else pc["BRIM_OBJETO"].get(p["pieza"], pc["BRIM_DEF"])


def separacion(p):
    return 3.0 if p["grupo"] == "rem" else 2 * pc["BRIM_DEF"] - 1
salida = {
    "carro": [dict(pieza=p["pieza"], cantidad=p["cantidad"], tanda=p["tanda"], capa=p["capa"], paredes=p["paredes"], relleno=p["relleno"],
                   gramos=p["gramos"], minutos=p["minutos"]) for p in carro if p["tanda"] != 0],
    "ferreteria": [dict(item=i, cantidad=c, donde=d) for i, c, d in materiales.ferreteria()],
    "maqueta": [dict(pieza=p["pieza"], grupo=p["grupo"], nombre_grupo=grupos.get(p["grupo"], p["grupo"]), cantidad=p["cantidad"],
                     capa=p["parametros"][0], paredes=p["parametros"][1], relleno=p["parametros"][2], gramos=p["gramos"], minutos=p["minutos"],
                     brim=brim(p), separacion=separacion(p))
                for p in maqueta["piezas"]],
    "maqueta_total_gramos": maqueta["total_gramos"],
    "maqueta_tandas": len(maqueta["tandas"]),
    "maqueta_camas": [dict(grupo=t["grupo"], piezas=t["piezas"]) for t in maqueta["tandas"]],
}
(Path(__file__).resolve().parent / "referencia.json").write_text(json.dumps(salida, ensure_ascii=False, indent=1), encoding="utf-8")
print(len(salida["carro"]), "piezas del carro,", len(salida["ferreteria"]), "de ferretería,", len(salida["maqueta"]), "de la maqueta")
