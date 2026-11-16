# Tarjetas de capacidades de las placas ESP32

Esta guía resume las capacidades de hardware, periféricos y nombres estándar de Arduino para las tres placas basadas en ESP32 disponibles en el catálogo de Unicomp:
- **ESP32 DevKit V1 (DOIT, 30 pines)** (`ESP32_DevKit_30P`)
- **ESP32-DevKitC (38 pines)** (`ESP32_DevKit_38P`)
- **NodeMCU-32S (Ai-Thinker)** (`NodeMCU_32S`)

La información corresponde exactamente al bloque `mcu` de la biblioteca y a las definiciones del núcleo de Arduino ESP32 (`pins_arduino.h`).

---

## 1. ESP32 DevKit V1 (DOIT, 30 pines)

- **Identificador en catálogo:** `ESP32_DevKit_30P`
- **FQBN de Arduino:** `esp32:esp32:esp32doit-devkit-v1` (variante `doitESP32devkitV1`)
- **Módulo / SoC:** ESP32-WROOM-32 (chip ESP32-D0WD-V3, 2 núcleos Xtensa LX6 @ 240 MHz, 4 MB Flash, 520 KB SRAM)
- **LED integrado:** `G2` (`LED_BUILTIN`, `BUILTIN_LED`)
- **GPIO disponibles:** 25 pines (no expone GPIO 0 ni el bus SPI de flash GPIO 6–11).

| GPIO / Pin | Nombre(s) Arduino | ADC | Táctil | DAC | Notas |
|---|---|---|---|---|---|
| **TX** (GPIO 1) | `TX` | — | — | — | UART0 TX (puente serie USB) |
| **G2** (GPIO 2) | `LED_BUILTIN`, `BUILTIN_LED`, `A12`, `T2` | ADC2_CH2 | T2 | — | Pin de arranque (boot-mode), LED integrado |
| **RX** (GPIO 3) | `RX` | — | — | — | UART0 RX (puente serie USB) |
| **G4** (GPIO 4) | `A10`, `T0` | ADC2_CH0 | T0 | — | Propósito general |
| **G5** (GPIO 5) | `SS` | — | — | — | Pin de arranque (sdio-timing), SPI SS |
| **G12** (GPIO 12) | `A15`, `T5` | ADC2_CH5 | T5 | — | Pin de arranque (flash-voltage: LOW = 3,3 V) |
| **G13** (GPIO 13) | `A14`, `T4` | ADC2_CH4 | T4 | — | Propósito general |
| **G14** (GPIO 14) | `A16`, `T6` | ADC2_CH6 | T6 | — | Propósito general |
| **G15** (GPIO 15) | `A13`, `T3` | ADC2_CH3 | T3 | — | Pin de arranque (boot-log) |
| **G16** (GPIO 16) | — | — | — | — | Propósito general (UART2 RX) |
| **G17** (GPIO 17) | — | — | — | — | Propósito general (UART2 TX) |
| **G18** (GPIO 18) | `SCK` | — | — | — | SPI SCK |
| **G19** (GPIO 19) | `MISO` | — | — | — | SPI MISO |
| **G21** (GPIO 21) | `SDA` | — | — | — | I2C SDA |
| **G22** (GPIO 22) | `SCL` | — | — | — | I2C SCL |
| **G23** (GPIO 23) | `MOSI` | — | — | — | SPI MOSI |
| **G25** (GPIO 25) | `A18`, `DAC1` | ADC2_CH8 | — | DAC1 | Salida analógica DAC1 (8 bits) |
| **G26** (GPIO 26) | `A19`, `DAC2` | ADC2_CH9 | — | DAC2 | Salida analógica DAC2 (8 bits) |
| **G27** (GPIO 27) | `A17`, `T7` | ADC2_CH7 | T7 | — | Propósito general |
| **G32** (GPIO 32) | `A4`, `T9` | ADC1_CH4 | T9 | — | ADC1 (funciona con Wi-Fi) |
| **G33** (GPIO 33) | `A5`, `T8` | ADC1_CH5 | T8 | — | ADC1 (funciona con Wi-Fi) |
| **G34** (GPIO 34) | `A6` | ADC1_CH6 | — | — | Solo entrada (sin resistencias pull-up/down) |
| **G35** (GPIO 35) | `A7` | ADC1_CH7 | — | — | Solo entrada (sin resistencias pull-up/down) |
| **G36** (GPIO 36) | `A0` | ADC1_CH0 | — | — | Solo entrada (SENSOR_VP, sin pull-up/down) |
| **G39** (GPIO 39) | `A3` | ADC1_CH3 | — | — | Solo entrada (SENSOR_VN, sin pull-up/down) |

---

## 2. ESP32-DevKitC (38 pines)

- **Identificador en catálogo:** `ESP32_DevKit_38P`
- **FQBN de Arduino:** `esp32:esp32:esp32` (variante `esp32`)
- **Módulo / SoC:** ESP32-WROOM-32 (chip ESP32-D0WD-V3, 2 núcleos Xtensa LX6 @ 240 MHz, 4 MB Flash, 520 KB SRAM)
- **LED integrado:** ninguno (`null`, la variante genérica no define `LED_BUILTIN`)
- **GPIO disponibles:** 32 pines (expone GPIO 0 y los 6 pines de la flash interna).

| GPIO / Pin | Nombre(s) Arduino | ADC | Táctil | DAC | Notas |
|---|---|---|---|---|---|
| **G0** (GPIO 0) | `A11`, `T1` | ADC2_CH1 | T1 | — | Pin de arranque (boot-mode; pulsador BOOT) |
| **TX** (GPIO 1) | `TX` | — | — | — | UART0 TX (puente serie USB) |
| **G2** (GPIO 2) | `A12`, `T2` | ADC2_CH2 | T2 | — | Pin de arranque (boot-mode) |
| **RX** (GPIO 3) | `RX` | — | — | — | UART0 RX (puente serie USB) |
| **G4** (GPIO 4) | `A10`, `T0` | ADC2_CH0 | T0 | — | Propósito general |
| **G5** (GPIO 5) | `SS` | — | — | — | Pin de arranque (sdio-timing), SPI SS |
| **CLK** (GPIO 6) | — | — | — | — | Bus flash SPI interna (reloj). No conectar al circuito |
| **SD0** (GPIO 7) | — | — | — | — | Bus flash SPI interna (MISO). No conectar al circuito |
| **SD1** (GPIO 8) | — | — | — | — | Bus flash SPI interna (MOSI). No conectar al circuito |
| **SD2** (GPIO 9) | — | — | — | — | Bus flash SPI interna (WP). No conectar al circuito |
| **SD3** (GPIO 10) | — | — | — | — | Bus flash SPI interna (HOLD). No conectar al circuito |
| **CMD** (GPIO 11) | — | — | — | — | Bus flash SPI interna (CS). No conectar al circuito |
| **G12** (GPIO 12) | `A15`, `T5` | ADC2_CH5 | T5 | — | Pin de arranque (flash-voltage: LOW = 3,3 V) |
| **G13** (GPIO 13) | `A14`, `T4` | ADC2_CH4 | T4 | — | Propósito general |
| **G14** (GPIO 14) | `A16`, `T6` | ADC2_CH6 | T6 | — | Propósito general |
| **G15** (GPIO 15) | `A13`, `T3` | ADC2_CH3 | T3 | — | Pin de arranque (boot-log) |
| **G16** (GPIO 16) | — | — | — | — | Propósito general (UART2 RX) |
| **G17** (GPIO 17) | — | — | — | — | Propósito general (UART2 TX) |
| **G18** (GPIO 18) | `SCK` | — | — | — | SPI SCK |
| **G19** (GPIO 19) | `MISO` | — | — | — | SPI MISO |
| **G21** (GPIO 21) | `SDA` | — | — | — | I2C SDA |
| **G22** (GPIO 22) | `SCL` | — | — | — | I2C SCL |
| **G23** (GPIO 23) | `MOSI` | — | — | — | SPI MOSI |
| **G25** (GPIO 25) | `A18`, `DAC1` | ADC2_CH8 | — | DAC1 | Salida analógica DAC1 (8 bits) |
| **G26** (GPIO 26) | `A19`, `DAC2` | ADC2_CH9 | — | DAC2 | Salida analógica DAC2 (8 bits) |
| **G27** (GPIO 27) | `A17`, `T7` | ADC2_CH7 | T7 | — | Propósito general |
| **G32** (GPIO 32) | `A4`, `T9` | ADC1_CH4 | T9 | — | ADC1 (funciona con Wi-Fi) |
| **G33** (GPIO 33) | `A5`, `T8` | ADC1_CH5 | T8 | — | ADC1 (funciona con Wi-Fi) |
| **G34** (GPIO 34) | `A6` | ADC1_CH6 | — | — | Solo entrada (sin resistencias pull-up/down) |
| **G35** (GPIO 35) | `A7` | ADC1_CH7 | — | — | Solo entrada (sin resistencias pull-up/down) |
| **G36** (GPIO 36) | `A0` | ADC1_CH0 | — | — | Solo entrada (SENSOR_VP, sin pull-up/down) |
| **G39** (GPIO 39) | `A3` | ADC1_CH3 | — | — | Solo entrada (SENSOR_VN, sin pull-up/down) |

---

## 3. NodeMCU-32S (Ai-Thinker)

- **Identificador en catálogo:** `NodeMCU_32S`
- **FQBN de Arduino:** `esp32:esp32:nodemcu-32s` (variante `nodemcu-32s`)
- **Módulo / SoC:** ESP32-WROOM-32 (chip ESP32-D0WD-V3, 2 núcleos Xtensa LX6 @ 240 MHz, 4 MB Flash, 520 KB SRAM)
- **LED integrado:** `G2` (`LED_BUILTIN`, `BUILTIN_LED`)
- **Pulsador integrado:** `G0` (`KEY_BUILTIN`)
- **GPIO disponibles:** 32 pines (expone GPIO 0 y los 6 pines de la flash interna).

| GPIO / Pin | Nombre(s) Arduino | ADC | Táctil | DAC | Notas |
|---|---|---|---|---|---|
| **G0** (GPIO 0) | `KEY_BUILTIN`, `A11`, `T1` | ADC2_CH1 | T1 | — | Pin de arranque (boot-mode), pulsador integrado (`KEY_BUILTIN`) |
| **TX** (GPIO 1) | `TX` | — | — | — | UART0 TX (puente serie USB) |
| **G2** (GPIO 2) | `LED_BUILTIN`, `BUILTIN_LED`, `A12`, `T2` | ADC2_CH2 | T2 | — | Pin de arranque (boot-mode), LED integrado |
| **RX** (GPIO 3) | `RX` | — | — | — | UART0 RX (puente serie USB) |
| **G4** (GPIO 4) | `A10`, `T0` | ADC2_CH0 | T0 | — | Propósito general |
| **G5** (GPIO 5) | `SS` | — | — | — | Pin de arranque (sdio-timing), SPI SS |
| **CLK** (GPIO 6) | — | — | — | — | Bus flash SPI interna (reloj). No conectar al circuito |
| **SD0** (GPIO 7) | — | — | — | — | Bus flash SPI interna (MISO). No conectar al circuito |
| **SD1** (GPIO 8) | — | — | — | — | Bus flash SPI interna (MOSI). No conectar al circuito |
| **SD2** (GPIO 9) | — | — | — | — | Bus flash SPI interna (WP). No conectar al circuito |
| **SD3** (GPIO 10) | — | — | — | — | Bus flash SPI interna (HOLD). No conectar al circuito |
| **CMD** (GPIO 11) | — | — | — | — | Bus flash SPI interna (CS). No conectar al circuito |
| **G12** (GPIO 12) | `A15`, `T5` | ADC2_CH5 | T5 | — | Pin de arranque (flash-voltage: LOW = 3,3 V) |
| **G13** (GPIO 13) | `A14`, `T4` | ADC2_CH4 | T4 | — | Propósito general |
| **G14** (GPIO 14) | `A16`, `T6` | ADC2_CH6 | T6 | — | Propósito general |
| **G15** (GPIO 15) | `A13`, `T3` | ADC2_CH3 | T3 | — | Pin de arranque (boot-log) |
| **G16** (GPIO 16) | — | — | — | — | Propósito general (UART2 RX) |
| **G17** (GPIO 17) | — | — | — | — | Propósito general (UART2 TX) |
| **G18** (GPIO 18) | `SCK` | — | — | — | SPI SCK |
| **G19** (GPIO 19) | `MISO` | — | — | — | SPI MISO |
| **G21** (GPIO 21) | `SDA` | — | — | — | I2C SDA |
| **G22** (GPIO 22) | `SCL` | — | — | — | I2C SCL |
| **G23** (GPIO 23) | `MOSI` | — | — | — | SPI MOSI |
| **G25** (GPIO 25) | `A18`, `DAC1` | ADC2_CH8 | — | DAC1 | Salida analógica DAC1 (8 bits) |
| **G26** (GPIO 26) | `A19`, `DAC2` | ADC2_CH9 | — | DAC2 | Salida analógica DAC2 (8 bits) |
| **G27** (GPIO 27) | `A17`, `T7` | ADC2_CH7 | T7 | — | Propósito general |
| **G32** (GPIO 32) | `A4`, `T9` | ADC1_CH4 | T9 | — | ADC1 (funciona con Wi-Fi) |
| **G33** (GPIO 33) | `A5`, `T8` | ADC1_CH5 | T8 | — | ADC1 (funciona con Wi-Fi) |
| **G34** (GPIO 34) | `A6` | ADC1_CH6 | — | — | Solo entrada (sin resistencias pull-up/down) |
| **G35** (GPIO 35) | `A7` | ADC1_CH7 | — | — | Solo entrada (sin resistencias pull-up/down) |
| **G36** (GPIO 36) | `A0` | ADC1_CH0 | — | — | Solo entrada (SENSOR_VP, sin pull-up/down) |
| **G39** (GPIO 39) | `A3` | ADC1_CH3 | — | — | Solo entrada (SENSOR_VN, sin pull-up/down) |
