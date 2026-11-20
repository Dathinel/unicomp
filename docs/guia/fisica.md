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

## Actuadores y sensores

Con la física en marcha, las piezas del circuito se acoplan con las mecánicas: un servo mueve una paleta, un pulsador se cierra cuando algo lo empuja y un sensor Hall lee el campo de un imán. El acople es por pieza: en el montaje, cada pieza mecánica puede llevar el campo `device` con la referencia de la pieza del circuito que es por fuera — `"device": "M1"` en la caja del servo. Al armar la escena, con la casilla marcada y la simulación corriendo, la app convierte esa pieza en el actuador o sensor que el modelo del componente dice ser, y la física y el MNA se pasan las señales en cada paso.

Cada dispositivo espera su pieza en una convención concreta:

- **El servo:** la caja, con el eje en su origen y a lo largo de su +Y; el brazo es la otra pieza de su bisagra.
- **El pulsador y el final de carrera:** el cuerpo, con la cara del émbolo en su origen y el émbolo hacia +Y.
- **El motor DC:** la caja, en la bisagra de su eje.
- **El sensor Hall:** el 49E, sensible a lo largo de su +Y.
- **El paso a paso:** la caja del motor, en la bisagra de su eje; `device` puede ser el motor (NEMA 17, 28BYJ-48) o su driver (A4988, TMC2208, ULN2003).
- **El encoder H206:** el disco que gira en su bisagra.
- **Los sensores de distancia** (HC-SR04, VL53L0X, FC-51, TCRT5000): miran por su +Y desde su origen.
- **El MPU6050:** mide en los ejes de su pieza.

Para que un sensor tenga cuerpo en Mecánica, la biblioteca incluye seis **carcasas impresas** ya diseñadas bajo esa convención: `Carcasa_HC-SR04`, `Carcasa_VL53L0X`, `Carcasa_FC-51`, `Carcasa_TCRT5000`, `Carcasa_H206` y `Carcasa_GY-521` (en `biblioteca\mecanica\sensores`, fabricadas en PLA según `mecanica-biblioteca.json`), con el origen en el ojo o punto de detección del sensor, su eje de medida orientado hacia +Y y el punto `ancla_modulo` para asentar la placa. Se importan en el ensamblaje con Archivo › Importar › **STL, 3MF, OBJ o GLB…** (eligiendo el `.glb` de la biblioteca) y se les asigna en sus propiedades el `device` con la referencia del componente del circuito (por ejemplo `"device": "US1"` o `"IMU1"`). La física acopla automáticamente la detección espacial con las señales eléctricas del sensor. La biblioteca trae además mallas bajo esta convención para el 49E suelto (`SS49E`) y la sonda de temperatura (`DS18B20` o `DS18B20_sonda`).

### El servo (SG90, MG996R)

La pieza mecánica es la caja del servo y el brazo es la otra pieza de su bisagra: una concéntrica y una coincidente, o una unión de rodamiento. El modelo del servo lee el ancho del pulso PWM que le llega del micro o del PCA9685 (el SG90: de 0,5 ms a 2,4 ms para 0° a 180°; el MG996R: hasta 2,5 ms), el mismo que mueve el brazo sin física, y la física gira la bisagra a su velocidad sin carga — el SG90: 0,1 s por cada 60° a 4,8 V — con el par limitado al de bloqueo (el SG90: 1,8 kgf·cm; el MG996R: 9,4). El par y su reacción los sufren la caja y el brazo. Si el brazo empuja contra un tope más de 1 s, sale el aviso de servo bloqueado con la corriente que consume. Con el `+` y el `-` del servo cableados, el par y la velocidad salen de la tensión que llega de verdad (por debajo de 3,5 V el servo se reinicia y suelta) y esa corriente se la pide al circuito: un servo bloqueado tira del buck o de la pila que lo alimenta; sin cablearlos, usa sus 4,8 V nominales. El ángulo positivo es antihorario visto desde arriba, a lo largo del +Y de la caja. Sin bisagra hacia el brazo, el aviso dice que falta la relación.

### El pulsador y el final de carrera

La pieza es el cuerpo del pulsador, con la cara del émbolo en su origen y el émbolo hacia +Y. Unicomp le pone un émbolo propio que se hunde hasta 0,25 mm; el contacto eléctrico se cierra cuando algo lo empuja con más de la fuerza de accionamiento (1,6 N en el 6×6; el final de carrera: 0,5 N y 1,5 mm de recorrido). El instante del cierre sale interpolado dentro del milisegundo de la física y el MNA lo ve en su paso de 100 µs.

### El motor DC

La pieza es la caja del motor: el par kt·I del circuito, por la reductora (la razón sale del nombre: `Motor_TT_1-48` es 1:48), empuja la bisagra, y la fuerza contraelectromotriz del motor sale de la velocidad que da la física.

### El sensor Hall (KY-024, KY-003)

La pieza es el 49E, sensible a lo largo de su +Y. El campo lo calculan como un dipolo los imanes de disco del montaje — los comerciales como `S-05-03-N`, cuyo grado da la remanencia; «norte hacia abajo» en las notas de la pieza lo invierte — y sustituye al estímulo en Hz. Sin pieza con `device` o sin imanes de disco, el sensor sigue con el estímulo de siempre.

### Los estudios de movimiento

Un motor de un estudio de movimiento que lleva un sensor — el viento de la estación — hace girar su eje en la física a la velocidad que da el estímulo del sensor.

### El paso a paso (A4988, TMC2208, 28BYJ-48 con ULN2003)

El driver cuenta los pasos y los micropasos como sin física; la física lleva el eje a ese ángulo con un resorte del par de retención (el NEMA 17 17HS4401: 0,4 N·m y 200 pasos; el 28BYJ-48: 34 mN·m tras su reductora). Si la carga pide más par, el rotor se queda atrás: los pasos perdidos se cuentan de 4 en 4 y se avisan, y el eje que pinta el 3D del circuito es el de la física. Si `device` es el motor, el driver es el que está conectado a sus bobinas (1A…2B, o el conector del ULN2003).

### El encoder H206

El disco de 20 ranuras gira en la horquilla: cada vez que el haz entra o sale de una ranura, D0 cambia en su instante exacto, interpolado dentro del milisegundo de la física, aunque el MNA vaya de 100 en 100 µs. D0 queda alto con el haz cortado.

### Los sensores de distancia (HC-SR04, VL53L0X, FC-51, TCRT5000)

Un rayo al centro y un anillo de rayos en el borde del cono de cada uno buscan lo más cercano en la escena, con la reflectancia infrarroja de su material (`reflectance` en `materiales.json`). Lo que sale por los pines: el eco del HC-SR04 (2·d/c), la distancia en mm del VL53L0X por I²C (8190 sin nada en 2 m), OUT del FC-51 (bajo con un obstáculo dentro de su alcance de 10 cm; una superficie negra no se ve) y AO y DO del TCRT5000 (AO baja con la reflexión, máxima a 2,5 mm). Sin física, la distancia y la reflectancia se mueven en la pestaña Comportamiento.

### El MPU6050

La aceleración (con la gravedad: en reposo, 1 g hacia arriba) y la velocidad angular de su pieza llegan a sus registros, en los rangos que pida el programa.

### La banda transportadora

Una pieza con la propiedad `belt` se acopla sola desde la App a la física al simular (F5), convirtiéndose mediante `PhysicsCoupling` en un actuador `ConveyorBelt` de Jolt. Su superficie animada se mueve y arrastra por fricción lo que lleva encima (monedas, piezas, probetas), y patina si la fuerza de rozamiento no alcanza para vencer la inercia.

El campo `belt` lleva la dirección del arrastre en el marco local de la pieza (`"direction": {"x": 1, "y": 0, "z": 0}`) y se puede accionar de dos formas:
- **Velocidad lineal fija:** especificando `"speed": 200` (en mm/s).
- **Accionada por rodillo:** enlazando `"roller": "P7"` (una pieza cilíndrica en bisagra) y `"rollerRadius": 10` (en mm): la velocidad de avance es la velocidad tangencial $\omega \cdot r$ de ese rodillo, que a su vez puede girar accionado por un motor DC o un motor paso a paso con su `device`.

Para que funcione correctamente, la banda debe ser un cuerpo propio (una pieza fija sin otras piezas pegadas rígidamente a ella).

### El ejemplo del servo y el botón

`guias\servo-boton.unicomp` es el montaje completo: un ESP32 con el SG90 en G13, el pulsador de G27 a masa (el programa lo lee con `INPUT_PULLUP`) y un LED con una resistencia de 220 Ω en G2; el servo se alimenta de una `Fuente_12V_5A` con un `Buck_LM2596` a 5 V (soporta los 650 mA del servo atascado contra el botón, que el pin 5V de la NodeMCU no daría) y la masa de la fuente va unida a `U1.GND`; en Mecánica, una base de MDF con el servo atornillado, una paleta de madera de 60 × 10 × 3 mm en su eje y el pulsador a 40 mm del eje y a 60°, sobre un taco de MDF.

1. Abre el archivo con Archivo › **Abrir…** (Ctrl+O). El sketch ya va dentro del montaje (`codigo/U1/servo_boton/servo_boton.ino`, en la pestaña Código): escribe el PWM con `ledcAttach` y `ledcWrite`, sube el servo de 0° a 90° un grado cada 5 ms y lo devuelve, con unos 2 s por cada sentido; la interrupción de G27 enciende el LED mientras el botón está pulsado.
2. Pulsa **Compilar y cargar** (Ctrl+R) para pasar el sketch al ESP32 emulado y arranca la simulación con F5. Lo que se ve: la paleta toca el botón a unos 60°, el LED se enciende unos 0,33 s después de la orden (el escenario pide entre 0,25 y 0,45 s), el servo queda bloqueado contra el botón y avisa, y a los 2,5 s vuelve y el LED se apaga. Diez corridas dan exactamente lo mismo.

## Límites de esta versión

- El campo `belt` de una banda transportadora y el campo `device` de una pieza mecánica **todavía no** se editan desde la interfaz visual del inspector de Mecánica: se especifican directamente en el archivo de montaje (`montaje.json`).
- La estación meteorológica (`guias\estacion-mecanica.unicomp`) trae el 49E del KY-024 como pieza con `device` y la malla del SS49E. Su anemómetro sale de la física cuando el circuito del montaje tiene el KY-024 como KY1; sin el circuito en el mismo archivo, el viento **todavía no** mueve el rotor.
- Una pieza que se mueve choca como su envolvente convexa: para piezas con cavidades complejas **todavía no** hay descomposición convexa automática.
- Las relaciones **Tornillo** y **Leva** **todavía no** pasan a la física: las resuelve el contacto entre superficies con un aviso.
- Un cuerpo físico tiene un solo material: **todavía no** se admiten materiales compuestos dentro de un mismo subensamblaje rígido.
- Los componentes electrónicos del montaje sobre la protoboard **todavía no** entran en la simulación de colisiones de la física.
- Las fuerzas y aceleraciones de la simulación dinámica **todavía no** alimentan el análisis de esfuerzos por elementos finitos.

## Atajos

| Acción | Tecla |
|---|---|
| Simular / seguir | F5 o Espacio |
| Pausar | Mayús+F5 |
| Un paso | F6 |
| Reiniciar | Ctrl+F5 |

El resto de atajos está en la lista completa: Ayuda › **Atajos** (F1) o [atajos.md](atajos.md).
