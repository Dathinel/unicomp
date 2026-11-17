# La física al simular

Con la casilla **Física al simular** marcada, la simulación mueve las piezas del montaje de verdad: caen, giran en sus relaciones y chocan entre sí y con el suelo, con gravedad y fricción. No es el estudio de movimiento de arriba, que prescribe giros y solo detecta choques: aquí las piezas responden a las fuerzas. Hace falta que el montaje tenga piezas mecánicas; sin ellas no hay nada que mover.

La casilla está en la pestaña Mecánica (Ctrl+4), en la sección Ensamblaje, debajo del estudio de movimiento. Se guarda en el `.unicomp` y se deshace con Ctrl+Z. La física se arma al correr la simulación (F5), no al marcarla; si falta el motor de física, la casilla queda apagada y el texto dice el motivo.

## Recorrido con la estación meteorológica

`guias\estacion-mecanica.unicomp` es el ejemplo completo: casi todo el conjunto está fijo y lo que se mueve es el rotor del spinner — el fidget spinner con sus tres imanes y pinchos, que cuelga del tornillo M8 de la punta del mástil a través del rodamiento 608.

1. Abre el archivo con Archivo › **Abrir…** (Ctrl+O), o pulsa el botón de ejemplo **Estación en MDF (láser)** si el montaje no tiene piezas. Entra a Mecánica con Ctrl+4.
2. Baja a «Estudio de movimiento» y marca **Física al simular**: debajo sale «La física arranca con la simulación (F5).»
3. Pulsa **F5** (o Espacio). La escena se arma en segundo plano y el texto de debajo pasa a «N cuerpos, M uniones, K avisos.», con los primeros avisos.
4. En el 3D el rotor queda colgado de su bisagra: no cae ni se despega. Para verlo moverse, arrástralo con el ratón: lo agarras por donde haces clic y un muelle lo tira hacia el cursor, como en Blender; al soltar sigue girando solo. Solo responde lo que se mueve: una pieza fija no se deja arrastrar.
5. **Mayús+F5** pausa la simulación y la física con ella; **F6** avanza un paso; **Ctrl+F5** reinicia y las piezas vuelven a su sitio.
6. Si cambias el montaje — mueves una pieza, pones o quitas una relación — la próxima marcha vuelve a armar la física.

## Qué pasa a la física

Al arrancar la marcha, la app traduce el montaje a un mundo físico:

- **Cuerpos:** cada grupo de piezas es un subensamblaje rígido y va como un solo cuerpo, compuesto de las mallas de sus piezas; una pieza sin grupo va sola, y un grupo marcado como flexible en el archivo parte sus piezas. La forma con que choca es la envolvente convexa de su malla si se mueve, y la malla tal cual si está fija.
- **Lo fijo:** una pieza con la relación **Fija** o un apoyo empotrado queda estática, y con ella todo su subensamblaje. Un apoyo la deja girar en su punto, como una rótula al mundo; un apoyo deslizante todavía no pasa (aviso).
- **Suelo:** hay un suelo fijo debajo de lo más bajo del montaje, a la altura de la mesa.
- **Masa:** la de la lista de materiales, la misma del cajetín del plano; una pieza impresa cuenta con su estimación de filamento. La inercia sale de la malla.

Las relaciones del ensamblaje se traducen a uniones; donde no hay relaciones entre dos cuerpos, las uniones de fabricación deciden: atornillada, pegada, remachada y ranura quedan fijas, un rodamiento sin concéntrica avisa y un contacto no une nada. Las relaciones dentro de un mismo subensamblaje no hacen falta: ya es rígido.

| Relaciones del ensamblaje | Unión en la física |
|---|---|
| **Fija** (sobre una pieza del cuerpo) | Cuerpo estático: no cae ni se mueve |
| **Bloqueo** | Fija: los dos cuerpos se mueven juntos |
| **Concéntrica** (eje con eje) + **Coincidente** | Bisagra: gira en el eje |
| **Concéntrica** sola | Cilíndrica: gira y se desliza a lo largo del eje |
| **Coincidente** o **Distancia** de planos, uno solo | Planar: se desliza por el plano y gira en su normal |
| Dos **Coincidente** o **Distancia** de planos cruzados | Deslizadora: avanza por la arista de los planos |
| **Coincidente** de puntos | Rótula en el punto (bisagra si los puntos marcan una línea) |
| **Paralela**, **Perpendicular**, **Ángulo** | No forman unión: solo quitan giros a la bisagra o la deslizadora |
| **Límite de ángulo** | Topes del giro de la bisagra |
| **Límite de distancia** | Topes del avance de la deslizadora |
| **Engranaje** | Engranaje: las ruedas giran con la razón de dientes |
| **Piñón y cremallera** | El piñón gira y la cremallera avanza |
| **Tornillo**, **Leva** | No pasan todavía: aviso |
| **Tangente**, **Distancia** u otro **Coincidente** que no sea plano–plano o punto–punto | No pasa: la resuelve el contacto, con aviso |

Lo que no encaje en la tabla sale con un aviso y el contacto hace lo que pueda.

## El reloj

La física da pasos de 1 ms de tiempo simulado, colgados del reloj de la simulación — el mismo del circuito y del micro: si la simulación va más lenta que el tiempo real (con el micro emulado, por ejemplo), la física también; en pausa no se mueve y **Ctrl+F5** la devuelve a su estado de partida.

## Materiales y pares

La masa es la de la lista de materiales. La fricción y el rebote de cada contacto salen de la tabla de pares de `materiales.json` (la sección «pairs»: PLA–PLA, MDF–acero, goma–PLA…). Un par sin fila usa fricción 0,5 y no rebota, con aviso. Un cuerpo tiene un solo material — el de la primera pieza que lo tiene —, así que en un subensamblaje con materiales distintos la fricción de todo el cuerpo sale de ese.

## Detección continua

Una pieza que se mueve y mide menos de 5 mm por su lado más fino lleva detección continua: a velocidad no atraviesa las paredes. Sirve para monedas y piezas finas.

## Avisos

Debajo de la casilla se ven los tres primeros y, si hay más, «(y N avisos más)».

| Aviso | Qué significa | Qué hacer |
|---|---|---|
| «…» no tiene geometría: no entra en la física | La pieza no tiene malla y no es un cuerpo. | Revisar la pieza: reimportar el archivo o arreglar la operación de la modelada. |
| «…» no tiene material: se simula con 1,5 g/cm³ y fricción 0,5 | Masa y rozamiento aproximados. | Elegir un material de la biblioteca en su inspector. |
| «…»: su malla no es cerrada; la masa y la inercia salen de su envolvente convexa | Masa e inercia aproximadas. | Reimportar la malla cerrada o arreglarla en el programa de origen. |
| «…»: su envolvente convexa no se pudo hacer; va como su caja | Choca como su caja, no como la pieza. | Simplificar la pieza o revisar su malla. |
| Nada del ensamble está fijo (relación Fija o apoyo empotrado): todo cae hasta el suelo | Ningún cuerpo es estático. | Poner una relación Fija o un apoyo empotrado a la base. |
| El apoyo deslizante de «…» no pasa a la física: la pieza queda libre (o en el suelo) | El apoyo deslizante no se traduce. | Usar un apoyo empotrado o una relación. |
| Sin fricción medida para …: se usa 0,5 y sin rebote (añada el par en materiales.json) | El par de materiales no está en la tabla. | Añadir el par en los materiales del proyecto, o aceptar el valor por defecto. |
| No se pudo mirar qué piezas empiezan metidas una en otra (falta Manifold): si alguna salta al simular, revise las interferencias | No se detectaron solapes iniciales. | Correr Interferencias (I); si falta la DLL, reinstalar la app. |
| «…» y «…» empiezan metidas una en otra: no chocan entre sí en la física | Solape inicial (un tornillo en su agujero): se ignoran entre sí. | Normal en un montaje real; si las piezas saltan, revisar interferencias. |
| El rodamiento «…» no tiene relación concéntrica: las piezas quedan sueltas (añada la concéntrica y la coincidente del eje) | La unión de rodamiento sola no basta. | Añadir la concéntrica y la coincidente (o «De las uniones»). |
| … no pasa a la física todavía: la resuelve el contacto | Relación que la física no traduce. | Normal: el contacto la resuelve; si la pieza se comporta mal, revisar la relación. |
| …: solo fijan la orientación y no pasan a la física todavía | Solo hay paralelas, perpendiculares o ángulos entre dos cuerpos. | Añadir una concéntrica o un coincidente si quieres una unión de verdad. |
| … no tiene unión en Jolt: no pasa a la física | Relación Tornillo o Leva. | Pendiente de una versión futura; el contacto hace lo que pueda. |
| …: no se puede medir a lo largo de la unión; no pasa a la física | Un límite de distancia o de ángulo sin dirección medible. | Revisar el límite o quitarlo. |

## Límites de esta versión

- Los actuadores y sensores del diseño — servos, motores, botones que se cierran por contacto, imanes y Hall, banda transportadora, sensores de distancia, MPU6050 — todavía no hablan con la física: el circuito no la mueve ni la física mueve el circuito.
- Una pieza que se mueve choca como su envolvente convexa: una pieza cóncava (una canaleta, un aro) no es exacta. Falta la descomposición convexa.
- Las relaciones **Tornillo** y **Leva** no pasan.
- Un cuerpo tiene un solo material.
- Los cuerpos electrónicos del montaje no entran en la física.
- Las fuerzas de la simulación no alimentan todavía las comprobaciones de esfuerzo.

## Atajos

| Acción | Tecla |
|---|---|
| Simular / seguir | F5 o Espacio |
| Pausar | Mayús+F5 |
| Un paso | F6 |
| Reiniciar | Ctrl+F5 |

El resto de atajos está en la lista completa: Ayuda › **Atajos** (F1) o [atajos.md](atajos.md).
