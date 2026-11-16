# Lámina, cajas y chapa

La pestaña **Mecánica** (Ctrl+4) corta y dobla láminas: cajas de MDF, triplex, acrílico o cartón para el láser, bisagras vivas que curvan la pieza al salir de la máquina y chapa doblada con su desarrollo exacto. Todo son **operaciones del árbol** del contexto Pieza, igual que las de [cad.md](cad.md): no hay un asistente aparte, cada una se edita en su inspector, se deshace con Ctrl+Z y se guarda dentro del `.unicomp`. Lo que se corta después (agujeros, ranuras) llega solo a los archivos de fabricación.

Los botones están en la barra del contexto Pieza. De lámina (de corte): **Caja de láminas** y **Bisagra viva**. De chapa (de doblar): **Brida base**, **Brida de arista**, **Dobladillo** y **Doblez en línea**, más **Desplegar** para enseñar el desarrollo en el 3D. Ninguno tiene tecla de fábrica.

## Una caja de láminas, paso a paso

Una caja de 120 × 80 × 60 por dentro, en MDF de 3 mm:

1. Pulsa Ctrl+4 y, en Mecánica, **Nueva pieza**. Se abre el contexto Pieza.
2. Pulsa **Caja de láminas**. Salen las paredes de una caja de 120 × 80 × 60 mm por dentro con fondo de dedos (cinco láminas, cinco cuerpos); si la pieza no tenía material le pone MDF de 3 mm y proceso láser. Cada lámina es un sólido con su nombre (Frente, Fondo, Lado izquierdo, Lado derecho, Base) y su desarrollo ya queda listo para el láser.
3. En el inspector, «Medidas» elige si L, W y H son **exteriores** o **interiores**. L va en X, W en Y y H en Z; con interiores la app suma 2 T a L y W, y T a H por cada lado cerrado (fondo o tapa con dedos). «Espesor (vacío: T del material)» lo fija a mano; vacío, sale de la instancia.
4. «Dedos en las esquinas» es el número de tramos de la unión vertical: **impar**, para que las dos esquinas queden iguales. Vacío, la app cuenta los que quepan con el «Ancho objetivo del dedo» (2,5 T de fábrica; lo recomendable es de 2 a 3 T y una nota avisa si sale fuera). Las paredes largas (frente y fondo) se quedan las filas pares de las esquinas, como en mecanica.py.
5. «Holgura de encaje de las ranuras» es lo que la ranura es más ancha que la pestaña que entra en ella: la regla Slot admite **de 0 a 0,2 mm**. Fuera de ella la operación queda en ámbar con el motivo y **Fabricar no exporta**.
6. «Fondo»: **con dedos** (una lámina más que encaja entre las paredes, con los dedos alternados: los pares son de la pared y los impares de la base, que llega con ellos hasta la cara de fuera), **base con lengüetas pasantes** (una placa mayor con ranuras; cada pared baja una lengüeta de T que la atraviesa) o **sin fondo**. Con base salen sus campos: márgenes (10 mm de fábrica por lado), «Lengüetas en los lados largos» (3), «en los lados cortos» (2) y «Ancho de la lengüeta» (20 mm); se reparten a len·k/(n + 1) a lo largo de cada pared.
7. «Tapa»: **abierta**, **con dedos** (otra lámina igual al fondo) o **tejado a dos aguas**. El tejado pone los frontones en los lados cortos, cada uno con una pestaña por faldón, y dos techos con las ranuras de esas pestañas; «Pendiente del tejado» (30° de fábrica, entre 0 y 80°), «Alero sobre los lados largos» (20 mm, medido por la pendiente), «sobre los frontones» (15 mm) y «Pestaña de los techos» (15 mm).
8. «Nombres (front=…;back=…;left=…;right=…;bottom=…)» renombra cada lámina (las claves son front, back, left, right, bottom, top, roof1 y roof2) y «Grabar el nombre en cada lámina» lo graba centrado en el desarrollo.
9. Para cortar agujeros después —la ventilación, el paso del cable—, pulsa S: el boceto nuevo lo llevas a la lámina en su inspector, en «Plano o cara», eligiendo «Lámina F1:front (sus ejes)» y así con cada pared. Dibuja con los ejes de la lámina (las cotas se leen como en el desarrollo), vuelve con **Volver a la pieza** y corta por todo (Mayús+E). El agujero aparece en el SVG de esa lámina.
10. De vuelta en Mecánica, **Fabricar** revisa y exporta: cada lámina sale en las hojas `laser\mdf-3mm-hoja-N.svg` y `.dxf`.

Los límites los vigila la operación y los dice en rojo: L y W tienen que pasar de 4 T (H, de 2 T), los dedos no pueden salir más bajos que T, la holgura no puede ser negativa, las lengüetas tienen que caber en su pared y la pestaña del tejado en su faldón.

El material manda: T sale de la instancia de la pieza, así que cambiarlo en Mecánica rehace toda la caja en cadena. En «Cambiar en cadena», pasarla de MDF de 3 mm a cartón de 3,3 reevalúa dedos, lengüetas y ranuras: en la caja de 120 × 80 × 60 por dentro el frente pasa de 126 a 126,6 mm, y en la caseta el muro crece de 73 a 73,3 mm (la lengüeta baja T) y el SVG exportado sigue cumpliendo la regla Slot, con sus 14 ranuras a juego 0.

### Ejemplo: la caseta de la estación

La caseta de la estación meteorológica sale del generador con las mismas siete láminas que dibujaba `mecanica.py`. Los números, en el inspector de «Caja de láminas»:

- Medidas **exteriores** 186 × 116 × 70, 7 dedos.
- Fondo **base con lengüetas pasantes**: márgenes 75 a la izquierda, 8 a la derecha y 17 delante y detrás; 3 lengüetas en los largos y 2 en los cortos, de 20 mm.
- Tapa **tejado a dos aguas**: pendiente 30°, aleros 25 y 20 mm, pestaña de 15 mm.
- Nombres: `front=Muro largo 1;back=Muro largo 2;left=Frontón A;right=Frontón B;bottom=Base;roof1=Techo 1;roof2=Techo 2`.

Después, un boceto en cada lámina («Lámina … (sus ejes)») con sus cortes por todo: el círculo del mástil y las tres ranuras de las escuadras en la base, las rejillas en los muros, los agujeros de los sensores en los frontones. Las pruebas comparan los siete desarrollos con la referencia a 0,01 mm en las medidas y ±0,5 % en el área neta.

## Bisagra viva

La bisagra viva (*kerf bending*) es un patrón de cortes que deja una zona de la lámina flexible: se dibuja donde quieras doblar, por ejemplo una esquina redondeada o una tapa curva. No dobla la pieza en el 3D; la lámina se dobla a mano tras el corte.

1. Con la caja (o una brida base) ya en el árbol, pulsa S y dibuja **un rectángulo** sobre la lámina, en «Lámina … (sus ejes)»: la región que va a curvarse.
2. **Volver a la pieza** y pulsa **Bisagra viva**. La región se llena de cortes en filas a tresbolillo: cada fila va corrida media celda respecto a la anterior, con un margen de un puente en cada extremo.
3. En el inspector: «Cortes a lo» **largo** o **ancho** del rectángulo, «Largo del corte» (20 mm de fábrica), «Puente entre cortes» (3 mm), «Paso entre filas» (2 mm), «Ancho del corte» (vacío: el kerf del láser) y «Deformación admisible de la lama» (0,015, para estimar el radio).
4. Las notas de la operación dan la estimación: «…filas cada 2 mm, cortes de 15 mm con puentes de 3 mm; radio mínimo estimado … mm (lamas de … mm torcidas en … mm con γ 1,5 %), hasta …° en esta región (verificar con un ensayo)». Es aproximado —sale de la torsión de cada lama—, así que **verifícalo con un ensayo** en tu material antes de fiar la pieza.

En el desarrollo los cortes salen como líneas sueltas de corte, no como contornos: el láser los traza tal cual y no llevan compensación de kerf. Un rectángulo de 60 × 40 en una pared de 3 mm, con cortes de 15 a lo ancho cada 2 mm, da 30 filas (las pruebas cuentan más de 40 cortes sueltos y ni un solo contorno cerrado de ranura). Si los cortes no caben («acórtelos o agrande la región»), si el paso no pasa del ancho del corte, o si el boceto no es un rectángulo sobre una lámina, la operación lo dice en rojo.

## Chapa doblada

Un soporte de aluminio de 1 mm, 40 × 25 exteriores por 30 de ancho:

1. Pulsa S y dibuja el rectángulo de la base: 38 × 30 (38 de plano más R + T del doblez dan los 40 exteriores). Vuelve a la pieza.
2. Pulsa **Brida base**: el contorno cerrado se convierte en chapa. Si la pieza no tenía material le pone **aluminio 5052-H32 de 1 mm** y proceso láser. En el inspector: «Espesor (vacío: T del material)», «Radio interior de los dobleces (vacío: el mínimo del material)», «Factor K (vacío: el de la tabla)», «Al revés» (la chapa nace hacia el otro lado del plano) y «Nombre del desarrollo». Para el ejemplo, pon Radio `1` y K `0,44`.
3. Pulsa **Brida de arista** y, con «Aristas de la chapa (elíjalas en el 3D)», haz clic en la arista del borde por donde sube el ala, en la cara de arriba. Pon «Largo» `25`, «Ángulo» `90` y «Medido» **por fuera (arista viva)**.
4. Ya está: el 3D enseña la L doblada y el desarrollo, listo para el láser, mide **63,26 mm** (las pruebas miden 63,2619).

La cuenta de siempre, con θ en radianes: el doblez estira la fibra neutra BA = θ·(R + K·T). A 90° con R 1, T 1 y K 0,44, BA = π/2·(1 + 0,44) = **2,262 mm**; y lo que el doblez acorta respecto a las cotas exteriores es BD = 2·(R + T)·tan(θ/2) − BA = 4 − 2,262 = **1,738 mm**. Desarrollo = 40 + 25 − BD = 63,26, con la línea del doblez en el centro de la zona (a 38 + BA/2 del borde). Las notas de la operación la confirman: «Brida de 25 mm a 90°, R 1, K 0,44: BA 2,262 mm».

### Las operaciones de chapa

- **Brida base:** un boceto con un contorno cerrado (valen arcos y agujeros). Crea la lámina inicial y fija el radio y el K de sus dobleces, que las demás heredan salvo que digan otros.
- **Brida de arista:** una o varias aristas rectas del borde (no de un agujero ni de un doblez; en la cara de arriba dobla hacia arriba y «Doblar al otro lado» la invierte). El doblez cae por fuera de la arista, sin recortar el borde. «Medido» decide qué es el largo: **por fuera (arista viva)**, **por dentro** o **desde el doblez** (la tangente). «Retranqueo al principio» y «al final» acortan la brida a lo largo de la arista; con el «Alivio» **rectangular** se abre una muesca en cada retranqueo («Ancho del alivio» T y «Fondo del alivio» R + T, de fábrica). El ángulo va de 0 a 180° y el largo tiene que salir del doblez.
- **Dobladillo:** una arista; «Tipo» **cerrado** (hueco 0) o **abierto** (hueco T de fábrica) y «Largo total» (6 mm). Dobla 180° con radio de modelado máx(hueco/2, 0,05·T); su BA también entra en el desarrollo y en la tabla de dobleces su BD sale «—» (a 180° no hay arista viva de referencia).
- **Doblez en línea** («Doblez sobre línea» en el árbol): un boceto con **una línea** sobre la chapa. La zona de doblez, de ancho BA, queda centrada en la línea; «Se queda quieto el lado» **mayor** o **menor** decide qué mitad no se mueve —la otra gira y las bridas que cuelgan de ella se mueven con ella— y «Doblar hacia abajo» invierte el sentido. La línea tiene que cruzar la chapa y su plano no puede cruzar otra brida ya puesta.
- **Desplegar:** enseña el desarrollo en el 3D. Suprímelo (o bórralo) para volver a ver la pieza doblada.

Las bridas van sobre chapa, no sobre las láminas de una caja; si lo intentas, la operación lo dice en rojo.

### K, radio mínimo y agujeros cerca del doblez

El factor K y el radio interior mínimo salen de la tabla de materiales (`build\chapa.json`, con su fuente en cada fila), por R/T y por espesor:

| Material | K por R/T | Radio interior mínimo (T ≤ 1 / ≤ 2 / ≤ 3 mm) |
|---|---|---|
| Aluminio 5052-H32 | 0,41 / 0,44 / 0,50 | 1 / 2 / 3,5 mm |
| Aluminio 6061-T6 | 0,44 / 0,47 / 0,50 | 1,5 / 4 / 7,5 mm |
| Aluminio 1050-H14 | 0,39 / 0,44 / 0,50 | 0,5 / 1 / 2 mm |
| Acero DC01 | 0,35 / 0,42 / 0,45 / 0,50 | 0,5 / 1,5 / 2,5 mm |
| Inoxidable AISI 304 | 0,44 / 0,47 / 0,50 | 1 / 2,5 / 4,5 mm |
| Latón CuZn37 | 0,41 / 0,45 / 0,50 | 1 / 2 / 3,5 mm |
| Acrílico colado (PMMA) | 0,44 / 0,48 / 0,50 | T (dato aproximado: se dobla en caliente) |

Sin fila para el material, K es el de por defecto (**0,44**) y no hay radio mínimo que comprobar. El K escrito a mano tiene que estar entre 0 y 0,5.

Dos avisos vigilan la fabricación y bloquean la exportación:

- **Radio bajo el mínimo del material:** la operación queda en ámbar («Radio interior de … mm, menor que el mínimo de … mm para … de … mm (chapa.json): se agrieta»). Sube el radio o cambia de material.
- **Agujero cerca del doblez:** si un agujero queda a menos de **2T + R** del borde de la zona de doblez, el desarrollo lo lista («…a … mm del doblez D1 (mínimo 2T + R = … mm): se deforma al doblar») y Fabricar no exporta. Aléjalo del doblez o hazlo después del plegado.

## Qué sale

- **Fabricar** acomoda los desarrollos en las hojas de láser de 600 × 400 mm (5 mm de margen, 3 entre piezas), compensadas por el kerf: contornos de corte en rojo de 0,1 mm, dobleces en **azul a trazos** (capa DOBLEZ en el DXF), cortes de la bisagra como líneas sueltas sin compensar y, si lo pediste, el nombre grabado en cada lámina. Con proceso «a mano» van, en cambio, a `plantillas.pdf` 1:1.
- **En el plano** de una pieza de chapa, el desarrollo ocupa el sitio de la isométrica con el rótulo «Desarrollo» y los dobleces a trazo y punto, y las notas llevan la tabla de dobleces: «Desarrollo de Soporte: 63,26 × 30 mm en chapa de 1 mm; BA = θ·(R + K·T)» y, por doblez, sentido, ángulo, R, K, BA, BD y la línea («D1: arriba 90°, R 1 mm, K 0,44, BA 2,262 mm, BD 1,738 mm…»).

En una pieza modelada, recuerda: rojo bloquea y **ámbar también bloquea** la exportación (la holgura fuera de la regla Slot, un radio bajo el mínimo). El «Qué cambiar» y las notas de cada operación dicen el motivo; F4 salta a la primera en rojo.

## Qué falta todavía

De la ficha de C5 en `docs\diseno-cad.md`:

- Uniones de caja con tuerca cautiva en T (M3) y con escuadra impresa; tapa encajada y corredera, y la tapa con bisagra viva integrada en la caja (hoy la bisagra es una operación aparte sobre cualquier lámina, sin doblarla en el 3D).
- Cierre de esquina y alivio de esquina automáticos entre dos bridas vecinas; posición de la brida «material dentro» y «material fuera» (hoy, doblez por fuera); bridas sobre aristas de arco y sobre las láminas de una caja.
- Cortes que cruzan una zona de doblez (no llegan al desarrollo: solo llegan los que caen dentro de una lámina plana) y muescas en el borde de la chapa hechas después de la brida base (Fabricar lo avisa y no exporta: dibújalas en el boceto de la brida base); el doblez sobre línea parte por un plano y rechaza la línea si ese plano cruza otra brida.
- Plano de cada lámina de una caja (hoy el plano de la caja es el del conjunto de láminas; las láminas salen al láser) y la tabla de dobleces como tabla dibujada (hoy va en las notas).
- Verificar contra la norma las filas de `chapa.json` marcadas como dato (EN 485-2, DIN 6935) y el radio estimado de la bisagra viva con un ensayo.
- Rendimiento: una caja de 120 × 80 × 60 con fondo de dedos se regenera en unos 2,8 s (casi todo en el corte por plano medio de cada lámina y en las uniones de muchos dedos).

## Preguntas frecuentes

- **La caja dice que necesita el espesor T.** La pieza no tiene material: pónselo en Mecánica (o escribe el «Espesor» a mano) y se rehace sola.
- **La operación está en ámbar y no exporta.** En una pieza modelada el ámbar también bloquea: la holgura de encaje fuera de 0–0,2 mm o un radio bajo el mínimo del material. El mensaje dice cuál.
- **¿Dónde veo el desarrollo?** **Desplegar** lo enseña en el 3D; en el plano de la pieza sale como vista «Desarrollo»; y al exportar va a las hojas de láser sin que hagas nada más.
- **La bisagra no dobla la pieza en el 3D.** No tiene que: es el patrón de cortes. La lámina se curva a mano tras el corte, hasta el radio estimado de las notas (verifícalo con un ensayo).
- **Pulso Brida de arista y falla.** La arista tiene que ser del borde de una chapa (brida base), recta, no de un agujero ni de un doblez, y no vale en las láminas de una caja.
- **Los agujeros que corté después no salen en el SVG.** Salen si el boceto estaba en la cara de una lámina («Lámina … (sus ejes)») y el corte la atravesó; el desarrollo se saca de seccionar el sólido final, así que llega todo lo cortado hasta la última operación.
