# Placas Uno, Nano y Mega 2560 (AVR)

Desde la ronda F9 Unicomp emula el **ATmega328P** de las placas compatibles con Uno R3 y con Nano, y el **ATmega2560** de la Mega 2560, con un núcleo propio, ciclo a ciclo a 16 MHz, dentro de la propia app (no hace falta ningún módulo aparte, como el del ESP32). El programa es el mismo `.ino` que cargarías en la placa: lo compila `arduino-cli` (el del Arduino IDE 2) para `arduino:avr:uno`, `arduino:avr:nano:cpu=atmega328` o `arduino:avr:mega:cpu=atmega2560` y el micro emulado corre el HEX que sale.

## Poner una placa

En el catálogo, **Placa Uno R3** (cabeceras hembra: se conecta con cables a sus pines desde arriba; descansa en la mesa) y **Placa Nano** (30 pines machos: entra en la protoboard, a caballo del canal). Sus pines se llaman como en la serigrafía: `D0`–`D13`, `A0`–`A5` (y `A6`, `A7` en el Nano, solo analógicos), `5V`, `3V3`, `GND`, `VIN`, `RESET`, `AREF`; en el Uno, `SDA` y `SCL` de la cabecera R3 son los mismos que `A4` y `A5`. En la **Placa Mega 2560** (cabeceras hembra, en la mesa): `D0`–`D53` y `A0`–`A15`, con `SDA`/`SCL` iguales a `D20`/`D21` y Serial1, Serial2 y Serial3 en `D18`/`D19`, `D16`/`D17` y `D14`/`D15`. La placa se da por alimentada por USB: `5V` y `3V3` dan tensión sin conectar nada a `VIN`.

## Un módulo de 3,3 V con una placa de 5 V

El AHT20+BMP280 y muchos módulos son de 3,3 V: a 5 V se queman, y a 3,3 V sus unos no llegan al nivel alto que pide la TWI del AVR (0,7·5 V). Entre medias va el **Conversor de nivel lógico (4 canales)** del catálogo: `LV` al `3V3` de la placa, `HV` al `5V`, `GND` a masa, el módulo en `LV1`…`LV4` y la placa en `HV1`…`HV4` (para I²C, SDA y SCL en dos canales). Trae sus pull-ups de 10 kΩ a los dos lados; el bus I²C de la simulación cruza el conversor y no sale ningún aviso. Sin alimentar `LV` o `HV` los MOSFET no conducen: el módulo no contesta y un aviso dice por qué.

## Programarla

Igual que un ESP32 (guía [micros.md](micros.md)): «Programa…» en la pestaña Micro del banco o «Nuevo programa» en la pestaña Código, y **Compilar y cargar** (Ctrl+R). La placa de la pieza elige el FQBN; si la cambias a mano en la pestaña Código por una que no es de un ATmega328P, se verifica pero no se carga. El monitor serie, el trazador y el envío de texto funcionan igual (la UART0 sale por `D1` y entra por `D0`, a la velocidad de `Serial.begin`: 9600 queda en 9615 baudios y 115 200 en 117 647, como en la placa real, por el divisor UBRR).

Los avisos del código conocen la placa: `analogRead(13)` dice que D13 no tiene ADC, usar `D0`/`D1` con `Serial` avisa del puente USB, y `analogRead(0)` es A0, como en el AVR.

## Qué emula

- **CPU** con ciclos, banderas, pila e interrupciones con su prioridad y latencia. **SPM** permite que el código de la sección de arranque borre y programe la flash: páginas de 128 bytes en el 328P y 256 bytes en el 2560. Se respetan la ventana de habilitación, los bloqueos de arranque y la espera de programación. El HEX de aplicación sigue arrancando en cero por defecto; la configuración de fusibles de arranque está disponible en el motor, todavía sin controles en la interfaz.
- **Temporizadores 0, 1 y 2** en todos sus modos (normal, CTC, PWM rápido, fase correcta y fase y frecuencia correctas), con el preescalador común: `millis()`, `delay()`, `micros()`, `tone()` y `Servo.h` van con los tiempos de la placa. `analogWrite` en D3, D5, D6, D9, D10 y D11 sale como PWM con su periodo exacto (490 Hz o 976 Hz) y el MNA ve su valor medio; las salidas por comparación en CTC conmutan el pin en el ciclo justo.
- **ADC** de 10 bits: 13 ciclos de su reloj por conversión (25 la primera), referencias AVcc (la tensión del `5V` de la placa en el MNA) y 1,1 V internos. Cambiar canal o referencia durante una conversión afecta a la siguiente.
- **USART0**, con su FIFO de dos bytes y otro byte que puede esperar en el registro de desplazamiento; un nuevo arranque con ambos llenos causa sobrecarga. Las tramas de 5, 6 y 7 bits limitan el dato a ese ancho.
- **TWI (I²C) maestro** con los códigos de estado de la hoja: `Wire` habla con los sensores del montaje (AHT20, BMP280…) igual que el ESP32, con la comprobación de pull-ups, alimentación y direcciones.
- **SPI maestro** con el CS de cada dispositivo del montaje, **INT0/INT1** (`attachInterrupt`) y las **interrupciones de cambio de pin**, la **EEPROM** (3,4 ms por escritura) y el **1-Wire** por llamadas (OneWire, DallasTemperature).
- El botón **RESET** y la caída de la alimentación por debajo de 2,7 V reinician el micro. **MCUSR** conserva la causa hasta que el programa borra sus banderas escribiendo cero. Una escritura de EEPROM ya iniciada termina durante RESET si la alimentación sigue siendo suficiente.

No emula (dice un aviso si el programa lo usa): el perro guardián, dividir el reloj (`CLKPR`), apagar periféricos (`PRR`), la captura de entrada, el comparador analógico, la USART síncrona y el SPI como esclavo. La TWI sí hace de esclava (`Wire.begin(8)`): otro micro del montaje unido por SDA y SCL le habla como maestro, y estira SCL mientras atiende cada byte, así que `Wire.requestFrom` de otro Uno recibe lo que el `onRequest` del esclavo escribe (el ESP32 también espera si su módulo lleva el parche 0014). Dormido en un modo que para el reloj de E/S (todos menos Idle) los temporizadores y la USART se paran, salvo el Timer2 con su cristal de 32,768 kHz (ASSR), que sigue en Power-save y despierta con su desborde; en Power-down, Power-save y Standby, además, el ADC (una escritura de EEPROM empezada sí acaba: va con su propio oscilador), y solo despierta lo que la hoja dice para ese modo. En ADC Noise Reduction la conversión arranca sola al dormir. Lo que llega por serie mientras duerme se pierde, como en la placa. En el monitor serie se elige la UART (Serial, Serial1… hasta Serial3 en la Mega). La EEPROM empieza borrada en cada arranque de la simulación.

Al dormir, el PWM de los temporizadores detenidos queda en el nivel de su fase actual; el circuito deja de recibir su valor medio hasta el despertar. Las escrituras asíncronas de Timer2 pasan al contador tras dos flancos de TOSC, indicados por ASSR. En la Mega, configurar Timer1 con OC1C desconectado conserva el PWM de Timer0 en D13. Si OC0A y OC1C están activos a la vez, **OCM** combina sus niveles: AND con PORTB7 = 0 y OR con PORTB7 = 1. DDRB7 debe valer 1 para sacar la señal. La salida combinada sigue los flancos de ambos temporizadores; al desconectar uno vuelve la salida del otro.

La interrupción TWI nunca se presenta antes del sello de la petición del maestro. Puede haber espera adicional de hasta un cuanto si el esclavo aún no ha corrido. El módulo ESP32 con el **parche 0014** también espera cuando la esclava AVR estira SCL. La versión para revisión está en `.entorno/qemu-esp32/modulo-scl`; el módulo habitual no se sustituye automáticamente. Con un módulo anterior, el ESP32 conserva la limitación de leer el dato que ya haya en TWDR.

La autoprogramación usa 4,5 ms por borrado o escritura. Durante una operación NRWW se para la CPU, pero siguen los periféricos; tras programar RWW, el cargador debe habilitar su lectura antes de saltar allí. Si intenta ejecutar esa zona bloqueada, el motor lo detiene con un diagnóstico. Un RESET con alimentación suficiente deja acabar la operación iniciada. La flash modificada y los bits de bloqueo se conservan durante ese reset, pero no se guardan al rearmar la simulación.

## Velocidad

Sin circuito alrededor, Blink corre a unas **7 veces el tiempo real** (unos 85 millones de instrucciones por segundo en el equipo de desarrollo, en la app compilada AOT y en las pruebas en Release); con el MNA de un montaje pequeño, entre 1,5 y 3 veces. Cifras en «Resultado de F9» de `docs/diseno-micros-fisica.md`.

## Depurar

**Depurar** (F5) en la pestaña Código funciona con un Uno, un Nano o una Mega igual que con el ESP32: puntos de parada en el `.ino` (también con condición o contador), Continuar, Pausar, pasos, Variables y Pila, con el mundo congelado mientras el micro está parado. Usa `avr-gdb` (de la cadena avr-gcc de ZakKemble, que el núcleo `arduino:avr` no trae): Unicomp lo busca en `.entorno\avr-gcc` o en la variable `UNICOMP_AVR_GDB`; sin él, Depurar dice que falta. El panel Periféricos enseña los registros del ATmega328P o del ATmega2560 bit a bit (UDRn, SPDR y SPSR no se leen: leerlos tiene efectos); Tareas es del ESP32. Los puntos de parada por pin («Parar cuando D8 sube») valen en cualquier pin digital de la placa.

Inspeccionar los registros de 16 bits de los temporizadores por GDB conserva TEMP: no altera una escritura alta/baja pendiente del programa.

## El ejemplo del servo y el botón

`guias\servo-boton.unicomp` con la placa Uno en lugar del ESP32 (servo en D9 con `Servo.h`, botón en D2 por `attachInterrupt`, LED en D13) se comporta igual que con el ESP32: la paleta toca el botón hacia los 61° y el LED se enciende unos 0,33 s después de empezar la rampa. Ojo, como en la placa real: `Servo.h` saca un primer pulso de 1,5 ms (90°) entre `attach()` y `write(0)`.
