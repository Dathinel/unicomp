# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Curvas de referencia para la edición de claves de Unicomp (ronda A1): insertar, reemplazar, borrar, mover y escalar claves
# con la API de Blender y guardar la curva resultante en 200 instantes (como build\blender-fcurves.py).
# Uso (en segundo plano, sin ventana):
#   blender -b --factory-startup --python build\blender-edicion.py -- tests\Unicomp.Core.Tests\Datos\blender-edicion.json
import json
import sys

import bpy

out = sys.argv[sys.argv.index("--") + 1]
FRAMES = [-10 + 0.25 * i for i in range(200)]


def curve(name, extend="CONSTANT"):
    ob = bpy.data.objects.new(name, None)
    bpy.context.scene.collection.objects.link(ob)
    ob.animation_data_create()
    action = bpy.data.actions.new(name)
    ob.animation_data.action = action
    fc = action.fcurve_ensure_for_datablock(ob, "location", index=0)
    fc.auto_smoothing = "NONE"
    fc.extrapolation = extend
    return fc


def insert(fc, frame, value):
    fc.keyframe_points.insert(frame, value)
    fc.update()


def nearest(fc, frame):
    return min(fc.keyframe_points, key=lambda k: abs(k.co.x - frame))


def delete(fc, frame):
    fc.keyframe_points.remove(nearest(fc, frame))
    fc.update()


def move(fc, frame, to):
    k = nearest(fc, frame)
    dx = to - k.co.x
    k.co.x += dx
    k.handle_left.x += dx
    k.handle_right.x += dx
    fc.keyframe_points.sort()
    fc.update()


def scale(fc, pivot, factor):
    for k in fc.keyframe_points:
        for p in (k.co, k.handle_left, k.handle_right):
            p.x = pivot + (p.x - pivot) * factor
    fc.keyframe_points.sort()
    fc.update()


def settype(fc, frame, interp=None):
    k = nearest(fc, frame)
    if interp:
        k.interpolation = interp
    fc.update()


CASES = []


def case(name, build):
    fc = curve(name)
    build(fc)
    CASES.append((name, fc))


case("insertar-en-orden", lambda fc: [insert(fc, f, v) for f, v in [(0, 0), (10, 2), (20, -1), (30, 1.5)]])
case("insertar-desordenado", lambda fc: [insert(fc, f, v) for f, v in [(20, -1), (0, 0), (30, 1.5), (10, 2)]])


def insertar_medio(fc):
    for f, v in [(0, 0), (10, 2), (20, -1)]:
        insert(fc, f, v)
    insert(fc, 15, 3)


case("insertar-en-medio", insertar_medio)


def insertar_tras_lineal(fc):
    for f, v in [(0, 0), (10, 2), (20, -1)]:
        insert(fc, f, v)
    for k in fc.keyframe_points:
        k.interpolation = "LINEAR"
    fc.update()
    insert(fc, 5, 1)
    insert(fc, 30, 0.5)


case("insertar-tras-lineal", insertar_tras_lineal)


def insertar_tras_constante(fc):
    for f, v in [(0, 0), (10, 2), (20, -1)]:
        insert(fc, f, v)
    for k in fc.keyframe_points:
        k.interpolation = "CONSTANT"
    fc.update()
    insert(fc, 14, 1)


case("insertar-tras-constante", insertar_tras_constante)


def segunda_tras_lineal(fc):
    insert(fc, 0, 0)
    fc.keyframe_points[0].interpolation = "LINEAR"
    fc.update()
    insert(fc, 10, 2)
    insert(fc, 20, -1)


case("insertar-segunda-tras-lineal", segunda_tras_lineal)


def antes_de_lineal(fc):
    for f, v in [(10, 0), (20, 2), (30, -1)]:
        insert(fc, f, v)
    for k in fc.keyframe_points:
        k.interpolation = "LINEAR"
    fc.update()
    insert(fc, 0, 3)


case("insertar-antes-de-lineal", antes_de_lineal)


def reemplazar(fc):
    for f, v in [(0, 0), (10, 2), (20, -1), (30, 1)]:
        insert(fc, f, v)
    insert(fc, 10, -2)


case("reemplazar", reemplazar)


def borrar(fc):
    for f, v in [(0, 0), (5, 2), (10, -1), (15, 1.5), (20, 0)]:
        insert(fc, f, v)
    delete(fc, 10)


case("borrar-medio", borrar)


def borrar_primera(fc):
    for f, v in [(0, 0), (5, 2), (10, -1), (15, 1.5)]:
        insert(fc, f, v)
    delete(fc, 0)


case("borrar-primera", borrar_primera)


def mover(fc):
    for f, v in [(0, 0), (6, 2), (12, -1), (18, 1.5), (24, 0)]:
        insert(fc, f, v)
    move(fc, 12, 15)


case("mover", mover)


def mover_cruza(fc):
    for f, v in [(0, 0), (6, 2), (12, -1), (18, 1.5), (24, 0)]:
        insert(fc, f, v)
    move(fc, 6, 14)


case("mover-cruzando-otra", mover_cruza)


def escalar(fc):
    for f, v in [(0, 0), (6, 2), (12, -1), (18, 1.5)]:
        insert(fc, f, v)
    scale(fc, 0, 2)


case("escalar-tiempo", escalar)


def escalar_pivote(fc):
    for f, v in [(4, 0), (8, 2), (14, -1), (18, 1.5)]:
        insert(fc, f, v)
    scale(fc, 8, 0.5)


case("escalar-tiempo-pivote", escalar_pivote)


def cambiar_interp(fc):
    for f, v in [(0, 0), (10, 2), (20, -1), (30, 1)]:
        insert(fc, f, v)
    settype(fc, 10, "LINEAR")
    settype(fc, 20, "CONSTANT")


case("cambiar-interpolacion", cambiar_interp)

result = []
for name, fc in CASES:
    result.append({
        "name": name,
        "keys": [
            {
                "frame": k.co.x, "value": k.co.y, "interp": k.interpolation,
                "left": k.handle_left_type, "right": k.handle_right_type,
                "handleLeft": [k.handle_left.x, k.handle_left.y], "handleRight": [k.handle_right.x, k.handle_right.y],
            }
            for k in fc.keyframe_points
        ],
        "frames": FRAMES,
        "values": [fc.evaluate(f) for f in FRAMES],
    })
with open(out, "w", encoding="utf-8") as f:
    json.dump({"blender": bpy.app.version_string, "cases": result}, f, indent=1)
