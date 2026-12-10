# Placas STM32 (Blue Pill y Nucleo F401RE)

Desde la ronda F11 Unicomp emula dos placas con STM32: la **Blue Pill** (STM32F103C8, Cortex-M3 a 72 MHz) y la **Nucleo F401RE** (STM32F401RE, Cortex-M4F a 84 MHz). Cada micro corre en **Renode** (MIT, de Antmicro), un emulador aparte que Unicomp abre como proceso, en paso cerrado con el circuito: el micro avanza lo mismo que el mundo y nunca se adelanta. El programa es el mismo que cargarías en la placa: un sketch `.ino` que compila `arduino-cli` con el núcleo **STM32 de Arduino** (`STMicroelectronics:stm32`).

## Qué hace falta

- **Renode 1.17** en `.entorno\renode` (la carpeta portable de su release; o la ruta del `renode.exe` en `UNICOMP_RENODE`). Sin él, la placa se puede montar pero no se emula.
- El núcleo **STMicroelectronics:stm32** en arduino-cli (Proyecto › Gestor de placas › buscar «STM32»). Trae el compilador y el `arm-none-eabi-gdb` con el que se depura.

## Poner una placa

En el catálogo, **Placa Blue Pill** (40 pines machos: entra en la protoboard a caballo del canal) y **Placa Nucleo F401RE** (conectores hembra con la disposición del Uno R3 y los dos conectores morpho machos). Los pines se llaman por su puerto, como en la serigrafía de la Blue Pill y en las tablas de la Nucleo: `PA0`–`PA15`, `PB0`–`PB15`, `PC0`–`PC15` y `PD2`, más `3V3`, `5V`, `GND`… La placa se da por alimentada por USB.

- **Blue Pill:** el LED de la placa es `PC13` (`LED_BUILTIN`) y **se enciende con LOW** (está entre 3V3 y el pin); en el 3D se ve encendido así. `PA13` y `PA14` salen por la cabecera SWD del extremo. Serial es la **USART1** (`PA9` TX, `PA10` RX): ahí va el adaptador USB-serie, y el monitor serie la ve como UART 0.
- **Nucleo F401RE:** el LED LD2 es `PA5` (D13), se enciende con HIGH. Serial es la **USART2** (`PA2`/`PA3`), que va al USB del ST-LINK de la placa (el monitor serie). Las hembras de Arduino llevan `A0`–`A5` y `D0`–`D15` con su pin del STM32 (D14/D15 = `PB9`/`PB8`, el I²C).

Los GPIO son de 3,3 V. Los tolerantes a 5 V (FT) lo son solo en entrada digital; los analógicos (`PA0`–`PA7`, `PB0`, `PB1` y, en la Nucleo, `PC0`–`PC5`) no. Cada pin da 25 mA como mucho (8 mA para mantener los niveles de la hoja).

## Programarla

Igual que un ESP32 o un Uno (guía [micros.md](micros.md)): «Programa…» o «Nuevo programa» y **Compilar y cargar** (Ctrl+R). La placa de la pieza elige el FQBN (`GenF1:pnum=BLUEPILL_F103C8` o `Nucleo_64:pnum=NUCLEO_F401RE`, siempre con los símbolos de depuración); el micro corre el ELF que sale.

- **El monitor serie** tiene tres UART: en la Blue Pill, USART1 (Serial), USART2 y USART3; en la Nucleo, USART2 (Serial, el ST-LINK), USART1 y USART6.
- **Wire** va por `PB7` (SDA) y `PB6` (SCL) en la Blue Pill y por `PB9`/`PB8` en la Nucleo; **SPI** por `PA5`/`PA6`/`PA7`; `analogRead(A0)` es `PA0`, a 10 bits por omisión con 3,3 V de referencia (`analogReadResolution(12)` da los 12 del ADC).
- En la Nucleo también llega al montaje **I2C3**, por ejemplo con `TwoWire bus(PC9, PA8)` (SDA/SCL), alimentando el dispositivo y con sus pull-ups. Son tres buses distintos en la frontera.
- `analogRead(ATEMP)` funciona en ambas placas. En la Nucleo, a 12 bits y VDDA=3,3 V, devuelve **943** para el sensor fijo a 25 °C (0,76 V); la cuenta no es una temperatura en grados. El puente admite el canal 16 usado por el HAL del F401 con el sensor habilitado, además del 18 indicado en RM0368. La discrepancia y las fuentes están en «Revisión F11b» del diseño.
- `analogWrite` y **Servo.h** van con los temporizadores (TIM1–TIM4; en la Nucleo también TIM5 y TIM9–TIM11): el MNA ve el PWM o los pulsos.
- `attachInterrupt` (EXTI) funciona en cualquier pin, como en la placa.
- **OneWire y DallasTemperature:** el DS18B20 se puede leer por GPIO. Conecta VDD a 3V3, GND a GND y DQ a PB12, con una resistencia de 4,7 kΩ entre DQ y 3V3. El ejemplo `f11_onewire_ds18b20` comprueba la primera presencia, descubre el sensor y escribe su temperatura por Serial; con la magnitud T predeterminada devuelve `25.0000` °C.

## Ejemplos

En `guias\firmware`:

| Carpeta | Placa | Qué hace |
|---|---|---|
| `f11_blink` | Blue Pill | el LED de la placa (PC13, al revés) y uno del montaje en PB12, cada segundo |
| `f11_analogreadserial` | Nucleo F401RE | lee A0 (PA0) y lo escribe por el ST-LINK |
| `f11_wire_aht20` | Blue Pill | humedad y temperatura del AHT20 por `Wire` (PB7/PB6) |
| `f11_servo` | Blue Pill | barrido de un servo en PA8 con `Servo.h` (544–2400 µs cada 20 ms) |
| `f11_interrupcion` | Blue Pill | un pulsador en PA0 con `attachInterrupt` cuenta las pulsaciones y cambia el LED |
| `f11_onewire_ds18b20` | Blue Pill | DS18B20 en PB12 con OneWire/DallasTemperature: presencia, descubrimiento y temperatura |

## Qué emula

- **La CPU** (Cortex-M3 o M4F, con la FPU) de Renode, con el NVIC, el SysTick y el DWT.
- **GPIO** con sus modos, pull-ups y pull-downs, drenador abierto y funciones alternativas; **EXTI** con el AFIO (F1) o el SYSCFG (F4); **USART** (las tres del monitor); **temporizadores** con su PWM; **DMA**.
- **I²C v1** (los dos del F103, los tres del F401) y **SPI v1** en maestro, y el **ADC** con conversiones por software: estos los escribe Unicomp (en el puente de Renode, `native\renode\unicomp_puente.cs`) para que hablen con los dispositivos y las tensiones del montaje. También el RCC del F103 (Renode no lo trae para esa familia).

El **1-Wire por software** atiende cada bajada y liberación del maestro durante la corrida. Las lecturas GPIO ven la presencia y los bits del dispositivo según el tiempo virtual de ese acceso, sin esperar al final del paso ni reducir el cuanto. Admite la conmutación entre salida baja y entrada usada por OneWire y la liberación mediante salida alta, incluido drenador abierto. Esta vía se activa solo en los pines conectados a dispositivos 1-Wire del montaje. Las respuestas se resuelven al leer IDR; no generan interrupciones EXTI ni pulsos eléctricos del sensor en el MNA. La vía de llamadas representa una línea con pull-up ideal: la validación usa alimentación externa y resistencia de 4,7 kΩ; no modela el tiempo de subida RC ni acredita alimentación parásita.

No emula: el USB de la Blue Pill ni el USB OTG del F401 (Serial va por la USART), el CAN, el RTC, el perro guardián, el DMA del ADC ni varios canales del ADC en secuencia, ni SPI e I²C como esclavos. El sensor de temperatura del chip se fija a 25 °C; las referencias internas son 1,20 V (F103) y 1,21 V (F401).

El puente autentica cada arranque con un secreto nuevo y comprueba la versión y la familia. Si un cliente ajeno ocupa la conexión o el saludo no termina dentro del plazo, la placa informa del fallo y se termina Renode. El límite predeterminado de arranque es 90 s; la espera de terminación del proceso tiene un límite adicional de 5 s.

Los resets RCC, los remapeos de TIM1–TIM4, el período del PWM centrado, los niveles forzados, SPI de 16 bits con LSBFIRST y el inicio ADC por segunda escritura de ADON siguen los registros descritos en [ST RM0008](https://www.st.com/resource/en/reference_manual/cd00171190.pdf). Para el ADC de la Nucleo, véase [ST RM0368, capítulo 11](https://www.st.com/resource/en/reference_manual/rm0368-stm32f401xbc-and-stm32f401xde-advanced-armbased-32bit-mcus-stmicroelectronics.pdf) y la nota de compatibilidad anterior.

## Velocidad y coste

Renode tarda unos segundos en arrancar (compila el puente al cargarlo) y ocupa del orden de 370 MB de memoria por micro. Un STM32 que no duerme (`delay()` de Arduino espera en un bucle) corre a unas 40 millones de instrucciones por segundo: la Blue Pill va a ×0,4–0,6 del tiempo real. El sondeo frecuente de DallasTemperature añade muchas llamadas síncronas y puede ir bastante más despacio. Cifras en «Resultado de F11» de `docs/diseno-micros-fisica.md`.

## Depurar

**Depurar** (F5) en la pestaña Código funciona como con el resto de placas: puntos de parada en el `.ino` (con condición o contador), Continuar, Pausar, pasos, Variables y Pila, con el mundo congelado mientras el micro está parado. Usa el **gdbstub de Renode** y el `arm-none-eabi-gdb` del núcleo STM32 (o el de Arduino-Pico; también `UNICOMP_ARM_GDB`). El panel **Periféricos** enseña los registros (sacados de las cabeceras CMSIS del núcleo, Apache-2.0; los DR de las USART, el I²C, el SPI y el ADC y los SR1/SR2 del I²C no se leen, porque leerlos tiene efectos). Los puntos de parada por pin («Parar cuando PB13 sube») valen en cualquier pin de la placa.
