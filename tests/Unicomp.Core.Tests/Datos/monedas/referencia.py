"""Referencia del montaje de ejemplo de las monedas (ronda M2.7 de Unicomp): lo que dicen los scripts del proyecto, para que la prueba
de Unicomp lo compare sin depender de esa carpeta. Sale referencia.json junto a este archivo.

  - carro: las piezas impresas de chasis_impreso/salida/piezas.json (las de materiales.py: sin la tanda 0) con cantidad, tanda,
    capa, paredes, relleno, gramos y minutos, y la ferretería de materiales.ferreteria() (la tabla del README);
  - maqueta: las piezas de maqueta_impresa/salida/piezas.json (exportar.py) con su grupo, cantidad, parámetros, gramos y minutos,
    y el total de gramos.

Uso: python -I referencia.py [carpeta del proyecto final]
"""
import json
import sys
from pathlib import Path

RAIZ = Path(sys.argv[1] if len(sys.argv) > 1 else r"D:\cosas uni\Micros\Micros teoria\github\Sensores-Teoria\proyecto-final")
sys.path.insert(0, str(RAIZ / "chasis_impreso"))
import materiales  # noqa: E402  (lee el README del chasis)

carro = json.loads((RAIZ / "chasis_impreso" / "salida" / "piezas.json").read_text(encoding="utf-8"))["piezas"]
maqueta = json.loads((RAIZ / "maqueta_impresa" / "salida" / "piezas.json").read_text(encoding="utf-8"))
grupos = {t["tanda"].rsplit("_", 1)[0]: t["grupo"] for t in maqueta["tandas"]}
salida = {
    "carro": [dict(pieza=p["pieza"], cantidad=p["cantidad"], tanda=p["tanda"], capa=p["capa"], paredes=p["paredes"], relleno=p["relleno"],
                   gramos=p["gramos"], minutos=p["minutos"]) for p in carro if p["tanda"] != 0],
    "ferreteria": [dict(item=i, cantidad=c, donde=d) for i, c, d in materiales.ferreteria()],
    "maqueta": [dict(pieza=p["pieza"], grupo=p["grupo"], nombre_grupo=grupos.get(p["grupo"], p["grupo"]), cantidad=p["cantidad"],
                     capa=p["parametros"][0], paredes=p["parametros"][1], relleno=p["parametros"][2], gramos=p["gramos"], minutos=p["minutos"])
                for p in maqueta["piezas"]],
    "maqueta_total_gramos": maqueta["total_gramos"],
    "maqueta_tandas": len(maqueta["tandas"]),
}
(Path(__file__).resolve().parent / "referencia.json").write_text(json.dumps(salida, ensure_ascii=False, indent=1), encoding="utf-8")
print(len(salida["carro"]), "piezas del carro,", len(salida["ferreteria"]), "de ferretería,", len(salida["maqueta"]), "de la maqueta")
