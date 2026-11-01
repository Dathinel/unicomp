# Pendientes

Límites conocidos y hallazgos de revisión sin arreglar. Se quitan al cerrarlos; lo cerrado va a `CHANGELOG.md`.

## Tras la revisión del 31-oct (tabla completa en `revision-fases-0-3.md`)

- Seis módulos con los headers a lo largo de z (A4988, TB6612FNG, TMC2208, Lector_microSD, DS3231, TCRT5000_x5_linea) se quedan `SIN HUELLA` con el exportador nuevo: girarlos en Blender o aceptar huellas giradas en `huella()`.
- Las patas (`Leg`) se clavan por la columna de la huella, no por su posición en el modelo (TO-92: 1,27 mm de desvío visual, como al abrirlas de verdad).
- Montajes guardados con la huella vieja pueden abrirse con piezas en huecos imposibles y avisar `PIN_A_MEDIAS`: sin probar.
- La App no usa `VisualVersion` ni `Measurement.SeveralBranches` de forma explícita (el texto «varias ramas» sale por `Measurement.Text`).

Preguntas para Daniel: ¿colisión de cuerpos entre piezas o solo huecos?; ¿rieles partidos elegibles por montaje (D-005)?; ¿se aprueba `Rodaje.Gpu` y cómo se distribuye?; ¿los dos equipos (RTX 3050 e Intel integrada) son criterio de la fase 2?; confirmar con el multímetro los pares internos del pulsador (D-004) y después corregir la descripción del INDICE de Blender y regenerar la biblioteca.

## Tras las rondas 0 y A (1-nov; cifras en `experimentos.md` §5-6, verificación en `CHANGELOG.md`)

- Tras B0 (`NearestHole` en O(1); `experimentos.md` §5) lo que pesa en cada edición ya no son las patas (`PinHoles` de las 20 piezas: 16 µs; `Fill`: 0,1 ms) sino las instantáneas JSON de deshacer (dos `Write` y un `Read`, ~1,7 ms) y, en los avisos con `Layout3D`, la comprobación de colores: `NetBuilder.PinsOf` por cada cable recorre todos los pines con claves de texto (~1 ms con 30 cables; para C1).
- `guias/led-con-pulsador.json` coloca el pulsador con las patas 1-2 a 4,5 mm cruzando el canal: va girado 90° a caballo del canal (arreglar en C2 con `GuideValidator`).
- LCD_1602, OLED y HC-SR501 (header debajo) no traen `asiento_mm`: el plástico del header queda 0,5 mm hundido; ponerlo en sus `.blend` como el ESP32 y regenerar la biblioteca.
- `GuideProgress` se recalcula en cada lectura (0,44 ms con 20 piezas): cachear por `ElectricalVersion` en C2. C3 debe escribir en `LiveSimulation` directo y no por `CircuitViews.Edit` (lo caro es el camino de edición, no rearmar el MNA: 0,06 ms).
- `DialogGate.cs`, `SettingsStore.cs`, `Controls.xaml`, `Typography.xaml` y `KeyboardShortcutHost.cs` son reescrituras «con el mismo patrón» con 73-91 % de líneas largas iguales a Rodaje; no se pueden enlazar tal cual. Daniel decide si ese parecido vale (pregunta 3 de `diseno.md` §6).
- Cifras: exe 9,9 → 11,4 MB y `dist\` 66,9 → 68,5 MB entre 0.2 y A6 (presupuesto 80 MB; D5 vigila). `CHANGELOG.md` «Inventario al 31-oct» es una foto fechada con cifras viejas.
- `ThemeResources.Brush`/`SolidColor` castean con `As<T>`: el cast directo de `externo/rodaje` rompe bajo Native AOT (allí funciona por otros usos de `SolidColorBrush`). No volver a copiarlo.
- Sin probar con ratón nada de A3-A6 (anchos y plegados persistentes, `DialogGate`, barra de título, barra de glifos, vistas): lista en `pruebas-a-mano.md`.

## Revisión de bloque B y B′ (codex, 1-nov)

Por gravedad; cada uno con su prueba que antes fallaba. «En marcha» = repartido el 1-nov (codex en Core; agentes RB-App y RB-Esquema en la App y el esquema).

- **P1 `MainWindow.Autosave`:** tras ofrecer una copia recuperable, editar y esperar al temporizador sobrescribe esa copia antes de Recuperar/Descartar. Conservar aparte la copia pendiente. *En marcha (RB-App).*
- **P1 `CircuitViews.Swap`/`Plug`:** cambiar de modelo con otra huella deja el cable del esquema en el hueco anterior y no comprueba ocupación (puede cortocircuitar). Capturar los huecos con la definición vieja y validar la colocación antes de sustituir. *En marcha (codex).*
- `AutoPlace3D` entrega a `WireRoute` la punta enterrada de la pata: los cables pin a pin nacen bajo la placa. *En marcha (codex).*
- `EditorSession` agarra la pata por la punta enterrada (1,5 mm): en perspectiva no se coge. Detectar el tramo visible y `LegMesh`. *En marcha (codex).*
- Recolorear un cable (y deshacer) solo sube `VisualVersion`: `COLOR_CABLE` no se recalcula. *En marcha (codex).*
- Inspector: Valor con varias piezas de magnitud distinta aplica «1k» a una resistencia y a un condensador. *En marcha (RB-App).*
- `OccupancyGrid`: los pines fraccionarios de la fuente (−V2, L, N) caen en la misma celda y pueden dar tramos diagonales. *En marcha (RB-Esquema).*
- `ThumbnailCache` ~73: si falla la escritura, la petición queda en `_pending` sin completar. `Assembly3DView.MeshFor` reutiliza la malla GPU por id: un GLB regenerado puede guardar la miniatura vieja con el hash nuevo. **Tras unir la rama de agy** (toca los mismos archivos).
- Preferencias no reprograma el temporizador del autoguardado; Nuevo ignora `DefaultBoard`; el alto contraste de Windows no reaplica el tema; el inspector no lista `Unplaced` con «Colocar» por referencia. *En marcha (RB-App).*
- Estructura: la compatibilidad de modelos está duplicada entre `InspectorFields` y `ComponentDefinition.FindByValue` (*en marcha, RB-App*); el ciclo de recuperación (ruta, versiones, copia pendiente) vive repartido entre parciales de `MainWindow` sin pruebas: servicio de documento sin WinUI (tarea para C o D6).
- Docs: dos listas activas de pruebas a mano para B/B′ con frases caducadas; `diseno.md` §4 describe como «Falta» lo ya hecho. *En marcha (RB-Esquema).*

Preguntas nuevas para Daniel: al cambiar de modelo por valor, ¿basta compartir prefijo, modelo eléctrico y pines, o deben coincidir también límites, polaridad y familia (y pedir confirmación si cambian)?; ¿la separación de patas es libre o debe respetar el largo del alambre de cada pieza?; ¿una medida anotada sigue a la pieza al renombrarla o borrarla, o conserva los nombres históricos?

## Tras las rondas B y B′ (verificador, 1-nov)

- Miniaturas en frío (B2): el cuadro más largo llega a 102-106 ms (10 fps) en el primer lote, seguramente por coincidir con la subida de las mallas (313 ms tras publicar); el «Terminado» pedía no bajar de 30 fps. En marcha con agy: esperar las mallas o acotar el lote por tiempo real.
- Autoprueba del tema (B7): `WindowCapture` copia la pantalla y la captura de Claro falla si otra ventana tapa la de Unicomp (1 de 3 corridas). En marcha con agy: traer la ventana al frente o `PrintWindow`.
- B10 solo está cubierto en Core: el InfoBar «N piezas sin sitio» con «Colocar U2» y el fantasma no pasan por la autoprueba. En marcha con agy.
- Cifras que bajaron sin salirse del presupuesto: edición 0,65 → 1,48 ms (B8 ruta con cajas y B10 `Fill` idempotente; tope 2 ms) y fps con animación de corriente 236 → 143 (`RebuildFlowMesh` 6,9 ms por cuadro tras B8; tope 60). Si C3 las empeora, tarea de recorte.
- `InspectorSection.xaml.cs` (B6) es el de Rodaje con miembros quitados (73 % de líneas iguales), como `SettingsStore` (94 %) y `Typography.xaml` (89 %): pregunta 3 de `diseno.md` §6.
- Tras el arreglo del símbolo de la fuente (los siete pines tienen extremo), los cinco sin usar (+V2, −V2, L, N, PE) salen como puntos en columna a la izquierda del símbolo: decidir si se ocultan los de red (L, N, PE) o se rotulan. Pregunta para Daniel.
- De B0: lo que queda de cada edición ya no son las patas sino las instantáneas JSON de deshacer (~1,7 ms) y `NetBuilder.PinsOf` por cable en los avisos con `Layout3D` (~1 ms con 30 cables): para C1.

## Revisión de bloque de las rondas 0 y A (codex, 1-nov): se arregla tras unir la ronda B

Por gravedad; cada uno con su prueba que antes fallaba.

- **P1 `MainWindow.Files.SaveAsync`** conserva la ruta, espera la miniatura y después guarda el `session.Views` vigente: si entre medias termina Nuevo u otra apertura, escribe el montaje nuevo sobre la ruta vieja. Serializar las operaciones de documento y comprobar la identidad del montaje tras cada `await` (`DialogGate` solo protege `ContentDialog`).
- `EditorSession.Reset` cambia `Views` pero no limpia la `SchematicSession` (selección por referencia textual, arrastres a medias): seleccionar R1, Nuevo y añadir otro R1 resucita la selección. Reinicio completo de `SchematicSession` al sustituir el montaje.
- En Esquema, el tiempo y el banco se refrescan con `Assembly.Painted`, que A6 apaga: la lectura se queda atrás mientras `LiveSimulation` avanza. Refrescar los datos de simulación con un temporizador propio, no con el render 3D.
- `App.OnLaunched` pisa el aviso de biblioteca ausente con el de `ajustes.json` dañado; y `MainWindow.Notifications` reemplaza siempre el aviso anterior aunque tenga acción pendiente. Política de cola (pregunta nueva para Daniel, abajo).
- «Animar corriente» solo toca `Assembly.AnimateFlow` (arranca en `false`) y nunca lee ni escribe `AppSettings.AnimateFlow` (vale `true`). Iniciar la vista desde los ajustes y guardar cada cambio.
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
- El baricentro del esquema solo actúa al colocar varios a la vez; mover un símbolo vuelve a trazar sus propios cables (los vértices movidos de esos cables se pierden; los de los demás no); el enrutado del esquema cruza cables si rodear cuesta más (coste por cruce, no prohibición) y dos cables del mismo pin pueden compartir tramo.
- En astables con BJT Newton no converge en algunos subpasos (se acepta).
