# Revisión independiente de las fases 0-3 (31-oct)

Codex y agy revisaron `main` en `b5a0b2e` solo leyendo (agy además corrió las 79 pruebas). Los informes originales se resumen aquí; los arreglos entraron por cuatro ramas unidas a `main` el mismo día (`fix-geometria`, `fix-simulacion`, `fix-esquema-app`, `fix-docs`). Tras unirlas: 95 pruebas, 0 advertencias con `-warnaserror`, AOT publicado sin advertencias, autoprueba correcta.

| # | Hallazgo | Estado |
|---|---|---|
| C1 | Picking roto en cenital ortográfica (`OrbitCamera.Ray` devolvía `Position` como origen) | Arreglado 92e4e13: el rayo nace en el plano cercano; prueba `Orthographic_rays_are_parallel_and_start_where_the_screen_point_is` |
| C2 | Huella exportada del ESP32 incoherente con sus pines (filas al revés en `huella()`) | Arreglado 221753d: filas buscadas contra la tabla real de `Breadboard`, tolerancia 0,5 mm en machos y medio paso en patas, `SIN HUELLA` si no cabe; biblioteca regenerada; prueba `Exporter_footprints_put_every_pin_in_its_declared_hole` con el catálogo real. Matiz: en patas (`Leg`) la prueba exige < 1 paso porque el pulsador 6x6 y el TO-92 doblan 1,1-1,3 mm |
| C3 | Girar una pieza declaraba huecos que las patas no alcanzan al cruzar el canal (`Shift` sumaba índices) | Arreglado 221753d: `AutoPlace3D.PinHoles` gira la posición real y clava al hueco más cercano; lo que no cae lo rechaza `Fits`; `Fill` exige que un DIP cruce el canal |
| C4 | El clic de la App entraba en `Move` y no alternaba el pulsador | Arreglado 7e450d3: máquina de estados `PressAt`/`MoveTo`/`ReleaseAt` en `EditorSession` con umbral de 4 px; prueba `Press_and_release_without_drag_is_a_click_and_only_a_real_drag_moves` |
| C5 | Reanudar la simulación esperaba todo el tiempo ya simulado | Arreglado 6f26d79: origen temporal relativo en `LiveSimulation.Loop`; prueba `Reanudar_tras_pausar_sigue_sin_esperar_el_tiempo_ya_simulado` |
| C6 | `Circuit` mutable compartido con el hilo antes de construir el simulador | Arreglado 72c0f17: `Circuit.Copy()` y `LiveSimulation.Set` guarda la copia; prueba con 200 ediciones intercaladas con construcción en otro hilo |
| C7 | Una edición solo visual reconstruía la simulación | Arreglado 8307a6c: `ElectricalVersion` + `VisualVersion` en `CircuitViews`; prueba `Mover_un_simbolo_no_reinicia_la_simulacion` |
| C8 | Deshacer dejaba `_selectedReference` inválida en `SchematicView` (`KeyNotFoundException` al girar) | Arreglado 26a9b53: `SchematicSession` en Core valida selección, cable pendiente y valor en edición contra el montaje vigente; 4 pruebas en `SchematicSessionTests` |
| C9 | Abrir un montaje con otra protoboard no cambiaba `Board` | Arreglado a2d3ef3: `Load` deriva `Board` de `Views.Layout.Board`; prueba `Loading_an_assembly_with_another_breadboard_replaces_the_board` |
| C10 | Multímetro con corriente arbitraria entre ramas paralelas | Arreglado 60245fa: corriente solo con exactamente un elemento; `Measurement.SeveralBranches` y texto «varias ramas»; prueba `Multimetro_no_da_corriente_con_varias_ramas_entre_las_puntas` |
| C11 | `CircuitAnalysis.Warnings` ponía `Seated=true` y `DipCrossesChannel=true` a todo | Arreglado 221753d: `Warnings(circuit, catalog, layout)` calcula ambos desde el `Layout3D`; prueba `Montaje_con_pata_en_el_canal_y_dip_sin_cruzarlo_avisa_solo_con_el_layout` |
| C-E1 | Estado de edición del esquema en la App | Arreglado 26a9b53: `Core/Editor/SchematicSession`; `SchematicView` queda con zoom, pan, dibujo y el `TextBox` |
| C-E2 | BOM dependía de `SymbolShapes.ValueText` (potenciómetro sin valor, valores distintos agrupados) | Arreglado 830ccbb: unidad según `ElectricalModel`, agrupación por (definición, valor numérico); prueba `Potenciometro_lleva_su_valor_y_dos_resistencias_distintas_no_se_agrupan` |
| C-T1 | `CLAUDE.md` de 7.878 caracteres como segundo changelog | Arreglado 6223e47: 2,4 KB; inventario en `CHANGELOG.md`, límites en `pendientes.md` |
| C-T2 | `plan.md` con stack provisional y experimento 3 pendiente pese a D-002 y a `SimulationTests` | Arreglado 6223e47 |
| C-P1 | ¿Módulos alimentan sin entrada? | Decidido D-003 (cc5573e): solo si un `PowerIn` cuelga de una fuente; prueba `El_esp32_solo_da_3_3_V_si_su_vin_cuelga_de_una_fuente`. Pendiente: cadenas buck → ESP32 solo por orden de lista |
| C-P2 | ¿Pares internos del pulsador 1-3/2-4 o 1-2/3-4? | Refutado como defecto (D-004): `electrico.json` es coherente con el Omron B3F (los unidos son los de 6,5 mm), con la guía, el símbolo y las pruebas; la descripción del INDICE de Blender es la errónea. Pendiente: Daniel lo confirma con el multímetro |
| C-P3 | ¿Qué equipo fija la aceptación de rendimiento? | Pendiente (pregunta ampliada en `plan.md`) |
| C-P4 | ¿Se aprueba `Rodaje.Gpu`? | Pendiente de Daniel |
| A-T1 | `docs/investigacion.md` (64 KB) cargaba contexto | Arreglado 6223e47: a `docs/historico/` |
| A-T2 | `CLAUDE.md` y `CHANGELOG.md` duplicados | Arreglado 6223e47 |
| A-P1 | ¿Colisión volumétrica entre piezas? | Pendiente (límite conocido en `pendientes.md`) |
| A-P2 | ¿Rieles de la 830 partidos? | Modelado D-005 (e60a8df): `Breadboard.SplitRails`, por defecto continuo; no se guarda ni se elige en la app hasta que Daniel decida |
| A-P3 | ¿Cuándo `Rodaje.Gpu`? | = C-P4 |

El informe de agy llegó truncado al principio: solo se conservaron sus observaciones de documentación y preguntas de diseño.

## Qué dejó abierto la ronda (detalle en `pendientes.md`)

- Seis módulos con los headers a lo largo de z (A4988, TB6612FNG, TMC2208, Lector_microSD, DS3231, TCRT5000_x5_linea) ya no reciben huella: hay que girarlos en Blender o aceptar huellas giradas en el exportador.
- `Breadboard.NearestHole` es fuerza bruta (830 huecos por pin) y `Fill` lo llama por ancla candidata; la suite tarda 1 s, sin medir en la app con 20 piezas.
- Las patas (`Leg`) se clavan por la columna de la huella, no por su posición en el modelo (TO-92 a 1,27 mm de desvío visual).
- Nada probado con el ratón: picking cenital, clic/arrastre con captura del puntero, `TextBox` del valor, montajes viejos con piezas en huecos imposibles con la huella nueva (`PIN_A_MEDIAS` al abrirlos).
