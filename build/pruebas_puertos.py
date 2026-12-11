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

spec = importlib.util.spec_from_file_location('ports', Path(__file__).with_name('puertos-biblioteca.py'))
ports = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ports)


class Puertos(unittest.TestCase):
    def test_el_jack_del_hub_no_se_convierte_en_usb(self):
        component = {'id': 'Hub_USB_4', 'pins': [{'name': 'DC', 'kind': 'Jack', 'position': {'x': 0, 'y': 0, 'z': 0},
                      'direction': {'x': 1, 'y': 0, 'z': 0}}]}
        ports.interfaces(component)
        ports.interfaces(component)
        self.assertEqual(len(component['ports']), 1)
        self.assertEqual(component['ports'][0]['kind'], 'dc-jack')
    def test_usb_no_cambia_posicion_y_es_idempotente(self):
        component = {'id': 'ESP32', 'pins': [], 'anchors': [{'name': 'usb', 'position': {'x': .02, 'y': .003, 'z': 0}}]}
        ports.interfaces(component)
        original = json.dumps(component, sort_keys=True)
        ports.interfaces(component)
        self.assertEqual(original, json.dumps(component, sort_keys=True))
        self.assertEqual(component['ports'][0]['position'], component['pins'][0]['position'])
        self.assertTrue(component['ports'][0]['inferred'])
        self.assertNotIn('role', component['pins'][0])

    def test_el_pin_usb_no_pide_alimentacion(self):
        # Sin PowerIn la placa se alimenta sola por USB; con él, el NodeMCU de la estación quedaba sin 3V3.
        component = {'id': 'NodeMCU_32S', 'pins': [{'name': 'USB', 'kind': 'Usb', 'position': {'x': .02, 'y': .003, 'z': 0},
                     'direction': {'x': 1, 'y': 0, 'z': 0}, 'role': 'PowerIn', 'nominalVoltage': 5}]}
        ports.interfaces(component)
        self.assertNotIn('role', component['pins'][0])
        self.assertNotIn('nominalVoltage', component['pins'][0])

    def test_indice_solo_anade_y_respaldo_conserva_bytes(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            index = root / 'INDICE.json'
            original = b'{"componentes":[{"detalle":[{"coleccion":"ESP32","descripcion":"original"}]}]}'
            index.write_bytes(original)
            catalog = root / 'catalogo.json'
            catalog.write_text('{"components":[{"id":"ESP32","pins":[],"anchors":[]}]}')
            ports.apply(catalog, index)
            self.assertEqual((root / 'INDICE.json.bak-p0').read_bytes(), original)
            self.assertEqual(json.loads(index.read_text())['componentes'][0]['detalle'][0]['descripcion'], 'original')
            ports.apply(catalog, index)
            self.assertEqual((root / 'INDICE.json.bak-p0').read_bytes(), original)


if __name__ == '__main__':
    unittest.main()
