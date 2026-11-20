# Animación

El panel de animación pone tiempo al montaje: mueves una pieza, la giras o la haces desaparecer a lo largo de los segundos, cambias de cámara con un marcador y lo ves reproducir en el 3D. Es el modelo de Blender (claves, curvas con manejadores, marcadores, cámaras ligadas a marcadores) con sus mismas teclas, así que lo que sabes de Blender vale aquí. Salir a vídeo, la animación generada desde la guía y la grabación de la simulación llegan en las rondas siguientes (A2 y A3); esta guía cubre lo que ya hay: el panel.

La animación **nunca mueve el montaje**: lo lee y lo pinta encima mientras el panel está abierto. Mover R1 en la línea de tiempo no la mueve en el esquema ni en la lista de materiales, y cerrar el panel devuelve las piezas a donde las pusiste. Todo se deshace con Ctrl+Z (una clave, un arrastre o un marcador es un paso) y se guarda dentro del `.unicomp` y del proyecto en carpeta.

## Abrir el panel

**Ver › Panel de animación** (Ctrl+Mayús+T) abre una banda bajo el lienzo, en Montaje, Dividido y Mecánica. En Esquema, Código y dentro de un boceto, una pieza o un plano no hay animación y el panel no aparece. El separador de arriba cambia su alto (arrastrado hasta abajo, o con doble clic, lo cierra).

## La barra de tiempo

| Control | Qué hace |
|---|---|
| ⏮ ◀ ▶ ▶ ⏭ | Al principio, cuadro anterior, reproducir o parar, cuadro siguiente, al final |
| «Cuadro 12 · 0,40 s» | Dónde está el cabezal, en cuadros y en segundos |
| Tasa | 24, 23,976, 25, 29,97, 30, 50, 59,94 o 60 cuadros por segundo. Cambiarla no mueve las claves: están en el tiempo, no en cuadros |
| Duración | Los segundos de la animación; el rango fuera de ella sale atenuado |
| Bucle | Al llegar al final vuelve al principio (activo de fábrica) |
| ● Autoclave | Ver más abajo |
| Insertar clave ▾ | Ubicación y giro, solo ubicación, solo giro, visible u oculta |
| Claves ▾ | Interpolación, manejadores, escalar el tiempo, elegir todas, copiar, pegar y borrar |
| Marcador | Pone o quita el marcador del cuadro |
| Cámaras ▾ y el icono de cámara | Cámaras de la animación y mirar por la que manda |

El tiempo va en los **ticks de Rodaje** (705 600 000 por segundo), así que cada cuadro cae exacto en el cuadro de Rodaje, también a 29,97. Reproduciendo, la vista se evalúa entre cuadros para que salga fluida; parado, en el cuadro exacto. Si el equipo no llega a la tasa, salta cuadros y lo dice en la barra de arriba («24 de 30 fps»).

## Poner claves

1. Elige una pieza (o varias) en el montaje. En Mecánica, las piezas del árbol.
2. Lleva el cabezal al cuadro que quieras: clic en la regla o ← →.
3. **I** inserta clave de ubicación y giro de lo elegido; **Alt+I** quita las del cuadro. Cada clave es un rombo en la Hoja de claves, una fila por objeto y una por canal (ubicación X, Y, Z; giro W, X, Y, Z; visibilidad).
4. Otro cuadro, otra posición, otra **I**: entre dos claves la pieza se mueve con una curva suave (Bézier con manejadores auto-limitados, que no se pasa de su valor). El giro es un cuaternión con camino corto, sin el bloqueo de cardán.

Una pieza que sale de la animación con **Visible/Oculta** desaparece del 3D a partir de su clave: la visibilidad es siempre un salto, nunca un fundido.

### Autoclave

El botón rojo **● Autoclave** hace lo que en Blender: con él encendido, soltar una pieza en otro sitio (o girarla con R) **no mueve el montaje, inserta clave** en el cuadro actual, y el marco del lienzo se pone rojo para que se note. Si la pieza no tenía animación, además guarda su posición de siempre en el primer cuadro (Blender no lo hace; aquí evita que la pieza salte al principio).

Con el panel abierto y el autoclave apagado, una pieza con claves no se deja mover a ciegas: la barra de estado dice «R1 está animada: activa el autoclave (●) o pon una clave con I». Una pieza sin claves se mueve como siempre.

## Hoja de claves y Curvas

- **Hoja de claves:** un rombo por clave. Clic elige (Mayús o Ctrl suma o quita), arrastrar en vacío elige por caja, arrastrar una clave elegida la lleva en el tiempo cuadro a cuadro (se pega a los cuadros) y suelta todas las elegidas a la vez. La fila de un objeto lleva el rombo de todas sus claves en ese cuadro. Clic en el nombre de una fila elige todas sus claves.
- **Curvas:** la F-curve de cada canal, con los colores X rojo, Y verde, Z azul y W gris. Las claves elegidas enseñan sus manejadores: arrastrar uno lo cambia y lo vuelve alineado (el otro lado gira con él). Arrastrar la clave la lleva en el tiempo y en valor. Clic en el nombre de un canal lo oculta o lo muestra.
- **Regla:** clic o arrastrar recorre el tiempo. Los marcadores son banderas; arrastrar uno lo mueve, clic derecho lo renombra o lo quita.
- **Rueda** acerca el tiempo hacia el puntero; Ctrl+rueda lo desplaza y Mayús+rueda desplaza las filas (o, en Curvas, acerca los valores). Botón central o derecho arrastra el lienzo. **Inicio** lo encuadra todo.

### Interpolación y manejadores

**T** (o Claves › Interpolación) cambia el tramo que empieza en cada clave elegida: Constante, Lineal, Bézier, o las facilidades de Rodaje (entrada suave, salida suave, ambas, rebote, elástico: la misma curva que en el editor de vídeo). **V** cambia el tipo de manejador: automático limitado (el de fábrica), automático, vectorial, alineado o libre. Una clave nueva hereda la interpolación de la anterior, como en Blender. La extrapolación de fábrica es constante: antes de la primera clave y después de la última la pieza se queda quieta; Claves › Extrapolación la cambia a lineal o a **ciclo** (repite el tramo entre la primera y la última clave, para un giro sin fin).

## Marcadores y cámaras

**M** pone un marcador en el cuadro (otra vez lo quita). **Cámaras ▾ › Añadir una cámara desde la vista** crea una cámara donde está ahora la vista del lienzo y le pone su primera clave; muévela en otro cuadro con la vista y **I** (o con «Insertar clave» con la cámara elegida) y se anima como una pieza. **Ctrl+B** liga la cámara elegida al marcador del cuadro: desde ahí manda esa cámara, hasta el siguiente marcador con cámara. Antes del primero manda la del primero, como en Blender.

**Num 0** (o el icono de cámara) mira por la cámara que manda en el cabezal: la vista del lienzo la sigue mientras reproduces o recorres el tiempo. Arrastrar el lienzo o la rueda suelta la cámara y la vista se queda donde esté; Num 0 mientras la sigues devuelve la vista libre que tenías.

## Atajos

Con el foco en el panel (un clic en la hoja o en la regla) valen las teclas de Blender y mandan sobre las globales de la misma tecla:

| Tecla | Acción |
|---|---|
| Espacio | Reproducir o parar |
| ← → | Cuadro a cuadro |
| ↑ ↓ | Clave siguiente o anterior |
| Mayús+← / Mayús+→ | Al principio o al final |
| I / Alt+I | Insertar clave / quitar la del cuadro |
| Supr | Borrar las claves elegidas |
| A | Elegir todas |
| M | Marcador |
| Ctrl+B | Ligar la cámara al marcador |
| T / V | Interpolación / tipo de manejador |
| Ctrl+C / Ctrl+V | Copiar claves / pegarlas en el cuadro actual (en la pieza elegida si lo copiado era de un solo objeto) |
| Ctrl+Tab | Hoja de claves o Curvas |
| Ctrl+Mayús+T | Abrir o cerrar el panel (en cualquier sitio) |
| Num 0 | Mirar por la cámara de la animación (en cualquier sitio; Ctrl+Num 0 es la de las webcams del montaje) |

Todas se pueden reasignar en Ayuda › Atajos (F1); la lista de fábrica completa está en [atajos.md](atajos.md). Fuera del panel, **I** sigue siendo «Animar corriente» en Montaje e «Interferencias» en Mecánica.

## Lo que todavía no hace

- Los cables, los rótulos y los avisos del 3D **no siguen a la pieza animada**: se quedan donde está el montaje. La animación mueve la pieza, no lo conectado a ella.
- La opacidad y el color de los materiales tienen su canal en el archivo pero el 3D todavía no los pinta. Tampoco el explosionado ni el corte de sección.
- Sin render a imagen o vídeo, ni «Editar en Rodaje», ni la animación generada desde la guía o el explosionado, ni grabar la simulación: son las rondas A2 y A3.
- La rotación de las cámaras no tiene alabeo (la vista del lienzo siempre tiene el cielo arriba).
- En Mecánica, una pieza con copias (cantidad mayor que 1) mueve todas sus copias con el mismo movimiento relativo.
