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
