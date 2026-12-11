# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Curvas de referencia para el evaluador de F-curves de Unicomp (ronda A0).
# Uso (en segundo plano, sin ventana):
#   blender -b --factory-startup --python build\blender-fcurves.py -- tests\Unicomp.Core.Tests\Datos\blender-fcurves.json
# Cada caso arma una F-curve con fcurve_ensure_for_datablock, deja que Blender recalcule los manejadores (fcurve.update)
# y guarda los manejadores resultantes y fcurve.evaluate en 200 instantes (de -10 a 39,75 cada 0,25: exactos en float).
import json
import sys

import bpy

out = sys.argv[sys.argv.index("--") + 1]

# (cuadro, valor, interpolación, manejador izquierdo, manejador derecho[, (hx, hy) izquierdo, (hx, hy) derecho])
B, L, C = "BEZIER", "LINEAR", "CONSTANT"
AC, A, V, AL, F = "AUTO_CLAMPED", "AUTO", "VECTOR", "ALIGNED", "FREE"

CASES = [
    ("constante", "CONSTANT", False, [(0, 0, C, AC, AC), (5, 2, C, AC, AC), (12, -1.5, C, AC, AC), (20, 1, C, AC, AC)]),
    ("lineal", "CONSTANT", False, [(0, 0, L, AC, AC), (5, 2, L, AC, AC), (12, -1.5, L, AC, AC), (20, 1, L, AC, AC)]),
    ("lineal-extrapola", "LINEAR", False, [(0, 0, L, AC, AC), (5, 2, L, AC, AC), (12, -1.5, L, AC, AC), (20, 1.25, L, AC, AC)]),
    ("auto-limitado", "CONSTANT", False, [(0, 0, B, AC, AC), (4, 2, B, AC, AC), (10, 1.5, B, AC, AC), (13, -1, B, AC, AC), (24, 0.5, B, AC, AC)]),
    ("auto-limitado-extrapola", "LINEAR", False, [(0, 0, B, AC, AC), (4, 2, B, AC, AC), (10, 1.5, B, AC, AC), (13, -1, B, AC, AC), (24, 0.5, B, AC, AC)]),
    ("auto", "CONSTANT", False, [(0, 0, B, A, A), (4, 2, B, A, A), (10, 1.5, B, A, A), (13, -1, B, A, A), (24, 0.5, B, A, A)]),
    ("auto-extrapola", "LINEAR", False, [(0, 0.5, B, A, A), (4, 2, B, A, A), (10, 1.5, B, A, A), (13, -1, B, A, A), (24, 0.5, B, A, A)]),
    ("vector", "LINEAR", False, [(0, 0, B, V, V), (6, 2, B, V, V), (11, -1, B, V, V), (25, 1.5, B, V, V)]),
    ("alineado", "CONSTANT", False, [
        (0, 0, B, AL, AL, (-2, -0.5), (3, 1.25)),
        (8, 2, B, AL, AL, (6, 2.5), (10.5, 1)),
        (16, -1, B, AL, AL, (13, -1.5), (20, 0.25)),
        (24, 1, B, AL, AL, (22, 0.5), (27, 1.5))]),
    ("libre", "LINEAR", False, [
        (0, 0, B, F, F, (-3, 1), (2, 3)),
        (6, 1, B, F, F, (5, -2), (12, 2)),       # manejadores que se cruzan con los del siguiente: correct_bezpart
        (10, -1.5, B, F, F, (4, 0.5), (11, -3)),
        (24, 0.75, B, F, F, (20, 2), (30, 1))]),
    ("mezcla-manejadores", "CONSTANT", False, [
        (0, 0, B, AC, V),
        (5, 2, B, V, A),
        (9, 1, B, AL, A, (7.5, 0.5), (10, 1)),
        (14, -1, B, A, AL, (12, -1.5), (16, 0)),
        (20, 0.5, B, F, AL, (19, 2), (22, -0.5)),
        (28, 1.5, B, AC, AC)]),
    ("mezcla-interpolacion", "LINEAR", False, [(0, 0, C, AC, AC), (4, 1, L, AC, AC), (9, 2.5, B, AC, AC), (15, -0.5, B, V, A), (21, 1, L, AC, AC), (27, 0.25, B, AC, AC)]),
    ("tramos-desiguales", "CONSTANT", False, [(0, 0, B, AC, AC), (1, 1, B, AC, AC), (20, -1, B, A, A), (21, 2, B, AC, AC), (30, 0, B, A, A)]),
    ("limitado-viola", "CONSTANT", False, [(0, 0, B, AC, AC), (2, 1, B, AC, AC), (12, 1.25, B, AC, AC), (13, 3, B, AC, AC), (25, 2.5, B, AC, AC)]),
    ("ciclo", "CONSTANT", True, [(0, 0, B, AC, AC), (5, 2, B, AC, AC), (12, -1, B, AC, AC), (16, 0, B, AC, AC)]),
    ("ciclo-auto-desnivel", "CONSTANT", True, [(2, 0, B, A, A), (6, 1.5, B, A, A), (11, -0.5, B, A, A), (14, 1, B, A, A)]),
    ("ciclo-lineal", "CONSTANT", True, [(1, 0, L, AC, AC), (4, 2, L, AC, AC), (9, -1, B, AC, AC), (13, 0.5, L, AC, AC)]),
    ("una-clave", "LINEAR", False, [(3, 1.5, L, AC, AC)]),
]

FRAMES = [-10 + 0.25 * i for i in range(200)]
cases = []
for name, extend, cycle, keys in CASES:
    ob = bpy.data.objects.new(name, None)
    bpy.context.scene.collection.objects.link(ob)
    ob.animation_data_create()
    action = bpy.data.actions.new(name)
    ob.animation_data.action = action
    fc = action.fcurve_ensure_for_datablock(ob, "location", index=0)
    fc.auto_smoothing = "NONE"
    fc.extrapolation = extend
    fc.keyframe_points.add(len(keys))
    for kp, k in zip(fc.keyframe_points, keys):
        kp.co = (k[0], k[1])
        kp.interpolation = k[2]
        kp.handle_left_type = k[3]
        kp.handle_right_type = k[4]
    for kp, k in zip(fc.keyframe_points, keys):
        if len(k) > 5:
            kp.handle_left = k[5]
            kp.handle_right = k[6]
        # Con los dos alineados manda el izquierdo (como en Unicomp).
        kp.select_control_point = True
        kp.select_left_handle = True
        kp.select_right_handle = False
    if cycle:
        fc.modifiers.new("CYCLES")
    fc.update()
    cases.append({
        "name": name,
        "extrapolation": "Cycle" if cycle else ("Linear" if extend == "LINEAR" else "Constant"),
        "keys": [{
            "frame": k[0], "value": k[1], "interp": k[2], "left": k[3], "right": k[4],
            "handleLeft": list(k[5]) if len(k) > 5 else None, "handleRight": list(k[6]) if len(k) > 5 else None,
            "blenderLeft": list(kp.handle_left), "blenderRight": list(kp.handle_right),
        } for kp, k in zip(fc.keyframe_points, keys)],
        "frames": FRAMES,
        "values": [fc.evaluate(f) for f in FRAMES],
    })

with open(out, "w", encoding="utf-8", newline="\n") as f:
    json.dump({"blender": bpy.app.version_string, "cases": cases}, f, indent=1)
print("escritos", len(cases), "casos en", out)
