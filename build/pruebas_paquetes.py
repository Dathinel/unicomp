# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
import zipfile


class Paquetes(unittest.TestCase):
    def test_rechaza_un_LED_de_placa_desactualizado_antes_de_empaquetar(self):
        spec = importlib.util.spec_from_file_location('empaquetar', Path(__file__).with_name('empaquetar.py'))
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        with tempfile.TemporaryDirectory() as tmp:
            library = Path(tmp) / 'biblioteca'
            library.mkdir()
            catalog = {'version': 3, 'components': [{
                'id': 'Placa_Pico_W', 'category': 'micros',
                'electrical': {'mcu': {'engine': {'kind': 'rp2040'}}},
            }]}
            path = library / 'catalogo.json'
            path.write_text(json.dumps(catalog), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'Placa_Pico_W.*LED.*exportar'):
                mod.pack(library, Path(tmp) / 'salida', '1.0.0')
            self.assertFalse((Path(tmp) / 'salida').exists())
            card = catalog['components'][0]['electrical']['mcu']
            card['builtinLed'] = 'WL_GPIO0'
            card['builtinLedActiveLow'] = True
            path.write_text(json.dumps(catalog), encoding='utf-8')
            with self.assertRaisesRegex(ValueError, 'Placa_Pico_W.*LED.*exportar'):
                mod.pack(library, Path(tmp) / 'salida', '1.0.0')
            card['builtinLedActiveLow'] = False
            path.write_text(json.dumps(catalog), encoding='utf-8')
            mod.pack(library, Path(tmp) / 'salida', '1.0.0')
            with zipfile.ZipFile(Path(tmp) / 'salida/unicomp-micros.paquete') as archive:
                packed = json.loads(archive.read('catalogo.json'))
                self.assertEqual(packed['components'][0]['electrical']['mcu']['builtinLed'], 'WL_GPIO0')

    def test_h9_evidencia_real_coincide_con_entrada_definitiva(self):
        root = Path(__file__).resolve().parent.parent
        catalog = json.loads((root / 'dist/biblioteca/catalogo.json').read_text(encoding='utf-8'))
        self.assertEqual(len(catalog['components']), 246)
        first, second = root / 'dist/paquetes', root / 'dist/paquetes-repeticion'
        self.assertEqual(len(list(first.glob('*.paquete'))), 8)
        for archive in first.glob('*.paquete'):
            self.assertEqual(archive.read_bytes(), (second / archive.name).read_bytes(), archive.name)
            with zipfile.ZipFile(archive) as z:
                parts = json.loads(z.read('catalogo.json'))['components']
                self.assertGreater(len(parts), 0)
                for part in parts:
                    self.assertEqual(part, next(p for p in catalog['components'] if p['id'] == part['id']))
                    self.assertEqual(z.read(part['file']), (root / 'dist/biblioteca' / part['file']).read_bytes())
                for name in z.namelist():
                    self.assertEqual(z.read(name), (first / 'biblioteca' / archive.stem / name).read_bytes())
        spec = importlib.util.spec_from_file_location('empaquetar', root / 'build/empaquetar.py')
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        with tempfile.TemporaryDirectory() as tmp:
            for name in ('a', 'b'):
                output = Path(tmp) / name
                mod.pack(root / 'dist/biblioteca', output, '1.0.0')
                for archive in first.glob('*.paquete'):
                    self.assertEqual(archive.read_bytes(), (output / archive.name).read_bytes(), archive.name)

    def test_ocho_archivos_reproducibles_sin_copia_anterior(self):
        path = Path(__file__).with_name('empaquetar.py')
        self.assertTrue(path.exists(), 'Falta el empaquetador por categoría')
        spec = importlib.util.spec_from_file_location('empaquetar', path)
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            library = root / 'biblioteca'
            library.mkdir()
            (library / 'catalogo.json').write_text(json.dumps({'version': 3, 'components': []}))
            (library / 'catalogo.anterior.json').write_text('privado')
            mod.pack(library, root / 'a', '1.0.0')
            mod.pack(library, root / 'b', '1.0.0')
            files = list((root / 'a').glob('*.paquete'))
            self.assertEqual(len(files), 8)
            for file in files:
                self.assertEqual(file.read_bytes(), (root / 'b' / file.name).read_bytes())
                with zipfile.ZipFile(file) as z:
                    self.assertNotIn('catalogo.anterior.json', z.namelist())
                    self.assertIn('LICENSE', z.namelist())


if __name__ == '__main__':
    unittest.main()
