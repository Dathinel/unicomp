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
