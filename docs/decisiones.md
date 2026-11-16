# Decisiones

Una por número; no se borran, se marcan superadas.

## D-001 (31-oct): modelo bilateral con el `Circuit` como única fuente de verdad

- **Qué:** el `Circuit` (componentes con sus pines, redes y cables lógicos pin→pin) es el único dato de verdad. El 3D (`Layout3D`: posición y rotación en la protoboard, ruta de cada cable) y el esquema (`Schematic`: posición de cada símbolo y segmentos de cada cable) son dos vistas del mismo `Circuit`.
- **Cómo:** editar en cualquiera de las dos pasa por `Sync/CircuitViews`, que actualiza el `Circuit` y hace que la otra vista rellene sola lo que le falte (`AutoPlace3D`, `AutoLayoutSchematic`) sin mover lo que ya tenía. Desde el 3D manda lo físico: un cable lógico sin unión física (protoboard + cables) se quita. Desde el esquema manda el `Circuit` y el 3D lo realiza.
- **Por qué:** es lo que pidió Daniel (hacer un esquema y pasarlo a 3D, o montar en 3D y sacar el esquema) sin dos modelos que se desincronicen. Deshacer/rehacer sale gratis por instantáneas de `montaje.json`.
- **Coste:** cada edición nueva tiene que entrar por `CircuitViews`; una vista nunca escribe en la otra.

## D-002 (31-oct): stack confirmado por los experimentos de la fase 0

- **Interfaz y 3D:** WinUI 3 sin empaquetar + Direct3D 11 por TerraFX.Interop.Windows en un `SwapChainPanel`, Native AOT. Exe propio de ~4 MB; la carpeta pesa lo que el Windows App SDK (~60 MB). 0 advertencias de recorte ni de AOT con `CsWinRTAotWarningLevel` 2.
- **Modelos:** GLB exportado desde Blender por colección (`build/exportar-biblioteca.py`) con pines, anclas y pivotes en `extras`, y un lector GLB propio (`Geometry/GlbReader`, ~200 líneas, JSON con generador de fuente). Sin SharpGLTF ni reflexión.
- **Cálculo:** análisis nodal modificado propio (`Simulation/`): Newton-Raphson, LU densa con pivoteo, Euler hacia atrás o trapezoidal, modelos R/C/L, fuentes, diodo/LED, BJT, MOSFET nivel 1, relé, motor DC. Sin ngspice ni SpiceSharp.
- **Descartado:** Veldrid, Silk.NET, Stride, Evergine, Godot/Unity, WebView2 + three.js (razones en `plan.md`).
- **Pendiente de Daniel:** sacar `GpuDevice`/`CompositionSwapChain`/`ShaderCompiler` a un paquete `Rodaje.Gpu` compartido con Rodaje (regla de código compartido de la raíz). Mientras tanto la App lleva su copia mínima propia.

## D-003 (31-oct): un módulo o micro solo alimenta si su entrada cuelga de una fuente

- **Qué:** en `CircuitAnalysis.Simulation`, de los componentes sin modelo eléctrico propio (`Module`, `Microcontroller`…) solo se convierten en fuente los pines `PowerOut` con `nominalVoltage`, y solo si alguno de sus pines `PowerIn` (el `VIN` del ESP32) está en una red ya alimentada por un `Supply` (o por otro `PowerOut` ya activado). Un componente sin pines `PowerIn` sigue alimentando siempre.
- **Por qué:** pregunta de la revisión de Codex (31-oct): el ESP32 daba 3,3 V sin nada enchufado. Un estudiante tiene que alimentar la placa; si no, el LED de su montaje no enciende y el aviso de «sin alimentación» tiene sentido. No se modela alimentación externa implícita (USB): la biblioteca no tiene pin USB, así que el `VIN` hace de entrada.
- **Coste:** superado (1-nov): la propagación de alimentados se resuelve en punto fijo acotado, así las cadenas (buck → ESP32) funcionan en cualquier orden de la lista. Pruebas: `El_esp32_solo_da_3_3_V_si_su_vin_cuelga_de_una_fuente` y `Fuente_con_dos_salidas_alimenta_las_dos_y_el_emisor_en_cascada_tambien`; el extracto `tests/Datos/catalogo.json` lleva ahora la `Fuente_12V_5A` real del exportador.

## D-004 (31-oct): el pulsador 6x6 une por dentro las patas 1-3 y 2-4 (las separadas 6,5 mm)

- **Qué:** `build/electrico.json` se queda como está (`bonds` `[["1","3"],["2","4"]]`). La descripción del catálogo de Blender («los pares 1-2 y 3-4 (misma x) están unidos internamente [inferido de Omron B3F — confirmar con multímetro]») se da por errónea: en el Omron B3F los pines unidos por dentro son los separados 6,5 mm (en el modelo, 1-3 y 2-4 van a 6,5 mm en x; 1-2 y 3-4 a 4,5 mm en y) y el contacto cierra entre los de 4,5 mm. Así es como lo usan la guía `led-con-pulsador.json` (patas 1 y 2) y el símbolo del esquema (dos patas).
- **Por qué:** hallazgo de Codex (pregunta de diseño): el modelo y la descripción se contradecían. Cambiar `electrico.json` habría roto la guía, el símbolo y la prueba del extracto, y además iría contra la hoja de datos.
- **Pendiente:** Daniel lo confirma con el multímetro en su pieza. Mientras (1-nov), la descripción ya sale corregida en el catálogo por la clave `description` de `electrico.json` (el exportador la deja pisar la de Blender), marcada «provisional, pendiente de confirmar con multímetro»; lo que queda es corregir la descripción en `D:\cosas uni\Modelado 3D` (INDICE) para quitar el override. Si el multímetro dice lo contrario, se invierte `bonds` en `electrico.json`, `TestCatalog`, `CatalogJsonTests` y la guía, y se regenera.

## D-005 (31-oct, provisional): rieles de la 830 continuos por defecto

- **Qué:** cada riel de alimentación es una sola red de punta a punta. `Breadboard.SplitRails` (init, por defecto `false`) parte los cuatro rieles por la mitad (entre los huecos 25 y 26 de la 830) en dos redes cada uno, como traen algunas protoboards.
- **Por qué:** la pregunta la trajo la revisión independiente (agy, 31-oct); la protoboard de la biblioteca es continua y es lo que ven los estudiantes de Daniel. Queda modelado para no tener que tocar `NetOf` cuando aparezca una partida.
- **Pendiente de Daniel:** si hace falta elegirlo por montaje (guardarlo en `montaje.json` y un conmutador en la app) o basta con el valor fijo. Hasta entonces no se guarda ni se elige.

## D-006 (1-nov): Unicomp deja de ser ligera: acabado al nivel de Rodaje

- **Qué:** la App se reconstruye con la arquitectura de interfaz de Rodaje (`Shell/`, `Theme/` con paleta semántica, `Services/` sin WinUI compilados por pruebas, `Views/<Área>/Logic`, acciones por id, un InfoBar, temas en caliente, preferencias, onboarding, aviso de versión, splash) y con los paneles de un simulador de aula: catálogo con búsqueda y miniaturas, inspector, guía como pestaña propia, avisos explicados, banco de instrumentos, inicio, autoguardado e informe HTML. Diseño y rondas en `docs/diseno.md`; es la fase 4 de `plan.md`.
- **Por qué:** Daniel, tras el primer repaso con ratón (1-nov): «se nota que está en la fase 0, le falta muchísimo orden y diseño; está bien que dije simple pero hace falta muchísimas cosas para que tenga un mínimo de calidad como las otras apps; tiene potencial de ser igual de pesada que Rodaje». El Core ya aguanta (95 pruebas); lo que no da la talla es la App.
- **Cómo se prioriza:** por los tres momentos del estudiante (primer minuto, lab guiado, entregar informe); lo que no sirve a uno de ellos va a Después. Los archivos copiados de Rodaje llevan `// compartido con Rodaje: no editar aquí` hasta que Daniel decida cómo se comparten (pregunta 3 de `diseno.md`; D-002 sigue abierta).
- **Coste:** la App crece del orden de Rodaje (presupuesto: `dist\` ≤ 80 MB, primer cuadro ≤ 1 s, ≥ 60 fps con 20 piezas y 30 cables); se posponen micro guionado, vista explosionada y medir mm; cada ronda exige verificación y revisión de bloque.

## D-007 (1-nov): Unicomp apunta a ser Proteus/Multisim en 3D; el motor propio sigue en v1, ngspice después como módulo, MATLAB en Después

- **Qué:** la meta de producto es un simulador de aula completo (edición de propiedades con cualquier valor, cambio de modelo, cables y esquema sin solapes, instrumentos), no una app ligera. El motor de cálculo sigue siendo el MNA propio (D-002) para la v1; ngspice entra como módulo opcional aparte (proceso por named pipe, como los módulos de IA de Rodaje) cuando un lab necesite modelos que el propio no tiene, con pruebas que comparen los dos motores sobre los mismos montajes; MATLAB queda en Después: primero exportar netlist SPICE y medidas en CSV/MAT, y co-simulación con Simulink solo si un profesor lo pide.
- **Por qué:** Daniel, en el segundo repaso del 1-nov: «que sea un Proteus y Multisim pero en 3D con la lógica de ngspice y, si puede ser, en un futuro con MATLAB integrado». El MNA propio ya simula los labs 1-4, va en el exe y compila con AOT; ngspice tiene licencia mixta (BSD/LGPL/GPL), estado global y puede abortar: no entra dentro del exe (D-002), pero sí como módulo aparte con su licencia.
- **Cómo se prioriza:** antes de más motor, lo que Daniel vio fallar en el primer minuto (ronda B′ de `diseno.md` §5); después el lab guiado (C) y el informe (D); el módulo ngspice y la exportación SPICE/CSV se planifican al cerrar la fase 4.
- **Coste:** la ronda B′ añade seis tareas a la fase 4; el módulo ngspice es un programa aparte (protocolo, empaquetado, licencia) que no entra en el presupuesto de `dist\` de la app.

## D-008 (6-nov): interacción de la simulación en caliente sobre `LiveSimulation`; humo y zumbador por iconos

- **Qué:** pulsador, interruptor y potenciómetro escriben en `LiveSimulation` (`SetClosed`, `SetPosition`) sin pasar por `CircuitViews.Edit` mientras dura el gesto: el elemento vivo cambia su sello y el `Simulator` no se rearma ni vuelve a t = 0 (`Rebuilds` lo prueba). El resultado solo entra a la edición — y por tanto a deshacer — al cerrarse: `CommitTurn` deja un paso «girar RV1» cuando el ratón sale de la pieza, al pulsar o al cancelar; el interruptor deja «cerrar/abrir S1» al clic; el pulsador mantenido no deja paso ninguno (nunca fue una edición). `KeepSimulation` deja marcada la `ElectricalVersion` para que el `Changed()` posterior no llame a `Live.Set` (rearme).
- **Efectos:** el LED quemado (persistente hasta Reiniciar, `Diode.BurnSeconds` con la corriente y la tensión del momento) se pinta oscuro y lleva un billboard con glifo de humo (no partículas: la v1 no tiene pipeline de partículas); el aviso «LED quemado» trae las cifras y la resistencia mínima (`LedBurn.Message` con `WarningFixes.MinimumSeriesOhms`) y sale una vez por LED hasta que la instantánea lo olvida. La resistencia por encima de su potencia se tiñe al rojo (`Resistor.Overloaded`). El zumbador con corriente (carga resistiva `MaxVoltage/MaxCurrent`, `IsTwoPinLoad`/`IsBuzzer` por el nombre) lleva un glifo de altavoz que late en vez de los anillos animados de `diseno.md` §5 (lo más simple que se ve).
- **Sonido:** `SimulationSounds` con `Console.Beep` en un hilo propio (zumbido en ráfagas, chasquido al quemarse un LED), ajuste Sonido apagado por defecto y modelo puro `SimulationSoundModel.Buzzing` probado sin WinUI. Motor: el giro del nodo `rotor` queda pendiente (la biblioteca no lo necesita todavía).
- **Por qué:** rearmar el MNA costaba 0,06 ms (0.2 de `experimentos.md`), pero el camino de `CircuitViews.Edit` — instantáneas JSON, historia, avisos — es lo caro por muesca de rueda; además un giro debe ser UN paso de deshacer, no veinte. La vía directa cumple «el potenciómetro cambia el brillo a ≥ 30 fps» de `diseno.md` §5 sin tocar el editor.
- **Coste:** el estado en caliente (interruptor cerrado, cursor) vive duplicado entre `Views.Circuit` y `LiveSimulation` hasta comprometerse; al rearmar (Reiniciar, una edición) el `Circuit` guardado manda. Deshacer sí rearma, como cualquier edición.

## D-009 (6-nov): se cierran todas las preguntas abiertas con la opción recomendada

- **Qué:** Daniel, el 6-nov: «escoja la opción recomendada en todas y termínelo». Las preguntas que quedaban en `diseno.md` §6, al final de `pendientes.md` y en D-002/D-004/D-005 se dan por cerradas con la recomendación que ya traía cada una. Ninguna estaba bloqueando código: todas se habían implementado de forma provisional con la recomendada, así que esta decisión confirma lo que hay y quita el «provisional».

| Pregunta | Decidido | Estado en el código |
|---|---|---|
| §6.1 Acento | Verde protoboard `#3DAA6B` propio, no el naranja de Rodaje | Ya |
| §6.2 Bandas de las resistencias | Reexportar la biblioteca con las bandas como mallas, no rótulo | Ya (tinte por submalla) |
| §6.3 Código compartido con Rodaje | **(c) submódulo `externo/rodaje`** con archivos enlazados; lo que arrastre dependencias se escribe propio con el mismo patrón. Se acepta el parecido del 73-94 % de las reescrituras (`DialogGate`, `SettingsStore`, `Typography.xaml`, `InspectorSection`): es obra del mismo titular y la alternativa es peor (dos copias que divergen) | Ya |
| §6.4 Patas y módulos | Regla única «cuerpo a 2 mm» y módulo apoyado en `Bounds.Min.Y` | Ya (0.1) |
| §6.5 Informe | HTML autocontenido, impreso a PDF desde el navegador; sin librería de PDF en v1 | D1 |
| §6.6 Guías de serie | Las 4 que hay; más guías cuando un profesor las pida | Ya (C2) |
| §6.7 Motor | MNA propio en la 1.0; ngspice como módulo opcional aparte en una fase posterior | Ya (D-007) |
| §6.8 MATLAB | Primero exportar netlist SPICE y medidas CSV; co-simulación solo si un profesor la pide | Después |
| §6.9 Separación de patas | Por instancia, con la del catálogo como valor por defecto; **libre**, sin atarla al largo del alambre de la pieza | Ya (B9) |
| D-002 `Rodaje.Gpu` | No se saca todavía: Unicomp sigue con su copia mínima propia. Se extrae a paquete compartido al cerrar la fase 4, cuando se sepa qué necesita cada una | Ya |
| D-004 pulsador 6x6 | Se mantiene `bonds` `[["1","3"],["2","4"]]` (lo que dice la hoja del Omron B3F). Deja de ser provisional: si el multímetro de Daniel dijera lo contrario, se invierte entonces. Queda quitar el *override* de `description` corrigiendo el INDICE de Blender | Ya |
| D-005 rieles partidos | **Elegible por montaje**, continuos por defecto, guardado en `montaje.json` | Ya (casilla en el inspector, `Layout3D.SplitRails`) |
| Colisión entre piezas | Solo huecos de patas, como hoy; la colisión de cuerpos queda en «Después» (límite documentado) | Ya |
| Política del InfoBar | Se queda la de `PendingNotifications` (un error o un aviso con botón no se pisa; las pistas sí; el avance de una acción larga tapa y devuelve) en vez de reemplazo simple: es la que no pierde un error | Ya |
| Archivo › Nuevo con la simulación corriendo | **Pausa la simulación**: el montaje nuevo arranca quieto, como al abrir un archivo | D-009 |
| Criterio para cambiar de modelo por valor | Basta compartir prefijo de referencia, modelo eléctrico y pines compatibles; si cambian los límites (tensión/corriente máximas) o la polaridad, la sustitución se hace igual pero avisando. No se exige la misma familia | Ya (B12) |
| Licencia de la biblioteca 3D y de las guías | **CC BY 4.0**, aparte de la GPLv3 del código | Ya (`LICENCIAS.md`) |
| Términos de la Sección 7 (atribución) | Unicomp **no** los lleva: GPL-3.0-only simple. No hay ecosistema de complementos ni marca que proteger todavía | Ya (`LICENSE`) |

- **Por qué:** todas las recomendaciones se habían razonado en su sitio y el código ya iba por ahí; mantenerlas abiertas solo dejaba el repositorio lleno de «provisional» sin cambiar nada. Las que sí tenían coste real (§6.3 y D-002) se cierran por la opción que cumple la regla de la casa de no copiar código a mano.
- **Coste:** lo que se dé por cerrado aquí se reabre solo con una decisión nueva. Dos puntos siguen fuera de esta decisión porque no dependen de un criterio sino de un hecho: la confirmación con multímetro de D-004 y la revisión legal de los términos del Windows App SDK (`docs/legal.md`).

## D-011 (15-nov, provisional): hay punto de operación, pero la simulación en vivo sigue arrancando de cero; los avisos miran también la tensión simulada y los sensores llevan estímulo

- **Qué:** (1) El motor resuelve el punto de operación en continua (`Simulator.OperatingPoint`: C abiertos, L en corto, estado de latches y relés en punto fijo). Lo usan los avisos; `LiveSimulation` solo arranca ahí con `StartAtOperatingPoint = true` (como «Initial DC solution» de Proteus) y **de fábrica sigue arrancando de cero**, como al enchufar la fuente. (2) `CircuitAnalysis.Warnings` añade a las reglas por red dos que salen de ese punto de operación: `SOBRETENSION_PIN` con la tensión simulada y `SOBRECORRIENTE_SALIDA`. (3) Un sensor lleva su magnitud en `ComponentInstance.Stimulus` y se cambia en caliente con `LiveSimulation.SetStimulus`, igual que el cursor de D-008: no rearma ni vuelve a t = 0, y `EditorSession.SetStimulus`/`CommitStimulus` lo dejan en un paso de deshacer; Reiniciar, deshacer o cualquier otra edición rearman.
- **Por qué no arranca en el punto de operación:** se probó así y un astable de dos transistores dejó de oscilar (`EstacionMotorTests.Un_astable_de_dos_BJT_arranca_desde_cero_y_se_queda_quieto_desde_su_punto_de_operacion`). Su punto de operación es un equilibrio exacto con los dos transistores conduciendo; en el circuito real el ruido lo saca de ahí en nanosegundos, pero el integrador implícito con paso de 100 µs amortigua ese modo rápido y un empujón de microvoltios en los condensadores no basta. Desde cero arranca solo por la carga desigual. Además, al dar a Simular se ve cargarse el condensador, que es lo que pasa en la mesa. Lo que motivó pedirlo (el LM358 que no convergía en el arranque y tardaba en asentarse) se arregló en el modelo: la estación converge desde cero en todos sus pasos.
- **Por qué los otros dos:** la salida saturada de un op-amp directa a un GPIO no avisaba porque no hay camino de 0 Ω hasta una fuente; y un NTC o una LDR eran resistencias fijas que solo se cambiaban editando.
- **Coste y pendiente de Daniel:** decidir si la App ofrece el arranque en el punto de operación como ajuste (Preferencias › Simulación). Los avisos cuestan una solución de continua por edición (unos 0,3 ms en la escena de 20 piezas). Un pin que pasa de su máximo solo mientras conmuta (DO de un KY-024 a 5 V contra un GPIO, que en reposo está en bajo) no sale en los avisos de reposo, pero `LiveSimulation` lo mira en cada paso (tres seguidos por encima de máx + 0,1 V) y lo deja en `SimulationSnapshot.Warnings` hasta Reiniciar; la App lo enseña como notificación. `SOBRECORRIENTE_SALIDA` sigue siendo solo de reposo: en marcha saltaría con el arranque de cualquier motor.

## D-012 (15-nov): el esquema se ordena solo mientras el alumno no lo toque

- **Qué:** D-001 decía que cada vista rellena lo que le falta «sin mover lo que ya tenía». Para el esquema eso ahora vale solo desde que el alumno coloca algo a mano en él (mover, girar o voltear un símbolo, arrastrar su etiqueta o un vértice, cablear o borrar desde el esquema, pegar, «Ordenar»): `Schematic.Manual`. Mientras sea `false`, cada cambio del circuito vuelve a colocar y trazar el esquema entero (`AutoLayoutSchematic.Relayout`, al consultarlo). «Ordenar todo el esquema» (Ctrl+Mayús+L) lo recoloca y lo deja otra vez en automático; es un paso de deshacer.
- **Por qué:** casi todos los montajes se hacen en el 3D pieza a pieza. Colocando cada símbolo al llegar, sin conexiones todavía, el esquema acababa en una columna por mucho que mejorara el autotrazado; ordenado entero sale igual que colocado de golpe (la estación meteorológica de 28 piezas: de 1015 puntos de cruce y 2922,5 de cable a 1 y 93).
- **Cómo:** el esquema sigue siendo una vista del `Circuit` (las masas, las flechas de alimentación, las uniones y las etiquetas de red se deducen al pintar, `Schematic/SchematicNets`); `montaje.json` pasa a la v3 con `unit`, `compact`, `gap` y `manual`. Un montaje v2 se abre con `manual = true`: lo que el alumno hubiera ordenado no se toca.
- **Coste:** reordenar cuesta un trazado completo por cambio de circuito mientras el esquema está a la vista (la firma del circuito evita repetirlo si no cambió); y un alumno que solo mira el esquema lo ve recolocarse al añadir piezas en el 3D.

## D-013 (15-nov): un corto detiene la simulación y dice dónde está; una pieza que pasa de su límite dice cuál, cuánto y por qué

- **Qué:** (1) `ShortGuard` (`Editor/ShortCircuit.cs`) vigila en cada paso cada salida de alimentación: fuentes y pilas, pines `PowerOut` de un micro (3V3, 5V) y la salida de un regulador o buck. Detiene la marcha si: al armar, una fuente tiene + y − en la misma red o dos fuentes ideales quedan sobre las mismas dos redes (antes, matriz singular y «no converge» con todo a cero); en marcha, la corriente vuelve a la fuente por un camino sin carga (cables, contactos, fusibles, bobinas, el canal de un transistor u otra fuente) con 100 mA o más durante tres pasos, o la salida pasa de su límite 20 ms seguidos (2 ms si pasa de diez veces el límite). El camino es el de menor resistencia `|ΔV|/I` de cada pieza en ese paso, siguiendo el sentido de la corriente (Dijkstra sobre los nodos); el que lo cierra es el primer contacto, si no el transistor, si no la pieza de menos resistencia; en un corto por cables, el cable. Detenida, `LiveSimulation` no avanza ni arranca (`Fault`), la instantánea publicada es la de antes del tramo del corto con `Fault` puesto y solo una edición o «Reintentar» (`Reset`) la sueltan. (2) `PartFailures` mira al final de cada tramo los límites del catálogo y deja un aviso en `SimulationSnapshot.Warnings` hasta rearmar: inversa del LED (5 V) y del electrolítico (1 V), tensión del condensador, Vgs del MOSFET (±20 V o `vgsMax`), corriente del transistor y de un pin del micro, potencia de la resistencia y corriente del zener; el LED quemado y la sobretensión de pin en marcha llevan ahora la causa. (3) La App lo enseña en la barra («⛔ Detenida por corto en S1 a los 10,30 ms») con «Ir al corto» y «Reintentar», y `EditorSession.HighlightedNet` devuelve el camino del corto cuando no hay nada elegido, así que las dos vistas lo tiñen como una red.
- **Por qué:** «que no se pueda simular con un corto» (Daniel, hoja de ruta, «Nunca dejar pasar un error»): seguir simulando con kiloamperios da números falsos en todo el circuito. El criterio del camino sin carga separa el corto de verdad (un MOSFET que conduce a masa sin carga, un pulsador entre los rieles) de un arranque legítimo (un condensador que se carga, un motor que arranca), y la espera de 2 ms deja que un LED sin resistencia se queme (1 ms) y se explique como LED, no como corto.
- **Coste:** una pila o fuente sin `maxCurrent` en el catálogo se da por 3 A, y los límites de inversa y Vgs son típicos de hoja, no del catálogo; los límites de las piezas se miran al final de cada tramo (50 ms), no en cada paso; el resaltado tiñe las redes enteras que toca el camino, no solo sus cables; un relé solo cuenta como conductor entre sus contactos; un lazo de tres o más fuentes ideales sigue quedando en «no converge» sin explicación.

## D-014 (15-nov, propuesta): CAD paramétrico propio sobre OCCT, sincronizado con la electrónica, y biblioteca en paquetes por categoría

- **Qué:**
  - Unicomp tiene un CAD paramétrico de nivel profesional dentro de la pestaña Mecánica, en el contexto de edición de pieza y de boceto: bocetos con restricciones, árbol de operaciones con historia, variables, ensamblajes con relaciones y movimiento, lámina y chapa, caja de la electrónica e impresión 3D.
  - **Kernel B-rep externo: Open CASCADE (OCCT 8.0.x, LGPL 2.1 con excepción)**, por un envoltorio C propio con `LibraryImport`, dentro del instalador.
  - **Manifold** (Apache-2.0) para las mallas importadas.
  - El **resolvedor de restricciones**, los bocetos, las cotas, la chapa, el generador de cajas, la sincronía con el circuito y la imprimibilidad son **propios**.
  - La biblioteca de piezas se reparte en `.paquete` por categoría con el formato de Rodaje (`Rodaje.Packages` desde `externo/rodaje`), con índice firmado en `Dathinel/unicomp-catalogo` y una clave propia. El instalador trae todos los oficiales.
  - Los precios de la lista de materiales son opcionales y los escribe el alumno.
  - Diseño y rondas en `docs/diseno-cad.md`.
- **Por qué:**
  - Daniel, el 15-nov: «esa parte idónea de modelado 3D creo que se podría profundizar más, al final es una gran parte de los proyectos» y «todas las opciones tienen que ser a nivel profesional de pulido y capacidades».
  - Redondeo, vaciado, barrido, líneas ocultas exactas y STEP no son factibles con un kernel propio en un plazo razonable.
  - La interacción (el resolvedor) y lo que distingue a Unicomp (la caja que sigue al montaje) sí lo son, y se quedan propios.
- **Cambia:**
  - D-013 punto 3: hay un quinto tipo de pieza, `Modeled`, y la pregunta 1 de `diseno-mecanica.md` se responde con la b.
  - D-001: también el CAD solo lee el `Circuit`; las operaciones derivadas guardan su origen y quedan en rojo si desaparece.
  - D-006: el presupuesto de `dist\` (≤ 80 MB) no alcanza con OCCT (pregunta 1 de `diseno-cad.md`).
- **Coste:**
  - Una dependencia nativa compilada con MSVC (`build\compilar-occt.ps1`), con su fuente en cada release.
  - Entre 35 y 50 MB más (se mide en C0).
  - Un cambio pequeño en `Rodaje.Packages` (`ItemKind.Other`).
  - Unas once rondas (C0–C9, P0–P1), de las que C0, C1, P0 y M1 van en paralelo desde el principio.

## D-015 (15-nov): la mecánica es una sección propia del montaje, `Mechanics`, que solo lee el `Circuit`

- **Qué:** `montaje.json` v4 añade `mechanics` al lado de `circuit`, `layout3D` y `schematic` (diseño completo en `diseno-mecanica.md`). Las piezas mecánicas son de cuatro tipos (lámina, perfil, comercial e importada); las electrónicas entran por referencia (`U1`) como cuerpos con la masa y la caja del catálogo. Un solo `Drawing2D` alimenta SVG, DXF, PDF y pantalla. Los esfuerzos van en dos niveles: fórmulas, que deciden si se exporta, y elementos finitos bajo demanda. **Nada sale a fabricación con una comprobación en rojo**, sin forma de saltarla. Hay una pestaña «Mecánica» (Ctrl+4; ver la nota del final). Daniel tomó las opciones recomendadas de `diseno-mecanica.md` §11: las piezas impresas se importan (STL o 3MF), las NTC de pago se consultan en la biblioteca de la universidad mientras se sigue la ISO equivalente y los precios son opcionales y los escribe el alumno.
- **Por qué:** un tornillo o un muro de MDF no tiene pines ni red; dentro del `Circuit` ensuciaría redes, esquema, avisos y simulación. D-001 se mantiene: el `Circuit` sigue siendo la única verdad **eléctrica**; `Mechanics` es la verdad de los **cuerpos** y nunca escribe en el `Circuit`.
- **Cómo:** un v3 carga con `Mechanics` vacío; quitar una pieza del circuito (a mano o por `DropUnknown`) quita su cuerpo y las cargas de masa que colgaban de él. Materiales en `build\materiales.json` y comerciales en `build\comerciales.json`, con fuente por fila; `catalogo.json` v3 lleva un bloque `mechanical` opcional (masa de las piezas electrónicas, tipo de las de `componentes/mecanica`).
- **Coste:** un montaje v4 no abre en una app anterior (falla con el mensaje de versión). El nivel de elementos finitos con tetraedros lineales es demasiado rígido en flexión; mientras no haya cuadráticos, bloquea solo el nivel 1.
- **Nota de la unión con C1 (15-nov):** las variables del boceto van en `Mechanics.Variables` (`diseno-cad.md` §4.4) y los bocetos en `Mechanics.Sketches` hasta que C2 traiga las `PartDefinition`; un v3 con la sección `cad` de la rama C1 carga y la pasa ahí. La pestaña Mecánica queda en **Ctrl+4**, no en Ctrl+3: Ctrl+N sigue el orden de la barra (Montaje, Esquema, Dividido, Mecánica) y Ctrl+3 ya es Dividido en la guía y en la costumbre del alumno. La sección del catálogo con las piezas de `componentes/mecanica` se llama «Piezas mecánicas» para no confundirse con la pestaña.

## D-016 (15-nov, propuesta): micros emulados por placa, IDE propio, comportamientos abiertos y física con Jolt, orquestados desde C#

- **Qué:**
  - **No se cambia de lenguaje.** C# con .NET 10 y Native AOT orquesta; los motores pesados son nativos, por DLL con `LibraryImport` (Jolt por `joltc`, Wasmtime) o por proceso aparte (QEMU, Renode, `arduino-cli`, `clangd`). Lo caliente que es C# ya va sobrado (11 µs por paso del MNA para 100 µs simulados).
  - **ESP32 y ESP32-S3:** el QEMU con periféricos de lcgamboa (GPIO, ADC, I²C, SPI, LEDC, Wi-Fi, ESP-NOW) dentro de un módulo propio `unicomp-mcu-esp32` (GPL-2.0-or-later), **un proceso por micro**, con el protocolo de módulos de Rodaje para el control y memoria compartida para el paso cerrado. **AVR y RP2040:** núcleos propios en C#; simavr y rp2040js solo como oráculo. **STM32:** Renode por proceso.
  - **Frontera de cosimulación por eventos con sello de tiempo:** el mundo (MNA y física) va un cuanto por delante y el micro detrás con sus entradas sabidas; PWM como descriptor; buses por transacción con comprobación eléctrica; cuanto adaptable de 1 ms a 2 µs. **Manda el tiempo virtual**: si algo no da abasto, todo va más lento junto y se dice.
  - **IDE en una pestaña «Código» (Ctrl+4)** con editor propio sobre DirectWrite (sin WebView2), LSP (`arduino-language-server` + `clangd`; Jedi para MicroPython), `arduino-cli` para compilar, bibliotecas y subir (al emulado y a la placa real), monitor y trazador serie, depurador por el gdbstub con GDB/MI, y REPL de MicroPython.
  - **Comportamientos en tres niveles** detrás de `IDeviceModel` v1 (caras eléctrica, digital, física y visual): propios en C#, descriptores JSON (mapa de registros) en paquetes de contenido y WebAssembly aislado con combustible para terceros (única excepción a «un paquete nunca trae código»).
  - **Física con Jolt 5.7** (MIT), paso de 1 ms, cuerpos y uniones leídos de `Mechanics` y de las relaciones del CAD; actuadores y sensores como comportamientos.
  - **Cámara virtual** con el D3D propio hacia el PC (MJPEG local y después cámara virtual de Windows) y **audio** por WASAPI; **Blender como herramienta externa opcional** por su CLI, y dentro solo mallas básicas, modificadores, PBR, luces, cámara, fotogramas clave y vídeo.
  - Diseño y rondas F0–F13 en `docs/diseno-micros-fisica.md`.
- **Por qué:** Daniel, el 15-nov: emular el micro por placa, un Arduino IDE o un Thonny dentro de la app, modelos de comportamiento abiertos, física («un servo mueve una madera que pulsa un botón que activa el Arduino»), cámara y micrófono, y herramientas de Blender, «todo a nivel profesional». Las tres pruebas de fuego usan ESP32, y el único emulador libre que corre su firmware real con esos periféricos es el de lcgamboa; su GPL-2 obliga a ir por proceso. Portar la app no da margen que haga falta y tira 1535 pruebas.
- **Cambia:**
  - D-001: también los micros, la física y la cámara solo **leen** el `Circuit`, `Mechanics` y el catálogo.
  - D-008 y D-011: el pulsador, el imán y los sensores pueden accionarse además por la física.
  - `plan.md`, «Micros»: el micro guionado de v1 queda superado por el firmware real; el emulador AVR propio se confirma (F9).
  - `formato-paquete.md` de Rodaje (por P0.1): `ItemKind.Component` con `device.json` y `.wasm`.
- **Coste:**
  - Unas 38 semanas de agente (hasta 45), en 14 rondas.
  - Un módulo GPL-2 de ~45 MB y una cadena de Arduino de ~1,85 GB descargable.
  - DLL nativas de Jolt y Wasmtime en el instalador.
  - El MNA tiene que pasar a LU dispersa antes del proyecto de las monedas (F4).
  - Lo que F0 descubra que le falta al QEMU de lcgamboa se escribe en C en un fork propio (`Dathinel/qemu-unicomp`).
- **Pendiente de Daniel:** el orden de las placas tras el ESP32 y si el módulo del ESP32 va dentro del instalador (`diseno-micros-fisica.md` §10).

## D-017 (15-nov, aceptada por Daniel): animación con la lógica de Blender, trabajo en grupo con anfitrión dentro de la app, y Mac y Linux con apps nativas sobre un motor compartido

- **Qué:**
  - **Animación** con el modelo de Blender (acciones, F-curves por canal, Hoja de claves, Curvas, marcadores, cámaras por marcador), en un panel inferior de Montaje y Mecánica, con el tiempo en *ticks* de Rodaje. Animaciones generadas (montaje paso a paso desde la guía, explosionado y ensamblado, giro, simulación grabada) que dejan claves editables. `montaje.json` v5 con la sección `animation`; la animación solo **lee** el resto (D-001).
  - **Vídeo:** render fuera de línea con el D3D propio a PNG (por defecto) y a MP4 H.264/HEVC por **Media Foundation**; **«Editar en Rodaje»** escribe un `.rodaje` con `Rodaje.Core` del submódulo (`ProjectReference`). No se lleva el FFmpeg de Rodaje (147 MB y sus obligaciones LGPL); si hay un Rodaje instalado, su FFmpeg da formatos extra. **Modo Render final** por acumulación de muestras, sombras, oclusión, HDRI y tono AgX; Cycles por Blender sigue como externo (D-016).
  - **Trabajo en grupo:** `Uid` inmutable en cada componente y formato de carpeta `.unicompdir` con JSON canónico; **panel «Equipo» común** (comentarios, historial, tareas) con chinchetas ancladas por `Uid` en cada vista, sin pestaña aparte; historial con autor, comparador semántico visual y restaurar; ramas y **unión semántica a tres bandas** con comprobación del dominio y controlador de unión de Git; GitHub desde la app; tareas por partes e informe de autoría opcional; el autor es un **alias**, nunca el correo.
  - **Tiempo real sin servidor propio** (Daniel, 15-nov): una instancia de Unicomp hospeda la sala y los demás entran con un enlace; conexión entre pares con **iroh** (MIT/Apache, QUIC cifrado de extremo a extremo, perforación de NAT y relés de respaldo) por una DLL propia en Rust; aprobación del anfitrión y claves ancladas; el anfitrión ordena y valida las ediciones con el motor, reserva por sección; cada miembro guarda la copia completa, reconexión, traspaso de anfitrión y suplente. Alcance limitado: un protocolo propio sin acceso a archivos ni red. Sin CRDT. Descartados tsnet (runtime de Go en el proceso y servidor de control), ZeroTier (BSL, incompatible con la GPLv3) y WireGuard (red IP entera).
  - **Mac y Linux con apps nativas** (Daniel, 15-nov): un **motor compartido** (`Unicomp.Engine`: Core, lógica de vistas y renderizador, en C# con Native AOT como biblioteca nativa con API en C `unicomp.h`, más OCCT, Manifold, Jolt, Wasmtime, iroh y QEMU) y una interfaz nativa por sistema: Windows, la WinUI 3 de hoy; Mac, Swift con AppKit y SwiftUI; Linux, Qt 6 en C++. El renderizador vive en el motor (WebGPU por Dawn en Mac y Linux; D3D11 sigue en Windows hasta igualar). Uno Platform queda de plan B (una sola interfaz).
  - **Ya, antes de más interfaz:** la App de Windows habla con el Core solo por la fachada del motor (con una prueba de arquitectura); la lógica de vistas (selección, gizmos, cámara, inspector por descriptores) pasa al motor; el renderizador sale de la App detrás de `IGpuDevice`; sonido, vídeo, cámara virtual, IPC y texto por interfaces de plataforma; `unicomp.h` con una prueba en C; el Core sigue sin nada de Windows. Las apps de Mac y Linux, después de las tres pruebas de fuego, Linux primero.
  - Diseño y rondas A0–A4, E0–E5 y X0–X4 en `docs/diseno-equipo-animacion-plataformas.md`.
- **Por qué:** Daniel, el 15-nov, pidió exportar animaciones «a la misma lógica que Blender», trabajo en grupo de verdad «más allá de guardarlo y que otra persona lo abra» y compatibilidad con Mac y Linux; después, que el servidor sea una instancia de Unicomp en el PC más potente y que cada sistema tenga su app con su mejor lenguaje. Hoy el 58 % del código ya es portable y los shaders son 77 líneas: la frontera cuesta poco ahora y mucho después de las rondas grandes de interfaz.
- **Cambia:**
  - D-001: también la animación y el trabajo en grupo solo leen el `Circuit`; las operaciones de la sala entran por `CircuitViews` en el anfitrión.
  - D-002: el renderizador pasa de la App al motor; D3D11 queda como backend de Windows junto a WebGPU.
  - D-016: la ronda F12 baja de 4 a 2,5 semanas (la animación y el vídeo pasan a A0–A4); el editor de código de F2 va al motor y solo su dibujo es de cada sistema.
  - `montaje.json` v5 (`Uid`, `animation`), junto con la reserva de M1.1 para no subir la versión dos veces.
- **Coste:**
  - Unas 35,5 semanas de agente antes o en paralelo con C, M y F (animación 10, equipo 12,5, sala 9, motor 4) y 37,5–46,5 después para las apps de Linux y Mac.
  - Tres interfaces que mantener: cada pantalla nueva cuesta ~1,7 veces lo que costaría con una sola.
  - Rust en la cadena de compilación (`unicomp_p2p`) y su inventario de licencias.
  - Los relés públicos de iroh no garantizan servicio; un relé propio es opcional.
- **Pendiente de Daniel:** si consigue un Mac y paga la cuota de Apple ya o Linux primero (`diseno-equipo-animacion-plataformas.md` §11).

- **Aceptada por Daniel (15-nov):** la sala entre pares con iroh, igual que lo que se diseñó para Rodaje. Un cambio frente a la propuesta: iroh no entra como DLL dentro del proceso sino como **proceso aparte** (`unicomp-p2p`, en Rust), como en el diseño de Rodaje y como los módulos de QEMU: un fallo de red o del runtime de Rust no tumba la app, y el mismo ayudante puede compartirse con Rodaje (mismo código de invitación con la clave pública del anfitrión, sin cuentas ni puertos abiertos, relé de n0 por defecto y relé propio opcional). E5.1 se ajusta a eso. Mac o Linux primero: Linux primero (opción recomendada).

- **Red común (Daniel, 15-nov, tarde, por la sesión de Rodaje):** repositorio común `Dathinel/sala` (público, MIT) como submódulo en Rodaje y en Unicomp, con el ayudante de iroh (`dathinel-red`, Rust, paquete `modulo-red`) y el protocolo de la sala; relé de n0 por defecto y uno propio en Preferencias. Lo construye la sesión de Rodaje y avisa antes para revisar la API. Cada app tiene su sala y su ALPN (`unicomp/equipo/1`); la capa común solo lleva invitación, aprobación, roles, relevo del anfitrión y límites, y Unicomp define lo que viaja dentro (ediciones validadas por el anfitrión y reservas por sección, §E5). Rechazado: visor del anfitrión a lo Parsec y salas mixtas Unicomp + Rodaje; las apps se unen por el diseño común y por «Editar en Rodaje».

- **Render fuera de Windows (15-nov, alineado con Rodaje):** **Vulkan directo, no Dawn/WebGPU.** Se usa la capa `IGpu` de Rodaje.Render por `externo/rodaje` (D3D11 en Windows sin cambios, Vulkan en Linux, MoltenVK en Mac después), con los mismos shaders HLSL compilados a SPIR-V por DXC: un solo stack de GPU para las dos apps. La interfaz de Unicomp sigue siendo Qt 6 en Linux. X0 espera a que `IGpu` exista en Rodaje; la Parte 3 de `diseno-equipo-animacion-plataformas.md` donde dice Dawn queda sustituida por esto.

## D-018 (15-nov): `T` es siempre el espesor del material de la instancia; no hay variable del montaje llamada `T`

- **Qué:** en una pieza modelada, `T` vale el espesor nominal del material de **su instancia** (`MechPart.NominalThickness`) y `kerf`, el del montaje (`Mechanics.Kerf`). Son nombres reservados: `SetVariable` rechaza una variable del montaje o de la pieza que se llame así, y la regeneración ignora las que traiga un archivo anterior. Cada instancia se regenera con su propio contexto (su `T` y su variante), así que dos instancias de la misma `PartDefinition` en MDF de 3 y de 6 dan dos sólidos.
- **Por qué:** había dos fuentes para `T`. `diseno-cad.md` §4.4 la ponía como variable del montaje («`T` del MDF») y el código la tomaba de la instancia, pero una global `T` tapaba a la de la instancia: el alumno que seguía el diseño definía `T = 3` y cambiar el MDF por cartón (`ReplaceSheetMaterial`) no llegaba a la pieza. D-001 pide una sola verdad; la del espesor es el material elegido, que es lo que el cambio en cadena y la lista de materiales ya leen (como en las láminas, `diseno-mecanica.md` §2.2: «`T` es el espesor nominal del material»).
- **Coste:** un montaje de C1 con una global `T` pierde esa variable (sigue en la lista, pero no cuenta); la pieza toma la `T` de su material. Una pieza sin material de lámina no tiene `T`: la operación que la use queda en rojo con «variable desconocida».
