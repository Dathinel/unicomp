# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

"""Ocho paquetes oficiales reproducibles a partir de la biblioteca exportada; sin Blender ni red."""
import argparse
import importlib.util
import json
import re
import shutil
import zipfile
from pathlib import Path

CATEGORIES = ('basicos', 'sensores', 'modulos', 'actuadores', 'drivers', 'micros', 'alimentacion', 'mecanica')
BUILD = Path(__file__).resolve().parent


def encode(value):
    return (json.dumps(value, ensure_ascii=False, sort_keys=True, indent=2) + '\n').encode('utf-8')


def pack(library, output, version):
    library, output = Path(library).resolve(), Path(output).resolve()
    if not re.fullmatch(r'(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)', version):
        raise ValueError('La versión debe ser mayor.menor.parche')
    spec = importlib.util.spec_from_file_location('revision', BUILD / 'revisar-biblioteca.py')
    revision = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(revision)
    findings = revision.revisar(str(library), revision.nombres(BUILD / 'marcas.txt'), revision.nombres(BUILD / 'privado.txt'))
    if findings:
        raise ValueError('Revisión de biblioteca fallida: ' + str(findings))
    catalog = json.loads((library / 'catalogo.json').read_text(encoding='utf-8'))
    electrical = json.loads((BUILD / 'electrico.json').read_text(encoding='utf-8'))
    groups = {category: [] for category in CATEGORIES}
    for component in catalog['components']:
        expected = electrical.get(component['id'], {}).get('mcu')
        actual = component.get('electrical', {}).get('mcu') or {}
        if expected is not None and any(actual.get(field, default) != expected.get(field, default)
                                        for field, default in (('builtinLed', None), ('builtinLedActiveLow', False))):
            raise ValueError(f"{component['id']}: LED de placa desactualizado; vuelve a exportar la biblioteca con build/exportar-biblioteca.py")
        groups[component['category'].split('/')[0]].append(component)
    output.mkdir(parents=True, exist_ok=True)
    license_bytes = (BUILD / 'licencias' / 'LICENCIA-biblioteca.md').read_bytes()
    for category, components in groups.items():
        package = 'unicomp-' + category
        manifest = {'formatVersion': 1, 'id': package, 'version': version, 'kind': 'content',
                    'name': 'Unicomp · ' + category, 'author': 'Dathinel', 'license': 'CC-BY-4.0', 'apps': ['unicomp'],
                    'items': [{'id': 'catalogo', 'kind': 'component', 'name': category, 'file': 'catalogo.json'}]}
        files = {'LICENSE': license_bytes, 'catalogo.json': encode({'version': 3, 'components': sorted(components, key=lambda c: c['id'])})}
        for component in components:
            if not component.get('file'):
                continue
            name = component['file']
            path = (library / name).resolve()
            if not path.is_relative_to(library) or path == library or ':' in name or '\\' in name or '..' in Path(name).parts:
                raise ValueError('Ruta insegura: ' + name)
            files[name] = path.read_bytes()
        if category == 'mecanica':
            for name, kind in [('materiales.json', 'material'), ('comerciales.json', 'commercial-table'), ('agujeros.json', 'commercial-table')]:
                files[name] = (BUILD / name).read_bytes()
                manifest['items'].append({'id': name[:-5], 'kind': kind, 'name': name[:-5], 'file': name})
        files['paquete.json'] = encode(manifest)
        if sum(map(len, files.values())) > 64 * 1024 * 1024:
            raise ValueError(package + ' supera 64 MB')
        archive = output / (package + '.paquete')
        temporary = archive.with_suffix('.paquete.tmp')
        with zipfile.ZipFile(temporary, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for name, data in sorted(files.items()):
                info = zipfile.ZipInfo(name, date_time=(2000, 1, 1, 0, 0, 0))
                info.compress_type = zipfile.ZIP_DEFLATED
                info.external_attr = 0o100644 << 16
                z.writestr(info, data, compresslevel=9)
        temporary.replace(archive)
        # Distribución sin red: la misma selección exacta que el zip, sin copias de trabajo.
        included = output / 'biblioteca' / package
        if included.exists():
            if included.is_symlink() or included.is_junction() or not included.resolve().is_relative_to(output):
                raise ValueError('Destino de biblioteca inseguro: ' + str(included))
            shutil.rmtree(included)
        included.mkdir(parents=True, exist_ok=True)
        for name, data in sorted(files.items()):
            target = included / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        print(f'{package}: {len(components)} piezas, {archive.stat().st_size} bytes')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--origen', default=str(BUILD.parent / 'dist' / 'biblioteca'), help='Biblioteca GLB exportada')
    parser.add_argument('--salida', default=str(BUILD.parent / 'dist' / 'paquetes'))
    parser.add_argument('--version', default='1.0.0')
    args = parser.parse_args()
    pack(args.origen, args.salida, args.version)
