# Cambios

## Sin publicar

- Formato único de catálogo: `catalogo.json` v2 es el `ComponentCatalog` de Core, con el modelo eléctrico de `build/electrico.json` (valor, límites, papel de cada pin, huella de protoboard). `LibraryCatalog` y `CatalogEntry` desaparecen.
- `CircuitAnalysis`: del `Circuit` a los avisos y al simulador (nodos por redes, bonds y alias).
- Editor 3D sobre la Protoboard 830: colocar con fantasma imantado, girar, seleccionar, borrar, cablear con paleta, red resaltada, etiquetas de pines, deshacer/rehacer, guardar y abrir `.unicomp`.
- Esquema 2D (`SchematicView`) sobre el mismo montaje: añadir, arrastrar, cablear pin a pin, borrar, zoom, exportar SVG. Ida y vuelta 3D ↔ esquema (D-001).
- Edición completa. 3D: seleccionar y borrar cables (picking contra el eje de la bezier), cable a medias que sigue al ratón, huecos ocupados y patas fuera de la protoboard con aviso en la barra de estado, mover una pieza clavada arrastrándola (vuelve a imantar; sus cables la siguen), `R` también sobre la seleccionada, `7` cenital ortográfica y `F` encuadrar, «Exportar PNG…». Esquema: `R` gira y `V` voltea el símbolo (`SymbolPlacement.Rotation`/`Mirrored`), vértices de cable arrastrables, valor editable con doble clic (`ComponentInstance.Value`), «Exportar SVG…» con Guardar como. Miniatura del `.unicomp` a 256 px. Atajos sin efecto mientras se escribe un valor; panel Ayuda › Atajos.
- Autoprueba de la App: arma resistencia + LED + fuente, comprueba esquema, avisos y corriente, y deja PNG, SVG y TXT en `dist\`.
