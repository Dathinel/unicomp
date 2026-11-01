# Cambios

## Sin publicar

- Formato único de catálogo: `catalogo.json` v2 es el `ComponentCatalog` de Core, con el modelo eléctrico de `build/electrico.json` (valor, límites, papel de cada pin, huella de protoboard). `LibraryCatalog` y `CatalogEntry` desaparecen.
- `CircuitAnalysis`: del `Circuit` a los avisos y al simulador (nodos por redes, bonds y alias).
- Editor 3D sobre la Protoboard 830: colocar con fantasma imantado, girar, seleccionar, borrar, cablear con paleta, red resaltada, etiquetas de pines, deshacer/rehacer, guardar y abrir `.unicomp`.
- Esquema 2D (`SchematicView`) sobre el mismo montaje: añadir, arrastrar, cablear pin a pin, borrar, zoom, exportar SVG. Ida y vuelta 3D ↔ esquema (D-001).
- Modo guiado (fase 3): `guia.json` con pasos colocar/conectar/comprobar, `GuideRunner` compara redes (no posiciones) y dice qué falta y qué sobra; panel «Guía» en la App con el hueco destino en 3D y el pin en el esquema resaltados en magenta, «Siguiente» solo al cumplirse el paso. Cuatro guías en `guias/`.
- Lista de materiales (`Core/Bom`): componentes con cantidad, valor y referencias, cables por color con largo estimado; botón «Lista de materiales…» guarda el CSV.
- Autoprueba de la App: arma resistencia + LED + fuente, comprueba esquema, avisos y corriente, y deja PNG, SVG y TXT en `dist\`.
