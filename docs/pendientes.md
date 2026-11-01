# Pendientes

Límites conocidos y hallazgos de revisión sin arreglar. Se quitan al cerrarlos; lo cerrado va a `CHANGELOG.md`.

## Tras la revisión del 31-oct (tabla completa en `revision-fases-0-3.md`)

- Seis módulos con los headers a lo largo de z (A4988, TB6612FNG, TMC2208, Lector_microSD, DS3231, TCRT5000_x5_linea) se quedan `SIN HUELLA` con el exportador nuevo: girarlos en Blender o aceptar huellas giradas en `huella()`.
- Las patas (`Leg`) se clavan por la columna de la huella, no por su posición en el modelo (TO-92: 1,27 mm de desvío visual, como al abrirlas de verdad).
- `SplitRails` (D-005) se guarda en `montaje.json` desde B5 (`CircuitViews.SetBoard`), pero no se elige en la app hasta B6.
- Montajes guardados con la huella vieja pueden abrirse con piezas en huecos imposibles y avisar `PIN_A_MEDIAS`: sin probar.
- La App no usa `VisualVersion` ni `Measurement.SeveralBranches` de forma explícita (el texto «varias ramas» sale por `Measurement.Text`).

Preguntas para Daniel: ¿colisión de cuerpos entre piezas o solo huecos?; ¿rieles partidos elegibles por montaje (D-005)?; ¿se aprueba `Rodaje.Gpu` y cómo se distribuye?; ¿los dos equipos (RTX 3050 e Intel integrada) son criterio de la fase 2?; confirmar con el multímetro los pares internos del pulsador (D-004) y después corregir la descripción del INDICE de Blender y regenerar la biblioteca.

## Tras las rondas 0 y A (1-nov; cifras en `experimentos.md` §5-6, verificación en `CHANGELOG.md`)

- **Antes de C1:** `Breadboard.NearestHole` recorre los 830 huecos por pata y `PinHoles` lo llama 120-200 veces por edición: 7-19 ms por edición con 20 piezas, lineal en patas. Pasarlo a O(1) (rejilla por coordenada) o cachear `PinHoles`.
- `guias/led-con-pulsador.json` coloca el pulsador con las patas 1-2 a 4,5 mm cruzando el canal: va girado 90° a caballo del canal (arreglar en C2 con `GuideValidator`).
- LCD_1602, OLED y HC-SR501 (header debajo) no traen `asiento_mm`: el plástico del header queda 0,5 mm hundido; ponerlo en sus `.blend` como el ESP32 y regenerar la biblioteca.
- `GuideProgress` se recalcula en cada lectura (0,44 ms con 20 piezas): cachear por `ElectricalVersion` en C2. C3 debe escribir en `LiveSimulation` directo y no por `CircuitViews.Edit` (lo caro es el camino de edición, no rearmar el MNA: 0,06 ms).
- `DialogGate.cs`, `SettingsStore.cs`, `Controls.xaml`, `Typography.xaml` y `KeyboardShortcutHost.cs` son reescrituras «con el mismo patrón» con 73-91 % de líneas largas iguales a Rodaje; no se pueden enlazar tal cual. Daniel decide si ese parecido vale (pregunta 3 de `diseno.md` §6).
- Cifras: exe 9,9 → 11,4 MB y `dist\` 66,9 → 68,5 MB entre 0.2 y A6 (presupuesto 80 MB; D5 vigila). `CHANGELOG.md` «Inventario al 31-oct» es una foto fechada con cifras viejas.
- `ThemeResources.Brush`/`SolidColor` castean con `As<T>`: el cast directo de `externo/rodaje` rompe bajo Native AOT (allí funciona por otros usos de `SolidColorBrush`). No volver a copiarlo.
- Sin probar con ratón nada de A3-A6 (anchos y plegados persistentes, `DialogGate`, barra de título, barra de glifos, vistas): lista en `pruebas-a-mano.md`.

## Revisión de bloque de las rondas 0 y A (codex, 1-nov): se arregla tras unir la ronda B

Por gravedad; cada uno con su prueba que antes fallaba.

- **P1 `MainWindow.Files.SaveAsync`** conserva la ruta, espera la miniatura y después guarda el `session.Views` vigente: si entre medias termina Nuevo u otra apertura, escribe el montaje nuevo sobre la ruta vieja. Serializar las operaciones de documento y comprobar la identidad del montaje tras cada `await` (`DialogGate` solo protege `ContentDialog`).
- `EditorSession.Reset` cambia `Views` pero no limpia la `SchematicSession` (selección por referencia textual, arrastres a medias): seleccionar R1, Nuevo y añadir otro R1 resucita la selección. Reinicio completo de `SchematicSession` al sustituir el montaje.
- En Esquema, el tiempo y el banco se refrescan con `Assembly.Painted`, que A6 apaga: la lectura se queda atrás mientras `LiveSimulation` avanza. Refrescar los datos de simulación con un temporizador propio, no con el render 3D.
- `WindowPlacement` acota la posición guardada al monitor donde nace la ventana y con su DPI: una ventana guardada en otro monitor vuelve al primero. Resolver primero el monitor de la posición guardada.
- `SceneRenderer.RenderToTexture`: si `drawScene()` lanza, no se llama a `End()` y el contexto D3D conserva el destino y la profundidad enlazados. Desenlazar en el `finally`.
- `App.OnLaunched` pisa el aviso de biblioteca ausente con el de `ajustes.json` dañado; y `MainWindow.Notifications` reemplaza siempre el aviso anterior aunque tenga acción pendiente. Política de cola (pregunta nueva para Daniel, abajo).
- «Animar corriente» solo toca `Assembly.AnimateFlow` (arranca en `false`) y nunca lee ni escribe `AppSettings.AnimateFlow` (vale `true`). Iniciar la vista desde los ajustes y guardar cada cambio.
- `CrashReporter` nombra los informes por milisegundo y escribe con reemplazo: dos errores seguidos comparten destino y temporal. Nombre único también para el temporal.
- Dos decisiones de «clic o arrastre»: `PointerGestures` recuerda `_dragged` al pasar el umbral y `EditorSession.ReleaseAt` solo mira la distancia final; orbitar desde el vacío y volver cerca del origen acaba en clic. Una sola decisión acumulativa en Core compartida con la cámara.
- Docs (P3, para D6): «Sin publicar» del `CHANGELOG.md` repite el inventario de `diseno.md`; la regla de código compartido está en `CLAUDE.md`, `diseno.md` §3.10 y §6 a la vez (dejar la breve en `CLAUDE.md`, la tabla como autoridad y en §6 solo la decisión pendiente).

Preguntas nuevas para Daniel: ¿qué conserva el InfoBar cuando llegan varios avisos (cola con prioridad para errores y avisos con acción, o reemplazo)?; ¿Archivo › Nuevo deja la simulación pausada o sigue corriendo con el montaje nuevo?

## Límites conocidos

- B7: Preferencias › Atajos solo lista los atajos (la misma página que F1); cambiar teclas sigue pendiente (`diseno.md` §3.9, «Teclado (lista con rebind)»). Velocidad, paso y sonido de Simulación se guardan pero los aplica C3. Con el contraste alto de Windows activo manda el tema Alto contraste propio (negro, blanco y cian), no los colores exactos de la combinación elegida en Windows. La escala de la interfaz deja menús y diálogos al 100 % (como Rodaje).
- `GlbReader` ignora texturas e imágenes; `dist/Unicomp` arrastra DLL del Windows App SDK sin usar; el atlas de etiquetas tiene 256 celdas.
- La colisión entre piezas solo mira huecos de patas; la huella del exportador solo cubre patas y machos (módulos con header horizontal como el FC-51 se apoyan sin clavarse).
- Los bucks (OUT+ ajustable) no se simulan como fuente; las cadenas buck → ESP32 solo alimentan si el buck va antes en la lista (D-003); la autoprueba mide 12 V porque la biblioteca solo tiene `Fuente_12V_5A`; DHT11 y LDR no están en la biblioteca de Blender.
- El clic en el icono de aviso selecciona la pieza pero no abre la pestaña Avisos (C1); el globo del aviso se abre por `ToolTip.IsOpen` sin probar con ratón; la rejilla (G) es la del 3D, el esquema no la tiene; +/− y Ctrl+0 del teclado siguen sin acción; la corriente por cable es la del primer componente de su red (vale en serie, no en nudos); alternar el pulsador reconstruye el simulador (C y L a cero); avisos y reconstrucción van en el hilo de la UI tras cada edición eléctrica (1,7 ms con 20 piezas, `experimentos.md` §5).
- La guía no exige el color del cable; el símbolo del pulsador dibuja 2 de sus 4 patas; «Abrir guía…» arranca en Documentos; `GuideProgress` se recalcula entero en cada `Refresh`.
- El baricentro del esquema solo actúa al colocar varios a la vez; `AutoLayoutSchematic` no evita cruces y mover un símbolo pierde los vértices movidos de sus cables.
- En astables con BJT Newton no converge en algunos subpasos (se acepta).
