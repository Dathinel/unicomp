# El depurador

Unicomp integra un depurador a nivel de código fuente en la pestaña **Código** (Ctrl+5) para depurar el firmware del ESP32 emulado mientras interactúa con el circuito electrónico y la física. En lugar de limitarse a imprimir mensajes con `Serial.println` o necesitar una sonda física JTAG en la placa real, el depurador permite pausar la ejecución en cualquier línea, avanzar paso a paso, inspeccionar variables y registros de periféricos, y congelar todo el circuito en ese instante exacto.

## Para qué sirve

El depurador permite diagnosticar el comportamiento del código C++ de Arduino que corre en el microcontrolador emulado dentro de Unicomp:

- Permite fijar **puntos de parada** en líneas de código, con condiciones lógicas o tras un número determinado de pasadas.
- Permite avanzar **paso a paso** por las funciones del sketch para inspeccionar la secuencia lógica de ejecución.
- **Lo propio de Unicomp:** al detenerse el microcontrolador, **se para el mundo** entero. El circuito eléctrico, los instrumentos del banco (el osciloscopio y el multímetro) y la escena 3D quedan congelados en el instante virtual exacto de la parada. No se producen desincronizaciones entre el software y las magnitudes físicas.
- Permite fijar **puntos de parada por pin**: la simulación y el micro se detienen en el momento exacto en que un terminal GPIO cambia de estado (sea entrada o salida).
- Permite examinar el **estado interno** del microcontrolador: variables locales del marco activo, variables globales del sketch, expresiones vigiladas, la pila de llamadas de los dos núcleos de la CPU Xtensa, las tareas del planificador de FreeRTOS con su margen de pila libre y los registros de los periféricos hardware desglosados campo por campo.

## Empezar a depurar

Para iniciar la depuración del microcontrolador activo:

1. Entra en la pestaña **Código** con Ctrl+5 (o Ver › **Código**).
2. Comprueba que el selector de micro tenga seleccionado el ESP32 deseado y que este tenga un sketch asociado.
3. Pulsa el botón «Depurar» situado en la barra superior de herramientas, o pulsa **F5**.

> En la pestaña Código, la tecla **F5** corresponde a «Iniciar o continuar la depuración». Fuera de la pestaña Código (en el montaje o en el esquema), F5 ejecuta la acción global «Simular».

Al pulsar «Depurar» o F5, Unicomp realiza los siguientes pasos automáticamente:

1. Guarda los archivos abiertos del sketch que tengan modificaciones pendientes.
2. Compila el sketch con `arduino-cli` generando la imagen binaria (`.bin`) y el archivo de símbolos (`.elf`). Si la casilla «Optimizar para depurar (-Og)» está marcada, compila con la opción `--optimize-for-debug`.
3. Graba el binario resultante en la memoria flash emulada del micro.
4. Rearma la simulación: reinicia el circuito y arranca el proceso del emulador (`unicomp-mcu-esp32.exe`) con su gdbstub interno abierto en un puerto TCP local de `127.0.0.1`.
5. Lanza el depurador oficial de Espressif (`xtensa-esp-elf-gdb-no-python.exe`) con la configuración de registros de Xtensa (`XTENSA_GNU_CONFIG=lib\xtensa_esp32.so`) en modo GDB/MI (`--interpreter=mi3 -nx -q`).
6. Conecta gdb al puerto del micro emulado.
7. Registra en gdb todos los puntos de parada fijados previamente en el margen del editor.
8. Pone en marcha el micro y la simulación.

La primera vez que se depura, la operación tarda lo que tarde `arduino-cli` en compilar: unos 90 s en frío si la plataforma no estaba compilada, o entre 9 y 15 s con la caché caliente de compilación. Si el código no ha sufrido cambios y ya existe la imagen binaria con su correspondiente archivo ELF en la caché, la sesión arranca de inmediato.

Durante la preparación, la barra de depuración muestra el mensaje «Compilando y conectando el depurador…». Una vez conectado, pasa a indicar «U1 corriendo» y, cuando se produce una parada, describe la causa y el instante virtual en que se ha detenido.

## Puntos de parada

Los puntos de parada detienen la ejecución cuando el flujo del programa alcanza una línea concreta.

### En el margen del editor y con F9

- **Poner o quitar:** haz clic con el ratón en el margen izquierdo del editor, junto al número de línea donde quieras parar, o sitúa el cursor de texto en la línea y pulsa **F9** («Poner o quitar un punto de parada»). En el margen aparece un círculo rojo.
- Se pueden poner y quitar puntos de parada en cualquier archivo del sketch, tanto antes de iniciar la depuración como en caliente mientras el microcontrolador está corriendo.

### Menú del margen

Al hacer clic derecho con el ratón sobre el margen o sobre un punto de parada existente, se abre un menú contextual con las siguientes opciones:

- «Poner un punto de parada» o «Quitar el punto de parada»: alterna el punto en esa línea.
- «Condición…»: abre un cuadro de entrada para escribir una expresión booleana en C/C++ (por ejemplo, `dt_previo > 0` o `n_marcas == 3`). GDB evaluará la expresión cada vez que la ejecución alcance la línea y solo detendrá el micro si la condición se cumple.
- «Saltar las primeras veces…»: permite indicar un número entero de pasadas a ignorar antes de detenerse (por ejemplo, `3` ignora las 3 primeras veces que se ejecute la instrucción y detiene el micro en la 4.ª pasada).

### La lista de puntos de parada

En el panel inferior, al pulsar el selector «Puntos de parada», se muestra la lista de todos los puntos configurados en el proyecto:

- Archivo y número de línea (por ejemplo, `estacion_meteo.ino:101`).
- Expresión de condición si la tiene (`si dt_previo > 0`).
- Contador de saltos si se configuró (`tras saltar 3`).
- Contador de impactos durante la sesión (`· N veces`), que informa de cuántas veces se ha alcanzado dicho punto.
- Lista de puntos de parada por pin con su botón «Quitar».

## Avanzar

Cuando la sesión de depuración está activa, la barra de depuración aparece sobre el editor de código con los botones de control de ejecución y sus atajos de teclado:

- «Continuar» (**F5**): reanuda la ejecución del firmware y la simulación del circuito hasta alcanzar el siguiente punto de parada, un flanco de pin vigilado o una pausa manual.
- «Pausar» (**F6**): detiene el microcontrolador de inmediato en el tiempo virtual exacto de la corrida de cosimulación en curso.
- «Detener» (**Mayús+F5**): termina la sesión de depuración de forma limpia. Quita los puntos de parada en gdb, desconecta el depurador del emulador (`-target-detach` y `-gdb-exit`) y cierra el proceso de gdb. El microcontrolador y la simulación del circuito siguen corriendo con normalidad sin el depurador.
- «Reiniciar» (**Ctrl+Mayús+F5**): detiene la sesión de depuración actual y la vuelve a iniciar desde el arranque del programa.
- «Paso por encima» (**F10**): ejecuta la línea de código actual. Si contiene una llamada a una función, ejecuta la función por completo y se detiene en la instrucción siguiente.
- «Paso por dentro» (**F11**): si la línea actual llama a una función, entra en ella y se detiene en su primera línea ejecutable.
- «Salir» (**Mayús+F11**): ejecuta el resto de la función actual hasta que retorna a la función que la llamó, deteniéndose en la línea de retorno.
- «Hasta el cursor» (**Ctrl+F10**): reanuda la ejecución continua hasta que el micro alcanza la línea donde se encuentra situado el cursor de edición.

A la derecha de los botones, el texto de estado describe el motivo y el contexto de la detención (por ejemplo: `Parado en isrViento (estacion_meteo.ino:101): punto de parada 1 · t = 0,693 109 s, el mundo quieto`). En el editor, la línea de código en la que se encuentra detenido el micro aparece resaltada con un marcador visual de ejecución.

## Ver el estado

En la parte inferior de la pestaña Código se encuentran los paneles de inspección del estado interno del microcontrolador:

### Variables

La pestaña «Variables» contiene dos árboles de inspección:

- **Locales:** muestra las variables locales pertenecientes al marco de ejecución activo (marco 0). Al desplegar matrices, clases o estructuras complejas, el depurador consulta sus campos hijos. Cada entrada muestra su nombre, su valor actual y su tipo de datos.
- **Globales del sketch:** inspecciona automáticamente los símbolos del archivo ELF y lista todas las variables globales declaradas en los archivos fuente del sketch (`.ino`, `.cpp` y `.h`). Sus valores se actualizan en cada parada sin necesidad de buscarlas manualmente.

### Vigilados

La pestaña «Vigilados» permite supervisar expresiones arbitrarias de C/C++ durante toda la sesión:

- En el cuadro de texto superior («Expresión a vigilar (Intro): dt_previo, marcas[0], n_marcas * 2…»), escribe la expresión que desees evaluar y pulsa Intro.
- En cada detención, gdb evalúa la expresión en el contexto del marco actual. Mientras el microcontrolador está en marcha, se muestra `(sin parar)`.
- Las expresiones que correspondan a objetos o estructuras compuestas se pueden desplegar para inspeccionar sus miembros individuales.

### Pila

La pestaña «Pila» presenta la jerarquía de ejecución hardware y software:

- **CPU física y marcos de llamada:** muestra los dos hilos del ESP32 (`Thread 1` y `Thread 2`, correspondientes a los dos núcleos Xtensa), identificando con claridad cuál de ellos causó la detención («— la que paró»). Para cada CPU lista la secuencia de llamadas con su nivel, función, archivo y línea (`#0 isrViento () at estacion_meteo.ino:101`). Al hacer clic en cualquier fila de la pila, el editor salta directamente al archivo y línea correspondientes.
- **Tareas de FreeRTOS:** el depurador recorre las listas internas del planificador de FreeRTOS (`pxReadyTasksLists`, listas de tareas demoradas `xDelayedTaskList1` y `xDelayedTaskList2`, tareas suspendidas `xSuspendedTaskList`, pendientes por CPU y en espera de terminación). Por cada tarea reporta:
  - Nombre asignado a la tarea (`loopTask`, `IDLE0`, `IDLE1`, `ipc0`, etc.).
  - Estado del planificador: `corriendo en la CPU 0/1`, `lista`, `bloqueada`, `suspendida` o `borrada`.
  - Prioridad de la tarea y núcleo asignado (o sin afinidad).
  - Pila libre (`pila libre X de Y B`): calculado a partir de los bytes `0xA5` intactos desde la base de la pila (`pxStack`), lo que revela el margen mínimo de memoria disponible que le ha quedado a la tarea desde que arrancó.
  - Ubicación en código (`— en vTaskDelay (...)`), obtenida del contador de programa almacenado en su marco de cambio de contexto.

### Periféricos

La pestaña «Periféricos» proporciona una vista viva de los registros de hardware del ESP32 organizados por bloques funcionales:

- `GPIO (matriz y pines)` (base `0x3FF44000`)
- `IO_MUX (función de cada pad)` (base `0x3FF49000`)
- `RTC_IO (pads del dominio RTC)` (base `0x3FF48400`)
- `SENS (ADC SAR)` (base `0x3FF48800`)
- `I2C0` (base `0x3FF53000`) e `I2C1` (base `0x3FF67000`)
- `Temporizadores TIMG0` (base `0x3FF5F000`) y `TIMG1` (base `0x3FF60000`)
- `LEDC (PWM)` (base `0x3FF59000`)

Al desplegar cualquier periférico mientras el micro está detenido, Unicomp lee sus bloques de memoria física en tramos contiguos mediante gdb. Cada registro se muestra con su nombre oficial, dirección física y valor hexadecimal de 32 bits (por ejemplo, `GPIO_OUT_REG = 0x08000000 (0x3FF44004)`). Aquellos registros cuya lectura provocaría efectos secundarios destructivos (como las colas FIFO que se vacían al ser leídas) quedan protegidos y señalizados con el texto `(no se lee: leerlo vacía la FIFO)`.

Al desplegar un registro individual, se desglosa campo a campo según la especificación técnica de Espressif: nombre del campo, rango de bits `[MSB:LSB]`, valor decimal y hexadecimal, y su descripción funcional.

## El mundo se para con el micro

En un banco de pruebas real o en simuladores desacoplados, detener un microcontrolador deja el circuito exterior funcionando: los condensadores continúan cargándose, los motores siguen girando y las señales analógicas se pierden, generando desfases o lecturas irreales al reanudar la marcha.

En Unicomp, la simulación electrónica y la emulación del microcontrolador están acopladas en paso cerrado bajo el coordinador de cosimulación (`CosimCoordinator`):

- El micro y el circuito analógico (resuelto mediante análisis nodal modificado, MNA) avanzan de forma sincronizada en corridas de intercambio de hasta 1 ms.
- Cuando el micro se detiene por un punto de parada, un flanco de pin o una pausa con F6, el coordinador congela el circuito en ese mismo instante virtual.
- Si el circuito analógico hubiera avanzado pasos adicionales dentro de la corrida en curso (como máximo 1 ms por delante), el motor de simulación (`LiveSimulation`) descarta las muestras futuras calculadas (`SamplesAhead`) e interpola linealmente las tensiones nodales exactas correspondientes al momento de la parada (`AtHalt`).
- **El osciloscopio y el multímetro (Ctrl+B):** reflejan el instante exacto de la parada. La traza del osciloscopio termina con total precisión en el microsegundo en que se detuvo la CPU, y el multímetro mide las tensiones exactas de ese momento. La barra de estado lo confirma: `t = 0,693 109 s, el mundo quieto`.
- La vista 3D y los indicadores visuales (LEDs, visualizadores, movimiento de ejes) quedan igualmente inmóviles.
- Al pulsar «Continuar» (F5) o dar un paso con F10 o F11, el micro y el mundo reanudan su avance de forma simultánea sin saltos temporales ficticios.

## Parar cuando un pin cambia

Unicomp permite establecer puntos de parada asociados a eventos eléctricos en los pines del microcontrolador. Esta característica permite detener el sistema en el momento preciso en que una señal digital cambia de estado, sin necesidad de conocer de antemano qué línea de código o qué rutina de interrupción atenderá el evento:

1. Inicia la depuración con **F5**.
2. Abre el panel «Puntos de parada» en la parte inferior.
3. En la fila «Por pin:», selecciona el terminal en el desplegable de pines (admite todos los GPIO de frontera del ESP32: `G0` a `G39`).
4. Selecciona el flanco de disparo en el desplegable contiguo:
   - «baja»: detiene cuando el pin pasa de nivel alto a bajo (flanco descendente).
   - «sube»: detiene cuando el pin pasa de nivel bajo a alto (flanco ascendente).
   - «cambia»: detiene ante cualquier transición de nivel (subida o bajada).
5. Pulsa el botón «Parar cuando…».

El punto de parada se traslada al coordinador de cosimulación. En el nanosegundo en que el circuito o el micro produzcan la transición eléctrica en el pin seleccionado, la simulación y el procesador se detienen de golpe. La barra de depuración informa: `Parado: punto de parada por pin · t = X,XXXXXX s, el mundo quieto`.

En la lista de puntos de parada, la regla aparece registrada como `Pin: cuando G27 baja`, acompañada de un botón «Quitar» para desactivarla cuando ya no se necesite.

## Ejemplo: la ISR del viento de la estación

La estación meteorológica ilustra el flujo de trabajo completo del depurador con señales rápidas e interrupciones por hardware:

El sketch de la estación (`estacion_meteo.ino`) mide la velocidad del anemómetro a través del sensor Hall KY-024 (`M3`), cuya salida digital (DO) está conectada al terminal GPIO27 del ESP32 (`M1`). Cada paso de los imanes del anemómetro provoca una bajada en DO que dispara la rutina de interrupción `isrViento()`. A una velocidad de viento de 20 km/h, el anemómetro genera 13,78 imanes por segundo (13,78 Hz), lo que corresponde a un periodo teórico entre pulsos de $T = 1 / 13,78\text{ s} \approx 72\,571\ \mu\text{s}$.

Pasos para depurar la interrupción:

1. Abre el circuito de la estación meteorológica desde Archivo › **Abrir…** (Ctrl+O) o desde Guía › **Guías instaladas** › «Estación meteorológica».
2. En el inspector del sensor Hall KY-024 (`M3`), ajusta el estímulo de viento a 20 km/h.
3. Abre el banco de trabajo (Ctrl+B) y conecta una punta del osciloscopio al pin G27 para observar los pulsos.
4. Pulsa Ctrl+5 para abrir la pestaña **Código** y comprueba que el micro activo sea `M1`.
5. En el editor, localiza la rutina de interrupción `isrViento()` y sitúate sobre la línea:
   ```cpp
   dt_previo = dt;
   ```
6. Haz clic derecho en el margen izquierdo junto a esa línea y elige «Condición…». Introduce:
   ```cpp
   dt_previo > 0
   ```
   y pulsa Intro.
7. Haz clic derecho de nuevo sobre la misma línea, elige «Saltar las primeras veces…», escribe `3` y pulsa Intro. De este modo se omiten las transiciones iniciales de configuración del pin y del `attachInterrupt()`.
8. Pulsa **F5** (o el botón «Depurar»). Unicomp compila el firmware, carga el binario en la flash emulada y conecta gdb.
9. Al registrarse el cuarto pulso del sensor, la condición se cumple y el depurador detiene el micro.
10. Comprueba lo que se observa en la pantalla:
    - **Editor:** la línea `dt_previo = dt;` aparece resaltada como la línea de ejecución actual.
    - **Barra de depuración:** indica `Parado en isrViento (estacion_meteo.ino:101): punto de parada 1 · t = 0,693 109 s, el mundo quieto`.
    - **Variables / Vigilados:** en la pestaña «Vigilados», añade la expresión `dt_previo`. El valor leído es de aproximadamente `72571` µs (coincidente con el cálculo físico teórico a 20 km/h dentro de un margen del 1 %).
    - **Osciloscopio:** la traza del canal conectado a G27 está totalmente congelada. La señal se aprecia en nivel alto justo antes de la interrupción y concluye exactamente en el flanco de bajada que disparó la rutina.
    - **Pila:** muestra el marco `#0 isrViento ()` ejecutándose en el núcleo Xtensa correspondiente, mientras las tareas de FreeRTOS (`loopTask`, `IDLE0`, etc.) figuran bloqueadas o en espera.
11. Pulsa **F10** para dar un «Paso por encima» y observar cómo la asignación se completa, o pulsa **F5** («Continuar») para que la simulación vuelva a correr de forma fluida.

## Optimizar para depurar (-Og) y por qué a veces una variable local sale «optimized out»

### Por qué una variable sale «optimized out»

Por defecto, la compilación estándar de Arduino utiliza niveles de optimización agresivos (`-Os` para reducir el tamaño del binario o `-O2` para velocidad de ejecución). Durante este proceso, el optimizador de GCC realiza transformaciones profundas en el código:

- Reutiliza registros del procesador para múltiples propósitos a lo largo de una función.
- Mantiene variables locales únicamente en registros durante unas pocas instrucciones y descarta su almacenamiento en memoria.
- Elimina completamente variables intermedias si su resultado puede calcularse en línea o deducirse en tiempo de compilación.
- Reordena instrucciones de máquina para aprovechar mejor los cauces de la CPU.

Cuando el depurador detiene la ejecución en una función compilada con optimización agresiva, gdb con frecuencia no puede determinar la ubicación de una variable local en la memoria y devuelve el mensaje `value optimized out` (mostrado en el panel como `<optimized out>`). Asimismo, avanzar con F10 puede hacer que la línea activa salte hacia adelante y hacia atrás de forma confusa.

### La casilla «Optimizar para depurar (-Og)»

Para evitar este inconveniente, Unicomp incluye la casilla **«Optimizar para depurar (-Og)»** en el panel «Puntos de parada»:

- Al marcarla, Unicomp pasa el argumento `--optimize-for-debug` a `arduino-cli`.
- GCC compila el código con el nivel de optimización `-Og`. Este nivel aplica optimizaciones básicas que no perjudican la depuración, manteniendo todas las variables locales en ubicaciones estables de memoria o registros fijos y preservando la correspondencia estricta entre las líneas del código fuente y las instrucciones de máquina.
- Como contrapartida, el programa compilado con `-Og` genera un binario de mayor tamaño que ocupa más espacio en la memoria flash y RAM del microcontrolador.
- Unicomp gestiona una carpeta de caché independiente para estas compilaciones (`build-og`, generando archivos `-og.bin` y `-og.elf`). Por ello, marcar o desmarcar la casilla no obliga a recompilar todo el núcleo de Arduino desde cero, sino que alterna limpiamente entre las imágenes de la caché.

## Problemas frecuentes

- **Falta gdb («Falta xtensa-esp-elf-gdb: viene con el núcleo esp32 de Arduino»):**
  Unicomp utiliza el ejecutable `xtensa-esp-elf-gdb-no-python.exe`, distribuido junto con el núcleo de placas del ESP32. La aplicación lo busca en las rutas de datos de Arduino (configuradas en `arduino-cli.yaml` o en `%LOCALAPPDATA%\Arduino15\packages\esp32\tools\xtensa-esp-elf-gdb\`). Si no está presente, entra en el menú Proyecto › «Gestor de placas…» (o en el Arduino IDE) e instala o actualiza el paquete de tarjetas `esp32`.

- **El módulo es viejo y no tiene el parche 0005 («El módulo del ESP32 es anterior al depurador (le falta el parche 0005)»):**
  El depurador exige la versión 1.1 del protocolo de cosimulación entre Unicomp y el emulador QEMU. Si dispones de un binario antiguo de `unicomp-mcu-esp32.exe`, recompila el módulo ejecutando el guion `build\compilar-qemu-esp32.ps1` desde la raíz del proyecto o descarga la versión actualizada del módulo.

- **El punto de parada no se pone en esa línea:**
  Ocurre cuando se intenta colocar un punto de parada en una línea sin código ejecutable asociado: una línea en blanco, un comentario, una directiva del preprocesador (`#define`, `#include`) o una declaración que el compilador ha eliminado por optimización. GDB rechaza la línea o no detiene la ejecución en ella. Coloca los puntos de parada en líneas con sentencias ejecutables (asignaciones, llamadas o estructuras de control) o activa la casilla «Optimizar para depurar (-Og)».

- **El programa va lento a ×0,15:**
  El emulador QEMU traduce las instrucciones del firmware una a una con un reloj virtual exacto (`icount`, equivalente a unos 4 ns por ciclo). Si el bucle principal `loop()` se ejecuta de forma ininterrumpida sin invocar funciones de reposo como `delay()` o `vTaskDelay()`, el núcleo emulado consume el 100 % del tiempo de la CPU virtual y la relación de velocidad puede caer a un rango de **×0,12–0,16** respecto al tiempo real de reloj de pared. Es el comportamiento previsto para código de espera activa. Si el firmware duerme periódicamente, la simulación se aproxima a tiempo real (×1,0). Con independencia de este factor, el tiempo virtual interno es rigurosamente determinista y exacto: las medidas de temporizadores, el ADC y los buses I²C conservan su precisión física sin perder pulsos.

## Lo que todavía no hace

El depurador de la versión actual tiene las siguientes limitaciones conocidas respecto al diseño completo:

- **Pila completa de las tareas que no están corriendo:**
  Las dos tareas activas en los dos núcleos físicos de la CPU muestran su pila de llamadas completa y navegable en el panel «Pila». Para las restantes tareas de FreeRTOS que están en espera (listas, bloqueadas o suspendidas), el depurador identifica su estado, su prioridad, su memoria libre de pila y la función exacta donde están bloqueadas (`task.Where`), pero todavía no reconstruye la traza completa de marcos de llamada apilados en su contexto guardado.

- **Valores en línea en el editor:**
  La inspección de variables y expresiones se realiza a través de los paneles inferiores («Variables», «Vigilados» y «Periféricos»). Todavía no se muestran etiquetas flotantes con el valor de las variables directamente incrustadas sobre el texto del editor de código fuente.

- **Depurar la placa real por JTAG:**
  El comando Proyecto › «Subir a la placa real (USB)…» permite grabar el firmware directamente en un ESP32 físico a través de su conexión serie por USB. No obstante, la depuración interactiva con puntos de parada sobre el microcontrolador físico mediante JTAG (OpenOCD) queda reservada para fases futuras; la depuración interactiva actual opera exclusivamente sobre el microcontrolador emulado.
