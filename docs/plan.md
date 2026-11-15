# Unicomp: plan por fases (31-oct-2026)

Qué es: una app ligera de Windows para estudiantes que arma montajes electrónicos en 3D con los componentes exactos de su aula (los 152 modelos de `D:\cosas uni\Modelado 3D`), cables con lógica de red, avisos de errores típicos, medición y cálculo en tiempo real. Lo que ningún simulador conocido junta: 3D exacto de **sus** módulos (FC-51, HC-SR04, drivers, ESP32 DevKit, shields GVS), redes de protoboard reales, avisos en vivo y los labs de la universidad como guías paso a paso. Material de base en `historico/investigacion.md`.

## Stack: confirmado por D-002 (31-oct) tras los experimentos de la fase 0

La tabla es la propuesta original; lo que D-002 cambió va marcado **Sustituido**. Micros y licencia siguen como propuesta hasta la fase 3 y la publicación.

| Tema | Opción recomendada | Por qué | Alternativas descartadas |
|---|---|---|---|
| Interfaz y 3D | WinUI 3 + Direct3D 11 por TerraFX.Interop.Windows en un `SwapChainPanel`, Native AOT | Es lo que Rodaje ya tiene probado con AOT (dispositivo, cadena de intercambio, compilador de shaders, texto DirectWrite); exe estimado 40-45 MB sin instalador; licencia MIT; sin WebView2 (AtlasOS lo quita; el runtime fijo pesa 370 MB) | Veldrid (huérfano desde 2023), Silk.NET (3.0 en preview, AOT sin confirmar), Stride (motor entero, AOT sin confirmar), Evergine (licencia propietaria), Godot/Unity (no nativo ni código propio), WebView2 + three.js (solo valdría como prototipo) |
| Carga de modelos | Lector GLB propio (cabecera + JSON con generador de fuente + chunk binario; quedó en ~200 líneas) | AOT limpio, código propio; solo hacen falta nodos, mallas, materiales PBR y `extras` | SharpGLTF (advertencias de recorte, AOT no verificado por su autor) |
| Motor de cálculo | Análisis nodal modificado propio en C#, dentro del exe: R, C, L, fuentes DC/seno/pulso, interruptor, potenciómetro, diodo/LED, BJT y MOSFET nivel 1, relé, motor DC simplificado; paso fijo, Newton-Raphson, LU denso | Latencia de milisegundos, paso a paso, el bloque «micro» lee nodos y fija salidas cada paso; aritmética pura, AOT sin problema; para < 200 nodos sobra un núcleo | ngspice (licencia mixta BSD/LGPL/GPL, estado global, puede abortar: solo como módulo opcional aparte por named pipe, el patrón de los módulos de IA, y no en v1); SpiceSharp (MIT, pero reflexión y AOT abierto; sirve de referencia de modelos) |
| Micros | v1: micro como «pines con comportamiento» (GPIO, PWM, ADC, I2C de los módulos del catálogo) guionado por el usuario con reglas simples y monitor serie | Días de trabajo, no semanas; cubre los labs de sensores | Emulador AVR propio para Uno/Nano (semanas; opción para v2), ESP32 con firmware real (QEMU-xtensa, GPL y pesado: fuera) |
| Datos de componentes | Solo la biblioteca propia de Daniel, exportada a GLB desde Blender por lote con los pines, anclas y pivotes como nodos con `extras` (`pin`, `tipo`, `dir`), más un `catalogo.json` con valor eléctrico, límites, polaridad y huella | Todo modelado propio, sin marcas ajenas; evita la duda de licencia de KiCad/SparkFun (CC-BY-SA) y Adafruit (MIT con logos) en v1 | Importar KiCad/SparkFun/Adafruit (paquetes aparte con su licencia, para después si hace falta) |
| Código compartido con Rodaje | **Sustituido por D-002:** mientras Daniel no apruebe `Rodaje.Gpu`, la App lleva su copia mínima propia (`Unicomp.App/Gpu`, sin TitleRasterizer: las etiquetas usan `LabelAtlas`). Propuesta: paquete NuGet `Rodaje.Gpu` (GpuDevice, CompositionSwapChain, ShaderCompiler, ShaderCache) | Es lo más barato que cumple la regla de no copiar a mano; versiona bien | Submódulo (acopla historias), copiar con atribución (prohibido por la regla). **Fase 4 (D-006, confirmado en D-009):** Rodaje entra como submódulo `externo/rodaje` (como en Lanzador) y los archivos compartidos se enlazan desde él con `Compile/Page Include … Link`; lo que no sea autónomo se escribe propio (tabla en `diseno.md` §3.10). La lista de enlazados es la candidata al paquete al cerrar la fase |
| Formatos propios | `montaje.json` (componentes con posición/rotación, cables, redes, pasos guiados) y `catalogo.json`, ambos versionados y con generador de fuente | Son las dos decisiones de datos que condicionan todo y las más baratas de fijar primero | — |
| Cables | Bezier rígido que sale por el `dir` del pin con la terminación del tipo (Dupont hembra/macho, férula, JST); largo estimado para la lista de materiales; sin física | Es exactamente `H['conectar']` de Blender, ya probado en los labs | Cuerdas con física (coste alto, aporta nada al aprendizaje) |
| Licencia | Código GPLv3 como las demás apps; la biblioteca de modelos como paquete de datos aparte con CC BY 4.0 | Separar código y datos deja reutilizar los modelos en otros programas | — |

## Fases

### Fase 0: cuatro experimentos de un día (antes de aprobar el resto)

1. Exportar `FC-51` y `Resistencia_axial` a GLB desde Blender y comprobar que `pin_*`, `ancla_*` y pivotes llegan como nodos con `extras` {pin, tipo, dir}. Decide la ruta de datos.
2. Proyecto WinUI 3 + TerraFX + `PublishAot=true` con un cubo girando en un `SwapChainPanel`. Decide el stack y mide el exe.
3. MNA en C# para un divisor de tensión y un LED con resistencia, con prueba contra valores calculados a mano. Decide el motor.
4. Medir cuánto de `GpuDevice`/`CompositionSwapChain` de Rodaje depende de FFmpeg: si el extracto a `Rodaje.Gpu` es limpio o no.

Terminado cuando: los cuatro corren y el resultado (cifras, advertencias de AOT, peso) queda en `docs/experimentos.md`.

### Fase 1: núcleo sin interfaz, con pruebas

- `Unicomp.Core`: catálogo (lector de `catalogo.json`), montaje (`montaje.json`, deshacer), redes (hueco → columna → red, rieles, canal central; módulos con header hembra reciben Dupont), geometría (rayos, AABB, bezier de cables, largo), MNA con los modelos de la tabla, avisos (corto V-GND, LED sin resistencia o invertido, electrolítico al revés, 5 V a pin de 3,3 V, sin GND común, pin a medias, DIP mal puesto en el canal) con límites por componente del catálogo, lista de materiales con cables por color y largo.
- `build\exportar-biblioteca.py` (bpy por lote): GLB + `catalogo.json` desde los `.blend` fusionando los `ajustes.json`, con los `dir` inferidos marcados.
- Pruebas: redes de una protoboard 830 completa, MNA contra valores a mano y contra un barrido de ngspice de referencia hecho una vez (no se distribuye), avisos con montajes de los labs.

Terminado cuando: cobertura de Core, 0 advertencias, los montajes de los labs 1-4 (`conexiones.md`) cargan y dan las redes esperadas.

### Fase 2: visor y edición

- Cámara orbital, carga GLB bajo demanda con instancias (protoboard decimada), shader PBR simple con una luz, picking por rayo, gizmos de mover/rotar con imán a huecos, cables en 3D, etiquetas de pines al acercar, rejilla.
- Colocar desde un panel de catálogo con búsqueda, clavar en protoboard con resalte de red al pasar el ratón, cablear pin a pin con color sugerido (rojo V, negro GND) y aviso si un rojo acaba en GND, vista «solo cables» y «cables transparentes».
- Avisos en vivo con icono sobre la pieza y una línea con la causa; multímetro con dos puntas; animación de corriente opcional (puntos por el cable).
- Guardar/abrir `.unicomp` (zip con `montaje.json` y miniatura), lista de materiales a CSV, captura cenital ortográfica para el informe.

Terminado cuando: un montaje de 20 componentes y 30 cables va a 60 fps en la RTX 3050 y a 30 fps en una Intel integrada; `pruebas-a-mano.md` con lo que Daniel prueba con el ratón.

### Fase 3: enseñar (hecho el 31-oct: guía paso a paso desde JSON con marcadores, esquema bilateral exportado a SVG/PNG; el resto pasa a la fase 4 o a Después)

- Modo guiado paso a paso desde un archivo de pasos (colocar X en hueco, cablear A→B color), que avanza cuando la red coincide (no la posición exacta); los labs de la uni como primeras guías. **Hecho.**
- Esquema 2D generado desde las redes y exportado a SVG/PNG. **Hecho.**

### Fase 4: acabado al nivel de Rodaje (D-006, 1-nov)

Daniel, tras el primer repaso con ratón: «le falta muchísimo orden y diseño; tiene potencial de ser igual de pesada que Rodaje». Unicomp deja de ser «ligera y simple»: la App se reconstruye con la arquitectura de interfaz de Rodaje (Shell, Theme, Services sin WinUI, atajos por id, temas en caliente, preferencias, onboarding, versión nueva, splash) y gana catálogo con búsqueda y miniaturas, inspector, banco de instrumentos, avisos explicados, pantalla de inicio, autoguardado e informe HTML. El diseño completo, panel por panel, con las rondas de tareas y sus criterios está en **`docs/diseno.md`**: ronda 0 (decidir y medir), A (armazón), B (primer minuto), B′ (el segundo repaso de Daniel: cables sin atravesar piezas y con formas, separación de patas, esquema → montaje sin duplicados, esquema sin solapes, propiedades con cualquier valor y cambio de modelo, banco que se quita), C (lab guiado), D (informe y acabado), 34 tareas. Visión de producto y motor: D-007.

Lo que quedaba de la vieja fase 3 entra aquí: osciloscopio de 2 canales con CSV (D2), guías rediseñadas con validador (C2). Micro guionado con monitor serie, vista explosionada y medir en mm pasan a Después.

Terminado cuando: las rondas pasan sus criterios y la revisión de bloque, Daniel completa los tres momentos de `diseno.md` §1 con `pruebas-a-mano.md`, y las cifras de `experimentos.md` cumplen el presupuesto (≥ 60 fps con 20 piezas y 30 cables en la RTX 3050, `dist\` ≤ 80 MB, primer cuadro ≤ 1 s).

**Estado (11-nov):** las rondas 0, A, B, B′, C y D están hechas y unidas en `main`, cada una con su verificación independiente y su revisión de bloque (la de D, el 6-nov; los arreglos de la de C, el 11-nov): 792 pruebas, 0 advertencias, exe AOT de 14,2 MB y autoprueba completa en verde, que desde el 11-nov corre fuera de pantalla. El repaso final (D6) está unido: documentación al día y arreglos cortos de `pendientes.md` cerrados. Para el «Terminado» faltan tres cosas:

1. **Las pruebas a mano de Daniel.** Nada está confirmado con ratón todavía: `pruebas-a-mano.md` recorre los tres momentos en 107 puntos.
2. **El presupuesto de arranque.** El primer cuadro llega a los 0,39 s en caliente y a los 0,67 s con los archivos recién escritos (antes 0,73-0,80 y 1,26 s): cumple en todo lo que se puede medir sin reiniciar; falta la cifra tras un reinicio (`pendientes.md`). Lo demás del presupuesto se cumple: unos 200 fps con 20 piezas y 30 cables y `dist\` en 71,4 MB (`experimentos.md` §8 y §9).
3. **La revisión de bloque final** (otro modelo, lectura) sobre el repaso D6 y los arreglos del 11-nov, y las decisiones de Daniel de la lista de `pendientes.md` (19 a 21 son nuevas).

### Después (no en v1)

- **Lo diferido de la fase 4** (`pendientes.md`, «Comportamientos diferidos» y «Límites conocidos»): sensores con estímulo, pantallas y reloj, servos y motores paso a paso con su driver, teclados matriciales, portafusibles x4, rotor del motor y anillos del zumbador, cambiar teclas, pegar y duplicar en Montaje, colisión entre cuerpos de piezas y texturas de los modelos.
- **Motor (D-007):** ngspice como módulo opcional aparte (proceso propio por named pipe con JSON, como los módulos de IA de Rodaje; con su licencia y fuera del presupuesto de `dist\`), para los labs que pidan modelos que el MNA propio no tiene. Parte de `validacion-ngspice.md` (los 16 circuitos comparables y los 10 casos de behaviors caen dentro del criterio), que pasa de comparación hecha a mano a prueba automática de los dos motores sobre los mismos montajes.
- **MATLAB y SPICE (D-007):** primero exportar la netlist SPICE del montaje y las medidas y trazas en CSV/MAT; co-simulación con Simulink solo si un profesor la pide.
- **Micros:** micro guionado (GPIO, PWM, ADC, I2C) con monitor serie; emulador AVR propio para Uno y Nano.
- **Enseñar:** modo reto, «grabar guía» desde un montaje, modo solo lectura para el profesor, generador de señales editable y más guías de serie cuando un profesor las pida.
- **Editor:** vista explosionada por `dir` de montaje, medir distancias en mm, símbolos ANSI/IEC conmutables, minimapa, alinear y distribuir, PDF nativo, editor de temas propios y varios estilos de teclado.
- **Datos:** importar `.fzz` y netlists de KiCad, paquetes de modelos de terceros con su licencia, inglés.
- **Mecánica (D-015):** sección `Mechanics` del montaje, materiales, comerciales, esfuerzos, exportadores y planos NTC, en las rondas M0 a M5 de `diseno-mecanica.md`.
- **Código compartido (D-009):** sacar `Rodaje.Shell` y `Rodaje.Gpu` a paquete al cerrar la fase 4; la candidata es la lista de enlazados de `diseno.md` §3.10.
- **Publicación:** sin remoto hasta que la app esté terminada y casi depurada; la lista de comprobación está en `legal.md`.

## Riesgos reales

- **La biblioteca no tiene repositorio.** La licencia quedó fijada (CC BY 4.0, D-009) y `legal.md` la documenta como obra propia; antes de publicarla hay que quitar logotipos de fabricante y decidir si va en el repositorio o como release aparte.
- Sin motor, picking y gizmos son trabajo propio: 2-3 semanas de núcleo gráfico antes de ver el primer montaje.
- Medidas marcadas `[inferido]` en el índice (coletas acortadas, conectores): «exacto al real» exige revisarlas contra hojas de datos.
- Una app nativa compite con simuladores web que cuestan cero instalar; la ventaja tiene que ser visible en el primer minuto (sus módulos, sus labs).

## Preguntas para Daniel

Están en la única lista, al final de `pendientes.md`. De las cinco de este plan siguen abiertas alcance, micro y público (8 a 10 de esa lista, junto con el criterio de la Intel integrada, la 7); biblioteca (CC BY 4.0) y código compartido con Rodaje se cerraron en D-009.
