# Importar y exportar piezas

Unicomp intercambia piezas 3D con otros programas: los STEP de los fabricantes entran como piezas reales del ensamblaje, las mallas STL, 3MF y OBJ sirven para imprimir, los `.scad` se regeneran con OpenSCAD y todo el montaje mecánico puede volver a salir a STEP o a OBJ.

Todo entra y sale por Archivo › **Importar** y Archivo › **Exportar**, o por el botón **Importar STEP, STL, 3MF, OBJ o SCAD…** de la pestaña Mecánica, que acepta cualquiera de los formatos. Al importar, la app salta a Mecánica para que veas lo que entró; el resultado lo dice la barra de estado y, si algo falla, también un aviso. Todo es un solo paso de deshacer y queda dentro del `.unicomp`, sin archivos sueltos.

| Formato | Qué entra | Qué pieza es |
|---|---|---|
| STEP (`.step`, `.stp`) | Pieza o ensamblaje con nombres, colores, material y colocación | Modelada, proceso comprado, en un subensamblaje |
| STL | Una pieza (el nombre del archivo) | Importada, en PLA para imprimir |
| 3MF | Una pieza por objeto | Importada, en PLA para imprimir |
| OBJ | Una pieza por objeto o grupo | Importada, en PLA para imprimir |
| `.scad` | La malla que genera OpenSCAD y sus variables | Importada, en PLA, con editor de variables |

## Importar un STEP

**STEP (pieza o ensamblaje)…** admite `.step` y `.stp` (AP203, AP214 y AP242). Es el formato que más se aprovecha:

- El archivo entra como un **subensamblaje** con el nombre del ensamblaje raíz o, si no lo trae, el del archivo. El grupo se mueve en bloque, como en SolidWorks; si ya había un grupo con ese nombre, el nuevo es «nombre 2».
- Cada pieza distinta del archivo es una **pieza modelada** cuyo árbol empieza por la operación **Cuerpo importado**: detrás se le pueden añadir agujeros, cortes y redondeos como a cualquier pieza del CAD. Las instancias repetidas son una sola pieza con copias, y la cantidad lo dice.
- Vienen los nombres, los colores (también los de cada cara, que se conservan aunque cortes la pieza) y el material del archivo, que se guarda en las notas («material del archivo: …») y vuelve a salir al exportar.
- Los subensamblajes anidados se aplanan en el grupo. Cada pieza queda con proceso **comprado**.
- Una instancia con simetría o escala no se puede colocar (Unicomp solo gira y traslada): se omite y la barra de estado lo dice. Una pieza que solo trae superficies, sin volumen, entra y se ve, pero no admite operaciones booleanas.

La barra de estado resume la entrada, por ejemplo: «motor.step: 5 piezas distintas y 7 instancias en el subensamblaje «17HS4401» (se mueve en bloque), aplanado de 3 subensamblajes.»

Como son piezas modeladas normales, puedes abrirlas con **Editar pieza**, cambiarles el material o el acabado, ponerlas en relaciones de ensamblaje o exportarlas otra vez con su forma exacta.

## Importar STL, 3MF, OBJ o GLB

**STL, 3MF, OBJ o GLB…** trae mallas sueltas, normalmente para imprimir:

- Un STL es una pieza (con el nombre del archivo); un 3MF, una por objeto; un OBJ, una por cada objeto `o` o grupo `g` que declare; un GLB, una con todas sus mallas (en metros y con el y hacia arriba, como los de la biblioteca: así entran las carcasas de los sensores de `mecanica\sensores`).
- Cada una entra como pieza **Importada** en PLA, con capa de 0,2 mm, 4 perímetros y 20 % de relleno, lista para la tanda de impresión. La malla queda dentro del `.unicomp`.
- Si la malla no está cerrada, Manifold intenta repararla. Si no puede, la pieza se ve igual pero su comprobación queda en rojo y bloquea Fabricar.
- El OBJ solo trae geometría: las mallas entran sin color ni material. Y como el formato no declara unidades, se lee en milímetros; la barra de estado lo avisa («El OBJ no dice sus unidades: se leyó en mm.»).

El resultado dice, por ejemplo: «3 piezas importadas de piezas.3mf en PLA; 1 reparada con Manifold; 1 sin cerrar (no se exportan a fabricación).»

## Importar un .scad con OpenSCAD

**OpenSCAD (.scad)…** genera la pieza con OpenSCAD, que **no viene con Unicomp** (es GPL y se instala aparte, de openscad.org). Si está instalado —o le indicas dónde en Preferencias › **Herramientas externas**— la app lo encuentra sola en su carpeta de programa o en el PATH.

- El `.scad` y todo lo que incluye (`include`, `use`, `import` de su carpeta) se guardan dentro del `.unicomp`, así que el archivo sigue siendo portable. Una biblioteca instalada como BOSL2 la busca OpenSCAD en su sitio.
- Las variables de nivel superior salen en el **Inspector**, como el *Customizer* de OpenSCAD: pestañas `/* [Nombre] */`, descripciones de las líneas `//`, rangos `// [10:200]` y listas `// [a, b]`. Solo entran valores literales antes del primer `module` o `function`; las de la pestaña `[Hidden]` no salen.
- Cambias una medida y pulsas **Aplicar con OpenSCAD**: la app corre OpenSCAD con las variables y sustituye la malla. La barra de estado dice las medidas antes y después, y **Ctrl+Z lo deshace** entero.
- Sin OpenSCAD, una pieza ya importada se ve con su última malla guardada y **Aplicar con OpenSCAD** queda deshabilitado. Los avisos `WARNING` de OpenSCAD se muestran en la barra de estado tras generar.

## Exportar a STEP y a OBJ

Archivo › **Exportar** ofrece tres salidas de la mecánica:

- **STEP AP214 de la mecánica…** y **STEP AP242 de la mecánica…**: el conjunto con un subensamblaje por grupo, nombres, colores (de pieza y de cara) y material. Las piezas modeladas van con su forma exacta; las láminas, los comerciales y las mallas importadas van como triángulos: **facetadas** en AP214 (un plano por triángulo: pesa, pero lo abre cualquier CAD) y **teseladas** en AP242 (más ligero). Cuál elegir depende del programa que lo vaya a abrir (FreeCAD, SolidWorks, Fusion…).
- **OBJ de la mecánica…**: en milímetros y con la y arriba, un objeto por pieza y un `.mtl` al lado con los colores. Sirve para Blender, MeshLab o la vista de Windows.

Si estás en la pestaña Mecánica con piezas elegidas, salen **solo esas**; en cualquier otro caso, todo el montaje. Una pieza modelada con operaciones en rojo o ámbar sale con su último cuerpo bueno y la barra de estado lo avisa; una que aún no se regeneró o no tiene forma se salta con su aviso. Las modeladas sin teselar todavía no salen al OBJ y también se dice.

## Qué se guarda dentro del .unicomp

Nada de lo importado vive en archivos sueltos: los cuerpos STEP van en `cad/importado/`, las mallas STL en `mecanica/` y las fuentes `.scad` en `mecanica/scad/`, todo dentro del zip del `.unicomp`. Por eso el archivo se puede mover o compartir tal cual; lo único externo es OpenSCAD, que solo hace falta para regenerar los `.scad`.

## Ejemplo: un motor NEMA 17 en el conjunto

Un motor comprado como STEP del fabricante, sujeto a una pieza propia y el conjunto entero de vuelta a STEP para abrirlo en FreeCAD:

1. Descarga el STEP del motor (por ejemplo, el de un 17HS4401 de la ficha del proveedor) y elige Archivo › Importar › **STEP (pieza o ensamblaje)…**.
2. El motor entra como subensamblaje —«17HS4401» o el nombre del archivo— con cada pieza distinta (tapas, estator, eje, conector) como pieza modelada de proceso comprado. La barra de estado dice cuántas piezas e instancias trajo.
3. Crea la pieza que lo sujeta: Ctrl+4, **Nueva pieza**, un boceto con el contorno, **Extruir** y, si hace falta, **Agujero** (H) para el eje o los taladros del patrón.
4. En Mecánica, monta la relación: **Relación de ensamblaje** (J) con el tipo **Coincidente** entre una cara delantera del motor y la cara de la pieza, y **Concéntrica** entre el eje y el agujero; **Relación en el 3D** y dos clics en cada par.
5. Archivo › Exportar › **STEP AP214 de la mecánica…** (o AP242), abre el `.step` en FreeCAD: el motor llega con sus nombres y colores y tu pieza con su forma exacta.

## Ejemplo: una pieza de OpenSCAD que cambia de medida

Una carcasa paramétrica generada en OpenSCAD, editada desde el inspector sin tocar el código:

1. Instala OpenSCAD desde openscad.org (o apunta a él en Preferencias › **Herramientas externas** si no lo encuentra solo).
2. Archivo › Importar › **OpenSCAD (.scad)…** y elige el `.scad`. La pieza entra como Importada en PLA y la barra de estado dice cuántas variables encontró.
3. Selecciónala en el árbol de Piezas: en el inspector aparece «Variables de archivo.scad (OpenSCAD)» con sus pestañas, rangos y descripciones.
4. Escribe otra medida (por ejemplo, el ancho) y pulsa **Aplicar con OpenSCAD**. La barra de estado dice las medidas antes y después, y **Ctrl+Z lo deshace**.
5. Si sale bien, Ctrl+S guarda la pieza ya regenerada dentro del `.unicomp`.

## Si algo sale mal

La barra de estado cuenta el resultado y, si empieza por «No se pudo», salta un aviso con el motivo:

- **«No se pudo importar archivo.step: …»** — el STEP no tiene piezas, falta el kernel CAD o el archivo no se puede leer; el texto tras los dos puntos dice cuál.
- **«No se pudo importar archivo.scad: OpenSCAD no está instalado…»** — instala OpenSCAD o indícalo en Preferencias › **Herramientas externas**. Si la pieza ya estaba importada, el inspector muestra el mismo aviso seguido de «Mientras tanto se usa la última malla guardada» y **Aplicar con OpenSCAD** queda deshabilitado.
- **«OpenSCAD no pudo generar la pieza: ERROR…»**, **«OpenSCAD tardó más de lo permitido y se paró.»** o **«OpenSCAD no dejó ninguna forma (¿la selección no dibuja nada?).»** — el `.scad` falla en OpenSCAD o no dibuja nada con las variables dadas; ábrelo en OpenSCAD para ver el error.
- **«Faltan las fuentes de OpenSCAD de esta pieza…: vuelva a importar archivo.scad»** — las fuentes de la pieza no están en el `.unicomp`; impórtala otra vez.
- **«… sin cerrar (no se exportan a fabricación)»** tras importar una malla — Manifold no pudo cerrarla: la pieza se ve, pero su comprobación está en rojo y bloquea Fabricar. Repara la malla en el programa de origen o busca otra.
- **«pieza» no está regenerada: no se exportó.** o **«pieza» no tiene forma: no se exportó.** en la salida STEP — espera a que termine de regenerarse o revisa la operación en rojo (F4 va a la primera).
- **«Con operaciones en rojo o ámbar (sale su último cuerpo bueno): …»** — la pieza salió al STEP con la forma de antes del error; arréglala en su árbol si la forma importa.
- **«El OBJ no dice sus unidades: se leyó en mm»** — no es un error: el OBJ no declara unidades y Unicomp asume milímetros; si el archivo era de otra escala, escálalo en el programa de origen.
- **«Falta cad/importado/….brep en el montaje: vuelva a importar el STEP.»** — una pieza importada perdió su cuerpo dentro del archivo; vuelve a importar el STEP.
- **«Nada que exportar»** — el montaje no tiene piezas mecánicas todavía.

## Preguntas frecuentes

**¿Por qué mi STEP entró como «nombre 2»?** Porque el grupo que forma ya existía en el montaje (un STEP anterior con el mismo nombre de ensamblaje o de archivo). Es el mismo subensamblaje, solo que con el nombre libre siguiente.

**¿Puedo importar el STEP dentro de una pieza, para seguir su árbol?** El STEP siempre entra como piezas del ensamblaje, no dentro de otra pieza. Cada pieza distinta ya es modelada: ábrela con **Editar pieza** y añádele operaciones detrás de **Cuerpo importado**.

**¿Un STEP de una sola pieza también entra como subensamblaje?** Sí: aunque el archivo traiga una pieza sola, entra como un grupo de una pieza que se mueve en bloque. Si solo quieres esa pieza, puedes sacar el grupo o dejarlo, da igual para exportar.

**¿Los STEP se deshacen?** Sí: toda la importación es un solo paso de Ctrl+Z, y Ctrl+S la guarda dentro del `.unicomp`.

**¿Hace falta OpenSCAD para importar STL o STEP?** No: solo para los `.scad`. Sin OpenSCAD, todo lo demás funciona igual y una pieza `.scad` ya importada se sigue viendo con su última malla.

**¿Por qué mi pieza importada no cambia de medida en el inspector?** Porque no viene de un `.scad`: solo esas muestran las variables de OpenSCAD. Una STL o un STEP traen la forma hecha; si es paramétrica, mejor exporta el `.scad` o el STEP editable.

**¿Cómo exporto solo una pieza y no todo el montaje?** En la pestaña Mecánica, selecciónala en el árbol de Piezas (Ctrl+clic suma varias) y luego Archivo › **Exportar**: salen solo las elegidas. Sin selección, o desde otra pestaña, sale todo.

**¿Qué formato de salida conviene?** STEP si el destino es un CAD (AP214 si no sabes qué soporta, AP242 si el programa lo prefiere y hay muchas mallas). OBJ si solo quieres la geometría con colores para Blender o la vista de Windows.

**¿El OBJ que exporto vuelve a entrar bien?** Sí: Unicomp lo escribe en mm con y arriba y un objeto por pieza, y al reimportarlo cada objeto `o` vuelve como pieza Importada. Los colores del `.mtl` no vuelven: el OBJ de entrada solo lee geometría.

**¿Qué significa «se mueve en bloque»?** El subensamblaje importado es un grupo rígido: sus piezas comparten grupo y el solucionador las trata como un solo cuerpo, así que al arrastrarlo o relacionarlo se mueve entero.

**¿Puedo importar desde otra pestaña que no sea Mecánica?** Sí: Archivo › **Importar** funciona desde cualquier pestaña; la app salta a Mecánica para que veas lo que entró y el resultado sale en la barra de estado.

**¿Importar dos STEP seguidos mezcla los grupos?** No: cada archivo forma su propio subensamblaje. Si dos comparten nombre, el segundo entra como «nombre 2».
