# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""P1: interfaces del catálogo; no modifica .blend. --indice añade campos tras una copia .bak-p0."""
import argparse
import copy
import json
import shutil
from pathlib import Path


def interfaces(component):
    """Usa geometría existente; toda medida típica queda marcada como inferida."""
    ports = copy.deepcopy(component.get('ports') or [])
    holes = copy.deepcopy(component.get('mountingHoles') or [])
    zones = copy.deepcopy(component.get('keepouts') or [])
    pins = component['pins']
    # El pin USB es solo el conector, como el de las placas GVS: con rol PowerIn la placa dejaba de alimentarse sola
    # (sin PowerIn se da por enchufada al PC) y la estación quedaba sin 3V3. Se corrige también lo ya exportado.
    for pin in pins:
        if pin['kind'] == 'Usb' and pin.get('role') == 'PowerIn':
            pin.pop('role')
            pin.pop('nominalVoltage', None)
    for port in ports:
        if port.get('inferred') and any(p['kind'] == 'Jack' and p['position'] == port['position'] for p in pins):
            port.update(kind='dc-jack', shape='circle')
    unique = {}
    for port in ports:
        unique.setdefault((port['name'], port['kind']), port)
    ports = list(unique.values())
    for anchor in component.get('anchors') or []:
        name = anchor['name'].lower()
        if name == 'usb' and not any(p['kind'] == 'Usb' and p['position'] == anchor['position'] for p in pins):
            pins.append({'name': 'USB', 'kind': 'Usb', 'position': anchor['position'],
                         'direction': {'x': 1, 'y': 0, 'z': 0}})
        if name == 'antena' and not any(z['name'] == name for z in zones):
            pos = anchor['position']
            zones.append({'name': name, 'kind': 'rf', 'box': {'min': {k: v - .01 for k, v in pos.items()},
                          'max': {k: v + .01 for k, v in pos.items()}},
                          'note': 'Sin metal a 10 mm; volumen inferido desde el ancla', 'inferred': True})
        if name.startswith(('m1', 'm2', 'm3', 'm4', 'tornillo', 'fijacion')) and not any(h['name'] == anchor['name'] for h in holes):
            holes.append({'name': anchor['name'], 'd': 3.2, 'padD': 6, 'position': anchor['position'],
                          'direction': {'x': 0, 'y': 1, 'z': 0}, 'inferred': True})
    for pin in pins:
        if pin['kind'] not in ('Usb', 'Jack'):
            continue
        if any(p['position'] == pin['position'] and p['kind'].startswith('usb-' if pin['kind'] == 'Usb' else 'dc-') for p in ports):
            continue
        kind = 'usb-micro' if pin['kind'] == 'Usb' else 'dc-jack'
        if pin['kind'] == 'Usb' and component['id'] in ('Hub_USB_4', 'Portatil_15'):
            kind = 'usb-a'
        ports.append({'name': pin['name'].lower(), 'kind': kind, 'shape': 'rect' if pin['kind'] == 'Usb' else 'circle',
                      'w': 8 if kind == 'usb-micro' else 12, 'h': 3.2 if kind == 'usb-micro' else 7, 'r': .8,
                      'position': pin['position'], 'direction': pin['direction'], 'plugClearance': [12, 7], 'inferred': True})
    # Aberturas funcionales deducidas: el catálogo conserva su advertencia hasta medirlas pieza a pieza.
    ident = component['id'].lower()
    model = component.get('electrical', {}).get('model')
    kind = ('display' if ident.startswith(('lcd_', 'oled_')) else
            'air' if any(s in ident for s in ('aht20', 'bmp280', 'bme280', 'dht', 'ntc')) else
            'light' if 'ldr' in ident else 'sound' if any(s in ident for s in ('buzzer', 'zumbador', 'microfono')) else
            'ultrasonic' if 'hc-sr04' in ident else 'ir' if ident.startswith(('fc-51', 'h206')) else
            'led' if model == 'Led' else 'button' if model == 'Switch' else 'pot-shaft' if model == 'Potentiometer' else None)
    if kind and not any(p['kind'] == kind for p in ports):
        size, minimum = component.get('sizeMm') or [10, 10, 10], component.get('minMm') or [0, 0, 0]
        position = {'x': (minimum[0] + size[0] / 2) / 1000, 'y': (minimum[2] + size[2]) / 1000,
                    'z': -(minimum[1] + size[1] / 2) / 1000}
        ports.append({'name': kind, 'kind': kind, 'shape': 'rect', 'w': max(.1, size[0]), 'h': max(.1, size[1]), 'r': 0,
                      'position': position, 'direction': {'x': 0, 'y': 1, 'z': 0}, 'inferred': True})
    component.update(ports=ports, mountingHoles=holes, keepouts=zones)
    return component


def blender_empties(collection, component):
    """Empties de trabajo: se exportan al GLB; el .blend original queda intacto."""
    import bpy
    for field, prefix in [('ports', 'puerto_'), ('mountingHoles', 'fijacion_'), ('keepouts', 'zona_')]:
        for entry in component.get(field, []):
            name = prefix + entry['name']
            if any(o.name == name for o in collection.all_objects):
                continue
            obj = bpy.data.objects.new(name, None)
            collection.objects.link(obj)
            pos = entry.get('position', entry.get('box', {}).get('min', {'x': 0, 'y': 0, 'z': 0}))
            obj.location = (pos['x'], -pos['z'], pos['y'])
            obj['unicomp_interface'] = json.dumps(entry, ensure_ascii=False)


def read_blender(collection, component):
    """Las interfaces medidas en empties prevalecen sobre las deducidas del índice."""
    from mathutils import Vector
    def vector(v):
        return {'x': round(float(v[0]), 5), 'y': round(float(v[2]), 5), 'z': round(float(-v[1]), 5)}
    for obj in collection.all_objects:
        if obj.type != 'EMPTY':
            continue
        for field, prefix in [('ports', 'puerto_'), ('mountingHoles', 'fijacion_'), ('keepouts', 'zona_')]:
            if not obj.name.startswith(prefix):
                continue
            if obj.get('unicomp_interface'):
                entry = json.loads(obj['unicomp_interface'])
            else:
                entry = {'name': obj.name[len(prefix):], 'inferred': bool(obj.get('inferred', False))}
                if field != 'keepouts':
                    entry.update(position=vector(obj.matrix_world.translation),
                                 direction=vector(obj.matrix_world.to_quaternion() @ Vector(obj.get('dir', [0, 0, 1]))))
                keys = {'ports': ('kind', 'shape', 'w', 'h', 'r', 'plugClearance'),
                        'mountingHoles': ('d', 'padD'), 'keepouts': ('kind', 'box', 'note')}[field]
                for key in keys:
                    if key not in obj:
                        if key in ('note', 'r', 'plugClearance'):
                            continue
                        raise ValueError(f'{obj.name}: falta la propiedad {key}')
                    value = obj[key]
                    entry[key] = value.to_dict() if hasattr(value, 'to_dict') else value.to_list() if hasattr(value, 'to_list') else value
            entries = component.setdefault(field, [])
            entries[:] = [e for e in entries if e['name'] != entry['name']]
            entries.append(entry)


def apply(catalog_path, index_path=None):
    catalog_path = Path(catalog_path)
    catalog = json.loads(catalog_path.read_text(encoding='utf-8'))
    for component in catalog['components']:
        interfaces(component)
    if index_path:
        index_path = Path(index_path)
        backup = index_path.with_name('INDICE.json.bak-p0')
        if not backup.exists():
            shutil.copy2(index_path, backup)
        index = json.loads(index_path.read_text(encoding='utf-8'))
        by_id = {c['id']: c for c in catalog['components']}
        for component in index['componentes']:
            for detail in component.get('detalle', []):
                if (source := by_id.get(detail['coleccion'])):
                    for field in ('ports', 'mountingHoles', 'keepouts'):
                        existing = detail.setdefault(field, [])
                        for entry in source[field]:
                            if not any(e['name'] == entry['name'] for e in existing):
                                existing.append(entry)
        index_path.write_text(json.dumps(index, ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
    catalog_path.write_text(json.dumps(catalog, ensure_ascii=False, indent=1) + '\n', encoding='utf-8')
    print(f"P1: {len(catalog['components'])} piezas, {sum(len(c['ports']) for c in catalog['components'])} puertos")


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--catalogo', default=str(Path(__file__).resolve().parent.parent / 'dist/biblioteca/catalogo.json'))
    parser.add_argument('--indice')
    args = parser.parse_args()
    apply(args.catalogo, args.indice)
