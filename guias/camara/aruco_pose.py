# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Posición de un marcador ArUco visto por una cámara virtual de Unicomp (guía docs/guia/camara-audio.md).

Abre el flujo MJPEG con cv2.VideoCapture, detecta marcadores del diccionario DICT_4X4_50 con el refinado de esquinas a subpíxel y saca
la pose de cada uno con cv2.solvePnP, con la matriz de la cámara y la distorsión que da la propia cámara en <ref>.json (como las daría
una calibración con tablero de ajedrez). Imprime una línea de JSON por marcador, con tvec en milímetros en el marco de OpenCV
(x a la derecha, y hacia abajo, z hacia delante, desde el centro óptico).

Uso:
    python aruco_pose.py http://127.0.0.1:8090/U7.mjpg --lado-mm 40
"""
import argparse
import json
import os
import sys
import urllib.request

# En el equipo de desarrollo OpenCV vive en <entorno>/python-opencv (pip install --target ...); si ya está instalado, no hace falta nada.
_ruta = os.environ.get("UNICOMP_OPENCV")
if _ruta and os.path.isdir(_ruta):
    sys.path.insert(0, _ruta)

import cv2  # noqa: E402
import numpy as np  # noqa: E402


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("url", help="flujo de la cámara, p. ej. http://127.0.0.1:8090/U7.mjpg")
    ap.add_argument("--lado-mm", type=float, default=40.0, help="lado del marcador, sin el margen blanco (mm)")
    ap.add_argument("--id", type=int, default=None, help="solo este marcador")
    ap.add_argument("--cuadros", type=int, default=5, help="cuadros que se leen; se usa el último")
    args = ap.parse_args()

    info = json.load(urllib.request.urlopen(args.url.rsplit(".", 1)[0] + ".json", timeout=60))
    matriz = np.array([[info["fx"], 0, info["cx"]], [0, info["fy"], info["cy"]], [0, 0, 1]], dtype=np.float64)
    dist = np.array(info["distCoeffs"], dtype=np.float64)

    captura = cv2.VideoCapture(args.url)
    imagen = None
    for _ in range(args.cuadros):
        ok, cuadro = captura.read()
        if ok:
            imagen = cuadro
    captura.release()
    if imagen is None:
        print(json.dumps({"error": "no llegó ningún cuadro"}))
        return 2

    parametros = cv2.aruco.DetectorParameters()
    parametros.cornerRefinementMethod = cv2.aruco.CORNER_REFINE_SUBPIX
    detector = cv2.aruco.ArucoDetector(cv2.aruco.getPredefinedDictionary(cv2.aruco.DICT_4X4_50), parametros)
    esquinas, ids, _ = detector.detectMarkers(cv2.cvtColor(imagen, cv2.COLOR_BGR2GRAY))
    if ids is None:
        print(json.dumps({"error": "no se detectó ningún marcador", "ancho": int(imagen.shape[1]), "alto": int(imagen.shape[0])}))
        return 3

    h = args.lado_mm / 2
    objeto = np.array([[-h, h, 0], [h, h, 0], [h, -h, 0], [-h, -h, 0]], dtype=np.float64)
    for identificador, puntos in zip(ids.flatten(), esquinas):
        if args.id is not None and int(identificador) != args.id:
            continue
        ok, rvec, tvec = cv2.solvePnP(objeto, puntos.reshape(4, 2), matriz, dist, flags=cv2.SOLVEPNP_IPPE_SQUARE)
        if not ok:
            continue
        print(json.dumps({"id": int(identificador), "tvec_mm": [float(v) for v in tvec.flatten()], "rvec": [float(v) for v in rvec.flatten()],
                          "esquinas_px": [[float(x), float(y)] for x, y in puntos.reshape(4, 2)]}))
    return 0


if __name__ == "__main__":
    sys.exit(main())
