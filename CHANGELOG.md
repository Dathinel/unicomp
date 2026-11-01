# Cambios

## Sin publicar

- Formato único de catálogo: `catalogo.json` v2 es el `ComponentCatalog` de Core, con el modelo eléctrico de `build/electrico.json` (valor, límites, papel de cada pin, huella de protoboard). `LibraryCatalog` y `CatalogEntry` desaparecen.
- `CircuitAnalysis`: del `Circuit` a los avisos y al simulador (nodos por redes, bonds y alias).
- Editor 3D sobre la Protoboard 830: colocar con fantasma imantado, girar, seleccionar, borrar, cablear con paleta, red resaltada, etiquetas de pines, deshacer/rehacer, guardar y abrir `.unicomp`.
- Esquema 2D (`SchematicView`) sobre el mismo montaje: añadir, arrastrar, cablear pin a pin, borrar, zoom, exportar SVG. Ida y vuelta 3D ↔ esquema (D-001).
- Edición completa. 3D: seleccionar y borrar cables (picking contra el eje de la bezier), cable a medias que sigue al ratón, huecos ocupados y patas fuera de la protoboard con aviso en la barra de estado, mover una pieza clavada arrastrándola (vuelve a imantar; sus cables la siguen), `R` también sobre la seleccionada, `7` cenital ortográfica y `F` encuadrar, «Exportar PNG…». Esquema: `R` gira y `V` voltea el símbolo (`SymbolPlacement.Rotation`/`Mirrored`), vértices de cable arrastrables, valor editable con doble clic (`ComponentInstance.Value`), «Exportar SVG…» con Guardar como. Miniatura del `.unicomp` a 256 px. Atajos sin efecto mientras se escribe un valor; panel Ayuda › Atajos.
- Modo guiado (fase 3): `guia.json` con pasos colocar/conectar/comprobar, `GuideRunner` compara redes (no posiciones) y dice qué falta y qué sobra; panel «Guía» en la App con el hueco destino en 3D y el pin en el esquema resaltados en magenta, «Siguiente» solo al cumplirse el paso. Cuatro guías en `guias/`.
- Lista de materiales (`Core/Bom`): componentes con cantidad, valor y referencias, cables por color con largo estimado; botón «Lista de materiales…» guarda el CSV.
- Autoprueba de la App: arma resistencia + LED + fuente, comprueba esquema, avisos y corriente, y deja PNG, SVG y TXT en `dist\`.
- Simulación en vivo (`Core/Editor/LiveSimulation`): el Simulator se reconstruye al cambiar el Circuit y avanza con paso fijo de 0,1 ms en un hilo aparte; la UI lee instantáneas inmutables (V por nodo, I por componente, LED apagado/encendido/sobrecorriente). Botones Ejecutar/Pausar y Reiniciar. El LED en 3D se aclara con su corriente; «Corriente» anima puntos por los cables (velocidad según I, color según V).
- Avisos en vivo: tras cada edición `EditorSession.Warnings`; en 3D un rótulo «AVISO» sobre la pieza (el texto en la barra de estado al pasar el ratón), panel «Avisos» bajo el visor y borde rojo del símbolo en el esquema.
- Multímetro («Medir»): dos puntas por clic en hueco o pin; V entre ellas, I si abrazan un solo componente de dos terminales, Ω con la simulación en pausa. Lectura flotante sobre la segunda punta y a la derecha de la barra de estado.
- Pulsadores e interruptores llevan su estado en `ComponentInstance.Closed`: un clic en la pieza lo alterna (con deshacer); llega al simulador y a los avisos.
- La autoprueba simula 0,5 s en vivo, exige el LED encendido a ≈10 mA y mide 12 V entre rieles con el multímetro.
- Unidas las ramas `app-vivo`, `app-edicion` y `core-guiado` en `main`. La autoprueba abre `guias/led-basico.json`, comprueba que su propio montaje cumple los 7 pasos y deja la lista de materiales (3 filas de piezas, 3 de cables) en `distutoprueba-bom.csv`.
- Revisión independiente del bloque del 31-oct (Codex y agy): tabla hallazgo → arreglo en `docs/revision-fases-0-3.md`; lo abierto en `docs/pendientes.md`. Arreglos unidos en cuatro ramas:
  - Geometría: picking en cenital ortográfica (el rayo nace en el plano cercano); huellas del exportador calculadas contra la tabla real de la protoboard (ESP32 corregido, biblioteca regenerada: 131 componentes, 77 con huella); giro validado contra huecos reales (`AutoPlace3D.PinHoles`, `Fits` rechaza lo que no cae); avisos `PIN_A_MEDIAS` y `DIP_CANAL` desde el `Layout3D`; `Board` se deriva del montaje al abrirlo; `Breadboard.SplitRails` (D-005).
  - Simulación: reanudar sigue desde el tiempo simulado; `LiveSimulation` trabaja con una copia del `Circuit`; `CircuitViews.ElectricalVersion`/`VisualVersion` (mover símbolos no reinicia la simulación); multímetro sin corriente con varias ramas («varias ramas»); BOM con unidad según `ElectricalModel` y agrupación por definición y valor.
  - App: clic sin arrastre conserva su acción (alterna el pulsador) y solo más de 4 px mueve la pieza (`EditorSession.PressAt`/`MoveTo`/`ReleaseAt`); estado de edición del esquema en `Core/Editor/SchematicSession` con selección que se invalida sola.
- D-003: el ESP32 y los módulos solo dan tensión en sus `PowerOut` si alguno de sus `PowerIn` cuelga de una red con fuente. D-004: el pulsador 6x6 mantiene los pares 1-3 y 2-4.
- Documentación: `CLAUDE.md` reducido a estado, reglas, comandos y siguiente paso; inventario abajo; `docs/README.md` como índice; `docs/investigacion.md` pasa a `docs/historico/`.

### Inventario al 31-oct

- `Unicomp.Core`: `Catalog` (`ComponentDefinition` = `catalogo.json` v2, `CatalogJson.ReadFile`), `Circuit` + `EditHistory`, `Nets` (`Breadboard` 830/400, `NetBuilder`), `Layout3D` + `AutoPlace3D` + `WireRoute`, `Schematic` + `AutoLayoutSchematic` + `SymbolShapes` + `SvgWriter`, `Sync/CircuitViews` (D-001) y `Sync/CircuitAnalysis`, `Simulation/` (MNA propio), `Warnings/WarningRules` (9 avisos), `Geometry` (`GlbReader`, `TriangleMesh`, `OrbitCamera`, `Ray`, `Aabb`, `TubeMesh`), `Serialization/UnicompFile`, `Editor/EditorSession` + `LiveSimulation`, `Guides`, `Bom`.
- `build/exportar-biblioteca.py` + `build/electrico.json`: 131 componentes (78 con modelo) a `dist/biblioteca/` + `catalogo.json` v2 (16,5 MB, 8 s). `dist/` no se versiona.
- `Unicomp.App` (WinUI 3 + D3D11 por TerraFX, Native AOT): editor 3D sobre la Protoboard_830 y esquema 2D sobre el mismo `CircuitViews`; todo el estado en `EditorSession` y `SchematicSession`; `Gpu/SceneRenderer` y `Gpu/LabelAtlas`.
- `guias/`: LED básico, LED con pulsador, divisor con potenciómetro, ESP32 + FC-51.
- Autoprueba (`Unicomp.bat -Autoprueba`): resistencia + LED + fuente de 12 V, 3 símbolos y 3 cables, 0 avisos, 0,5 s simulados con el LED a ≈10 mA, 12 V con el multímetro, guía `led-basico.json` cumplida en 7 pasos, BOM 3+3 filas; deja `dist\autoprueba.png`, `.svg`, `.txt` y `-bom.csv`. Última: 38758 triángulos, 391 ms, 10,23 mA, 12,00 V.
- 95 pruebas, 0 advertencias con `-warnaserror`. Publicado AOT: exe 9,8 MB, carpeta 66,8 MB, 0 advertencias. Autoprueba: 399 ms, 10,23 mA, 12,00 V, guía 7/7, BOM 3+3.
