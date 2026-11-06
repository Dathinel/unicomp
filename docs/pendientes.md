# Pendientes

Límites conocidos y hallazgos de revisión sin arreglar. Se quitan al cerrarlos; lo cerrado va a `CHANGELOG.md`.

## Tras la revisión del 31-oct (tabla completa en `revision-fases-0-3.md`)

- Seis módulos con los headers a lo largo de z (A4988, TB6612FNG, TMC2208, Lector_microSD, DS3231, TCRT5000_x5_linea) se quedan `SIN HUELLA` con el exportador nuevo: girarlos en Blender o aceptar huellas giradas en `huella()`.
- Las patas (`Leg`) se clavan por la columna de la huella, no por su posición en el modelo (TO-92: 1,27 mm de desvío visual, como al abrirlas de verdad).
- Montajes guardados con la huella vieja pueden abrirse con piezas en huecos imposibles y avisar `PIN_A_MEDIAS`: sin probar.
- La App no usa `VisualVersion` ni `Measurement.SeveralBranches` de forma explícita (el texto «varias ramas» sale por `Measurement.Text`).

Preguntas para Daniel: ¿colisión de cuerpos entre piezas o solo huecos?; ¿rieles partidos elegibles por montaje (D-005)?; ¿se aprueba `Rodaje.Gpu` y cómo se distribuye?; ¿los dos equipos (RTX 3050 e Intel integrada) son criterio de la fase 2?; confirmar con el multímetro los pares internos del pulsador (D-004) y después corregir la descripción del INDICE de Blender y regenerar la biblioteca.

## Tras las rondas 0 y A (1-nov; cifras en `experimentos.md` §5-6, verificación en `CHANGELOG.md`)

- Tras B0 (`NearestHole` en O(1); `experimentos.md` §5) lo que pesa en cada edición ya no son las patas (`PinHoles` de las 20 piezas: 16 µs; `Fill`: 0,1 ms) sino las instantáneas JSON de deshacer (dos `Write` y un `Read`, ~1,7 ms). Los avisos y `GuideProgress` ya no van en el hilo que edita (C1) y `NetBuilder.PinsOf` indexa por red.
- `guias/led-con-pulsador.json` coloca el pulsador con las patas 1-2 a 4,5 mm cruzando el canal: va girado 90° a caballo del canal (arreglar en C2 con `GuideValidator`).
- LCD_1602, OLED y HC-SR501 (header debajo) no traen `asiento_mm`: el plástico del header queda 0,5 mm hundido; ponerlo en sus `.blend` como el ESP32 y regenerar la biblioteca.
- C3 debe escribir en `LiveSimulation` directo y no por `CircuitViews.Edit` (lo caro es el camino de edición, no rearmar el MNA: 0,06 ms).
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

- B7: Preferencias › Atajos solo lista los atajos (la misma página que F1); cambiar teclas sigue pendiente (`diseno.md` §3.9, «Teclado (lista con rebind)»). Velocidad, paso y sonido de Simulación se guardan pero los aplica C3. Con el contraste alto de Windows activo manda el tema Alto contraste propio (negro, blanco y cian), no los colores exactos de la combinación elegida en Windows. La escala de la interfaz deja menús y diálogos al 100 % (como Rodaje).
- `GlbReader` ignora texturas e imágenes; `dist/Unicomp` arrastra DLL del Windows App SDK sin usar; el atlas de etiquetas tiene 256 celdas.
- La colisión entre piezas solo mira huecos de patas; la huella del exportador solo cubre patas y machos (módulos con header horizontal como el FC-51 se apoyan sin clavarse).
- Los bucks (OUT+ ajustable) no se simulan como fuente; las cadenas buck → ESP32 solo alimentan si el buck va antes en la lista (D-003); la autoprueba mide 12 V porque la biblioteca solo tiene `Fuente_12V_5A` (ahora también `Bateria_9V_clip`; el DHT11 y el LDR ya están en la biblioteca de Blender).
- El globo del aviso y el de la sonda (C4) se abren por `ToolTip.IsOpen` sin probar con ratón, y el de la sonda se cierra y reabre con cada valor nuevo mientras se simula (si parpadea, cambiar solo el contenido); la rejilla (G) es la del 3D, el esquema no la tiene; +/− y Ctrl+0 del teclado siguen sin acción; la corriente por cable es la del primer componente de su red (vale en serie, no en nudos); alternar el pulsador reconstruye el simulador (C y L a cero); «Arreglar» del LED sin resistencia pone siempre 220 Ω (con la fuente de 12 V de la biblioteca el LED queda en sobrecarga: la resistencia calculada es de C3) y no actúa si otra pieza comparte la tira del ánodo.
- La guía no exige el color del cable; el símbolo del pulsador dibuja 2 de sus 4 patas; «Abrir guía…» arranca en Documentos.
- El baricentro del esquema solo actúa al colocar varios a la vez; mover un símbolo vuelve a trazar sus propios cables (los vértices movidos de esos cables se pierden; los de los demás no); el enrutado del esquema cruza cables si rodear cuesta más (coste por cruce, no prohibición) y dos cables del mismo pin pueden compartir tramo.
- En astables con BJT Newton no converge en algunos subpasos (se acepta).

## Ideas apuntadas (sin compromiso)

- Mapa del campus UMNG (vía Cajicá) con salones y zonas marcadas como fondo o contexto de la app: necesita referencia cartográfica. Camino sin fotos: trazados de edificios desde OpenStreetMap + corrección manual de nombres; o un mapa esquemático inventado pero coherente (Aulas A/B/C, Cafetería, Auditorio).
