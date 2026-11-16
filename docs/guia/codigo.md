# La pestaña Código

La pestaña **Código** (Ctrl+5 o Ver › **Código**, o el icono de código en la barra de vistas) lleva el entorno de desarrollo de Unicomp: programas los microcontroladores del circuito en C++ de Arduino, compilas con arduino-cli, cargas el binario en el micro emulado y depuras con los errores marcados en su propia línea.

Cuatro ideas definen su funcionamiento:

- Un **proyecto por micro**: cada microcontrolador del circuito (como el ESP32) tiene su propio programa y sus propios archivos, elegidos en el selector de la esquina superior izquierda.
- Dos formas de guardar: el proyecto puede vivir **dentro del montaje** (en `codigo/U1/<sketch>/` dentro del archivo `.unicomp`, y viaja con él) o estar **enlazado** a una carpeta de sketch del disco (se edita en su sitio original sin copiar nada).
- **Verificar** frente a **Compilar y cargar**: puedes comprobar la sintaxis con arduino-cli sin tocar la simulación, o compilar y cargar de golpe (Ctrl+R) para ver el circuito responder de inmediato en la emulación.
- Un **editor rápido**: con números de línea, puntos de parada, plegado de bloques, minimapa, varios cursores, autocompletado y soporte de accesibilidad.

## Ejemplo: la estación meteorológica

Un recorrido completo con el firmware de la estación meteorológica, de principio a fin:

1. Abre el montaje de la estación meteorológica con Archivo › **Abrir…** (Ctrl+O).
2. Pulsa Ctrl+5 (o Ver › **Código**). La vista cambia a la pestaña Código y el selector de micro muestra el ESP32 principal (U1).
3. Pulsa el botón **Proyecto** y elige **Abrir carpeta de sketch…**. Selecciona el archivo `estacion_meteo.ino` de la carpeta del sketch. La barra muestra las pestañas con todos sus archivos `.ino`, `.cpp` y `.h`.
4. En el editor, introduce un error de sintaxis a propósito en la función `setup()` (por ejemplo, escribe `int x = ;`).
5. Pulsa el botón **Verificar**. La app guarda los archivos y compila con arduino-cli sin cargar en la emulación.
6. La compilación falla: el cursor salta automáticamente a la línea del fallo, la pestaña muestra el número de errores y la línea queda marcada con un subrayado ondulado rojo. El número de línea en el margen cambia de color.
7. Pasa el ratón sobre el subrayado para leer el aviso con el mensaje exacto del compilador. Pulsa F8 para saltar al siguiente problema (o Mayús+F8 para volver al anterior).
8. Corrige la línea (o pulsa Ctrl+Z para deshacer).
9. Pulsa **Compilar y cargar** (Ctrl+R): los archivos se guardan, la compilación termina limpia, el firmware se transfiere al micro emulado y la simulación arranca.

## Proyectos y archivos

### El selector de micro

A la derecha de **Verificar** y **Compilar y cargar**, el desplegable lista todos los microcontroladores presentes en el circuito (por ejemplo, `U1 · NodeMCU-32S`). Al cambiar de micro, la pestaña carga su propio proyecto y sus pestañas de archivos. Si el montaje no contiene ningún microcontrolador, la pestaña muestra un aviso indicando que coloques un ESP32 desde el catálogo.

### Proyecto dentro del montaje o enlazado

- **Dentro del montaje**: el código se almacena en la ruta `codigo/U1/<sketch>/` dentro del archivo comprimido `.unicomp`. Viaja con el montaje y cualquier edición marca el archivo como modificado.
- **Enlazado**: apunta directamente a una carpeta del disco. Se edita en su sitio original, lo que permite trabajar a la vez con herramientas externas. Al pulsar Ctrl+S en la pestaña Código se guardan los archivos del sketch en el disco.

### El botón Proyecto

El menú del botón **Proyecto** gestiona el programa del micro activo:

- **Programa nuevo dentro del montaje**: crea un sketch básico con `setup()` y `loop()` dentro del `.unicomp`.
- **Abrir carpeta de sketch…**: abre un diálogo para seleccionar el `.ino` principal de una carpeta del disco y enlazarla.
- **Meter el sketch en el montaje**: copia la carpeta enlazada dentro del `.unicomp`, dejando la carpeta del disco intacta.
- **Guardar el sketch en una carpeta…**: extrae un sketch interno a una carpeta nueva del disco con el nombre del sketch y lo deja enlazado.
- **Avisos del compilador**: el nivel de advertencias de GCC (ver más abajo).
- **Abrir la carpeta en el Explorador**: abre la carpeta de trabajo del sketch en el Explorador de archivos de Windows.
- **Guardar todo**: guarda todos los archivos abiertos que tengan cambios pendientes.
- **Quitar el programa del micro**: desvincula el sketch del microcontrolador seleccionado.

### Pestañas de archivos

Cada archivo del sketch aparece en una pestaña superior. El punto (`●`) indica cambios sin guardar y el número entre paréntesis indica la cantidad de errores presentes en ese archivo.

El botón **+** abre el diálogo para crear un archivo nuevo del sketch:
- Permite crear archivos con extensiones `.h`, `.hpp`, `.c`, `.cpp` o `.ino`.
- El nombre solo admite letras, cifras y guion bajo (`_`), sin comenzar por una cifra.
- Al crear una cabecera `.h` o `.hpp`, se incluye automáticamente la directiva `#pragma once`.

## Placa y compilación

### Selección de placa y avisos

- **Placa (FQBN)**: cuadro editable con el identificador de placa de arduino-cli (por ejemplo, `esp32:esp32:nodemcu-32s` o `esp32:esp32:esp32`). Al desplegar la lista se consultan las placas instaladas mediante `arduino-cli board listall`. El micro emulado de Unicomp es un ESP32 clásico; si eliges otra placa distinta, el código se verificará, pero la app avisará de que no se puede simular en la emulación.
- **Avisos del compilador** (en el menú **Proyecto**): Ninguno, Por defecto, Más o Todos. De fábrica está en Ninguno, como en el Arduino IDE de serie.

### Compilar, verificar y diagnósticos

- **Verificar**: guarda los archivos y compila con la herramienta arduino-cli instalada. Sirve para revisar errores sin reiniciar la simulación.
- **Compilar y cargar** (Ctrl+R): guarda, compila, graba el binario resultante en la memoria flash del micro emulado e inicia la simulación del circuito.

Al terminar la compilación:
- Los errores aparecen con un subrayado ondulado rojo en el editor, y los avisos en ámbar.
- El número de línea en el margen izquierdo adopta el color del diagnóstico más grave.
- En la parte inferior, la pestaña **Problemas** lista cada fallo con su gravedad, archivo, línea, columna y mensaje; un clic en cualquier fila abre el archivo y sitúa el cursor en el punto exacto.
- La pestaña **Salida** contiene el registro completo del compilador con todos los detalles de la ejecución.
- Si la compilación falla, el editor enfoca directamente el primer error.
- F8 avanza al siguiente problema del proyecto y Mayús+F8 retrocede al anterior.

### Memoria de programa y variables globales

La barra de estado inferior muestra el consumo de memoria frente a los límites de la placa:

- **Programa**: porcentaje y bytes ocupados de la memoria flash.
- **Globales**: porcentaje y bytes ocupados de la memoria RAM para variables estáticas y globales.
- Un indicador en ámbar avisa si la RAM supera el 75 % o la flash supera el 90 %. Si el programa excede el tamaño máximo disponible, el indicador pasa a rojo.

## El editor de código

### Elementos visuales

- **Margen izquierdo**: muestra los números de línea. Un clic a la izquierda del número coloca o quita un punto de parada para el depurador.
- **Plegado de código**: triángulos en el margen para contraer o desplegar bloques entre llaves, comentarios multilínea y directivas `#if`...`#endif`. Atajos: Ctrl+Mayús+[ para plegar, Ctrl+Mayús+] para desplegar, Ctrl+K Ctrl+0 para plegar todo y Ctrl+K Ctrl+J para desplegar todo.
- **Guías de sangría**: líneas verticales que marcan los niveles de tabulación.
- **Minimapa**: franja a la derecha que reproduce una vista reducida del documento; un clic o arrastre desplaza la vista rápidamente.
- **Resalte de parejas**: resalta la llave, corchete o paréntesis compañero al situar el cursor junto a uno de ellos.
- **Colores de sintaxis**: resaltado de C++ y palabras clave de Arduino (funciones como `digitalWrite`, tipos y constantes como `HIGH` o `LOW`), garantizando un contraste accesible de al menos 4,5:1 en todos los temas visuales.

### Barra de estado

La barra inferior del editor detalla la posición del cursor:
- Línea y columna visual activa.
- Cantidad de caracteres seleccionados y número de cursores simultáneos.
- Codificación del archivo (UTF-8, con o sin marca BOM).
- Fin de línea conservado del archivo original (CRLF de Windows o LF).
- Tamaño de sangría en espacios.

### Edición inteligente

- **Pares automáticos**: al escribir `(`, `[`, `{`, `"` o `'`, el editor inserta automáticamente el carácter de cierre. Si tienes texto seleccionado, lo envuelve entre ellos. Escribir el carácter de cierre salta sobre él.
- **Sangría inteligente**: pulsar Intro tras una llave abierta sangra la siguiente línea de forma automática.
- **Autocompletado** (Ctrl+Espacio): propone funciones, tipos y constantes del núcleo de Arduino y los identificadores declarados en el propio archivo. Se abre también al teclear dos letras o tras escribir un punto.
- **Información de firma** (Ctrl+Mayús+Espacio): muestra los parámetros de la función activa y resalta el argumento actual al escribir `(` o `,`.
- **Ir a la definición** (F12 o Ctrl+clic): salta a la declaración de la función o variable en el archivo.
- **Cambiar el nombre** (F2): abre un cuadro sobre el símbolo para renombrarlo en el archivo.
- **Dar formato al documento** (Mayús+Alt+F): formatea el archivo activo utilizando el formateador del Arduino IDE (aplica el archivo `.clang-format` del sketch si existe).
- **Tamaño de letra**: Ctrl+rueda del ratón, o Ctrl++ y Ctrl+-, aumentan o disminuyen el tamaño de fuente. Ctrl+0 restablece el tamaño predeterminado (14 puntos).

## Buscar y reemplazar

Pulsar Ctrl+F abre la barra de búsqueda y Ctrl+H abre la barra con la fila de sustitución:

- **Aa**: distingue entre mayúsculas y minúsculas.
- **Palabra**: busca únicamente palabras completas.
- **.\***: activa expresiones regulares (permite usar `$1` y `${nombre}` en el texto de reemplazo).
- **↓** (F3) y **↑** (Mayús+F3): busca la siguiente o anterior coincidencia en el archivo.
- **En el proyecto**: busca el texto en todos los archivos del sketch y muestra los resultados en la lista Problemas.
- **Reemplazar**: sustituye la coincidencia actual y salta a la siguiente (tecla Intro en el campo de reemplazo).
- **Reemplazar todo** (Ctrl+Alt+Intro): reemplaza todas las apariciones del documento en un solo paso de deshacer.
- **✕** (Esc): cierra la barra de búsqueda.

## Atajos de teclado del editor

### Cursores y selecciones

- **Alt+clic**: añade un cursor adicional en la posición pulsada.
- **Ctrl+Alt+↑** / **Ctrl+Alt+↓**: añade un cursor en la línea superior o inferior.
- **Alt+Mayús+arrastre**: realiza una selección rectangular en columna.
- **Ctrl+D**: selecciona la siguiente aparición de la palabra o selección actual.
- **Ctrl+L**: selecciona la línea completa del cursor.
- **Ctrl+A**: selecciona todo el documento.
- **Esc**: cancela selecciones múltiples dejando únicamente el cursor principal; también cierra autocompletados o menús emergentes.

### Movimiento y edición de líneas

- **Alt+↑** / **Alt+↓**: desplaza las líneas seleccionadas una posición arriba o abajo.
- **Mayús+Alt+↑** / **Mayús+Alt+↓**: duplica las líneas seleccionadas hacia arriba o abajo.
- **Ctrl+Mayús+K**: elimina las líneas seleccionadas.
- **Tab** / **Mayús+Tab**: aumenta o reduce la sangría de las líneas seleccionadas.
- **Ctrl+/** (o **Ctrl+Mayús+7** en teclado en español): comenta o descomenta las líneas seleccionadas con `//`.
- **Ctrl+Retroceso** / **Ctrl+Supr**: borra la palabra completa hacia la izquierda o hacia la derecha.
- **Inicio**: la primera pulsación sitúa el cursor al inicio del texto; la segunda lo lleva a la columna cero.
- **Fin**: desplaza el cursor al final de la línea.

### Portapapeles y menú contextual

- **Ctrl+C**: copia la selección al portapapeles. Si no hay nada seleccionado, copia la línea entera.
- **Ctrl+X**: corta la selección (o la línea entera si no hay selección).
- **Ctrl+V**: pega el texto respetando si procedía de una línea completa.
- **Ctrl+Z** / **Ctrl+Y** (o **Ctrl+Mayús+Z**): deshacer y rehacer.
- **Clic derecho**: despliega el menú contextual con accesos a Ir a la definición, Cambiar el nombre, Cortar, Copiar, Pegar, Seleccionar todo, Comentar o descomentar, Dar formato al documento, Plegar todo y Desplegar todo.

## Accesibilidad e idiomas

- **Narrador**: el editor implementa la interfaz de automatización de interfaz de usuario de Windows (UI Automation con el patrón de texto), permitiendo a Narrador leer el texto por líneas, palabras o selecciones completas, así como anunciar los caracteres según se escriben.
- **IME de Windows**: compatibilidad integrada con métodos de entrada para idiomas con composición compleja (como japonés o chino) y teclas muertas mediante Text Services Framework. Muestra la composición subrayada directamente sobre el texto y ubica la ventana de candidatos junto al cursor.
- **Contraste**: todas las variantes de color del tema superan el criterio de contraste mínimo de 4,5:1 respecto al fondo, facilitando la lectura en temas oscuros, claros y de alto contraste.
