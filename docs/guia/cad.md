# El CAD de la pestaña Mecánica

La pestaña **Mecánica** (Ctrl+4 o Ver › **Mecánica**) lleva el CAD de Unicomp: dibujas piezas en 3D a partir de bocetos acotados, las unes en un ensamblaje y sacas planos y archivos de fabricación. Todo lo que haces ahí se deshace con Ctrl+Z y se guarda dentro del mismo `.unicomp`, sin archivos sueltos.

Cuatro ideas llevan su nombre:

- Un **boceto** es un dibujo en 2D sobre un plano. Lo acotas y lo atas con **restricciones** («esta línea es horizontal», «estas dos miden lo mismo») hasta que queda fijo.
- Una **pieza paramétrica** es una lista ordenada de **operaciones** («extruye este boceto 30 mm», «redondea estas aristas»). Cambias un número y la pieza entera se recalcula sola.
- El **ensamblaje** relaciona piezas entre sí — cara con cara, eje con agujero — en vez de colocarlas a ojo.
- Un **plano** es la hoja de taller con vistas, cotas y cajetín, que se exporta a PDF y DXF.

Todas las medidas son milímetros. En cualquier número puedes escribir otra unidad (`1.5 in`, `2 cm`) o una expresión (`ancho/2`, `espesor*2 + kerf`, `min(T, 4)`) y la app la convierte o la calcula.

## Los contextos

La pestaña tiene cuatro contextos. La ruta de arriba («Montaje › Mecánica › …») te dice en cuál estás; entrar en uno solo cambia la barra de herramientas y el panel derecho, sigues en la misma pestaña.

- **Mecánica** es el nivel del ensamblaje: la lista de piezas, las relaciones, las comprobaciones y la fabricación. Ahí empiezas siempre.
- **Pieza** edita una pieza por operaciones. Entras con **Nueva pieza** o **Editar pieza**, o por Ver › **Pieza de la mecánica**. Sales con **Volver a Mecánica** o con Esc.
- **Boceto** dibuja en 2D. Entras con el botón **Bocetos (CAD)**, con S dentro de una pieza o con doble clic en un boceto del árbol; también por Ver › **Boceto de la mecánica**. Sales con **Volver a la pieza**.
- **Planos** muestra la hoja de una pieza o del conjunto. Entras con **Planos** o por Ver › **Planos de la mecánica**. Sales con **Volver a Mecánica**.

## Ejemplo: la caja de 80 × 60 × 30

Una caja con la tapa redondeada y cuatro agujeros M3, de principio a fin:

1. Pulsa Ctrl+4 y, en Mecánica, el botón **Nueva pieza**. Se abre el contexto Pieza con el árbol casi vacío.
2. Pulsa S. Se crea un boceto en el plano XY y entras en el contexto Boceto.
3. Pulsa R (rectángulo): un clic y otro en la esquina opuesta. El tamaño todavía no importa.
4. Pulsa D (cota): clic en el lado horizontal, un clic donde quieras el texto y escribe `80` seguido de Intro. Lo mismo en el vertical con `60`.
5. Con **Seleccionar** toca un punto de esquina y pulsa la restricción **Fijo** (el ancla). El estado del boceto pasa a «Totalmente definido».
6. Pulsa **Volver a la pieza** y luego E (extruir). En el inspector escribe Distancia `30` y pulsa Intro. Ya tienes el bloque.
7. Pulsa F (redondeo). En el inspector marca «todas las aristas de la cara», pulsa **Elegir en el 3D** y haz clic en la cara de arriba. Escribe Radio `5` y pulsa Intro: los cuatro bordes de la tapa quedan redondos.
8. Pulsa S otra vez: se crea un segundo boceto, todavía en el plano XY. Sal con **Volver a la pieza**, selecciónalo en el árbol y, en su inspector, en «Plano o cara» pulsa **Elegir en el 3D** y toca la cara superior. El boceto se muda a la tapa.
9. Haz doble clic en ese boceto del árbol para abrirlo. Pulsa Mayús+P cuatro veces y deja un punto cerca de cada esquina. Con D acótalos entre sí (`60` y `40`) y sujeta el grupo con **Fijo**.
10. **Volver a la pieza** y pulsa H (agujero). El asistente toma el último boceto y trae Métrica `M3` de fábrica; deja el tipo pasante y «por todo». Nace un agujero en cada punto, taladrado hacia dentro de la pieza.
11. Pulsa **Planos**, elige la pieza en «Pieza del plano», rellena el cajetín y **Exportar PDF y DXF…**.

Los agujeros se taladran hacia dentro desde la cara del boceto. Por eso el boceto de los centros va en la tapa: en el plano XY apuntaría hacia fuera de la pieza y la operación fallaría.

## El boceto

### Herramientas de dibujo

Están en la fila de herramientas de arriba; la tecla de fábrica va entre paréntesis y también sale en la pista del botón.

- **Seleccionar**: clic elige, Ctrl o Mayús con clic añade, arrastrar mueve la geometría respetando sus restricciones (si no llega, lo dice un aviso). Supr borra la selección y Ctrl+A la elige toda.
- **Línea** (L): cada clic es un vértice y sigue encadenando. Termina con Esc, con clic derecho o cerrando sobre un punto que ya existe.
- **Rectángulo** (R): dos esquinas opuestas; salen cuatro líneas con sus horizontales, verticales y coincidentes puestas.
- **Circunferencia** (C): clic en el centro y otro en un punto de la circunferencia.
- **Arco** (A): centro, inicio y fin, en sentido antihorario.
- **Ranura** (Mayús+R): los dos centros y un tercer clic a media anchura.
- **Punto** (Mayús+P): un punto suelto. Es la forma de marcar los centros de los agujeros del asistente.
- **Cota** (D): eliges qué medir con clics y un último clic en vacío la coloca ahí.
- **Construcción** (X): con selección convierte lo elegido; sin selección cambia el modo de lo que dibujes después. La construcción sale a trazos grises y no forma perfiles, solo ayuda a atar.

Al dibujar, la app infiere sola coincidencias con puntos y curvas y horizontales o verticales (dentro de 3°): el icono junto al cursor enseña lo que va a aplicar. Mantén Ctrl pulsado para no inferir nada.

Esc suelta el trazo a medias y, con **Seleccionar**, vacía la selección. La rueda del ratón acerca y aleja, el botón central arrastra la vista y F encuadra todo el boceto.

### Restricciones

Se aplican a la selección desde la fila de restricciones; si lo elegido no vale, un aviso dice qué espera («elija dos líneas»). Las que tienen tecla de fábrica: **Coincidente** (Mayús+C), **Horizontal** (H), **Vertical** (V) y **Tangente** (Mayús+T). Sin tecla: **Paralelo**, **Perpendicular**, **Igual**, **Simétrico**, **Fijo**, **Punto medio**, **Punto sobre curva**, **Concéntrico** y **Colineal**. El panel lateral las lista todas con su botón de borrar.

### Cotas y variables

Lo que sale de la cota depende de lo que eliges: una línea o dos puntos dan distancia, punto y línea la distancia a la recta, dos líneas el ángulo (la distancia si son paralelas), una circunferencia el diámetro y un arco el radio. Al colocarla se abre el cuadro de edición: escribe el valor o la expresión y pulsa Intro; Esc cancela y, si la expresión no vale, el cuadro se queda abierto con el motivo. Doble clic en una cota puesta la vuelve a editar y arrastrar su texto la recoloca.

Con una cota seleccionada, **Cota conductora o de referencia** (botón o menú, sin tecla) la convierte en medida de solo lectura entre paréntesis: enseña el valor sin atar el boceto; otra pulsación la devuelve a normal.

En el panel, **Variables** guarda nombres con su expresión (`espesor = 3 mm`) que las cotas y las operaciones pueden usar (`espesor*2`). `T` (el espesor real de la plancha) y `kerf` son nombres reservados de la app.

### Los colores del boceto

- **Azul**: a la geometría aún le quedan grados de libertad, se puede mover.
- **Color normal del texto**: totalmente definida, no le queda ninguno.
- **Rojo**: sobredefinida o en conflicto. Quita la última cota o restricción, o pásala a referencia.
- **Gris a trazos**: geometría de construcción.
- **Trazo fantasma**: lo que dibujaría el siguiente clic.
- **Iconos de acento junto al cursor**: las restricciones que se aplicarán al hacer clic.

El estado sale escrito en el panel: «n grados de libertad», «Totalmente definido», «Sobredefinido» o «En conflicto», con la lista de problemas debajo.

## La pieza paramétrica

### Las operaciones

Están en la barra del contexto Pieza, agrupadas, y se rellenan en el inspector. Si falta algo (un boceto, una cara elegida), un aviso lo dice, por ejemplo «Primero un boceto (S): la operación usa sus contornos».

- De boceto a sólido: **Boceto** (S, en un plano del origen o en una cara), **Extruir** (E), **Cortar** (Mayús+E, la misma extrusión pero restando), **Revolución**, **Barrido** (un perfil que sigue una trayectoria), **Hélice** (el perfil sube en espiral) y **Recubrir** (une las secciones de varios bocetos). Sin tecla de fábrica excepto las indicadas.
- Detalles: **Agujero** (H), **Redondeo** (F), **Chaflán** (Mayús+F), **Vaciado**, **Salida**, **Nervio** y **Rosca**. Sin tecla de fábrica excepto las indicadas.
- Repetir y transformar: **Patrón lineal**, **Circular**, **Simetría**, **Combinar**, **Partir** y **Mover cuerpo**. Sin tecla de fábrica.
- Referencias: **Plano** (de desfase, en ángulo, medio, por tres puntos o tangente). Sin tecla de fábrica.

Lo importante de cada una:

- **Extruir** y **Cortar**: la distancia o la condición de fin («ciega», «plano medio», «por todo», «hasta cara», «hasta vértice», «hasta el siguiente»), la dirección y si suma, corta o crea un cuerpo nuevo.
- **Revolución**: el eje (una arista recta, una línea del boceto o un eje del origen) y el ángulo.
- **Agujero**: un boceto con un **punto** en cada centro; métrica (M3 de fábrica), tipo (pasante, avellanado, roscado, inserto, tuerca cautiva, autorroscante), ajuste ISO 273, profundidad «por todo» o en mm y rosca cosmética o modelada. Sin puntos avisa: «ponga un punto en cada centro».
- **Redondeo** y **Chaflán**: la cara (redondea todas sus aristas) o aristas sueltas elegidas en el 3D, y el radio o las distancias.
- **Vaciado**: el grosor de pared y la cara que se abre. **Salida**: el ángulo de desmoldeo, la cara y el plano neutro. **Nervio**: un boceto con la línea del nervio y su espesor. **Rosca**: la cara cilíndrica, métrica, cosmética o modelada ISO, con su holgura radial para impresión FDM (impresión 3D de filamento).
- **Patrón lineal** y **Circular**: la operación a repetir, las copias, la separación o el ángulo y las instancias a saltar. **Simetría**: la operación o el cuerpo entero reflejado en un plano.
- **Combinar**: suma, resta o interseca cuerpos. **Partir**: corta el cuerpo por un plano o cara. **Mover cuerpo**: traslada, gira y opcionalmente copia.

### El árbol y la barra de retroceso

El árbol es la receta: cada operación se construye sobre el resultado de las anteriores. Doble clic en un boceto lo reabre en el contexto Boceto. **Subir** y **Bajar** la reordenan, **Suprimir** la desactiva (las siguientes se reconstruyen sin ella), **Barra aquí** (Ctrl+B) pone la barra de retroceso tras la elegida — las posteriores quedan en gris hasta que la devuelvas al final — y **Primer error** (F4) salta a la primera en rojo.

En el inspector, las referencias (caras, aristas, vértices) se eligen en su lista o con **Elegir en el 3D**: clic sobre el cuerpo tal como era antes de esa operación. Al escribir en un campo, la pieza se recalcula en vista previa e **Intro la acepta** como un solo paso deshacible. Las referencias son topológicas: la app recuerda cada cara por su nombre, no por su número; si tras un cambio la encuentra por parecido, la operación queda en ámbar con «se reasignó por parecido: compruébelo», y si no la encuentra, en rojo con «ya no está en la pieza».

La regeneración es asíncrona: mientras recalcula sigues viendo la última forma buena, en gris.

Bajo el inspector, el panel de medida y propiedades enseña el volumen, la masa con la densidad del material y el centro de gravedad, y corta una sección por plano con su área y sus inercias.

### Los colores de la pieza

- **Color de acento**: operación bien calculada.
- **Rojo**: operación en error; bloquea las que van detrás y la fabricación. F4 va a la primera.
- **Ámbar**: un aviso, casi siempre una referencia reasignada por parecido. Revísala.
- **Gris**: suprimida, detrás de la barra de retroceso o bloqueada por un error anterior.
- En el 3D la pieza se tiñe de rojo si una operación falla, de ámbar con avisos y de gris mientras regenera; el resto del ensamblaje se ve en fantasma.

## El ensamblaje

En Mecánica, con varias piezas:

- **Relación de ensamblaje** (J): eliges el tipo en el combo — coincidente, concéntrica, distancia, ángulo, paralela, perpendicular, tangente, fija, bloqueo, engranaje, piñón y cremallera, tornillo, leva o límites de distancia y de ángulo — y su valor; con el botón **Relación en el 3D** pinchas una cara o eje y luego el segundo (la relación fija se pone con un solo clic sobre la pieza). El solucionador la prueba antes: si es imposible o contradice otra, no se añade; si cuaja, dice qué pieza se movió y cuántos grados de libertad quedan. En la lista, cada relación se edita (valor, invertir, suprimir, quitar).
- **De las uniones** (botón, sin tecla): propone relaciones a partir de las uniones de fabricación que ya haya.
- Cada pieza lleva su estado: el ancla si quedó fija o las flechas con los grados de libertad que le quedan. Arrastrar una pieza libre la mueve y el solucionador mantiene las relaciones al soltar.
- **Interferencias** (botón o I): comprueba choques y holguras sobre una copia, sin bloquear la app. Los choques salen en Comprobaciones en rojo y bloquean Fabricar; si no hay, dice «Sin choques entre piezas».
- **Estudio de movimiento**: **Motor en el 3D** y clic en una cara cilíndrica crean el estudio. Defines las rpm (o la velocidad que marque un sensor del circuito, como un KY-024), la duración y los pasos, y **Calcular** lo resuelve en segundo plano. El deslizador recorre el tiempo, **Reproducir** lo anima y, si choca algo, dice el paso y el instante.
- **Explosionado automático** (botón): crea los pasos de separación desde las uniones. El deslizador va de montado a separado, **Animar** o Ctrl+Mayús+E lo mueve, y cada paso se renombra, se le cambia la distancia en mm, se reordena o se quita.

## Los planos

En el contexto Planos (botón **Planos** o Ver › **Planos de la mecánica**):

- **Pieza del plano**: elige una pieza, un subconjunto explosionado o el conjunto entero.
- **Hoja y vistas**: formato ISO 5457 (automático o un A concreto), escala ISO 5455, el eje del alzado y las casillas de planta, vista lateral izquierda e isométrica. Las vistas salen en primera proyección europea: la planta debajo del alzado.
- **Cajetín** (ISO 7200): título, número, quién dibujó (alias), revisó, aprobó, propietario, revisión, fecha y estado; más la rugosidad general Ra (ISO 1302) y las notas, una por línea. La primera exportación rellena sola la fecha si está vacía.
- **Cotas**: llegan automáticas del modelo. Clic en el texto la selecciona y arrastrar la recoloca. Con una elegida, el campo de tolerancia acepta `±0,1`, `+0,2/0` o un ajuste ISO 286 (`H7`, `k6`); **Aplicar** la graba, **Borrar cota** la quita y **Restaurar automáticas** vuelve a las del modelo.
- **Cota huérfana**: si lo que medía desapareció al cambiar la pieza, la cota sale en rojo y bloquea la exportación. Bórrala o restaura las automáticas.
- **Exportar PDF y DXF…**: primero mira bloqueos; si falta algún dato abre «Antes de exportar el plano» (material, espesor real, acabado, cantidad, kerf, relleno, perímetros y orientación FDM, tolerancia general ISO 2768 y los del cajetín) y escribe el PDF con su DXF al lado.

La hoja se recompone sola cuando cambia el modelo y exportar la trae al día antes de escribir; lo que tocas tú en el plano se puede deshacer con Ctrl+Z.

## Fabricar: qué lo bloquea y cómo arreglarlo

El botón **Exportar SVG, DXF, plantillas PDF, STL y 3MF…** de Fabricar revisa antes de escribir nada: si hay bloqueos no se escribe ningún archivo y la lista sale en **Comprobaciones**. Si hay más de una pieza y aún no has comprobado interferencias, las comprueba él solito.

Lo que suele bloquear, y su arreglo:

- **Comprobación en rojo**: cada línea lleva su «Qué cambiar» y al hacer clic selecciona la pieza. Un choque entre piezas se arregla moviendo o corrigiendo la relación; una pieza que no cabe en la hoja de corte o en la cama de la impresora, cambiando su proceso o su tamaño; una malla importada abierta o ausente, volviéndola a importar.
- **Operación en rojo o bloqueada en la pieza**: entra en la pieza, F4 salta a la primera en rojo y el aviso dice el motivo (un parámetro que no da número, una referencia perdida, un contorno abierto). Arréglala y las que dependen se desbloquean solas.
- **Aviso en ámbar**: no siempre bloquea, pero si la exportación se queja, revisa la referencia reasignada.
- **Datos que faltan en el plano**: material, espesor real, cantidad, kerf, datos FDM, tolerancia general o campos del cajetín; el diálogo los pide antes de exportar. Las cotas huérfanas en rojo y las tolerancias mal escritas bloquean igual.
- **El kerf del láser** se escribe en el campo de Fabricar en milímetros: es la anchura del corte que el láser se come, y se compensa en los SVG y DXF.

Rojo bloquea, ámbar avisa: esa es la regla en toda la pestaña.

## Preguntas frecuentes

- **Pulso Extruir y no pasa nada.** Falta un boceto con un contorno cerrado, o no hay ninguno elegido en el inspector. El aviso «Primero un boceto (S)» va de eso.
- **El agujero dice que el boceto no tiene puntos.** Los centros se dibujan con Punto (Mayús+P), uno por agujero; los extremos de una línea no valen.
- **Cambié una cota y algo se rompió.** Ctrl+Z deshace el cambio entero. Para mirarlo, F4 salta a la primera operación en rojo y el árbol dice cuál referencia se perdió o se reasignó.
- **¿Puedo escribir una unidad o una fórmula en un número?** Sí: `40`, `1.5 in`, `ancho/2 + kerf`, `min(T, 4)`. Funciones como `min`, `max`, `abs`, `sqrt`, `round` y la constante `pi` están soportadas.
- **¿Dónde se guardan las piezas?** Dentro del `.unicomp`, junto con todo lo demás; no hay archivos CAD aparte.
- **Arrastro una pieza y no se deja.** Alguna relación se lo impide: las que quedan libres se mueven y el solucionador las recoloca al soltar.
- **El plano enseña cotas en rojo.** Son huérfanas: su geometría desapareció al regenerar la pieza. Bórralas o restaura las automáticas.
- **La exportación no escribe nada.** Mira Comprobaciones: algo está en rojo. No es un fallo del botón, es que un bloqueo lo impide.
