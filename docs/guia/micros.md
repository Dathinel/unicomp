# El ESP32 emulado

Unicomp corre el firmware real de un ESP32 —el mismo `.bin` que grabarías en la placa— dentro de un emulador (QEMU), en paso cerrado con la simulación del circuito. Lo que el firmware escribe por sus pines mueve el montaje, y lo que mide el montaje llega a sus entradas: el ADC lee las tensiones del circuito, las interrupciones cuentan los flancos de los sensores y el bus I²C habla con los chips emulados de los módulos que pusiste. Programas el sketch en tu editor de siempre, lo compilas con un botón y lo ves correr sin la placa.

Tres piezas lo hacen: el **módulo** `unicomp-mcu-esp32` (el emulador, un proceso aparte), el **programa** del micro (un sketch de Arduino que eliges con «Programa…» y que se guarda en el `.unicomp`) y la **pestaña Micro** del banco (Ctrl+Mayús+M), con «Compilar y cargar», el monitor serie y el reenvío TCP del 3333.

## Recorrido con la estación meteorológica

La estación es el ejemplo completo: su firmware lee la NTC, la LDR y el 3V3 por los canales analógicos, cuenta los flancos del KY-024 para el viento y saca la temperatura, la humedad y la presión por I²C.

1. Arma la estación con su guía (Guía › **Guías instaladas** › «Estación meteorológica») o abre un montaje que ya la tenga: lleva un NodeMCU-32S en la mesa, con la referencia M1.
2. Abre el banco (Ctrl+B) y la pestaña **Micro** (Ctrl+Mayús+M). Con un solo ESP32 la pestaña lo elige sola; con varios, el desplegable cambia de micro.
3. Pulsa **Programa…** y elige el `.ino` del firmware (la carpeta del sketch: Arduino exige que archivo y carpeta se llamen igual). La elección queda guardada en el montaje y se deshace con Ctrl+Z.
4. Pulsa **Compilar y cargar** (Ctrl+R): compila el sketch, lo carga en el emulador y arranca la simulación. En frío tarda alrededor de 90 s la primera vez; después, unos 9–15 s del clic a la primera línea del monitor.
5. En el monitor salen las líneas de arranque del chip y lo que el firmware imprime por serie: `# I2C: 0x38 0x77`, `# BMP280 en 0x77, chip-ID 0x58`, `# AHT20 en 0x38`, el encabezado CSV y una trama de medidas por segundo simulado.
6. El texto de la pestaña dice «TCP 127.0.0.1:N → 3333 del micro»: conecta un cliente TCP a esa dirección y llegan las mismas tramas por el Wi-Fi emulado.
7. Escribe `cal?` en el cuadro de abajo y pulsa Intro (o «Enviar»): el firmware contesta. `p0=1000.50` fija su presión de referencia y la guarda en la NVS: sigue ahí tras Reiniciar (Ctrl+F5).
8. En la barra de estado, «● Simulando … s ×0,15» indica a qué fracción del tiempo real va la emulación; con la estación es normal ver ×0,12–0,16.

## El módulo `unicomp-mcu-esp32`

El emulador es un programa propio, `unicomp-mcu-esp32.exe`: el QEMU del fork de lcgamboa con los parches de Unicomp, compilado como proceso aparte. Va aparte porque QEMU es GPL-2.0 y no puede cargarse dentro de `Unicomp.exe`; por eso es una descarga separada, fuera del instalador. Cada ESP32 emulado corre en su propio proceso, dentro de un Job Object que Windows cierra con la app.

La app lo busca, en este orden:

1. la carpeta de Preferencias › Micros y física › «Módulo del ESP32», si está puesta y contiene el exe;
2. `%UNICOMP_ENTORNO%\qemu-esp32\modulo\`;
3. `.entorno\qemu-esp32\modulo\` del árbol del programa, buscado hacia arriba desde el exe.

Si no lo encuentra, simular da el aviso «El micro no arrancó» con la causa «Falta el módulo del ESP32», y la página de preferencias lo confirma: «sin él, los micros con firmware no se emulan». Con el módulo en su sitio, abrir un micro tarda una o dos décimas de segundo (medido: 0,1–0,17 s) y su ROM arranca como la placa (`boot:0x13`).

## El programa y «Compilar y cargar»

- **Programa…** (pestaña Micro, o Simular › Programa del micro…): elige el `.ino` del micro elegido. Un micro sin programa no se emula; quitárselo al componente deja de emularlo.
- **Compilar y cargar** (Ctrl+R o el botón): compila el sketch del micro de la pestaña con `arduino-cli`, guarda la imagen unida de 4 MiB en la caché, la carga en el micro y rearma la simulación.
- **Simular** (F5) hace lo mismo con todos los que lo necesitan: si el sketch de un micro cambió desde la última carga, lo compila antes de arrancar.
- La compilación usa el `arduino-cli` de Preferencias › Micros y física o, si está vacío, el del Arduino IDE 2 instalado (para todos o para el usuario) o el del PATH. Sin él, el botón dice que lo instales o que lo indiques.
- La placa sale del catálogo: el NodeMCU-32S compila como `esp32:esp32:nodemcu-32s` y los DevKit como el ESP32 genérico.
- La caché es por contenido (la placa y las fuentes del sketch): si nada cambió no se recompila, y si el Arduino IDE ya compiló ese mismo sketch su imagen también vale. Tras la primera compilación completa, las ediciones sucesivas del `.ino` emplean la **compilación rápida incremental** de Unicomp (7,3–7,4 s en reposo para un cambio de una línea frente a los 28–34 s de `arduino-cli`, cifra que depende de la carga del equipo; ver detalles en [codigo.md](codigo.md)). Instalar o quitar una biblioteca o placa invalida la compilación guardada y fuerza una compilación completa con `arduino-cli`. Una compilación se corta a los 10 minutos.
- Si no compila, sale un aviso con el primer «error» del compilador y el montaje sigue sin emular el micro. La app espera hasta 60 s la primera salida serie; si el micro no arranca, sus avisos dicen por qué.

Al cargar, la imagen es una copia propia por micro (el emulador escribe en ella la NVS del firmware): Reiniciar (Ctrl+F5) y editar el montaje lo rearrancan desde cero conservando su NVS, y una carga nueva (compilar otra vez) empieza con la NVS vacía.

## La barra de progreso al compilar, cargar y depurar

«Compilar y cargar», «Simular» con un programa sin cargar y «Depurar» enseñan una sola barra en el InfoBar, con fases y porcentaje: preparar, compilar (por la vía rápida de unos 10 s o la completa de unos 30 s), cargar la imagen en el micro emulado y arrancarlo («esperando la primera línea del serie»); al depurar, además abrir gdb, **leer los símbolos del programa** (la espera larga, minutos con el equipo cargado) y conectar con el micro. «Cancelar» la para; «Sigue trabajando · último avance hace N s» dice que no se quedó colgada. Detalle y límites en `docs/diseno-progreso.md` y en la guía de Código.

## La pestaña Micro y el monitor serie

Se abre con Ctrl+Mayús+M, con Simular › Monitor serie o desde el banco (Ctrl+B). Arriba van el desplegable del micro, el nombre de su programa («Sin programa: elige su sketch (.ino)» si no tiene), los botones **Programa…**, **Compilar y cargar** y **Cerrarlo**, y el texto de estado: lo que hace la compilación, «M1 corriendo a los N s del clic» y el reenvío «TCP 127.0.0.1:N → 3333 del micro».

El monitor enseña lo que el firmware escribe por su UART0, al ritmo del tiempo simulado: se guardan los últimos 48 K caracteres y se ven los 16 K finales, línea a línea; si estás abajo del todo, sigue solo la última línea. El texto se puede seleccionar y copiar. Todavía no hay velocidad de línea, fin de línea, marcas de tiempo, vista hexadecimal ni botón de guardar.

Para hablarle, escribe en el cuadro de abajo y pulsa Intro o «Enviar»: se manda con salto de línea, como el monitor del Arduino IDE, y entra al principio de la siguiente corrida de la simulación, a la velocidad de la línea. Si el micro no está corriendo, el envío lo avisa. En la estación valen `cal?` (contesta por el monitor) y `p0=…` (fija la presión de referencia).

Si el micro deja de avanzar, la pestaña avisa «M1 no responde (sin latido hace N s)» desde el primer segundo y ofrece cerrarlo; a los 5 s sin latido la app lo cierra ella sola. **Cerrarlo** mata el proceso antes, sin esperar. En los dos casos el micro queda con un aviso en rojo («El micro dejó de correr»), sus pines al aire y el circuito sigue simulando. Un bucle infinito del firmware no cuenta como cuelgue: el emulado sigue llegando a sus citas con el mundo.

## El Wi-Fi y el puerto 3333

El firmware puede levantar su punto de acceso Wi-Fi con clave (WPA2). La app saca la clave del texto del sketch —`WiFi.softAP("red", "clave")`, también con una constante o un `#define`— y se la pasa al emulador para que el PC complete el saludo WPA2; si el sketch la arma en tiempo de ejecución, no se encuentra y el 3333 de un AP con clave no responde. Sin clave, el AP abierto funciona igual.

Al arrancar, la app elige un puerto libre de 127.0.0.1 y lo reenvía al 3333 del micro; la pestaña lo enseña («TCP 127.0.0.1:N → 3333 del micro»). Un cliente TCP cualquiera (PuTTY, netcat, un script) conectado a esa dirección recibe lo que el firmware manda por su servidor: el saludo y las tramas de la estación. Como va al tiempo simulado, a ×0,15 una trama por segundo llega cada unos 6,7 s de reloj.

## Qué ve el firmware

Con la estación armada por su guía, el firmware real ve esto:

| Sensor | Dónde | Cómo llega al micro |
|---|---|---|
| Sonda NTC | GPIO32 | La tensión que calcula el circuito llega al ADC muestra a muestra: a 10/25/60 °C de estímulo, el firmware imprime 10,09 / 25,05 / 60,06 °C (a menos de 0,03 °C de la cuenta teórica del propio sketch) y `vT` a ±1 mV del pin. |
| LDR | GPIO33 | Igual: la tensión del divisor entra por el ADC. |
| Monitor del 3V3 | GPIO35 | La alimentación medida: el firmware imprime 3300 mV. |
| KY-024 (anemómetro) | DO a G27 (AO a G34) | El comparador del módulo conmuta con el paso de los imanes y el flanco llega a G27 con su instante exacto: la ISR real cuenta 13,78 Hz como 20,0 km/h y 103,35 Hz como 150,0 km/h. |
| AHT20 | 0x38 (SDA en G21, SCL en G22) | Cada transacción I²C se atiende en el acto contra el chip emulado del módulo: comandos, medida de 80 ms y CRC incluidos. |
| BMP280 | 0x77 (mismo bus) | Por registros, con su chip-ID 0x58 y la compensación de la hoja de datos. |

Los estímulos analógicos (la temperatura de la NTC, la luz de la LDR, los imanes por segundo del KY-024) se cambian con el dial del inspector al elegir la pieza, o los pone la guía en su paso. Las magnitudes de los chips I²C salen de su descriptor (de fábrica 25 °C, 50 % y 1013,25 hPa); de momento no tienen dial en la interfaz.

El firmware además levanta el softAP con su clave, sirve el 3333, guarda y lee la NVS (Preferences) y reinicia el chip como la placa: al subir el pin EN la vCPU no ejecuta ni una instrucción de más.

## Si el bus I²C no está bien cableado

El módulo AHT20+BMP280 de la biblioteca lleva resistencias de pull-up de 10 kΩ en SDA y SCL (dato inferido): por eso la estación funciona sin resistencias sueltas. En cada transacción la app comprueba el circuito del bus —supuesto a 100 kHz— y lo que falle lo dice:

| Fallo | Qué pasa |
|---|---|
| SDA o SCL en reposo por debajo de 0,7·VDD | Falta el pull-up: NACK y aviso «falta la resistencia de pull-up de … a 3V3 (4,7 kΩ)». |
| Líneas por encima de VDD + 0,3 V | Pull-ups a 5 V: aviso «los pull-ups del bus I²C deben ir a 3V3, no a 5 V». |
| Subida R·C mayor de 1 µs | Pull-up débil: NACK y aviso con la resistencia y la capacidad medidas. |
| Sensor sin alimentación o fuera de su rango | NACK: el aviso dice la tensión que recibe y la que admite (2,0–5,5 V el AHT20, 1,71–3,6 V el BMP280). |
| Dos piezas con la misma dirección | NACK: el aviso nombra las dos. |

El aviso sale en rojo en la pestaña Avisos y nombra la causa. Con el firmware real se ve como en la placa: sin pull-ups el escaneo imprime `I2C: ningun dispositivo` y `AHT20: no encontrado en 0x38` aunque el bus siga cableado.

## La velocidad

El emulador traduce el binario instrucción a instrucción con un reloj virtual exacto (icount: 4 ns por instrucción), así que va a una fracción del tiempo real. Un `loop()` que no duerme mantiene la CPU invitada al 100 % y es el peor caso normal: el diseño se hizo con ×0,15 y en la app la estación corre a **×0,12–0,16** según la carga del equipo (el primer segundo, con el arranque y el escaneo I²C, baja a ≈ ×0,05–0,08). Un firmware que duerme con `delay` corre a unas 6 veces el tiempo real y el mundo lo frena a ×1.

Cómo leerlo:

- La barra de estado dice «● Simulando T s ×0,15»: el cociente de tiempo virtual entre tiempo de pared en el último segundo.
- De ×0,95 en adelante pone «Tiempo real». Por debajo de ×0,5 sale en el color de atención, y su pista nombra a quien limita: «Limita M1 (ESP32): su firmware no duerme. La emulación da ×0,15» o «Limita el circuito: ×0,6».
- Lo que mide el firmware —`delayMicroseconds`, los flancos, el serie— es exacto en tiempo virtual: solo llega más tarde, nunca se saltan pasos. Todo lo demás sigue ese mismo tiempo: el monitor, el osciloscopio y la animación 3D van a cámara lenta.

## Determinismo

Con las mismas entradas, el micro emulado produce la misma traza (comprobado en 78 corridas; queda un residuo sin efecto visible: el contador de instrucciones sale 1 más alto una de cada ~30 veces). Las excepciones son el 3333 reenviado al PC —la entrega de la red sigue el reloj de pared y una de cada diez corridas puede salir distinta— y lo que tú tecleas o arrastras en vivo.

## Lo que falta todavía

Está en la lista de la revisión de F1, sin fechas:

- el determinismo con el 3333 reenviado (las pruebas abren el micro con la red aislada);
- el ADC con la tabla medida de placas reales: hoy sale de la inversa del ajuste lineal del IDF (Vref 1100 mV);
- el RTC_IO sin modelar: los pulls de los pines RTC (G0, G2, G4, G12–15, G25–27, G32–39) y su modo analógico no llegan, y las salidas de G32 y G33 tampoco;
- las funciones directas del IO_MUX: solo U0TXD en G1 se traduce a su señal, las demás van como GPIO;
- el aviso de «periférico no emulado» por enganchar;
- el resto del monitor serie (trazador, velocidad, fin de línea, marcas de tiempo, guardar, hexadecimal);
- la barra informativa de la primera vez y la tarjeta del micro en el inspector;
- el paquete de instalación del módulo (`.paquete`), que hará la sesión de Rodaje;
- editor de código y MicroPython dentro de la app (QEMU los corre, pero la app solo compila sketches de Arduino).

## Preguntas frecuentes

**«Compilar y cargar» dice que falta arduino-cli.** Instala el Arduino IDE 2 (lo trae dentro) o indica su exe en Preferencias › Micros y física. Si el sketch ya estaba compilado por Unicomp (la imagen está en su caché), ni hace falta.

**El aviso dice «Falta el módulo del ESP32».** Es una descarga aparte, fuera del instalador: apunta su carpeta en Preferencias › Micros y física, o déjala en `.entorno\qemu-esp32\modulo\` junto al árbol del programa.

**¿Por qué va a ×0,15?** Porque el emulador ejecuta el firmware instrucción a instrucción con el reloj exacto, y un `loop()` que no duerme no le da respiro. Es lo normal con la estación, no una avería: las medidas son exactas, solo llegan más despacio.

**¿Vale cualquier sketch?** Cualquier `.ino` que compile para `esp32:esp32:nodemcu-32s` (o el ESP32 genérico de los DevKit) y deje una imagen unida de 4 MiB. Si el `.ino` no está en una carpeta con su nombre, la compilación lo dice.

**¿Se guarda lo que el firmware escribe en Preferences (NVS)?** Sí, dentro de la copia de la imagen que corre el micro: sobrevive a Reiniciar y a cerrar la simulación mientras no cargues otra imagen (compilar de nuevo la crea vacía).

**¿Y dos ESP32?** Cada uno en su proceso, con su programa y su puerto: corren en paralelo y el desplegable de la pestaña elige cuál ves y a cuál hablas.

**El micro dejó de responder.** A los 5 s sin latido la app lo cierra sola y el circuito sigue con sus pines al aire; «Cerrarlo» lo hace antes, y el aviso en rojo dice la causa con la cola de su salida de errores. Ctrl+F5 lo vuelve a abrir desde el arranque.

**¿Se edita el código dentro de la app?** Sí: la pestaña **Código** (Ctrl+5) incluye editor con autocompletado y diagnósticos de clangd, gestor de bibliotecas y placas, compilación rápida incremental y monitor y trazador serie (ver [codigo.md](codigo.md)). También puedes enlazar una carpeta de sketch externa y editarla con tu editor de siempre.

## Atajos de la pestaña

| Acción | Tecla |
|---|---|
| Compilar y cargar el programa del micro | Ctrl+R |
| Monitor serie | Ctrl+Mayús+M |
| Simular o parar | F5, Espacio |
| Pausar | Mayús+F5 |
| Reiniciar | Ctrl+F5 |

El resto de atajos está en la lista completa: Ayuda › **Atajos** (F1) o [atajos.md](atajos.md).
