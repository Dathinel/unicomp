import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
import zipfile


class Paquetes(unittest.TestCase):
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
