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
- **Gestor de bibliotecas…** y **Gestor de placas…**: ver [Bibliotecas, placas y versiones](#bibliotecas-placas-y-versiones).
- **Fijar las versiones en sketch.yaml**: compila y anota en `sketch.yaml` la plataforma y las bibliotecas que usa el sketch.
- **Subir a la placa real (USB)…**: ver [Subir a la placa real](#subir-a-la-placa-real).
- **Cadena: …** (gris): de dónde sale `arduino-cli` (Arduino IDE 2, paquete, PATH o Preferencias).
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

### Compilación rápida y caché

Una compilación completa con `arduino-cli` puede tardar cerca de medio minuto porque el compilador vuelve a buscar bibliotecas instaladas (cinco pasadas del preprocesador), genera prototipos con ctags y comprueba el núcleo precompilado. Para acelerar las pruebas, Unicomp incluye una **compilación rápida incremental**:

- **Cuándo se usa la compilación rápida**:
  1. Ya existe una compilación completa previa con éxito (la app guarda la «receta» en `unicomp-rapida/receta.txt` dentro de la carpeta de compilación con las órdenes exactas de compilación, enlace, ctags y los archivos a vigilar).
  2. Solo se ha modificado el archivo principal `.ino` del sketch. Los archivos `.cpp`, `.h` u otros `.ino` secundarios deben coincidir byte a byte con la copia de la última compilación en `build\sketch`.
  3. Las directivas de preprocesador (`#include`, `#define`, etc.) del `.ino` son exactamente las mismas que en la compilación anterior.
  4. La placa (FQBN) y el nivel de avisos del compilador se mantienen idénticos.
  5. Ninguno de los archivos vigilados (`platform.txt` de la plataforma ni `library.properties` de las bibliotecas utilizadas) ha cambiado su fecha de modificación.

  En este caso, Unicomp reasigna las líneas de los prototipos generados con ctags (0,08–0,09 s), compila el objeto `.o` del sketch con la misma orden de la última compilación completa (unos 4 s: casi todo es leer las cabeceras del núcleo, de WiFi y de ESP-IDF; no hay cabecera precompilada, se quitó por ser lo que más fallaba y ahorraba ~2 s) y ejecuta directamente las órdenes de enlace y generación de la imagen (`merged.bin`) guardadas en la receta previa (unos 4,5 s el enlace y 1,9 s la imagen y el tamaño).

- **Cuándo vuelve a `arduino-cli` completo**:
  - Si es la primera vez que se compila el sketch en esa sesión y no hay receta guardada.
  - Si se añade, elimina o altera cualquier directiva `#include` o `#define`.
  - Si se añaden o modifican archivos secundarios `.cpp`, `.h` u otros `.ino`.
  - Si cambian las firmas de funciones de modo que los prototipos no se puedan reasignar directamente con ctags.
  - Si se cambia la placa seleccionada (FQBN) o el nivel de avisos del compilador.
  - Si falla alguna orden interna de compilación o enlace (en cuyo caso `arduino-cli` asume la compilación completa para generar los diagnósticos detallados).
  - Si se instala o desinstala cualquier biblioteca o placa (ver invalidación de caché más abajo).

  *Errores de sintaxis:* si una compilación rápida falla por un error en el código del `.ino` (por ejemplo, dentro de `setup()`), la receta de la última compilación correcta **se conserva**. Al arreglar el fallo, la siguiente pulsación de Ctrl+R vuelve a tomar la vía rápida de inmediato.

- **Cuánto tarda en un cambio de una línea**:
  Medido con el firmware de la estación meteorológica en un cambio habitual (añadir una línea de código o un comentario dentro de `setup()`):
  - **32–34 s** con `arduino-cli` desde la línea de comandos.
  - **28,1–28,7 s** con `arduino-cli` mediante su daemon (servicio en segundo plano).
  - **En torno a 10 s** con la **compilación rápida de Unicomp**: 10,1–10,3 s en un equipo en reposo (CPU al 1–8 %) y 10,5 s medidos el 20-nov con la CPU al 11–17 % (prototipos 0,09 s, sketch 4,05 s, enlace 4,5 s, imagen y tamaño 1,9 s). Corregir un fallo de sintaxis tras un error previo tarda lo mismo (10,5 s). Las cifras de 7,3–7,4 s de antes eran con una cabecera precompilada de fondo que ya no existe.
  - *Salvedad importante:* estos tiempos dependen directamente de la carga de procesador del equipo. Con carga alta de CPU (múltiples compilaciones simultáneas o procesos pesados), la compilación rápida se estima en torno a **~22 s** (frente a 46–48 s con arduino-cli; sin medir de nuevo), ya que la fase de enlace del ESP-IDF (con cerca de 100 archivos y un ELF de 12 MB) escala con la carga del sistema.

- **Invalidación de la compilación guardada**:
  Instalar o desinstalar cualquier biblioteca o placa —tanto desde el Gestor de bibliotecas o el Gestor de placas de Unicomp como externamente desde el Arduino IDE— actualiza la fecha global de paquetes del sistema (`PackagesChanged`). Esto **invalida automáticamente la compilación guardada y la receta rápida**, obligando a que la siguiente verificación o carga ejecute una compilación completa limpia con `arduino-cli` para registrar las nuevas rutas e índices. En cambio, editar manualmente un archivo fuente dentro de una biblioteca instalada sin alterar su archivo `library.properties` no invalida la marca global.

### La barra de progreso

Compilar, verificar, compilar y cargar y depurar enseñan, arriba, una **barra de progreso** (no una rueda): una línea fina con «37 % · enlazando · quedan ~6 s» y, debajo del título, «Paso 3 de 5: enlazando». Las fases son las reales de la compilación: **preparar**, después las de la vía rápida (prototipos, sketch, enlazar, imagen) o las de la completa (buscar bibliotecas y generar prototipos, compilar el sketch, las bibliotecas y el núcleo, enlazar, imagen) y, con «Compilar y cargar», **cargar** la imagen en el micro y **arrancarlo**. El porcentaje sale de lo que tardó cada fase las últimas veces (la primera, de valores medidos con la estación); nunca baja. Si pasan más de 8 s sin novedades, el texto cambia a «Sigue trabajando · último avance hace N s» (así se distingue de un cuelgue) y vuelve a lo normal al haber avance. El botón **Cancelar** del InfoBar para la compilación. Lo mismo vale para **Fijar las versiones**, el **gestor** de placas y bibliotecas (dentro del diálogo, con el porcentaje de la descarga) y **Subir a la placa real** (con el de esptool).

Dos límites: arduino-cli no cuenta lo que hace por dentro, así que en una compilación completa el programa lee sus fases de lo que va dejando en la carpeta de compilación (el enlace a veces no se ve) y, si casi todo está al día, la fase de compilar casi no se nota; y el formato de las líneas de la descarga del gestor se reconoce por palabras y porcentajes, sin haberse comprobado con una descarga real.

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
- **Autocompletado** (Ctrl+Espacio): con clangd (ver [Autocompletado y errores al escribir](#autocompletado-y-errores-al-escribir)) propone lo que de verdad hay: tras `Wire.` los métodos de `TwoWire` con su firma, las macros de la placa, tus variables. Se abre también al teclear dos letras o tras `.`, `->` o `::`.
- **Información de firma** (Ctrl+Mayús+Espacio): muestra los parámetros de la función activa y resalta el argumento actual al escribir `(` o `,`.
- **Ir a la definición** (F12 o Ctrl+clic): salta a la declaración, también en otro archivo del sketch; si es del núcleo o de una biblioteca, la barra de estado dice dónde está.
- **Cambiar el nombre** (F2): renombra el símbolo en todos los archivos del sketch (con clangd; sin él, en el archivo).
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

## Autocompletado y errores al escribir

Unicomp usa el mismo motor que el Arduino IDE 2: `arduino-language-server` con `clangd`, los dos dentro del Arduino IDE (o del paquete `unicomp-cadena-arduino`). Arranca solo al abrir el proyecto de un micro, y otra vez si cambias de placa.

- La primera vez con el ESP32 tarda cerca de **un minuto** (prepara la base de compilación con `arduino-cli`). La barra de estado dice «Autocompletado: preparando clangd…» y, cuando está, cuánto tardó. Mientras tanto el autocompletado propone las palabras de Arduino y las de tu archivo.
- **Errores al escribir**: medio segundo después de dejar de escribir, lo que no compila (una función que no existe, un tipo mal escrito) sale subrayado en rojo y en **Problemas** con la etiqueta «[clang]», sin pulsar Verificar.
- **Errores falsos**: con el núcleo del ESP32, clangd marca cosas que el compilador de verdad acepta (`isnan`, `Serial.print`…). Unicomp no los enseña: lo que clangd dice de un sketch que compila queda como base y solo sale lo nuevo que escribas. Tras cada Verificar bueno, la base se rehace.
- **Pines de la placa**: dentro de `pinMode(`, `digitalWrite(`, `analogRead(`, `touchRead(`, `dacWrite(`, `ledcAttach(`… salen primero los pines que tu placa saca **y valen para esa llamada** (sin los de la flash; sin G34–G39 en las de salida; solo los de ADC en `analogRead`), con su número, sus nombres de Arduino y lo que tienen: `34 · G34 · ADC1_CH6 · solo entrada`, `4 · G4 · ADC2_CH0 (no con Wi-Fi) · T0`.

### Avisos de la placa

Además del compilador, Unicomp revisa el código contra la **tarjeta de la placa** (la del inspector) y pone en Problemas, con «[placa]», lo que la placa real no haría:

| Código | Aviso |
|---|---|
| `pinMode(34, OUTPUT);` o `digitalWrite(A6, HIGH);` | Error: G34–G39 son solo de entrada |
| `pinMode(35, INPUT_PULLUP);` | G34–G39 no tienen pull-up ni pull-down internos |
| `analogRead(4);` con `WiFi.begin(` o `WiFi.softAP(` en el sketch | ADC2 no lee con Wi-Fi encendido: use G32–G39 |
| `analogRead(16);` | G16 no tiene ADC |
| `pinMode(6, OUTPUT);` | Error: G6–G11 son de la flash |
| `pinMode(12, INPUT_PULLUP);` | G12 es de arranque: en alto, la flash arranca a 1,8 V |
| `pinMode(1, OUTPUT);` con `Serial.begin` | G1/G3 son la UART0 del USB: choca con el monitor serie |
| `ledcAttach(18, 5000, 20);` | Error: 5 kHz con 20 bits pide más de los 80 MHz del reloj |
| `dacWrite(25, 128);`, `touchRead(T0);`, `#include <BLEDevice.h>` | El micro emulado no emula el DAC, el táctil ni el BLE |

El pin se reconoce si es un número, un `#define`, una constante (`const int LED = 2;`) o un nombre de la variante (`A6`, `LED_BUILTIN`, `SDA`). Lo de comentarios y cadenas no cuenta.

## Bibliotecas, placas y versiones

En el menú **Proyecto**:

- **Gestor de bibliotecas…**: con «Solo instaladas» marcado enseña las tuyas (las del Arduino IDE si lo tienes instalado: es la misma carpeta) con su versión y si hay otra más nueva. Quita la marca y busca (`RF24`, `DHT`, `Servo`…) para ver todas las del índice. Elige la versión y pulsa **Instalar esta versión**, o **Quitar**. Las que vienen con la plataforma (Wire, WiFi…) no se pueden quitar. **Actualizar índices** baja la lista de internet (`arduino-cli update`).
- **Gestor de placas…**: lo mismo con las plataformas (`esp32:esp32`, `arduino:avr`…). Ojo: la del ESP32 baja cerca de 2 GB.
- **Fijar las versiones en sketch.yaml**: compila y escribe en la carpeta del sketch un `sketch.yaml` con la plataforma y las bibliotecas que **de verdad** usa, para que otro compañero compile igual. El de la estación con el E01 queda así:

```yaml
default_fqbn: esp32:esp32:nodemcu-32s
profiles:
  nodemcu-32s:
    fqbn: esp32:esp32:nodemcu-32s
    platforms:
      - platform: esp32:esp32 (3.3.12)
        platform_index_url: https://raw.githubusercontent.com/espressif/arduino-esp32/gh-pages/package_esp32_index.json
    libraries:
      - RF24 (1.6.2)
```

Cuando el proyecto tiene `sketch.yaml`, cada Verificar compara lo usado con lo fijado y, si no coincide, lo dice en Problemas: «[sketch.yaml] RF24: el proyecto fija 1.6.2 y está instalada la 1.7.0». Instala la versión fijada con el gestor (o vuelve a fijar si la nueva es la buena).

### Qué arduino-cli se usa

Preferencias › Micros y física dice cuál y con qué configuración. El orden de búsqueda es: la ruta de Preferencias (el exe o su carpeta), el **Arduino IDE 2** instalado (para todos o para tu usuario: se usa su configuración, así que ves sus mismas placas y bibliotecas), el paquete `unicomp-cadena-arduino` y el PATH. Si falta el servidor de lenguaje o clangd, todo funciona salvo el autocompletado de clangd.

## Monitor serie

Pestaña **Monitor serie** abajo, para el micro que estás viendo (el selector de micro de arriba):

- **Velocidad**: las del Arduino IDE (300 a 2 000 000 baudios). Si no es la del `Serial.begin` del micro, no sale texto (en la placa real sería basura): sale el aviso y el botón **Cambiar a …** con la buena.
- **Fin de línea** al enviar: sin fin, LF, CR o CRLF.
- **Marcas de tiempo**: la hora de cada línea en **tiempo simulado** (`00:00:12.345 → …`), no la del reloj: la simulación puede ir más lenta que la realidad.
- **Seguir**: baja sola a la última línea. **Filtrar líneas**: solo las que contienen el texto. **Limpiar** y **Guardar…** (a un `.txt`).
- **Enviar**: escribe y pulsa Intro. Con **Hex** marcado se mandan bytes: `63 61 6C 3F 0A` o `0x63,0x61` (sin fin de línea).
- **TCP 127.0.0.1:4001**: la UART0 del micro también está en ese puerto (el segundo micro, en el 4002…), para abrirla desde el PC sin puerto COM virtual. En Python:

```python
import serial
s = serial.serial_for_url("socket://127.0.0.1:4001", timeout=1)
print(s.readline())
s.write(b"cal?\n")
```

En PuTTY: conexión «Raw», 127.0.0.1, puerto 4001. El monitor dice cuántos programas hay conectados.

## Trazador

Pestaña **Trazador**: dibuja lo que el micro imprime por serie, con el mismo formato que el trazador del Arduino IDE 2:

- `valor`, o varios separados por comas, espacios o tabuladores (`1.5 2.7`): series «valor 1», «valor 2»…
- `nombre:valor` (`temp:21.5,hum:48`): series con nombre.
- Un **CSV con encabezado** (una línea de nombres y luego filas de números), como el de la estación (`t_ms,T_C,P_hPa,…`): las series se llaman como las columnas y, si la primera es `t_ms`, `ms`, `t` o `tiempo`, es el eje x. Sin ella, la x es el tiempo simulado.
- Las líneas que empiezan por `#` no se trazan.

Se ven hasta **8 series** a la vez; la leyenda deja elegir cuáles (guarda hasta 32). **Ventana**: los últimos 5, 10, 30 o 60 s, o Todo. **Pausa** congela el dibujo (lo que llega mientras se pierde, como en el Arduino IDE), **Limpiar** empieza de cero y **Exportar CSV…** guarda `t_s` y una columna por serie.

## Subir a la placa real

Proyecto › **Subir a la placa real (USB)…**:

1. Conecta la placa con un cable USB **de datos**. En la lista sale su puerto (`COM5 · CP210x (Silicon Labs)`; se reconocen los puentes CP210x, CH340/CH9102, FTDI y el USB de Espressif). Si no sale, **Buscar otra vez**.
2. **Subir** compila para la placa del proyecto y graba con esptool; la barra sigue sus porcentajes.
3. Si se queda en «Connecting…», sale «mantén pulsado BOOT»: mantenlo hasta que empiece a escribir.

Si falla, el mensaje dice qué hacer: que no entró en modo de carga (BOOT), que el puerto está ocupado (cierra el monitor del Arduino IDE u otro programa que lo tenga abierto) o que no hay nada en ese puerto (cable, controlador del puente).

## La tarjeta de la placa

Al seleccionar un ESP32 en el montaje, el inspector enseña **Tarjeta de la placa**: chip y núcleos, flash y SRAM, la placa de Arduino con que se compila, el ADC (qué pines son ADC1 y cuáles ADC2, que no lee con Wi-Fi), el PWM, los buses y la radio, los pines de solo entrada, los de arranque y los de la flash, y el LED de la placa. En gris, lo que el micro emulado no hace (DAC, táctil, Bluetooth, sensor Hall). La tabla de pines de cada placa está en [tarjetas-placas.md](tarjetas-placas.md).

## Diferencias con el Arduino IDE 2

| | Arduino IDE 2 | Unicomp |
|---|---|---|
| Autocompletado y errores al escribir | clangd | El mismo clangd, sin los errores falsos del ESP32 |
| Avisos de pines (G34 como salida, ADC2 con Wi-Fi…) | No | Sí, contra la tarjeta de la placa |
| Gestor de bibliotecas y placas | Panel lateral | Proyecto › Gestor…, mismas versiones e índices |
| `sketch.yaml` | Lo lee al compilar con perfil | Lo escribe con «Fijar las versiones» y avisa si lo instalado no coincide; compila con lo instalado |
| Monitor serie | El puerto COM de la placa | El micro emulado (y su UART en TCP); la placa real, con el monitor del Arduino IDE o PuTTY |
| Marcas de tiempo | Hora del PC | Tiempo simulado |
| Trazador | 8 series, formato `nombre:valor` | Igual, más el CSV con encabezado y la columna de tiempo; exporta CSV |
| Subir a la placa | Sí | Sí, con el aviso de BOOT |
