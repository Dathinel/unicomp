# Biblioteca de modelos: `dist\biblioteca`

La genera `build\exportar-biblioteca.py` (Blender 5.1 en lote, ver la cabecera del script) desde `D:\cosas uni\Modelado 3D\componentes`: **un GLB por colección** en `<categoria>\<Id>.glb` (variantes incluidas: `Resistencia_220.glb`, `LED_5mm_Rojo.glb`…), sin cámara ni luces, con `extras` en los nodos (pines, pivotes, props del JS) y mallas compartidas entre instancias (duplicados enlazados de Blender). La categoría `mecanica` no se exporta. Los rótulos de texto salen con resolución de curva 3 (eran 12). Solo se exportan UV cuando la colección usa texturas (serigrafías). Cifras en `experimentos.md`.

## `catalogo.json`

```json
{
 "version": 1, "generado": "2026-10-31 21:05", "origen": "Blender 5.1.2",
 "ejes": "glTF y-arriba (pos y dir ya convertidos de Blender con (x,y,z)->(x,z,-y)); pos en metros",
 "componentes": [
  {
   "id": "FC-51", "nombre": "FC-51", "categoria": "sensores", "archivo": "sensores/FC-51.glb",
   "descripcion": "…", "inferido": false,
   "medidas_mm": [39.2, 14.0, 10.4], "min_mm": [-16.0, -7.0, -2.5],
   "pines": [
    {"nombre": "OUT", "tipo": "macho", "pos": [0.0232, 0.00287, 0.00254], "dir": [1.0, 0.0, 0.0]}
   ],
   "anclas": [{"nombre": "tornillo_1", "pos": [0, 0, 0]}],
   "pivotes": [{"nombre": "optica", "pos": [-0.013, 0.0069, 0.0]}],
   "propiedades": {}, "objetos": 50, "bytes": 151720
  }
 ]
}
```

| Campo | Qué es |
|---|---|
| `id` | Nombre de la colección de Blender, único; es el nombre del GLB |
| `nombre` | `id` con los guiones bajos como espacios (para mostrar) |
| `categoria` | Carpeta de origen: `actuadores`, `alimentacion`, `basicos`, `drivers`, `micros`, `modulos`, `sensores` |
| `archivo` | Ruta del GLB relativa a `dist\biblioteca` |
| `descripcion`, `inferido` | La prop `descripcion` de la colección; `inferido` es true si trae un `[... inferid...]` (medidas sin hoja de datos) |
| `medidas_mm`, `min_mm` | Caja envolvente y su esquina mínima, en mm y **marco de Blender** (x, y, z arriba), tal como las guarda la biblioteca |
| `pines[]` | `nombre` (prop `pin`), `tipo` (`macho`, `hembra`, `borne`, `jst`, `cable`, `pad`, `usb`, `jack`, `pata`), `pos` en metros y `dir` (salida del cable), los dos **ya en glTF y-arriba**; opcionales: `alias` (otro nombre con el que se cablea), `interno: true` (pin de un submódulo enchufado, no se cablea desde fuera), `inferido: true` (el `dir` no venía del modelo). `tipo`, `dir`, `alias` e `interno` se fusionan con `componentes\<categoria>\ajustes.json` (claves `*`, `re:<regex>`, nombre exacto y `renombrar`) por si el `.blend` no se regeneró |
| `anclas[]`, `pivotes[]` | Empties `ancla_*` (sin el prefijo) y pivotes que giran (`eje`, `cuerno`, `aspas`…), con `pos` en glTF |
| `propiedades` | Props de la colección que no son las estándar: la `Protoboard_830` trae `paso_mm`, `x0_mm`, `y_filas_mm`, `rieles`, `x_rieles_mm`, `columnas`… para calcular los huecos (en marco de Blender, mm) |
| `objetos`, `bytes` | Objetos de la colección y peso del GLB |

En el GLB los pines también van como nodos `pin_<PIN>` con `extras` `{pin, tipo, dir}`, pero ahí `dir` sigue en el marco de Blender: la app usa el catálogo.
