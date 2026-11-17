# La pestaña Mecánica

Mecánica diseña la parte física del proyecto: la carcasa, el mástil, los soportes y la tornillería que sostienen la electrónica. Sirve para ver el conjunto en 3D, comprobar que las piezas aguantan sus cargas y sacar los archivos para fabricarlas (láser, corte a mano o impresión 3D).

Se llega de tres maneras: la tecla **Ctrl+4**, el menú Ver › **Mecánica** o el botón **Mecánica** de la barra de pestañas, junto a Montaje, Esquema y Dividido.

Al entrar, el lienzo deja de enseñar la protoboard y enseña las piezas; el panel de la derecha lleva, de arriba abajo: el resumen, los botones de los contextos, Fabricar, el árbol de Piezas, el Ensamblaje, el Inspector, Cambiar en cadena, Alternativas, Comprobaciones y la Lista de materiales. Todo se deshace con Ctrl+Z y se guarda dentro del `.unicomp` con Ctrl+S.

## Recorrido con la estación meteorológica

El ejemplo `guias\estacion-mecanica.unicomp` es la mecánica completa de la estación: caseta, mástil, rotor del anemómetro, abrigo de platos y ventilador, en MDF de 3 mm para cortar en láser.

1. Si el montaje no tiene piezas mecánicas, la pestaña ofrece los botones de ejemplo; pulsa **Estación en MDF (láser)**. Si no, abre el archivo con Archivo › **Abrir…** (Ctrl+O) y entra a Mecánica con Ctrl+4.
2. El resumen de arriba dice «151 piezas en 48 referencias; masa …» y, si algo falla, cuántas comprobaciones están en rojo.
3. En **Piezas**, el árbol agrupa el conjunto: Caseta, Mástil, Punta, Rotor, Abrigo, Ventilador y Plantillas. Haz clic en «Mástil»: se resalta en el 3D y el inspector dice que es un tubo PVC de ½" cortado a 400 mm.
4. En **Comprobaciones** están las cuentas del proyecto: el mástil y el tornillo M8 a flexión con viento de 150 km/h, el aplastamiento del zócalo, el rodamiento 608 a toda velocidad y el pincho del rotor. Haz clic en una para ir a su pieza.
5. En **Fabricar**, revisa el kerf (0,15 mm de fábrica) y pulsa **Exportar SVG, DXF, plantillas PDF, STL y 3MF…**. Elige la carpeta: salen `laser\mdf-3mm-hoja-1.svg` y `.dxf` (dos hojas de 600 × 400) y `plantillas.pdf` con las piezas cortadas a mano.
6. Prueba el cambio en cadena: en «Láminas que se cambian» elige «MDF de 3 mm», en «Material nuevo» «Cartón corrugado de 3 mm» y pulsa **Cambiar todas**. La pestaña recalcula sola ranuras, encajes, esfuerzos, masas y lista; Ctrl+Z lo deshace. El archivo `estacion-mecanica-carton.unicomp` es justamente eso.
7. Pulsa **Interferencias (I)**: comprueba que ninguna pieza atraviesa a otra. Un choque deja la exportación bloqueada.

## Las piezas

Cada pieza es de un tipo y se fabrica por un proceso; los dos se ven en el árbol y en el inspector.

- **Lámina:** un perfil 2D más un espesor (los muros y techos de la caseta). Proceso láser, router CNC o a mano.
- **Perfil:** un tubo, varilla o pincho cortado a un largo (el mástil de 400 mm). Proceso segueta o comprado.
- **Comercial:** tornillos, tuercas, arandelas, rodamientos e imanes por su referencia de la biblioteca («DIN933-M8x60», «608-2Z»). Siempre comprado.
- **Importada:** una malla STL o 3MF traída de otro programa (la cúpula del difusor), normalmente para imprimir.
- **Modelada:** una pieza del CAD paramétrico propio, con su árbol de operaciones.

La cantidad cuenta: una sola referencia puede ser varias copias (los 96 aros separadores del abrigo).

### Árbol y selección

El árbol agrupa las piezas por su grupo («Sin grupo» si no tienen). Cada fila enseña el nombre, la cantidad, el material con el espesor y el proceso, más un icono con el estado peor de sus comprobaciones. Un clic elige la pieza: se resalta en el 3D y sale en el inspector. Ctrl+clic suma piezas a la selección (y sobre una ya elegida la quita) y Mayús+arrastre elige por caja: de izquierda a derecha solo lo que queda entero dentro, al revés todo lo que toca, como en SolidWorks. Si a una pieza le quedan grados de libertad, arrastrarla en el 3D la mueve y el ensamblaje responde moviendo lo mínimo; al soltar, el cambio queda en un paso de deshacer. F encuadra la escena, 7 la pone cenital y G muestra la rejilla.

### Crear y editar

Arriba del panel hay cuatro botones que abren contextos propios de la misma pestaña:

- **Nueva pieza** crea una pieza modelada y la abre en el contexto Pieza (Ver › Pieza de la mecánica).
- **Editar pieza** abre la pieza modelada elegida en ese contexto.
- **Bocetos (CAD)** abre el contexto Boceto (Ver › Boceto de la mecánica).
- **Planos** abre el plano de la pieza elegida (Ver › Planos de la mecánica), con vistas, cotas y cajetín, exportable a PDF y DXF.

En cada contexto la barra dice la ruta (por ejemplo «Mecánica › Pieza») y **Volver a Mecánica** regresa. Los bocetos, las operaciones de la pieza y los planos siguen el mismo historial de deshacer del montaje.

### Importar

**Importar STL o 3MF…** trae piezas de otro programa (OpenSCAD, Blender…): un STL es una pieza y un 3MF una por objeto. Cada una entra como pieza importada en PLA, con capa de 0,2 mm, 4 perímetros y 20 % de relleno, y su malla queda dentro del `.unicomp`. Si la malla no está cerrada, Manifold intenta repararla; si no puede, la pieza se ve igual pero su comprobación queda en rojo y bloquea Fabricar.

## Materiales

La biblioteca trae maderas y cartones (MDF, triplex, cartón corrugado y paja), acrílico, plásticos de impresión (PLA, PETG, ABS), metales, tubo PVC y bambú, cada uno con densidad, módulo elástico y resistencia con su fuente. El material de una pieza se ve en el inspector y se cambia con las alternativas o con el cambio en cadena.

Un material marcado como aproximado (dato pendiente de verificar) no bloquea: sus comprobaciones salen en ámbar y el aviso queda anotado.

El espesor de una lámina puede ser una expresión con las variables T (el espesor nominal) y Kerf; el inspector enseña «espesor nominal; real «T» = …». Como las ranuras y pestañas se dibujan en T, al cambiar de material las medidas se reevalúan solas.

## Comprobaciones de esfuerzo

La lista de **Comprobaciones** junta lo verificado con fórmulas cerradas (nivel 1): vigas en voladizo y continuas, pandeo, tracción, la sección de una malla cortada, aplastamiento de canto, rodamientos, remaches impresos, roscas en plástico y calentamiento. Además, por sí solas se comprueban:

- los encajes pestaña–ranura de cada unión (juego entre 0 y 0,2 mm);
- el asiento de cada rodamiento en su alojamiento y su eje;
- que cada pieza tenga un material de la biblioteca que aguante lo que se le pide;
- que una lámina con líneas de doblez sea de un material que se dobla;
- que las mallas importadas estén cerradas y las piezas impresas quepan en la cama;
- las relaciones del ensamblaje que no se cumplen y, si se comprobaron, los choques de la interferencia.

Los colores:

- **Verde:** cumple el objetivo.
- **Ámbar:** cumple, pero el dato del material es aproximado. Deja exportar, con el aviso anotado.
- **Rojo:** no cumple. Bloquea la exportación y debajo dice «Qué cambiar: …».

El objetivo depende del material: metales con factor de seguridad (FS) ≥ 2 contra el límite elástico; madera, cartón y acrílico ≥ 3 contra la rotura; plásticos impresos contra su admisible, más exigente si la carga es sostenida. Las flechas se comparan con L/500 en carga sostenida y L/200 en corta.

Cada fila dice qué es, el esfuerzo contra el admisible y el FS con su objetivo. La pista al pasar el ratón da el detalle completo y «de dónde sale»: la fórmula usada y la fuente del material. Un clic en la fila selecciona la pieza.

Debajo de las Comprobaciones está la sección **Esfuerzos (elementos finitos)** (nivel 2), que analiza una pieza en 3D con una malla de tetraedros: muestra el mapa de tensiones de von Mises o desplazamiento, marca el peor nodo y orienta sobre concentraciones de carga y deformaciones. No bloquea la exportación (eso lo decide el nivel 1). Los detalles, las cinco condiciones de contorno y el recorrido paso a paso están en [esfuerzos.md](esfuerzos.md).

## Inspector

Con una pieza elegida, el inspector da: nombre e id, grupo, cantidad, material, espesor nominal y real, área neta, largo, la malla (triángulos, volumen, medidas y si es estanca o no), los ajustes de impresión (capa, perímetros y relleno), la masa y el tiempo estimado por pieza, la referencia comercial completa, el proceso y las notas, más sus comprobaciones (las rojas con ⛔).

## Cambiar en cadena y alternativas

**Cambiar en cadena** sustituye el material de todas las piezas que lo comparten, en un solo paso de deshacer:

- *Láminas:* en «Láminas que se cambian» elige el material y espesor actual («MDF de 3 mm»), en «Material nuevo» el destino (MDF, cartón, triplex o acrílico en los espesores que se venden) y pulsa **Cambiar todas**.
- *Impresas:* elige el plástico actual y el nuevo (PLA, PETG, ABS…) y pulsa **Cambiar todas las impresas**.

Al cambiar se recalcula solo lo que se deriva del modelo: las medidas en T y Kerf, los encajes y los asientos, las comprobaciones, las masas, la lista de materiales y las hojas o tandas. El texto de debajo cuenta qué cambió, qué mejoró, qué empeoró y si algo quedó en rojo.

**Alternativas**, con una pieza elegida, lista los candidatos compatibles: otros materiales y espesores de lámina, otro plástico o más relleno para una impresa, otras referencias de la misma familia y talla para un comercial (un tornillo más largo, otro rodamiento). Cada candidato lleva su FS recalculado y su masa; los que no sirven van tachados con el motivo. Un clic lo aplica: en un comercial cambian todas las piezas de la referencia; en las demás, solo esa pieza.

## Lista de materiales

Al final del panel está la compra: láminas por material y espesor (cuántas hojas de 600 × 400 salen al láser o los m² para cortar a mano), perfiles por largo, comerciales con su designación de compra («Tornillo DIN 933 M8 × 60, 8.8»), piezas impresas con gramos y minutos por pieza, importadas, ferretería y objetos de uso. El resumen de arriba da la masa total y, si hay impresión, los kilogramos, las horas y las bobinas de 1 kg.

## Ensamblaje, en corto

La misma pestaña monta el conjunto:

- **Relaciones:** con el tipo elegido en la lista y **Relación en el 3D (J)**, dos clics en las caras o ejes de las piezas (Esc cancela). **De las uniones** las propone a partir de las uniones de fabricación. La lista dice los grados de libertad que quedan (⚓ fijo, ↻ libre) y marca en rojo las que no se cumplen; cada una se edita (valor, límites, invertir, suprimir) o se quita.
- **Estudio de movimiento:** **Motor en el 3D** y un clic en una cara cilíndrica crean un motor; se ajustan rpm (o un sensor del circuito), duración y pasos, **Calcular** lo corre detectando choques paso a paso y **Reproducir** lo mueve, con su gráfica.
- **Física al simular:** con la casilla marcada, al correr la simulación las piezas caen, giran en sus relaciones y chocan de verdad, y se arrastran con un muelle. La guía completa está en [fisica.md](fisica.md).
- **Interferencias (I):** choques y contactos entre piezas; un choque bloquea Fabricar.
- **Explosionado:** **Explosionado automático** crea los pasos por las uniones; el deslizador y **Animar** (Ctrl+Mayús+E) lo muestran; cada paso cambia su distancia, sube, baja o se quita.

## Fabricar

El bloque **Fabricar** lista arriba todo lo que impide exportar. Cuando no queda nada, el botón se habilita.

1. Escribe el **Kerf**: lo que quema el láser, en milímetros (0,15 de fábrica). Los contornos se compensan solos en los archivos.
2. Pulsa **Exportar SVG, DXF, plantillas PDF, STL y 3MF…** y elige la carpeta (el diálogo propone el nombre `plantillas.pdf`).

Lo que se escribe:

| Archivo | Qué es |
|---|---|
| `laser\<material>-<espesor>mm-hoja-N.svg` y `.dxf` | Una hoja por material y espesor (600 × 400 mm, 5 mm de margen y 3 entre piezas), ya compensada por kerf. Rojo de 0,1 mm = cortar, negro = grabar, azul = doblar. |
| `impresion\stl\<pieza>.stl` | Un STL binario por pieza impresa, ya orientada como va en la cama. |
| `impresion\<tanda>-N.3mf` | Las camas de impresión: una tanda por material y grupo, con cada pieza acomodada. |
| `plantillas.pdf` | Plantillas 1:1 de las piezas cortadas a mano: línea continua para cortar, azul a trazos para doblar, naranja para pegar y gris de referencia, con el nombre y la cantidad, una regla de control de 100 mm y el aviso «imprimir al 100 %». Una pieza mayor que la hoja sale en mosaico con 10 mm de solape y marcas de unión. |

Si el montaje tiene más de una pieza y todavía no corriste las interferencias, Fabricar las comprueba solo antes de escribir nada.

## Qué bloquea la exportación

Nada sale a fabricación con algo en rojo, y no hay botón para saltarlo: se arregla o se cambia la pieza. La lista de encima del botón nombra cada motivo; en la tabla, cómo resolverlo.

| Motivo | Qué hacer |
|---|---|
| Una comprobación en rojo | Seguir el «Qué cambiar» de su fila: más sección, otro material, menos carga. |
| Encaje fuera de 0–0,2 mm | Poner ranura y pestaña del mismo espesor, o ajustar la ranura a la T de la pestaña. |
| Asiento de rodamiento suelto o apretado | Volver al rodamiento que pide el alojamiento, o llevar el agujero y el eje a su medida. |
| Material que no está en la biblioteca | Elegir uno de la biblioteca, o definirlo en el proyecto. |
| Doblez en un material que no se dobla | Pasar la pieza a cartón o cartulina. |
| Malla importada abierta o que falta | Reimportarla (Manifold la repara si puede) o arreglarla en el programa de origen. |
| Una pieza que no cabe en la hoja ni en la cama | Partirla con una unión, o cambiarla de proceso. |
| Pieza modelada sin regenerar o con una operación en rojo o ámbar | Esperar a que termine de regenerarse, o arreglar la operación en su árbol (F4 va al primer error). |
| Relaciones que no se cumplen | Corregirlas en su editor, suprimirlas o quitarlas. |
| Choques entre piezas | Mover las piezas que chocan; I los lista y los nombra. |

Las comprobaciones en ámbar (dato de material aproximado) no bloquean.

## Preguntas frecuentes

**¿Por qué no puedo pulsar Exportar?** Porque hay bloqueos: la lista de encima del botón los nombra. Si el montaje no tiene piezas, tampoco se habilita.

**¿Qué es el kerf?** Lo que quema el láser al cortar: el contorno real queda algo más pequeño que el dibujado. La app lo compensa al exportar, así que solo hace falta medirlo una vez en tu máquina (la «Probeta de ajuste» del ejemplo sirve para eso).

**¿Cambiar de material rompe los encajes?** No si las dos piezas del encaje cambian juntas: la ranura está dibujada en T y sigue al nuevo espesor. Si solo una pieza pasa a otro espesor (por una alternativa), el juego sale de 0–0,2 mm y el encaje se pone en rojo.

**¿Los datos de los materiales son de fiar?** Cada material lleva su fuente. Los pendientes de verificar van marcados y sus comprobaciones salen en ámbar: exportan, pero el aviso queda anotado.

**¿Las piezas electrónicas cuentan?** La mecánica solo lee el circuito: si el montaje trae cuerpos electrónicos, quitar una pieza del montaje quita su cuerpo mecánico y las cargas que colgaban de él.

**¿Y las cargas y apoyos?** Viajan dentro del `.unicomp`, como las de la estación (el viento a 40 y a 150 km/h). Al cambiar una pieza o un material, las comprobaciones que las usan se rehacen solas.

**¿Qué hago con los archivos?** El SVG o el DXF van al programa del láser (LightBurn, Inkscape), el STL y el 3MF al laminador (PrusaSlicer, Creality Print) y `plantillas.pdf` a la impresora, siempre al 100 %: la regla de control de cada hoja debe medir 100 mm.

## Atajos de la pestaña

| Acción | Tecla |
|---|---|
| Abrir Mecánica | Ctrl+4 |
| Relación de ensamblaje | J |
| Interferencias | I |
| Explosionar o reunir | Ctrl+Mayús+E |
| Encuadrar la escena | F |
| Cenital | 7 |
| Rejilla | G |

El resto de atajos, también los de los contextos Boceto y Pieza, está en la lista completa: Ayuda › **Atajos** (F1) o [atajos.md](atajos.md).
