# Pendientes

Límites conocidos y hallazgos de revisión sin arreglar. Se quitan al cerrarlos; lo cerrado va a `CHANGELOG.md`.

## Tras la revisión de bloque de la ronda D (6-nov, codex)

- Arreglado en el momento: fecha del informe en español (globalización invariable daba el mes en inglés), acción `file.exportScopeCsv` sin registrar (botón muerto + entrada en Archivo › Exportar), `ScopeBuffer` sincronizado con `Snapshot` coherente, índices de sonda soltados al reconstruir el circuito, revelado del armazón al primer cuadro (`FirstPresented`, antes esperaba 3 s sin simulación), pausa del osciloscopio con cursor sobre la copia congelada, traza por min/max (el seno rápido ya no se dibuja recto), armazón en la posición guardada (sin salto al revelar), `SettingsStore.Load` idempotente (el aviso de ajustes dañado ya llega).
- Decisiones/pendientes de la revisión: los vértices arrastrados del cable no comprueban colisión con piezas (a propósito, como en Proteus — el usuario manda; si molesta, decidir si se valida); `StartupSplash` y `FileDialogs` adaptan bloques de Rodaje (la regla permite «propio con el mismo patrón» cuando no se puede enlazar — conviene mantenerlos a la par si cambian allá); el primer cuadro en frío mide 1,24 s > 1 s de presupuesto (tarea de recorte abierta: perfilar la lectura inicial de exe/DLL de Windows App SDK o aceptar el umbral en caliente).
- «Abrir el informe en Edge sin red» e «imprimir a PDF de 2 páginas» son comprobaciones manuales (`pruebas-a-mano.md`): el HTML no referencia nada externo y trae `@media print`, pero hace falta el repaso con ratón.

## Tras la validación por pieza (6-nov)

- Comportamientos diferidos por necesitar diseño propio, no porque falten ganas: sensores con estímulo (DHT11, DHT22, HC-SR04, MPU6050, TCRT5000 y su placa x5, HC-SR501, FC-51, KY-003, VL53L0X, Joystick_KY-023), pantallas (LCD_1602, OLED_0.96), DS3231, servos y paso a paso con su driver (28BYJ-48 + placa ULN2003, NEMA17, A4988, TMC2208, PCA9685, encoder del JGA25) y los teclados matriciales 4x4 (necesitan una forma de pulsar teclas en el 3D — decisión de interfaz para Daniel).
- NEMA17_17HS4401 tiene un solo pin en el modelo (`JST`): sus dos bobinas no se pueden simular hasta reexportarlo con las patas eléctricas.
- Portafusibles_ATO_x4: cuatro fusibles que comparten `IN`; pide un compuesto (4 fusibles) todavía sin hacer.
- `IEC_C14_interruptor` exporta solo L, N y PE: el interruptor en serie con L que lleva la pieza real es decorativo (la geometría no saca el terminal conmutado; reexportar si se quiere simular).
- `Jack_DC_5.5x2.1` deja su pin `SW` flotante: es lo correcto con el conector insertado (el contacto conmutado abre), pero conviene decirlo en la descripción de la pieza.
- Matices de metadatos vistos al auditar contra hoja de datos: ESP32 usa el máximo absoluto por pin (40 mA; lo recomendado es ~20 mA), `Diodo_Zener_1N4733` no tiene `maxCurrent` (≈0,18 A para 1 W), `Motor_TT_1-48` usa corriente de marcha (el pico de bloqueo es ~3 veces mayor, importa para el aviso de sobrecorriente), `Bombillo_9V_E10` 0,1 A y `Motor_DC_JGA25-370_encoder` 12 V/1 A son valores típicos por confirmar contra la pieza física (etiqueta/multímetro).

## Tras la revisión del 31-oct (tabla completa en `revision-fases-0-3.md`)

- Seis módulos con los headers a lo largo de z (A4988, TB6612FNG, TMC2208, Lector_microSD, DS3231, TCRT5000_x5_linea) se quedan `SIN HUELLA` con el exportador nuevo: girarlos en Blender o aceptar huellas giradas en `huella()`.
- Las patas (`Leg`) se clavan por la columna de la huella, no por su posición en el modelo (TO-92: 1,27 mm de desvío visual, como al abrirlas de verdad).
- Montajes guardados con la huella vieja pueden abrirse con piezas en huecos imposibles y avisar `PIN_A_MEDIAS`: sin probar.
- La App no usa `VisualVersion` ni `Measurement.SeveralBranches` de forma explícita (el texto «varias ramas» sale por `Measurement.Text`).

Preguntas para Daniel: ¿colisión de cuerpos entre piezas o solo huecos?; ¿rieles partidos elegibles por montaje (D-005)?; ¿se aprueba `Rodaje.Gpu` y cómo se distribuye?; ¿los dos equipos (RTX 3050 e Intel integrada) son criterio de la fase 2?; confirmar con el multímetro los pares internos del pulsador (D-004) y después corregir la descripción del INDICE de Blender y regenerar la biblioteca.

## Tras las rondas 0 y A (1-nov; cifras en `experimentos.md` §5-6, verificación en `CHANGELOG.md`)

- Tras B0 (`NearestHole` en O(1); `experimentos.md` §5) lo que pesa en cada edición ya no son las patas (`PinHoles` de las 20 piezas: 16 µs; `Fill`: 0,1 ms) sino las instantáneas JSON de deshacer (dos `Write` y un `Read`, ~1,7 ms). Los avisos y `GuideProgress` ya no van en el hilo que edita (C1) y `NetBuilder.PinsOf` indexa por red.
- LCD_1602, OLED y HC-SR501 (header debajo) no traen `asiento_mm`: el plástico del header queda 0,5 mm hundido; ponerlo en sus `.blend` como el ESP32 y regenerar la biblioteca.
- C3 (unido el 6-nov, D-008) ya escribe en `LiveSimulation` directo; quedan: el motor no gira su nodo `rotor` (efectos de `diseno.md` §5), el zumbador lleva un glifo que late en vez de los anillos animados y el pitido es `Console.Beep` (sin latencia garantizada; si suena mal, WASAPI o un módulo de audio).
- `DialogGate.cs`, `SettingsStore.cs`, `Controls.xaml`, `Typography.xaml` y `KeyboardShortcutHost.cs` son reescrituras «con el mismo patrón» con 73-91 % de líneas largas iguales a Rodaje; no se pueden enlazar tal cual. Daniel decide si ese parecido vale (pregunta 3 de `diseno.md` §6).
- Cifras: exe 9,9 → 11,4 MB y `dist\` 66,9 → 68,5 MB entre 0.2 y A6 (presupuesto 80 MB; D5 vigila). `CHANGELOG.md` «Inventario al 31-oct» es una foto fechada con cifras viejas.
- `ThemeResources.Brush`/`SolidColor` castean con `As<T>`: el cast directo de `externo/rodaje` rompe bajo Native AOT (allí funciona por otros usos de `SolidColorBrush`). No volver a copiarlo.
- Sin probar con ratón nada de A3-A6 (anchos y plegados persistentes, `DialogGate`, barra de título, barra de glifos, vistas): lista en `pruebas-a-mano.md`.

## Revisión de bloque B y B′ (codex, 1-nov)

Por gravedad; cada uno con su prueba que antes fallaba. Los arreglos del núcleo (codex), RB-App y RB-Esquema están unidos y verificados el 1-nov (`CHANGELOG.md`); quedan:


Preguntas nuevas para Daniel: al cambiar de modelo por valor, ¿basta compartir prefijo, modelo eléctrico y pines, o deben coincidir también límites, polaridad y familia (y pedir confirmación si cambian)?; ¿la separación de patas es libre o debe respetar el largo del alambre de cada pieza? (La de las medidas anotadas quedó decidida de forma provisional en C4: siguen a la pieza al renombrarla y se quitan al borrarla; `CHANGELOG.md`.)

## Tras las rondas B y B′ (verificador, 1-nov)

- Verificar con Claude el exe tras el recorte de edición 3D de RB: dos corridas de `--medir` con `edicion_ms` ≤ 2 ms (antes 2,30-2,33) y autoprueba con las mismas capturas del esquema. El Core ya difiere los trazados hasta consultar el esquema o guardar, mantiene el medio paso y mide 3,29/3,73 → 1,81/1,70 ms por edición al montar en Debug (`experimentos.md` §5); el punto queda pendiente hasta verificar el exe.
- Fps con animación de corriente 236 → 145-172 (`RebuildFlowMesh` 6-7 ms por cuadro tras B8; tope 60): si C3 lo empeora, tarea de recorte.
- `InspectorSection.xaml.cs` (B6) es el de Rodaje con miembros quitados (73 % de líneas iguales), como `SettingsStore` (94 %) y `Typography.xaml` (89 %): pregunta 3 de `diseno.md` §6.
- Fuente (decisión provisional en C5, pendiente de Daniel): el símbolo oculta los pines de red (L, N, PE) y rotula +V2 y −V2 a la izquierda; un cable que llegue a L, N o PE en 3D acaba en el esquema en el lado del rótulo (extremo por defecto de `PinPosition`). Si Daniel prefiere verlos, basta quitar `MainsPins` de `SymbolShapes`.
- De B0: lo que queda de cada edición en el hilo que edita son las instantáneas JSON de deshacer (~1,7 ms); los avisos van aparte desde C1.

## Revisión de bloque de las rondas 0 y A (codex, 1-nov)

Lo que queda tras C0-doc (`CHANGELOG.md`: documento, esquema, InfoBar, «Animar corriente» y clic/arrastre cerrados el 1-nov):

- En Esquema, el tiempo y el banco se refrescan con `Assembly.Painted`, que A6 apaga: la lectura se queda atrás mientras `LiveSimulation` avanza. Refrescar los datos de simulación con un temporizador propio, no con el render 3D.
- Docs (P3, para D6): «Sin publicar» del `CHANGELOG.md` repite el inventario de `diseno.md`; la regla de código compartido está en `CLAUDE.md`, `diseno.md` §3.10 y §6 a la vez (dejar la breve en `CLAUDE.md`, la tabla como autoridad y en §6 solo la decisión pendiente).

Preguntas nuevas para Daniel: el InfoBar lleva desde C0-doc una política provisional (`PendingNotifications`: un error o un aviso con botón no se pisa y los demás esperan por prioridad; las pistas sí se pisan y solo espera la última; un aviso del mismo título se actualiza a sí mismo; el avance de una acción larga tapa el aviso y al terminar lo devuelve si no se pisa): ¿vale, o prefiere reemplazo simple?; ¿Archivo › Nuevo deja la simulación pausada o sigue corriendo con el montaje nuevo?

## Límites conocidos

- B7: Preferencias › Atajos solo lista los atajos (la misma página que F1); cambiar teclas sigue pendiente (`diseno.md` §3.9, «Teclado (lista con rebind)»). Con el contraste alto de Windows activo manda el tema Alto contraste propio (negro, blanco y cian), no los colores exactos de la combinación elegida en Windows. La escala de la interfaz deja menús y diálogos al 100 % (como Rodaje).
- `GlbReader` ignora texturas e imágenes; `dist/Unicomp` arrastra DLL del Windows App SDK sin usar; el atlas de etiquetas tiene 256 celdas.
- La colisión entre piezas solo mira huecos de patas; la huella del exportador solo cubre patas y machos (módulos con header horizontal como el FC-51 se apoyan sin clavarse).
- Los bucks (OUT+ ajustable) no se simulan como fuente; las cadenas buck → ESP32 sí alimentan en cualquier orden desde la propagación en punto fijo (D-003); la autoprueba mide 12 V porque la biblioteca solo tiene `Fuente_12V_5A` (ahora también `Bateria_9V_clip`; el DHT11 y el LDR ya están en la biblioteca de Blender).
- El globo del aviso y el de la sonda (C4) se abren por `ToolTip.IsOpen` sin probar con ratón, y el de la sonda se cierra y reabre con cada valor nuevo mientras se simula (si parpadea, cambiar solo el contenido); la rejilla (G) es la del 3D, el esquema no la tiene; +/− y Ctrl+0 del teclado siguen sin acción; la corriente por cable es la del primer componente de su red (vale en serie, no en nudos); alternar el pulsador reconstruye el simulador (C y L a cero); «Arreglar» del LED sin resistencia mete la mínima calculada (`WarningFixes.MinimumSeriesOhms`, p. ej. 560 Ω a 12 V) pero sobre el cuerpo de la primera resistencia del catálogo — las bandas pintadas no casan con el valor si falta el modelo exacto — y no actúa si otra pieza comparte la tira del ánodo.
- El símbolo del pulsador dibuja 2 de sus 4 patas; «Abrir guía…» arranca en Documentos (con Guías instaladas e Inicio solo es para JSON propios).
- El baricentro del esquema solo actúa al colocar varios a la vez; mover un símbolo vuelve a trazar sus propios cables (los vértices movidos de esos cables se pierden; los de los demás no); el enrutado del esquema cruza cables si rodear cuesta más (coste por cruce, no prohibición) y dos cables del mismo pin pueden compartir tramo.
- En astables con BJT Newton no converge en algunos subpasos (se acepta).
