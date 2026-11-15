# Revisión del montaje: 30 hallazgos

Revisión del 15 de noviembre de 2026 sobre `codex/unicomp-montaje-arreglos`, partiendo de `0f1e414`. Ese commit ya trae 25 hallazgos resueltos y dos resueltos parcialmente. En esta vuelta se corrigen el atlas y la distribución de rótulos (10 y 11), y se completan la colocación automática con piezas giradas (14) y el diagnóstico de captura de una guía que pide otra placa (20). El 27 se reserva para la unión, según el encargo.

Los números siguientes conservan el orden de `result.confirmados[]`, incluidos los hallazgos que describen la misma causa. «Heredado» significa que el arreglo y su regresión ya estaban en el punto de partida; se verificaron con la suite completa. Ninguno se descartó como «no era defecto».

## Por hallazgo

Las rutas de fuentes son relativas a `src/Unicomp.Core/`, salvo las que empiezan por `App:` (`src/Unicomp.App/`). Las pruebas Core están en `tests/Unicomp.Core.Tests/`; las App, en `tests/Unicomp.App.Tests/`.

| N.º | Estado y archivo de la corrección | Prueba de regresión |
|---|---|---|
| 1 | Arreglado, heredado. `Layout3D/AutoPlace3D.cs`, `Nets/Breadboard.cs`: medio paso con desempate local estable. | `MultiBoardTests.A_leg_half_a_pitch_from_two_rail_holes_plugs_into_the_same_one_wherever_the_board_is` |
| 2 | Arreglado, heredado. `Editor/EditorSession.cs`, `Nets/BoardSet.cs`, `Guides/GuideValidator.cs`: giro relativo a la placa. | `GuideSessionTests.The_rotation_of_a_guide_step_is_relative_to_its_board`; App `Views/GuideReplayTests.Every_shipped_guide_completes_following_only_the_panel` (0°, 90°, 270°) |
| 3 | Arreglado, heredado. `Sync/CircuitViews.cs`: rechazar crecimiento sobre una placa vecina. | `MultiBoardTests.A_board_cannot_grow_onto_its_neighbour` |
| 4 | Arreglado, heredado. `Sync/CircuitViews.cs`, `Nets/BoardSet.cs`: mover, añadir y agrandar respetan las piezas sueltas. | `FreePlacementTests.A_board_is_never_left_over_a_loose_piece` |
| 5 | Arreglado, heredado. `Sync/CircuitViews.cs`, `Editor/EditorSession.cs`: aviso al cambiar la separación de patas. | `SharedStripTests.Dragging_a_leg_out_of_the_strip_warns_like_moving_the_piece`; `Changing_the_leg_span_from_the_inspector_says_what_it_lets_go` |
| 6 | Arreglado, heredado. `Layout3D/AutoPlace3D.cs`, `Editor/EditorSession.cs`: extremo accesible del pin suelto y selección por el tramo visible. | `FreePlacementTests.A_slanted_ray_picks_the_pin_it_points_at_on_a_loose_board_not_one_further_along_the_row` (cinco casos) |
| 7 | Arreglado, heredado. `Layout3D/AutoPlace3D.cs`, `Layout3D/WireRoute.cs`: salida del borne y obstáculo propio. | `WireRouteTests.A_wire_from_a_terminal_sunk_in_its_own_body_leaves_it_and_goes_over_instead_of_through` (tres formas) |
| 8 | Arreglado, heredado. Misma causa que 3 y 4; `Sync/CircuitViews.cs`, `Nets/BoardSet.cs`. | `FreePlacementTests.A_board_is_never_left_over_a_loose_piece`; `MultiBoardTests.A_board_cannot_grow_onto_its_neighbour` |
| 9 | Arreglado, heredado. `Layout3D/WireRoute.cs`: poligonal si el arco necesario se dispara. | `WireRouteTests.An_arc_that_starts_beside_a_tall_body_goes_up_and_over_instead_of_ballooning` |
| 10 | Arreglado aquí. `App:Gpu/LabelAtlas.cs`, `App:Gpu/SceneRenderer.cs`, `App:Views/Canvas/Logic/LabelAtlasCache.cs`: LRU, celdas reservadas durante el cuadro y limpieza antes de rasterizar. Si el cuadro ocupa todas las celdas, se omite el texto adicional. | Nuevas: App `Views/LabelAtlasCacheTests.A_full_frame_keeps_every_cell_already_used_by_its_labels`; `Changing_readings_evict_the_least_recently_used_text_between_frames` (200 lecturas) |
| 11 | Arreglado aquí. `App:Gpu/LabelAtlas.cs`, `App:Gpu/SceneRenderer.cs`, `App:Views/Canvas/Assembly3DView.xaml.cs`, `App:Views/Canvas/Logic/LabelLayout.cs`: ancho medido por DirectWrite, recorte del fondo, prioridades, niveles hacia fuera y descarte por solape. Avisos, referencias, pines y lecturas comparten la distribución. | Nuevas: App `Views/LabelLayoutTests` (cinco casos: 38 pines y 12 referencias, prioridades, niveles, límites de pantalla); `Views/MontageReviewTests.Pin_priorities_follow_the_actual_selection_hover_and_circuit_connections` |
| 12 | Arreglado, heredado. `Editor/EditorSession.cs`: distancia a los segmentos del cable. | `FreePlacementTests.A_long_cable_can_be_picked_all_along_not_only_near_its_samples` |
| 13 | Arreglado, heredado. Duplicado de 1; `Layout3D/AutoPlace3D.cs`, `Nets/Breadboard.cs`. | `MultiBoardTests.A_leg_half_a_pitch_from_two_rail_holes_plugs_into_the_same_one_wherever_the_board_is` |
| 14 | Completado aquí. `Geometry/Ray.cs` y `Editor/EditorSession.cs` ya trataban el rectángulo girado y el rayo local; `Layout3D/AutoPlace3D.cs` todavía descartaba las esquinas vacías al colocar automáticamente. Ahora también usa rectángulos orientados y conserva la separación entre piezas. | Heredada: `FreePlacementTests.A_piece_turned_45_degrees_takes_its_own_rectangle_not_its_envelope`. Nueva: Core `MontageReviewTests.Automatic_table_placement_uses_the_empty_corner_of_a_turned_body` |
| 15 | Arreglado, heredado. `Nets/BoardSet.cs`: enrasar también los bordes máximos. | `MultiBoardTests.A_board_dropped_near_another_snaps_side_by_side_and_aligned` |
| 16 | Arreglado, heredado. `Nets/BoardSet.cs`, `App:Views/Canvas/Assembly3DView.xaml.cs`: rótulo en un borde libre. | `MultiBoardTests.The_tag_of_a_board_goes_beside_a_free_edge_and_inside_the_scene_bounds` |
| 17 | Arreglado, heredado. `Layout3D/AutoPlace3D.cs`: apoyar a `-Breadboard.SurfaceHeight`. | `FreePlacementTests.A_piece_with_footprint_is_left_on_the_table_beside_the_board_or_plugged_over_it`; `What_does_not_fit_on_the_board_is_spread_over_the_table_without_stacking` |
| 18 | Arreglado, heredado. Duplicado de 2; `Editor/EditorSession.cs`, `Nets/BoardSet.cs`, `Guides/GuideValidator.cs`. | App `Views/GuideReplayTests.Every_shipped_guide_completes_following_only_the_panel`, incluidas las placas a 90° y 270° |
| 19 | Arreglado, heredado. `Editor/EditorSession.cs`, `App:Views/Canvas/Assembly3DView.xaml.cs`: recalcular el resaltado y filtrar huecos inválidos. | `MultiBoardTests.Undoing_a_board_drops_the_hover_over_its_holes` (deshacer y montaje nuevo) |
| 20 | Completado aquí. `Editor/EditorSession.cs` ya rechazaba el hueco y `App:Views/Guide/GuideView.xaml.cs` mostraba el motivo. `App:Services/Capture/CaptureRun.cs` ahora conserva ese motivo en el problema devuelto y, por tanto, en el resumen de captura. | Heredada: `GuideSessionTests.Placing_a_guide_step_whose_board_is_missing_says_so_instead_of_an_empty_ghost`. Nueva: App `Views/MontageReviewTests.A_capture_of_a_guide_that_needs_another_board_names_the_missing_board` |
| 21 | Arreglado, heredado. `Editor/EditorSession.cs`: conservar la simulación si la firma del Circuit no cambia. | `FreePlacementTests.Moving_a_loose_piece_or_a_board_does_not_restart_the_simulation` |
| 22 | Arreglado, heredado. Duplicado de 4; `Sync/CircuitViews.cs`, `Nets/BoardSet.cs`. | `FreePlacementTests.A_board_is_never_left_over_a_loose_piece` |
| 23 | Arreglado, heredado. Duplicado de 3; `Sync/CircuitViews.cs`. | `MultiBoardTests.A_board_cannot_grow_onto_its_neighbour` |
| 24 | Arreglado, heredado. `Editor/EditorSession.cs`: encuadrar el cuerpo y el rótulo de cada placa. | `MultiBoardTests.The_tag_of_a_board_goes_beside_a_free_edge_and_inside_the_scene_bounds` |
| 25 | Arreglado, heredado. `Bom/BillOfMaterials.cs` y consumidores: placas agrupadas por tipo en CSV, TSV, informe y materiales. | `BomTests.The_protoboards_are_in_the_list_by_kind`; `Groups_components_by_name_and_value_and_wires_by_color_with_length` y demás casos de `BomTests` |
| 26 | Arreglado, heredado, con el mínimo aceptado por ambos revisores. `App:Views/Guide/Logic/GuidePanel.cs`: la pista distingue piezas con huella y sin huella. | App `Views/GuidePanelTests.Place_hint_says_where_the_piece_really_went` |
| 27 | No se resuelve aquí: reservado expresamente para la unión. Ningún archivo de formato modificado. | Pendiente la prueba cruzada de v3 de montaje y v3 de esquema, con conservación de placas, unidades y orden manual. |
| 28 | Arreglado, heredado. Duplicado de 3 y 4; `Sync/CircuitViews.cs`, `Nets/BoardSet.cs`. La secuencia de estación vigila solapes de placas y piezas sueltas. | `FreePlacementTests.A_board_is_never_left_over_a_loose_piece`; `MultiBoardTests.A_board_cannot_grow_onto_its_neighbour`; `StudentStationTests.Random_edits_on_the_station_keep_both_views_consistent_and_the_history_exact` |
| 29 | Arreglado, heredado. `Sync/CircuitViews.cs`: Replug omite anclas inválidas. | `MultiBoardTests.Moving_a_board_leaves_alone_a_piece_anchored_outside_it` |
| 30 | Arreglado dentro del alcance del catálogo actual, heredado. `StudentStationTests.cs`: contar solo JSON distinto y comprobar geometría de la mesa después de cada operación. | `StudentStationTests.Random_edits_on_the_station_keep_both_views_consistent_and_the_history_exact` (ocho semillas) |

## Validación

- `git submodule update --init --depth 1` ejecutado en este worktree.
- `UNICOMP_ENTORNO=D:\Programas de uso libre\Unicomp\.entorno`.
- Estado inicial: `build/probar.ps1` terminó con «Todo pasó»: 825 Core + 343 App = **1168 pruebas**, 0 advertencias y 0 errores.
- Ciclos rojo/verde observados aquí: dos pruebas del atlas (10), cinco de distribución (11), una de colocación automática (14) y una de captura de guía (20). Se añadió además una prueba de integración de prioridades con selección, hover y conexiones reales del Circuit.
- Resultado completo: **826 Core + 352 App = 1178 pruebas**, ninguna omitida, 0 advertencias y 0 errores; `build/probar.ps1` terminó con «Todo pasó».
- La limpieza del atlas usa el recorte de Direct2D: [contrato de Clear con PushAxisAlignedClip](https://learn.microsoft.com/en-us/windows/win32/direct2d/id2d1rendertarget-clear). Las métricas se obtienen con DirectWrite; la distribución y la caché se prueban sin WinUI ni GPU.
- La aplicación y los cambios de Direct2D/D3D se compilaron. No se abrió la aplicación ni se generaron capturas; queda la inspección visual para Claude/Daniel.
- Sin cambios en `src/Unicomp.Core/Schematic/`, `src/Unicomp.Core/Simulation/`, `build/electrico.json` ni `dist/`; sin commit, push, merge, rebase, stash ni cambio de rama.

## Para la unión

- **27:** unificar los campos de v3 de montaje y esquema; migrar `manual` por ausencia del campo, conservar placas y unidades, y añadir las dos lecturas cruzadas. Resolver allí los parámetros añadidos por spice/simulación.
- **30:** al incorporar `estacion/catalogo`, sustituir los modelos de prueba por NodeMCU_32S, KY-024, Sonda_NTC_10k_B3950, AHT20_BMP280 y LDR_GL5528. Esta vuelta usa el catálogo actual autorizado.
- **26:** un destino explícito «mesa» para las guías es una ampliación opcional; el arreglo mínimo del hallazgo corrige la pista y conserva la colocación automática existente.
