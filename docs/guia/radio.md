# La radio del montaje

Los micros y los módulos de radio de un montaje no se hablan por arte de magia: lo hacen por un **aire** común que Unicomp simula en el mismo tiempo virtual que el circuito. Una trama sale de una antena, tarda lo que dura en el aire más la latencia que tú configures, y llega a cada receptor que la oye o se pierde según la distancia entre las piezas. Sirve para tres cosas que usan los proyectos de la carrera:

- **ESP-NOW** entre dos ESP32 emulados (el firmware real, el mismo `esp_now_send` de la placa).
- Un **nRF24L01+** (el módulo E01-ML01DP5 de la estación) por SPI, con sus registros, su ACK automático y sus reintentos.
- El **Wi-Fi en modo estación**, que ve la red del montaje.

Necesitas el módulo del ESP32 con el layout 1.3 (el de `build\compilar-qemu-esp32.ps1` de esta versión; la guía [micros.md](micros.md) cuenta dónde se busca). Con uno anterior los micros siguen corriendo, pero su radio no sale del proceso: ESP-NOW no llega a nadie.

## Dónde está cada antena

El concentrador mide la distancia entre las piezas. La posición de una pieza sale de donde la pusiste en el 3D y, si la pestaña Mecánica la sujeta a un cuerpo (la pieza tiene su «Dispositivo»), de donde esté ese cuerpo: con la física en marcha, el carro con su ESP32 se aleja del receptor y la señal baja. Una pieza sin posición cuenta como si estuviera en el origen. Es el origen de la pieza, no el punto exacto de su antena: el error es el tamaño de la pieza.

## Qué se pierde y cuándo llega

- **RSSI.** `P(dBm) = potencia − (40,2 + 10·n·log₁₀(d))`, con `n = 3` (interior con obstáculos), `d` en metros y 40,2 dB de pérdida a 1 m a 2,44 GHz. Se puede añadir una pérdida fija por pared entre dos piezas.
- **Pérdida.** Cada receptor decide por su cuenta si pierde cada trama: `p = 1 / (1 + e^((RSSI − sensibilidad)/1,5))`. Con el margen en cero se pierde la mitad; con 10 dB de margen, una de cada 800. Sensibilidades: ESP32 a 1 Mbps −98 dBm, E01 a 250 kbps −96 dBm (1 Mbps −87, 2 Mbps −84).
- **Potencia.** ESP32, 19,5 dBm; E01-ML01DP5, la del chip (−18, −12, −6 o 0 dBm) más 20 dB del amplificador del módulo.
- **Latencia.** Una trama llega al fin de su tiempo en el aire más la latencia configurada. El tiempo en el aire sale de los bits: ESP-NOW a 1 Mbps con un preámbulo de 192 µs; el nRF24 con 8 bits de preámbulo, la dirección, 9 de control, la carga y el CRC a 250 kbps, 1 o 2 Mbps (un paquete de 32 B a 250 kbps ocupa 1,316 ms). La latencia mínima efectiva es un cuanto de la cosimulación (1 ms): lo que el micro manda llega al mundo con ese retraso, así que una latencia configurada menor se cumple como 1 ms.
- **Semilla.** Dos corridas con la misma semilla pierden las mismas tramas. La decisión de cada trama depende solo de la semilla, de su número y del receptor, no del orden en que se llamaron.

Para medir, el concentrador acepta una **pérdida fija** (la misma probabilidad para todos, sin mirar la distancia) y puede apuntar cada trama (`RadioRecord`): quién, a quién, cuándo y con qué RSSI.

## ESP-NOW entre dos ESP32

Monta dos NodeMCU-32S (M1 y M9, por ejemplo) con un programa cada uno: no hace falta cablear nada entre ellos. Las MAC salen del número de la referencia (`24:0A:C4:00:00:09` para M9), así que dos micros con el mismo número chocarían: ponles números distintos. Los ejemplos del repositorio están en `guias\firmware`:

- `f8_espnow_emisor` manda 1000 mensajes numerados, uno cada 5 ms, a la difusión o (con `UNICAST 1`) a la MAC del receptor, con ACK.
- `f8_espnow_receptor` cuenta lo que llega y cuánto tardó, y lo imprime cada segundo.

Una difusión no lleva ACK ni reintentos: lo que no llega es lo que la radio perdió. Un mensaje a una MAC sí: el receptor contesta con un ACK que viaja por el mismo aire y que puede perderse, y el emisor se entera por la retrollamada de envío (`ESP_NOW_SEND_SUCCESS` cuando llega el ACK). Si el ACK no llega, el controlador reintenta; la retrollamada de fallo tras agotar los reintentos todavía no llega en el emulador.

## El nRF24 (E01) por SPI

El E01-ML01DP5 del catálogo se cablea como en la guía de la estación (SCK a G18, MISO a G19, MOSI a G23, CE a G16, CSN a G17) y la biblioteca RF24 lo maneja sin cambios. Modela el mapa de registros de la hoja de Nordic, las dos FIFO de tres niveles, el canal, las direcciones de 3 a 5 bytes en seis tuberías, el ACK automático con carga útil, los reintentos con su retardo, el identificador de paquete que descarta los duplicados, `OBSERVE_TX`, el detector de potencia `RPD` (más de −64 dBm) y la línea IRQ con sus máscaras. Lo que no modela: la portadora continua, el límite de reintentos por ráfaga y las colisiones entre transmisiones simultáneas.

Para probar el enlace de la estación: pon `USAR_E01 = 1` en `estacion_meteo.ino`, un segundo NodeMCU-32S con otro E01 y el programa `receptor_e01`, y la línea CSV que la estación imprime por serie sale igual por el receptor. En la pestaña Comportamiento del E01 se ven sus registros.

## El Wi-Fi en modo estación

La estación del ESP32 solo ve la **red del montaje**: la que el programa pide con `WiFi.begin("red", …)` (Unicomp la lee del sketch) o la que fija quien abre el micro. La red es abierta: llama a `WiFi.begin("red")` sin clave (con una clave, el controlador exige WPA2 y rechaza una red abierta; la estación con WPA2 no está hecha). Con ella el micro se asocia, recibe su dirección (`192.168.4.x`) y sale por la red del emulador como siempre. Una red con otro nombre no aparece en el escaneo y el programa no se une (queda en `WL_DISCONNECTED`). El emulador ya no ofrece las tres redes de ejemplo de PICSimLab cuando hay una red del montaje.

## Medidas

Las cifras de una corrida de 1000 mensajes están en `docs/experimentos.md` (apartado «F8»). Lo que no hay todavía: una pantalla propia para el aire (latencia, pérdida fija, semilla y paredes se ajustan desde el código y las pruebas), BLE, y colisiones entre transmisores.
