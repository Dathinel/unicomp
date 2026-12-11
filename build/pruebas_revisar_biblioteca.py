# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Pruebas de revisar-biblioteca.py: un catalogo y un GLB minimos en una carpeta temporal.
#   python -m unittest build\pruebas_revisar_biblioteca.py
import importlib.util, json, os, struct, tempfile, unittest

spec = importlib.util.spec_from_file_location(
    "revisar_biblioteca", os.path.join(os.path.dirname(os.path.abspath(__file__)), "revisar-biblioteca.py"))
rev = importlib.util.module_from_spec(spec); spec.loader.exec_module(rev)

MARCAS, PRIVADOS = ["Adafruit", "TUF"], ["Fulano Detal"]


def glb(payload):
    """GLB minimo: cabecera de 12 bytes y un solo chunk JSON alineado a 4."""
    j = json.dumps(payload, ensure_ascii=False).encode("utf-8")
    j += b" " * (-len(j) % 4)
    return b"glTF" + struct.pack("<II", 2, 12 + 8 + len(j)) + struct.pack("<II", len(j), 0x4E4F534A) + j


def biblioteca(carpeta, descripcion="Sensor Hall 49E", extras=None, nodo="Placa", malla="Placa_malla"):
    with open(os.path.join(carpeta, "catalogo.json"), "w", encoding="utf-8") as f:
        json.dump({"version": 3, "components": [{"id": "Pieza_prueba", "file": "prueba/Pieza_prueba.glb",
                                                 "description": descripcion}]}, f, ensure_ascii=False)
    os.makedirs(os.path.join(carpeta, "prueba"), exist_ok=True)
    j = {"scenes": [{"extras": extras or {}}], "nodes": [{"name": nodo}], "meshes": [{"name": malla}]}
    with open(os.path.join(carpeta, "prueba", "Pieza_prueba.glb"), "wb") as f:
        f.write(glb(j))


class RevisarBiblioteca(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.addCleanup(self.tmp.cleanup)
        self.dir = self.tmp.name

    def hallazgos(self):
        return rev.revisar(self.dir, MARCAS, PRIVADOS)

    def test_limpio(self):
        biblioteca(self.dir, extras={"descripcion": "PCB 36x15 con serigrafia"})
        self.assertEqual(self.hallazgos(), [])
        self.assertEqual(rev.main([self.dir]), 0)

    def test_lcd_con_ruta_en_extras_falla_y_limpia_pasa(self):
        biblioteca(self.dir, extras={"descripcion": r"LCD_1602: D:\cosas uni\Modelado 3D"})
        self.assertEqual(rev.main([self.dir]), 1)
        biblioteca(self.dir, extras={"descripcion": "Pantalla LCD 1602"})
        self.assertEqual(rev.main([self.dir]), 0)

    def test_glb_roto_impide_publicar(self):
        biblioteca(self.dir)
        with open(os.path.join(self.dir, "prueba", "Pieza_prueba.glb"), "wb") as f:
            f.write(b"incompleto")
        self.assertEqual(rev.main([self.dir]), 1)

    def test_ruta(self):
        biblioteca(self.dir, descripcion=r"Generada desde D:\cosas uni\Modelado 3D")
        h = self.hallazgos()
        self.assertTrue(any("ruta" in x[2] for x in h), h)
        self.assertEqual(rev.main([self.dir]), 1)

    def test_nombre_privado(self):
        biblioteca(self.dir, extras={"descripcion": "Montaje de Fulano Detal para el lab"})
        h = self.hallazgos()
        self.assertTrue(any("Fulano Detal" in x[2] and "extras" in x[1] for x in h), h)

    def test_marca(self):
        biblioteca(self.dir, nodo="PCB_Adafruit_v2")
        h = self.hallazgos()
        self.assertTrue(any("Adafruit" in x[2] and "nodes" in x[1] for x in h), h)

    def test_palabra_entera(self):
        # TUF casa en Equipo_TUF_1 (el _ separa) pero no dentro de otra palabra.
        biblioteca(self.dir, nodo="Equipo_TUF_1")
        self.assertTrue(any("TUF" in x[2] for x in self.hallazgos()))
        biblioteca(self.dir, descripcion="Carcasa STUFA de prueba", nodo="Placa")
        self.assertFalse(any("TUF" in x[2] for x in self.hallazgos()))

    def test_fuente_cita_al_fabricante(self):
        h = []
        pats = [("ruta absoluta", rev.RUTA), ("marca «Joy-it»", rev.palabra("Joy-it"))]
        rev.revisar_texto("K", "mechanical.massSource", "https://joy-it.net/en/products/SEN-KY024LM", pats, h)
        self.assertEqual(h, [])
        rev.revisar_texto("K", "mechanical.massSource", r"C:\Users\alguien\ficha.pdf", pats, h)
        self.assertEqual([x[2] for x in h], ["ruta absoluta"])

    def test_anterior_ignorado(self):
        biblioteca(self.dir)
        with open(os.path.join(self.dir, "catalogo.anterior.json"), "w", encoding="utf-8") as f:
            json.dump({"components": [{"id": "Vieja", "description": "La de Fulano Detal"}]}, f)
        self.assertEqual(self.hallazgos(), [])


if __name__ == "__main__": unittest.main()
