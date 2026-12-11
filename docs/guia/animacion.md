# Animación

El panel de animación pone tiempo al montaje: mueves una pieza, la giras o la haces desaparecer a lo largo de los segundos, cambias de cámara con un marcador y lo ves reproducir en el 3D. Es el modelo de Blender (claves, curvas con manejadores, marcadores, cámaras ligadas a marcadores) con sus mismas teclas. También permite generar animaciones, grabar la simulación y exportar imágenes, vídeo o un proyecto editable de Rodaje.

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

## Animaciones generadas

**Generar ▾** en el panel (o Ver › Generar animación, o la paleta) hace las animaciones que más se usan sin poner una clave a mano. Todas dejan **claves normales**: después se retocan como cualquier otra. Cada una es **un paso de deshacer** (Ctrl+Z la quita entera). Generar otra vez la misma rehace sus claves desde la fuente. Si habías retocado alguna, la barra de estado lo dice y Ctrl+Z la devuelve. Los canales que no son suyos (un giro que pusiste tú a una pieza) y los marcadores que ya había no se tocan.

- **Montaje paso a paso desde la guía.** Con la guía del montaje abierta (Guía › Abrir guía…), cada «Coloca» hace aparecer su pieza, que baja 60 mm hasta su sitio frenando. Cada «Conecta» hace **crecer** su cable de un extremo al otro. Cada paso dura 1,5 s y lleva un marcador con su texto («Paso 4: Coloca R2…»). La cámara «Guía» encuadra lo de cada paso; mírala con Num 0. La guía de la estación da 78 pasos, casi dos minutos. Los pasos que tu montaje no tiene (una pieza que no pusiste) se saltan y se cuentan.
- **Explosionado y ensamblado desde el CAD.** Las piezas de Mecánica se separan paso a paso, en el orden de los pasos del explosionado (Mecánica › Explosionado), 1,5 s cada uno. Si el montaje no tiene pasos guardados, usa los automáticos por las uniones y relaciones (C4) **sin guardarlos**. El ensamblado es lo mismo al revés: empieza separado y se monta. Uno sustituye al otro.
- **Giro alrededor.** La cámara «Giro» da una vuelta a la escena en 8 s, un poco desde arriba y a la distancia que la encuadra entera, en ciclo (la animación puede durar más y sigue girando). En Mecánica rodea las piezas; en Montaje, la protoboard y lo colocado. Al generarla ya se mira por ella. Es lo que más se usa en una exposición.

## Grabar la simulación

Con la simulación corriendo (F5), **● Grabar toma** (Mayús+R con el panel enfocado) guarda lo que pasa: tensiones y corrientes, LED encendidos o quemados, resistencias al rojo, los avisos, el ángulo de los servos y motores, lo que muestran las pantallas (LCD, OLED) y, con «Física al simular», dónde está cada pieza. Graba en **tiempo de simulación**: si la simulación iba a ×0,6, la toma se ve a velocidad real igual. Pulsa otra vez para parar; parar o reiniciar la simulación y cambiar el circuito también la terminan, y no pasa de 10 minutos (ni de 256 MB). Si el circuito cambió o abriste otro montaje mientras grababas, la toma se descarta y la barra de estado lo dice: ya no se podría reproducir.

La toma es una **pista** que empieza en el cuadro donde estaba el cabezal al grabar, con un marcador «Toma N». Con la simulación parada y el panel abierto, al reproducir o recorrer ese tramo el 3D, el esquema, el inspector y el multímetro (la tensión y la corriente del instante) enseñan lo grabado **sin volver a simular**: dos reproducciones son idénticas y no dependen de lo rápido que vaya el equipo. Encima se puede animar la cámara con claves normales. Se guarda dentro del proyecto (`anim/toma1.bin`). Deshacer quita la pista. Si una pista no se puede enseñar (falta su archivo, está dañada o el circuito cambió), la barra de estado lo dice al pasar el cabezal por ella.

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
| Mayús+R | Grabar o parar la toma de la simulación |

Todas se pueden reasignar en Ayuda › Atajos (F1); la lista de fábrica completa está en [atajos.md](atajos.md). Fuera del panel, **I** sigue siendo «Animar corriente» en Montaje e «Interferencias» en Mecánica.

## Lo que todavía no hace

- Los cables **no siguen a la pieza animada**: se quedan donde está el montaje. En el montaje paso a paso no se nota porque cada cable aparece cuando su pieza ya está en su sitio. En la vista previa tampoco siguen los rótulos y avisos; la exportación de A3 sí los sitúa sobre la pieza animada y los oculta con ella.
- La opacidad y el color de los materiales tienen su canal en el archivo pero el 3D todavía no los pinta. Tampoco el corte de sección. Las trayectorias del explosionado se activan con **Trayectorias**.
- Sin guía no hay montaje paso a paso: todavía no se extrae el orden de colocación del historial de versiones.
- El desenfoque de movimiento y la profundidad de campo todavía no están disponibles; Render final mejora antialias, luz y contactos.
- La rotación de las cámaras no tiene alabeo (la vista del lienzo siempre tiene el cielo arriba).
- En Mecánica, una pieza con copias (cantidad mayor que 1) mueve todas sus copias con el mismo movimiento relativo.

## Exportar y reanudar (resultado de A3)

Abre **Exportar…** en el panel de animación. Elige 720p, 1080p o 4K y el formato. Se exporta el rango completo con los fps de la animación, desde una copia del montaje: puedes seguir editando mientras la cola trabaja.

- **Secuencia PNG:** una carpeta con `cuadro_000001.png`, `cuadro_000002.png`… y fondo transparente opcional. El selector pide un nombre terminado en `.png`; se usa ese nombre sin extensión como carpeta. Es la salida recomendada si necesitas reanudar: los cuadros escritos y comprobados no se repiten. Conserva el archivo oculto `.unicomp-render.json` junto a las imágenes.
- **MP4 H.264 / HEVC:** codificación de Windows, con transformaciones de hardware habilitadas y la alternativa del sistema cuando la ofrece Windows. Cada opción se comprueba codificando un cuadro; si no está disponible, queda desactivada con el motivo. En Windows N puede faltar Media Foundation. PNG y GIF siguen disponibles.
- **GIF:** limita el lado mayor a 640 píxeles y usa 15 fps. Su fondo es opaco.
- **Editar en Rodaje:** guarda un `.rodaje` y `video/plano_01.mp4`, etc., en una carpeta que no tenga ya `video/`. Cada cambio de cámara inicia un clip; conserva marcadores y los textos de la guía como títulos editables. Tras terminar, **Abrir en Rodaje** usa la asociación de Windows; si no existe, abre la carpeta. Lleva contigo el proyecto y su carpeta `video/`.
- **Más formatos con Rodaje:** ProRes 4444 con alfa y AV1 aparecen desactivados si no se encuentra un FFmpeg LGPL compatible o su codificador no funciona. Se usa el localizador y verificador de Rodaje; no se descarga FFmpeg. Una instalación que no esté en sus rutas puede indicarse mediante `RODAJE_FFMPEG`.

**Añadir y renderizar** guarda la copia y arranca la cola. **Solo añadir a la cola** permite preparar varios trabajos. En **Cola de render…** puedes ver su estado, cuadros, fps, tiempo restante y miniatura, pausar o iniciar/reanudar. También procesa los trabajos añadidos mientras está funcionando. Un trabajo fallido muestra su motivo y no impide los siguientes.

Al cerrar Unicomp la cola se pausa y conserva las copias. Al abrirlo, entra en la cola y pulsa **Iniciar / reanudar**. PNG continúa por los cuadros que faltan (también repara los dañados). MP4, GIF y Rodaje vuelven a empezar el trabajo incompleto; cancelar elimina sus temporales y conserva el archivo anterior. Un resultado terminado se abre con el botón de su fila.

**Trayectorias** muestra las líneas del explosionado en Mecánica; la opción del diálogo permite incluirlas en el archivo. Se calculan desde las claves actuales, por lo que siguen los retoques. El render reproduce la toma grabada sin arrancar la simulación ni los micros.

## Render final (A4)

Render final usa las luces, sombras, HDRI, materiales PBR y texturas del montaje, compartidos con la vista previa de F12. Sin configuración de luces, ambos usan el estudio procedural de Unicomp. Un montaje con luces y sin HDRI usa un entorno uniforme multiplicado por Ambiente.

La vista previa con luces y el final usan la vista **AgX del display sRGB de Blender 5.1**, sin look adicional. La previa usa exposición 0. Para preparar su LUT local, ejecuta `build\obtener-agx.ps1` (opcionalmente `-Blender <carpeta de Blender 5.1>`). La LUT no se versiona; si falta, el render indica cómo obtenerla.

Las superficies del final son opacas: el alfa menor que 1 de BaseColor o de su textura no produce transparencia, a diferencia de la vista previa. El fondo y los bordes suavizados sí conservan su alfa para PNG.

El fondo transparente de Render final solo se aplica a PNG; los demás formatos incluyen el fondo del entorno del montaje.

Activa **Render final (sombras, oclusión, HDRI y AgX)** en Exportar. Elige 16, 32 o 64 muestras: más muestras suavizan bordes y sombras. Las muestras se promedian antes de aplicar el tono; el resultado es repetible y no depende de la velocidad de reproducción.

La iluminación del montaje se completa con sombras suaves por muestras y oclusión de contactos. **Intensidad del HDRI** cambia su contribución y **Rotación del HDRI** mueve sus reflejos. **Exposición** se expresa en pasos: +1 duplica la luz antes de AgX. El tono reduce la saturación de las luces intensas.

**Plano de sombra bajo el montaje** añade un suelo invisible a −5 mm: solo aparece su sombra. No sustituye los suelos reales de Mecánica. Desactívalo si la pieza está por debajo de esa altura. **Fondo transparente en PNG** conserva la cobertura de los bordes y la sombra para componer en Rodaje; con el fondo desactivado se ve el HDRI. MP4 y GIF siguen componiendo cualquier alfa restante sobre fondo oscuro.

**Vista previa de Render final** muestra el instante actual a 640 × 360, refinándolo por muestras dentro del diálogo, sin crear archivos de salida ni cambiar el montaje. Vuelve a pulsar después de modificar las opciones. Cerrar el diálogo cancela el cálculo. Durante la exportación, la miniatura de la cola también se refina y muestra el número de muestras; pausar interrumpe entre muestras y no publica un cuadro parcial.

Las opciones quedan guardadas por trabajo. Cambiar muestras, exposición, HDRI o plano de sombra impide reanudar los PNG anteriores para no mezclar calidades: elige otra carpeta para exportar con las nuevas opciones. Los cuadros originales se conservan. La vista con luces comparte el sombreado y AgX con el final; el final añade muestreo y oclusión. La rugosidad viene del material y su textura; no hay trazado de rayos, refracción ni cáusticas. Las sombras y la oclusión dependen del encuadre: no reemplazan a Cycles para escenas de gran extensión.
