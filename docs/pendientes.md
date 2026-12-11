# Pendientes

Lo que queda abierto, por tema. Cada punto se quita al cerrarlo y lo cerrado va a `CHANGELOG.md`. Lo que solo Daniel puede juzgar con el ratón está en `pruebas-a-mano.md`; lo que se deja para otra versión, en `plan.md` («Después»).

## Por arreglar

### Pendiente de medir

- **Primer cuadro tras un reinicio.** El arranque mide 0,39 s en caliente y 0,67 s con los archivos recién escritos (`experimentos.md` §9), dentro del presupuesto de 1 s; falta la cifra con la caché de disco vacía, que solo se consigue reiniciando: tras un reinicio, antes de abrir nada, `Unicomp.bat -Medir -SinPublicar` y anotar `primer_cuadro_ms` de `dist\medir.txt`.

### Prioridad alta: se ve en el primer minuto

1. ~~**Mano (H) y Nombres de pines (L) no hacen nada.** Botón, menú y tecla responden «Esta acción llega en una ronda posterior»: `mode.hand` y `view.pinLabels` están en `ShortcutCatalog` y no tienen caso en `MainWindow.Actions`. La casilla «Nombres de los pines al acercar (L)» de Preferencias › Lienzo guarda `ShowPinLabels` y nadie lo lee: los nombres salen siempre a menos de 12 cm.~~ Hecho el 9-dic (`1bacfa4`): modo Mano y botón de nombres de pines; falta el repaso con ratón.
2. ~~**«Mayús+arrastrar desplaza» no existe.** Lo dicen el paso 2 del recorrido inicial y la pista «Mover la cámara» (`OnboardingGuide`) y lo pide `diseno.md` §3.2, pero el 3D solo desplaza con el botón derecho o el central (`PointerGestures.Move`). Añadir el gesto o corregir los dos textos.~~ Hecho el 9-dic (`1bacfa4`): Mayús+arrastre desplaza; falta el repaso con ratón.
3. ~~**Archivo › Nuevo y Cerrar no pausan la simulación.** D-009 decidió que el montaje nuevo arranca quieto; `EditorSession.Clear` solo llama a `Live.Set` y el hilo sigue corriendo.~~ **Hecho:** `Clear` pasa por `Reset` → `Live.SetCatalog`, que pausa la simulación. Regresión: `PendingCleanupRegressionTests.Clear_pauses_a_running_simulation`.

### Prioridad media

4. ~~**Cambiar de modelo por valor no avisa de límites ni polaridad distintos.** D-009 pide hacer la sustitución avisando; `SetValue` y `ReplaceDefinition` solo dicen «(ahora Resistencia 1k)».~~ Hecho el 9-dic (`32167f3`): aviso al sustituir el modelo.
5. ~~**Nota caducada en Preferencias › Simulación:** «La simulación en vivo toma la velocidad, el paso y el sonido desde la ronda C3; hasta entonces se guardan». C3 está hecha: sobra.~~ **Hecho:** la nota de C3 ya no está en `PreferencesView.xaml`.
6. **Seis módulos sin huella.** A4988, TB6612FNG, TMC2208, Lector_microSD, DS3231 y TCRT5000_x5_linea tienen los headers a lo largo de z y el exportador los deja `SIN HUELLA`: girarlos en Blender o aceptar huellas giradas en `huella()`.
7. **LCD_1602, OLED y HC-SR501 sin `asiento_mm`** (header debajo): el plástico del header queda 0,5 mm hundido. Ponerlo en sus `.blend` como en el ESP32 y regenerar la biblioteca.
8. ~~**El globo de la sonda se cierra y reabre con cada valor nuevo** mientras se simula (`ToolTip.IsOpen`); si parpadea en la prueba a mano, cambiar solo el contenido.~~ **Hecho:** la sonda usa el globo del lienzo en `Assembly3DView`, cuyo contenido se actualiza sin reabrir `ToolTip.IsOpen`. El seguimiento con ratón sigue en `pruebas-a-mano.md`.

### Prioridad baja

9. Descripción del pulsador 6x6: corregir el INDICE de Blender (`D:\cosas uni\Modelado 3D`) para quitar el `description` que la pisa desde `electrico.json` (D-004) y regenerar la biblioteca.
10. Montajes guardados con la huella anterior al 31-oct pueden abrirse con piezas en huecos imposibles y avisar `PIN_A_MEDIAS`: sin probar.
11. `StartupSplash` y `FileDialogs` adaptan bloques de Rodaje (propios con el mismo patrón, `diseno.md` §3.10): si cambian allá, se ponen a la par a mano.
12. Rendimiento en la Intel integrada (30 fps con 20 piezas y 30 cables, criterio de la fase 2): sin medir; todas las cifras de `experimentos.md` son de la RTX 3050.

### Del repaso final D6 y de la revisión de bloque de la ronda C (11-nov)

13. ~~(Media) **«10k» en una resistencia vertical la cambia por el LDR.** El LDR y el termistor son `Resistor` de 10 kΩ con la huella de la resistencia vertical y `FindByValue` prefiere la misma huella: teclear «10k» en una `Resistencia_330_vertical` pone `LDR_GL5516`. La pregunta 16 dejó fuera la familia; «Arreglar» ya la distingue con un atajo (`WarningFixes.InsertResistor`, la familia más numerosa de la misma huella).~~ **Hecho:** `ComponentCatalog.Compatible` distingue resistencias fijas de LDR y NTC. Regresiones: `MouseReviewRegressionTests` y `PendingCleanupRegressionTests.Ten_k_on_the_exported_vertical_resistor_keeps_a_fixed_resistor` (entrada «10k», catálogo real).
14. ~~(Media) **El SPDT se despacha por id fijo.** `CircuitAnalysis` crea el `ChangeoverSwitch` solo si la pieza es `Interruptor_SPDT_SS12D00`: debería salir de un dato del catálogo (común y contactos en `electrico.json`).~~ Hecho el 9-dic (`32167f3`): `electrical.changeover` en `electrico.json`.
15. (Media) **Estructura de la alimentación entre módulos.** `ModuleBehaviors` vive en `Simulation` y conoce el catálogo: su sitio es `Sync`, junto a `CircuitAnalysis`. La tensión de salida ya tiene una sola autoridad (`ElectricalValues.OutputVolts`); falta lo mismo para quién alimenta a quién (hoy lo deciden por separado los `emitters` de `CircuitAnalysis.Simulation` y `WarningRules`).
16. (Baja) **Autoprueba de fondo sin mediana de cuadros.** Fuera de pantalla Windows baja el reloj de composición a ~10 Hz, así que la mediana de hueco entre cuadros de las miniaturas (≤ 40 ms) solo se exige con `--visible`; de fondo queda el peor hueco (≤ 250 ms). Para medir fluidez de verdad hay que correrla visible.
17. ~~(Baja) **Texto del LED quemado sin resistencia.** Con el LED directo a 12 V el aviso dice «D1: 180564,54 kA, máximo 20,00 mA» (la corriente del modelo exponencial en el paso en que se quema): acotarla o decir «muy por encima».~~ **Hecho:** `LedBurn.Message` dice «más de 1 A» por encima de ese umbral y conserva el máximo y la resistencia recomendada; regresión en `MouseReviewRegressionTests`.
18. (Baja) Metadatos por confirmar contra la pieza física (etiqueta o multímetro): `Motor_TT_1-48` usa corriente de marcha (el pico de bloqueo es ~3 veces mayor e importa para el aviso de sobrecorriente); `Bombillo_9V_E10` 0,1 A y `Motor_DC_JGA25-370_encoder` 12 V/1 A son valores típicos.

### De las pruebas de estudiante (11-nov)

22. (Baja) **Un lazo de fuentes ideales no simula.** Fuentes en lazo dejan la matriz singular: la simulación queda «sin converger» con las lecturas a cero (ya no NaN). A distinta tensión sale `FUENTES_ENFRENTADAS`; un lazo que cuadra (dos pilas en serie en paralelo con una fuente de su suma) no tiene aviso. Las fuentes iguales en paralelo sobre el mismo par de nodos ya simulan (15-nov: `CircuitAnalysis.Simulation` las funde en una, y la corriente que muestra cada una es la total). Opciones para el lazo: resistencia serie mínima en la fuente o un aviso propio.
23. (Baja) **El cable de una pata tapada nace dentro de su pieza.** Con el ESP32 de 30 pines en j30, las filas f-i quedan bajo la placa: el cable automático ya no cae en un hueco tapado y sale de la pata (p. ej. `U1.3V3` en la guía del potenciómetro), dibujado desde la superficie a través de la placa del propio ESP32. Decidir si debe nacer en lo alto del header.
24. ~~(Baja) **La autoprueba cuenta mal las miniaturas en frío justo tras publicar.** Una de dos pasadas seguidas falló con «150 miniaturas, 150 PNG, 141 pintadas» (`SelfTestThumbnailsAsync`): las que el catálogo pidió al abrirse terminan de pintarse entre el borrado de la caché y la toma de `Cache.Rendered`, y ya no cuentan. La segunda pasada, con el mismo exe, salió correcta. Esperar a que no quede ninguna petición en vuelo antes de contar.~~ **Hecho:** `SelfTestThumbnailsAsync` espera las peticiones del catálogo con `Task.WhenAll` antes de borrar la caché y tomar `Cache.Rendered`; avisa si vence el plazo.
25. ~~(Media) **Las dos tierras del ESP32 no están unidas por dentro.** `ESP32_DevKit_30P` (y habrá que mirar el de 38 pines) no trae `bonds` entre `GND` y `GND_2`: un montaje que lleva cada una a un riel de GND distinto y confía en la placa del micro para unirlos (la estación meteorológica) queda con dos tierras separadas. `StudentStationTests` puentea los rieles con un cable. Añadir el `bonds` en `build/electrico.json` y regenerar.~~ **Hecho:** `build/electrico.json` une las tierras del ESP32 de 30 y 38 pines y del NodeMCU; `CatalogJsonTests` comprueba sus redes con el catálogo exportado.
26. ~~(Media) **El esquema no resuelve un alias de pin.** `AutoLayoutSchematic.PinPosition` lanza «D1.anodo no existe» si un `circuit.wires` nombra el pin por su alias. Desde la app ya no entra (`CircuitViews.Connect` guarda el nombre de catálogo y el 3D lo trata como el mismo pin, `PinIdentity`), pero un `montaje.json` escrito a mano con alias falla al trazar el esquema. Pasar el pin por `PinIdentity` en `Schematic\`.~~ Hecho el 9-dic (`32167f3`): `PinIdentity` en las redes del esquema.
27. (Baja) **Una guía no dice cuántas placas necesita.** `suggestedHole` admite «2:j30», pero `guia.json` no declara sus placas: el alumno (o el montaje de partida) tiene que añadir la segunda, y «Validar guía…» compara con las placas del montaje abierto.
28. (Baja) **Altura de las piezas sueltas: falta confirmar en una captura en perspectiva.** `AutoPlace3D.OnTable` ya apoya la base en la mesa (y = −8,5 mm), con regresiones en `FreePlacementTests` y `MouseReviewRegressionTests`. Las capturas existentes `dist/autoprueba-placas.png` y `dist/autoprueba-placas-giradas.png` son cenitales y no permiten confirmar la altura; las perspectivas revisadas no muestran con claridad el apoyo de una pieza suelta en la rejilla. No se generó otra captura: este lote no abre la app.
29. (Baja) **Un montaje necesita al menos una protoboard** (`RemoveBoard` no quita la última): un proyecto solo de módulos unidos por Dupont lleva una placa vacía.
30. (Baja) **`InteractionTests.El_paso_y_la_velocidad_se_aplican` depende del reloj:** con la CPU ocupada por otra compilación falló una vez (`live.Slow`) y pasó al repetirla.

### De la revisión ucrev4 de Devin (22-nov: progreso, A1 y F7)

31. ~~(Baja) **Firmware de MicroPython:** `FirmwareStore.Find` calcula el SHA-256 de 1,7 MB en cada llamada (también al pintar el gestor, en el hilo de la interfaz) y dos `BuildFlashImage` a la vez pueden chocar en el mismo archivo: cachear la huella por tamaño y fecha y escribir la imagen por temporal con cerrojo.~~ Hecho el 9-dic (`475bd1c`): huella en caché e imagen con temporal y cerrojo.
32. (Baja) **Lente de las cámaras de A1:** `ViewPoint.FovOf` y `AddCameraFromView` toman `Sensor = 36` como alto; en Blender, con `sensor_fit AUTO`, es el ancho en encuadre apaisado (con 50 mm a 16:9 saldrían ~22,8° verticales y no ~39,6°). Comprobarlo con el exportador de E0 antes de cambiarlo.
33. (Baja) **Dos operaciones largas a la vez** (esfuerzos y Ctrl+R) se alternan en el InfoBar cada 400 ms y la primera en acabar lo esconde hasta el siguiente tic de la otra: una pila de operaciones en `ProgressPresenter`.
34. ~~(Baja) **Depurador:** cancelar tras el rearmado deja el gdbstub del micro abierto hasta el siguiente rearmado; si el micro deja de emularse al rearmar se esperan 2 × `OpenTimeout` y el error es genérico.~~ Hecho el 9-dic (`475bd1c`): la espera termina y el gdbstub se cierra al cancelar.

### Del cierre del 9-dic (API para agentes y unión de ramas)

35. (Hecho, 10-dic) **Las nueve pruebas que fallaban solas eran de las pruebas, no del producto.** Las 5 del LM358 llevaban `[Theory]` en vez de `[NgspiceTheory]` (interacción del merge 9f6d92c): sin ngspice se omiten como las demás, y `NgspiceBench` ya dice que falta ngspice en vez de «file name has not been provided». Las 4 de `EstacionFirmwareTests` buscaban carpetas de módulo con los nombres de antes del 25-nov (`modulo` / `modulo-scl` → `modulo-pre-scl` / `modulo`): pasan las 10. Queda sin comprobar el LM358 contra ngspice real (no está en este equipo).
36. (Hecho, 10-dic: autoprueba de fondo en verde con el exe republicado, sin fallos) **La autoprueba de ventana no terminó en verde el 9-dic.** El fallo de la Pico W (LED de la placa) era el catálogo de `dist` desfasado respecto de `build\electrico.json` y quedó arreglado (3a4f42e; `empaquetar.py` ya lo rechaza). Después cae en «Windows no dio la imagen de la ventana» (`WindowCapture.Client`), en un paso distinto cada vez y con Rodaje abierto a la vez: repetir con Rodaje cerrado. `distiblioteca` no se pudo regenerar con Blender (no está `D:\cosas uni\Modelado 3D`): se sincronizaron a mano `mcu` de la Pico y la Pico W y `changeover` del SPDT.
37. (Hecho, 10-dic) **`project.save` y el Guardar escriben de forma atómica**: temporal único al lado y `File.Replace`/`Move`; la política del agente (`AgentPolicy`, con los ajustes del momento en la ventana) se vuelve a mirar justo antes de escribir y de sustituir, también en `.unicompdir`; un «Guardar como» fallido vuelve a la ruta anterior. Riesgo: sustituir pide que nadie tenga el archivo abierto sin compartir (OneDrive, antivirus): probar a mano en una carpeta de OneDrive.
38. (Hecho, 10-dic, `a444492` y `069c3b8`) **API para agentes validada:** suite con `-warnaserror` en verde y `build\escenarios.ps1 -Puerta -Paralelo 1` con el exe publicado: 6/6 y sin informes en `fallos`. La puerta no abría porque el script escribía `AgentGate` en vez de `agentGate` (la app distingue mayúsculas y reescribía los ajustes de fábrica); de paso, el recorrido inicial ya no lee la ventana cerrada (COMException en `OfferTourAsync` al cerrar una app de fondo). Lo de abajo queda como historia:
    **Implementada (codex/uc38, 10-dic):** `export.report` comparte el modelo y el escritor HTML del menú; `project.new/open` con `dryRun` valida y describe la acción sin sustituir el documento ni escribir el proyecto; MCP por `--mcp --conectar` usa la puerta autenticada; `escenarios.ps1 -Puerta` lanza apps con `--fondo`, datos temporales y cierre por `Local\unicomp-cerrar-<hash>`. Añadidas pruebas del informe, ensayo sin cambios, MCP con puerta cerrada (`gate_closed`), reenvío MCP y los seis escenarios por tubería. No se acredita aún el cierre: el turno tenía trabajos esperando más de 40 min; faltan compilar con `-warnaserror`, pasar `FullyQualifiedName~Agent` y ejecutar `build\escenarios.ps1 -Puerta -Paralelo 1` con el exe actualizado. Ya existían el cierre por evento y el registro previo `start` (`log_failed` si falla).

## Comportamientos diferidos

Piezas que se colocan, se cablean y se alimentan como módulos inertes, pero cuyo comportamiento pide diseño propio. Los behaviors que sí se simulan están en `modelos.md`.

- **Sensores con estímulo:** DHT11, DHT22, HC-SR04, MPU6050, TCRT5000 y su placa x5, HC-SR501, FC-51, KY-003, VL53L0X, Joystick_KY-023. Falta la forma de dar el estímulo (distancia, luz, temperatura, imán) desde la app.
- **Pantallas y reloj:** LCD_1602 (paralelo e I2C), OLED_0.96, DS3231.
- **Servos y motores con driver:** Servo_SG90 y MG996R, 28BYJ-48 con su placa ULN2003, NEMA17, A4988, TMC2208, PCA9685 y el encoder del JGA25. El NEMA17_17HS4401 va por sus cuatro hilos (`A+`, `A-`, `B+`, `B-`, 17-nov); sus bobinas siguen sin estamparse en el MNA.
- **Teclados matriciales 4x4:** necesitan una forma de pulsar teclas en el 3D (pregunta 3).
- **Portafusibles_ATO_x4:** cuatro fusibles que comparten `IN`; pide un compuesto que no existe (el x1 sí se simula como fusible).
- **`IEC_C14_interruptor`:** exporta solo L, N y PE; el interruptor en serie con L de la pieza real es decorativo hasta reexportar el terminal conmutado.
- **Efectos de la simulación (D-008):** el motor no gira su nodo `rotor`, el zumbador lleva un glifo que late en vez de anillos animados y el pitido es `Console.Beep` (sin latencia garantizada; si suena mal, WASAPI o un módulo de audio: pregunta 6).
- **Cambiar teclas:** Preferencias › Atajos solo lista los atajos, la misma página que F1 (`diseno.md` §3.9, «Teclado (lista con rebind)»; `KeyCapture` de Rodaje es enlazable cuando se haga).
- **Pegar y duplicar en Montaje:** copiar, cortar, pegar y duplicar piezas solo existen en el esquema; en 3D, Ctrl+C copia la imagen.

## Límites conocidos

- **Edición.** Lo que queda de cada edición en el hilo que edita son las instantáneas JSON de deshacer (dos `Write` y un `Read`, ~1,7 ms con 20 piezas); avisos y `GuideProgress` van aparte desde C1.
- **Simulación.** Cualquier edición, y deshacer, rearma el simulador (t = 0, C y L a cero); solo pulsador, interruptor y potenciómetro actúan en caliente (D-008). La corriente de un cable es la del primer componente de su red: vale en serie, no en nudos. En astables con BJT Newton puede no converger en algún subpaso (se acepta; la barra de estado lo dice); el astable de dos BJT de `validacion-ngspice.md` sí converge en sus 2500 pasos. Cada nodo lleva una fuga `Gmin` = 1e-12 S a tierra (un nodo al aire no deja la matriz singular): las resistencias se garantizan al 1 % hasta 10 GΩ por rama; por encima la fuga carga el circuito, como ngspice con `rshunt=1e12`. Una fuente de más de unos 2000 V con semiconductores puede no converger (Newton avanza 10 V por vuelta, hasta 200).
- **Piezas y huecos.** La colisión solo mira huecos de patas, no cuerpos (D-009), y los vértices arrastrados de un cable no comprueban colisión con piezas (pregunta 4). La huella del exportador solo cubre patas y machos: los módulos con header horizontal como el FC-51 se apoyan sin clavarse. Las patas (`Leg`) se clavan por la columna de la huella, no por su posición en el modelo (TO-92: 1,27 mm de desvío visual, como al abrirlas de verdad).
- **Esquema.** No tiene rejilla: la tecla G es la del 3D. Solo el operacional doble de 8 patas se parte en canales (un cuádruple o un sencillo salen como caja). Las masas y flechas de alimentación no se seleccionan: un clic sobre una selecciona la conexión de ese pin a su red (Supr la quita). El PNG del esquema sale del lienzo, así que hay que tener el esquema a la vista y lleva el fondo del tema. La tensión de una red se rotula junto a su tramo más largo, sin comprobar que no pise otro texto. Las etiquetas de red se nombran por el pin del micro o por el riel; una red sin nombre sale como `N<número>`. La fuente oculta L, N y PE y rotula +V2 y −V2 a la izquierda; un cable que llegue a L, N o PE en 3D acaba en el esquema en el lado del rótulo (pregunta 2). El baricentro solo actúa al colocar varios símbolos a la vez. Mover un símbolo vuelve a trazar sus propios cables (pierden los vértices movidos; los de los demás no). El enrutado cruza cables si rodear cuesta más (coste por cruce, no prohibición) y dos cables del mismo pin pueden compartir tramo. `Ctrl+0` (zoom 100 %) solo actúa aquí; en Montaje, `F` encuadra.
- **Avisos.** «Arreglar» del LED sin resistencia no actúa si otra pieza comparte la tira del pin del aviso: pide mover el LED a una tira libre.
- **Catálogo.** El límite por pin del ESP32 (20 mA recomendados) solo sale en la ficha y en la descripción: los GPIO no se simulan y `ElectricalSpec` tiene un solo umbral, sin sitio para el máximo absoluto (40 mA).
- **Globos.** El del aviso y el de la sonda se abren por `ToolTip.IsOpen`, sin probar con ratón.
- **Tema y escala.** Con el contraste alto de Windows activo manda el tema Alto contraste propio (negro, blanco y cian), no los colores exactos de la combinación elegida en Windows. La escala de la interfaz deja menús y diálogos al 100 % (como Rodaje).
- **Render y peso.** `GlbReader` ignora texturas e imágenes (las serigrafías salen en color plano); el atlas de etiquetas tiene 160 celdas (10 × 16); `dist\Unicomp` arrastra DLL del Windows App SDK sin usar.
- **Guías.** «Abrir guía…» es para JSON propios y recuerda su carpeta; las de serie están en Inicio y en Guía › Guías instaladas.

## Preguntas para Daniel

La única lista. Se avanza con la opción de la tercera columna. D-009 (6-nov, «escoja la opción recomendada en todas») cerró las que entonces estaban planteadas; las nueve de `diseno.md` §6 conservan su número porque otros documentos las citan.

| N.º | Pregunta | Opción con la que se avanzó | Estado |
|---|---|---|---|
| 1 | Pulsador 6x6: ¿qué patas une por dentro tu pieza? (multímetro) | 1-3 y 2-4, las separadas 6,5 mm, como la hoja del Omron B3F (D-004); por eso la guía «LED con pulsador» lo clava girado 90° | **Abierta** (es un hecho, no un criterio). Si sale lo contrario se invierte `bonds`; confirmado, se cierra el punto 9 de «Por arreglar» |
| 2 | Fuente en el esquema: ¿se ven los pines de red L, N y PE? | Ocultos; +V2 y −V2 rotulados a la izquierda (C5). Mostrarlos es quitar `MainsPins` de `SymbolShapes` | **Abierta** |
| 3 | Teclados matriciales 4x4: ¿cómo se pulsa una tecla en el 3D? | Recomendada: clic mantenido sobre la tecla, como el pulsador. Hoy no tienen comportamiento | **Abierta** |
| 4 | Vértices de cable arrastrados: ¿deben esquivar las piezas? | No se valida: el doblez queda donde se suelta | **Abierta** |
| 5 | Medidas anotadas cuando cambia la pieza de una punta | Siguen a la pieza al renombrarla y se quitan al borrarla; las de hueco a hueco se quedan (C4) | **Abierta** |
| 6 | Pitido del zumbador: ¿vale `Console.Beep`? | `Console.Beep` en hilo propio, apagado por defecto | **Abierta** (se oye en `pruebas-a-mano.md`, «Zumbador y sonido») |
| 7 | Rendimiento: ¿la Intel integrada del aula es criterio además de la RTX 3050? | Sí, 30 fps, como dice la fase 2 de `plan.md` | **Abierta**: falta medirla |
| 8 | Alcance: ¿solo electrónica o también la mecánica del chasis? | Solo electrónica en v1 | **Abierta** |
| 9 | Micro: ¿reglas guionadas, emulador AVR o nada? ¿En la carrera usan ESP32 o Arduino Uno? | Guionado con monitor serie, en «Después»; hoy el micro solo alimenta (D-003) | **Abierta** |
| 10 | Público: ¿compañeros con portátil de aula o público general? Fija GPU mínima e idioma | Compañeros de la carrera, en español | **Abierta** |
| 11 | Publicar binarios: ¿se consulta la convivencia de la GPLv3 con los términos del Windows App SDK? | Publicar primero solo el código (`legal.md`) | **Abierta** |
| 19 | Módulo `PC817_x2`: ¿cómo está cableado por dentro el tuyo? (resistencia de entrada, a qué pin va el LED, si la salida lleva pull-up a `+12` o es colector abierto) | Por canal, 68 Ω + LED de 1,15 V a la entrada y salida que drena a GND con ~80 Ω, sin pull-up (`modelos.md`, `optocoupler`) | **Abierta** (es un hecho: foto de la placa o multímetro) |
| 20 | `Interruptor_fusible_KCD11`: ¿el interruptor es de 6 A y el fusible de 3 A? | `maxCurrent` 6 A; el fusible mini de 3 A de la descripción no se simula ni limita | **Abierta**. Si manda el fusible, el límite baja a 3 A o la pieza pasa a ser interruptor + fusible |
| 21 | Módulos de varios canales (RGB, display, L293D, PC817 ×2): ¿qué corriente enseña «I» en el inspector? | La que publica el elemento del módulo; los avisos ya van por canal (`CircuitWarning.PinId`) | **Abierta**. Opciones: el canal peor, la suma de la alimentación o una línea por canal |
| 22 | Un cable en una tira que comparten dos patas: al mover en 3D una de las piezas, ¿el cable se va con ella? | Solo si es suyo (15-nov, rama `estacion/montaje`; antes seguía siempre a la pieza movida y recableaba en silencio): el cable nacido de una conexión sigue a las piezas de esa conexión, y el tendido a mano sigue a la pata solo si en la tira no queda la pata de otra pieza; lo demás se queda en la tira. La pieza que se va pierde esas uniones y se avisa («Al mover R1 se soltó la conexión R1.2 → R2.1: lo que queda en la tira no se va con la pieza»); deshacer lo devuelve (`CircuitViews.Settle` y `Move`, `SharedStripTests`) | **Decidida por encargo**, a confirmar por Daniel con el ratón. La alternativa descartada: que siga siempre a la pieza movida |
| §6.1 | Acento | Verde protoboard `#3DAA6B` propio | Cerrada (D-009) |
| §6.2 | Bandas de las resistencias | Mallas `_Banda0..3` del GLB teñidas con el valor; no hizo falta reexportar | Cerrada (D-009) |
| §6.3 | Código compartido con Rodaje | Submódulo `externo/rodaje`: se enlaza lo autónomo y lo demás se escribe propio con el mismo patrón. La lista de archivos es la tabla de `diseno.md` §3.10 | Cerrada (D-009). Queda sacar `Rodaje.Shell` y `Rodaje.Gpu` a paquete al cerrar la fase 4 |
| §6.4 | Patas y módulos de header lateral | Regla única «cuerpo a 2 mm» y módulo apoyado por la base de su caja | Cerrada (D-009) |
| §6.5 | Informe | HTML autocontenido; el PDF lo imprime el navegador | Cerrada (D-009) |
| §6.6 | Guías de serie | Las 4 que hay; más cuando un profesor las pida | Cerrada (D-009) |
| §6.7 | Motor | MNA propio en la 1.0; ngspice como módulo aparte después (D-007) | Cerrada (D-009) |
| §6.8 | MATLAB | Primero exportar netlist SPICE y medidas CSV; co-simulación solo si un profesor la pide | Cerrada (D-009) |
| §6.9 | Separación de patas | Por instancia, con la del catálogo por defecto | Cerrada (D-009) |
| 12 | Largo de las patas | Separación libre, sin atarla al largo del alambre de la pieza | Cerrada (D-009) |
| 13 | Colisión de cuerpos entre piezas | Solo huecos de patas; cuerpos en «Después» | Cerrada (D-009) |
| 14 | Rieles partidos (D-005) | Elegibles por montaje con la casilla del inspector; continuos por defecto | Cerrada (D-009) |
| 15 | `Rodaje.Gpu` (D-002) | Copia mínima propia en `Unicomp.App/Gpu`; paquete al cerrar la fase 4 | Cerrada (D-009) |
| 16 | Cambio de modelo por valor | Basta compartir prefijo, modelo eléctrico y pines; se avisa si cambian límites o polaridad | Cerrada (D-009); el aviso falta (punto 4 de «Por arreglar») |
| 17 | InfoBar | Política de `PendingNotifications`: un error o un aviso con botón no se pisa, las pistas sí | Cerrada (D-009) |
| 18 | Archivo › Nuevo con la simulación corriendo | Pausa: el montaje nuevo arranca quieto | Cerrada (D-009); falta hacerlo (punto 3 de «Por arreglar») |
