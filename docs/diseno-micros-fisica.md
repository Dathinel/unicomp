# Diseño de micros, código y mundo físico (15-nov-2026)

Sección «Micros, código y mundo físico» de `hoja-de-ruta.md`. Daniel, el 15-nov: emular el micro según su placa, un IDE dentro de la app al estilo del Arduino IDE y de Thonny con varios lenguajes, comportamientos y animaciones para cada componente que lo necesite (y abiertos a más), una pestaña por componente con su código, física para que «un servo mueva una madera que pulse un botón que active el Arduino», una cámara como la de Blender, un micrófono con entrada senoidal y herramientas de Blender para crear piezas. «Todo a nivel profesional.» Y la duda: «no sé si el lenguaje actual funcione y toque transportarlo a otro».

Es diseño, no código. Sigue el patrón de `diseno-cad.md`: motores externos nativos (por DLL con `LibraryImport` o por proceso aparte, como los módulos de Rodaje) y lo que distingue a Unicomp, propio. Las rondas del §9 se llaman **F0–F13** y encajan con C0–C9, P0–P1 y M0–M5. Fuentes numeradas [Fn] al final; lo marcado **(verificar)** se confirma en F0 antes de construir encima.

Material leído: `CLAUDE.md`, `plan.md`, `decisiones.md` (D-001 a D-015), `diseno-cad.md`, `diseno-mecanica.md`, `modelos.md`, `inventario-monedas.md`, `inventario-monitor-estres.md`, `experimentos.md` §10, `Editor/LiveSimulation.cs`, `Simulation/Micro.cs`; en Rodaje, `protocolo-modulos.md` y `formato-paquete.md`; el firmware de la estación (`estacion_meteo.ino`, `FIRMWARE.md`, `compilacion.txt`).

## 0. Resumen

| # | Decisión (propuesta D-016) | Por qué, en una línea |
|---|---|---|
| 1 | **Se queda C# / .NET 10 / Native AOT.** No se porta nada | Lo caliente ya cabe (11 µs por paso del MNA para 100 µs de tiempo), los motores que faltan son nativos y entran por DLL o por proceso igual desde C#, C++ o Rust, y hay 1535 pruebas que no se tiran |
| 2 | **ESP32 y ESP32-S3: QEMU con periféricos de lcgamboa** (el que usa PICSimLab: GPIO, ADC, I²C, SPI, LEDC, Wi-Fi y ESP-NOW), como `libqemu-xtensa.dll` dentro de un **módulo por proceso, uno por micro**, `unicomp-mcu-esp32` (GPL-2.0) | Es el único emulador libre que corre el firmware real del ESP32 con los periféricos que usan los tres proyectos; GPL-2 no se enlaza dentro de un programa GPLv3, por proceso sí |
| 3 | **AVR (Uno, Nano, Mega) y RP2040 (Pico): núcleos propios en C#** dentro del proceso; simavr y rp2040js solo como oráculo en pruebas. **STM32: Renode** (MIT) por proceso | Núcleos pequeños, exactos por ciclo y en paso cerrado con el MNA sin coste de procesos; Renode cubre decenas de STM32 y es .NET 10 |
| 4 | **Frontera de cosimulación por eventos con sello de tiempo**: el mundo (MNA, física) va un cuanto por delante y el micro detrás con sus entradas ya sabidas; PWM como descriptor; I²C, SPI, UART y 1-Wire **por transacción con comprobación eléctrica**; cuanto adaptable de 1 ms a 2 µs | Exactitud donde importa (la ISR del anemómetro mide periodos al microsegundo) sin pagar 10 000 sincronizaciones por segundo cuando no hace falta |
| 5 | **IDE con editor propio** sobre DirectWrite (sin WebView2), inteligencia por LSP: `arduino-language-server` + `clangd` para C++, Jedi para MicroPython; `arduino-cli` para compilar, subir y bibliotecas; depurador por el gdbstub de QEMU con `xtensa-esp-elf-gdb` | Monaco exige WebView2 (AtlasOS lo quita, Rodaje lo evitó); Scintilla en una ventana hija no deja dibujar encima (diálogos, autocompletar con el tema, valores en línea al depurar) |
| 6 | **Comportamientos en tres niveles:** propios en C# (`IDeviceModel`), **descriptores JSON** (mapa de registros, leyes, animaciones) en paquetes de contenido, y **WebAssembly aislado** (Wasmtime por su API C) para los de terceros con código | C# en caliente no existe con AOT; Wasm da aislamiento, determinismo y cualquier lenguaje (como los chips propios de Wokwi) |
| 7 | **Física: Jolt Physics 5.7** (MIT) por su API C (`joltc`, MIT) con `LibraryImport`, paso fijo de 1 ms | Mantenido, siempre determinista desde 5.7, mallas estáticas no convexas, motores en las uniones, engranaje y cremallera |
| 8 | **Cámara virtual con el D3D propio** (lente, sensor, ruido, distorsión) que sale al PC como **MJPEG por HTTP local** y, después, como **cámara virtual de Windows** (`MFCreateVirtualCamera`); audio por WASAPI | El programa de visión del alumno (OpenCV) la abre sin instalar controladores |
| 9 | **Blender como herramienta externa opcional** (CLI `blender -b`), no dentro; dentro, mallas básicas, modificadores, PBR, luces, cámara y fotogramas clave para el montaje | Las piezas exactas son del CAD (OCCT); lo de mallas es poco y Blender ya está en la máquina de Daniel |
| 10 | **El tiempo que manda es el virtual.** Tiempo real es la meta, no la regla: si algo no da abasto todo va más lento, junto, y la barra lo dice («×0,6») | Una simulación que se salta pasos para no retrasarse da números falsos (D-013: «nunca dejar pasar un error») |

Tamaño honesto: **unas 40 semanas de agente** en 14 rondas (§9.4), de las que la primera útil (F1, el firmware real de la estación leyendo la NTC simulada) llega en unas 4.

## 1. ¿Hay que cambiar de lenguaje?

**No.** La respuesta sale de mirar qué parte de todo esto ejecuta código caliente y en qué lenguaje está cada pieza.

### 1.1 Dónde se va el tiempo

| Parte | Quién la ejecuta | Lenguaje | Coste medido o estimado |
|---|---|---|---|
| MNA (circuito) | Unicomp | C# | **11–12 µs por paso** de 100 µs con la estación en Release (`experimentos.md` §10): 9 veces menos que tiempo real |
| Emulación del ESP32 | QEMU (TCG) | C | Lo caro de todo; no cambia según quién lo orqueste **(medir en F0)** |
| Emulación AVR / RP2040 | Núcleo propio | C# | Un ATmega328P a 16 MHz son 16 M instrucciones/s; un intérprete en C# con despacho por tabla da del orden de 100–300 M/s **(medir en F9)**: entre 6 y 20 veces tiempo real |
| Física | Jolt | C++ | 60 cuerpos a 1 kHz: del orden de 5–10 % de un núcleo **(medir en F5)** |
| Render y cámara | GPU por D3D11 | C# + HLSL | 0,1 ms de GPU por cuadro hoy (`experimentos.md` §5) |
| Orquestación (eventos, buses, comportamientos) | Unicomp | C# | Microsegundos por transacción; miles por segundo |

Lo caliente que no es C# ya es nativo (QEMU, Jolt, Wasmtime) y entra por DLL o por proceso, que se hace igual desde C#, C++ o Rust. Lo caliente que sí es C# (MNA, núcleos AVR/RP2040) va sobrado. Native AOT compila a código nativo sin JIT: un bucle de C# con `Span<T>` y sin asignaciones queda a 1,2–2× de C++ en este tipo de cálculo, y aquí sobra margen de ×9.

### 1.2 Lo que de verdad pesa a favor de C++ o Rust, y por qué no alcanza

| Argumento | Peso | Respuesta |
|---|---|---|
| Pausas del recolector de basura rompen el tiempo real | Medio | El bucle de simulación no asigna (ya es así: `stackalloc`, arreglos reutilizados); con `GCSettings.LatencyMode = SustainedLowLatency` en marcha y el GC de estación de trabajo, las pausas de gen0 son de decenas de µs, por debajo del cuanto de 1 ms. Se mide en F1 con `GC.CollectionCount` antes y después de un minuto simulado: la meta es 0 recolecciones en el hilo del mundo |
| Los emuladores están en C | Bajo | Se integran por proceso (QEMU, Renode) o se reescriben propios (AVR, M0+). Ninguno se enlazaría dentro de la app aunque fuera C++: QEMU es GPL-2 (§2.6) |
| Jolt, OCCT, Wasmtime tienen API en C++ o Rust | Bajo | Los tres traen API C (`joltc`, el envoltorio C de OCCT de `diseno-cad.md`, `wasmtime.h`); `LibraryImport` es AOT limpio, sin reflexión, como ya se hace con D3D11 y Win32 por TerraFX |
| Tiempo real duro | Nulo | Windows no es un sistema de tiempo real con ningún lenguaje. Por eso manda el tiempo virtual (decisión 10) |

### 1.3 Lo que costaría portar

- **1535 pruebas** (1179 de Core y 356 de App), el MNA validado contra ngspice a ±2 mV, los behaviors de `modelos.md`, el editor 3D, el esquema, la interfaz con el acabado de Rodaje y el código compartido con Rodaje por el submódulo. Portar es rehacer meses de trabajo verificado para ganar un margen que no hace falta.
- **WinUI 3** solo es de primera clase en C# y C++/WinRT; en Rust no hay WinUI 3 estable. C++/WinRT es más lento de escribir y de compilar, y Rodaje (la vara de medir) es C#.

### 1.4 Veredicto y salvaguardas

C# con .NET 10 y AOT **orquesta**; los motores pesados son nativos y se cargan por DLL (`LibraryImport`) si su licencia lo permite y su fallo no puede tumbar la app, o por **proceso aparte** si son GPL-2, pesados o inestables, con el protocolo de módulos de Rodaje para el control y **memoria compartida** para el paso cerrado. Si una medida de F0 o F9 desmintiera las cifras del §1.1, lo que se reescribe en C es ese núcleo concreto, detrás de la misma interfaz (`IMcuEngine`), no la app.

## 2. Emulación de microcontroladores por placa

### 2.1 Qué hay en 2026, familia por familia

| Familia | Candidato | Licencia | Exactitud | Periféricos útiles | Integración | Peso | Estado 2026 | Veredicto |
|---|---|---|---|---|---|---|---|---|
| **ESP32, ESP32-S3** | **QEMU de lcgamboa** (rama `picsimlab-esp32`) [F1][F3] | GPL-2.0 (QEMU) | Por instrucción, no por ciclo; determinista con `-icount` (no exacto por ciclo, lo dice el propio QEMU) [F8] | GPIO con retrollamadas de cambio y dirección, ADC (fijar valor por canal), I²C y SPI síncronos con el modelo del dispositivo, LEDC (16 ciclos de trabajo), UART, RMT, Wi-Fi estación y punto de acceso por SLIRP, **ESP-NOW** entre instancias por `-nic socket` [F1][F3] | Biblioteca dinámica `libqemu-xtensa` con `qemu_picsimlab_register_callbacks`; **una instancia por proceso** [F3] | ~43 MB la DLL de Windows [F3] | Activo; usado por PICSimLab y Velxio (probado con arduino-esp32 3.3.10) [F3][F4] | **Elegido** |
| ESP32, S3, C3… | QEMU de Espressif [F2][F5] | GPL-2.0 | Igual | UART, temporizadores, flash, eFuse, criptografía, SD, PSRAM, panel RGB virtual, Ethernet OpenCores, TWAI desde 2025; **sin GPIO general, sin ADC, sin Wi-Fi** [F2][F5] | Ejecutable `qemu-system-xtensa` | binario mingw64 | Muy activo: `esp-develop-9.2.2-20261109` (9-nov-2026) añade C6, H2, C5, P4 [F5] | Referencia y fuente de arreglos; base para C3/C6 cuando lcgamboa no los traiga |
| ESP32 | Wokwi | Propietario (nube, ficha de acceso) | Bueno | Muy completo | Servicio | — | Activo | **Descartado**: cerrado y en la nube |
| **AVR** (Uno, Nano, Mega) | simavr [F6] | GPL-3.0 | Por ciclo | Temporizadores, ADC, USART, TWI, SPI, gdbstub | Biblioteca C, pensada para POSIX (en Windows por MSYS2) | ~1 MB | Mantenimiento lento (último empuje mayo-2025, sin versión 2025) [F6] | **Oráculo de pruebas** |
| AVR | avr8js [F7] | MIT | Por ciclo | Igual, más el ecosistema de Wokwi | TypeScript: exige Node o un motor JS | — | Activo | Referencia de diseño |
| AVR | **Núcleo propio en C#** | GPLv3 (propio) | Por ciclo | Los que use el catálogo | En proceso, paso cerrado sin coste | < 1 MB | — | **Elegido** (lo que `plan.md` ya preveía para v2) |
| **RP2040** | rp2040js [F9] | MIT | Por ciclo del M0+ | GPIO, PIO, UART, I²C, SPI, ADC, PWM, USB CDC; corre MicroPython y CircuitPython con REPL; gdbserver en el puerto 3333 [F9] | TypeScript | — | Activo | Referencia y oráculo |
| RP2040 | Renode + simulador de PIO externo (comunitario) [F10] | MIT | — | DMA, I²C; PIO aparte en C++ | Proceso | — | No está en la lista oficial de Renode [F11] | Descartado |
| RP2040 | **Núcleo propio en C#** (Cortex-M0+ doble, ARMv6-M) | GPLv3 | Por ciclo | GPIO, ADC, PWM, I²C, SPI, UART, temporizador, USB CDC para el REPL; PIO al final | En proceso | < 1 MB | — | **Elegido** |
| **STM32** | **Renode** [F11][F12] | MIT | Por instrucción | Decenas de familias (F0, F1 Blue Pill, F4, F7, G0, H7, L0, L1, L5, WBA) con GPIO, I²C, SPI, USART, temporizadores | Proceso, consola de control por puerto (`-P`) y `pyrenode3`; la versión portable trae su runtime .NET 8 [F12] | 297 MB en disco la carpeta portable; ~370 MB de memoria por micro (medido en F11) | Activo | **Elegido** |
| STM32 | QEMU oficial [F13] | GPL-2.0 | Por instrucción | F100, F205, F405, L475 con ADC, EXTI, USART, SPI, temporizadores; **sin GPIO ni I²C** [F13] | Proceso | — | Activo | Descartado: sin GPIO no sirve en un aula |

Las tres pruebas de fuego usan **ESP32** (la estación, las dos placas de las monedas y el monitor de estrés: `inventario-monitor-estres.md`). Por eso el ESP32 va primero y las demás familias son amplitud (F9–F11). El catálogo solo tiene tres placas con micro (`ESP32_DevKit_30P`, `ESP32_DevKit_38P`, `NodeMCU_32S`): Uno, Nano, Mega, Pico, ESP32-S3, ESP32-CAM y Blue Pill hay que modelarlas en la biblioteca de Daniel (Cuadrilla, en cada ronda de su familia).

### 2.2 Cómo entra el ESP32

```text
Unicomp.exe (GPLv3, AOT)                         unicomp-mcu-esp32.exe (GPL-2.0, uno por micro)
 ├ Coordinador (hilo del mundo)  ◄── memoria compartida (anillos de eventos, barrera) ──►  bucle de QEMU
 │                               ◄── tubería del protocolo de módulos (control, JSON) ──►  anfitrión del módulo
 ├ UART0 ─► monitor serie / trazador        socket TCP local ◄── pyserial "socket://", Thonny
 ├ Radio (Wi-Fi, ESP-NOW, nRF24)  ◄── -nic socket ──►  esp32_wifi
 └ Depurador (GDB/MI)  ──► xtensa-esp-elf-gdb ──► gdbstub de QEMU (-s)
```

- **El módulo** es un programa en C (`native\unicomp-mcu-esp32\`) que enlaza `libqemu-xtensa.dll` de lcgamboa, registra las retrollamadas y habla el **protocolo de módulos v1 de Rodaje** para el control (cargar firmware, arrancar, reiniciar, pausar, leer el estado de los pines) y una **región de memoria compartida** propia para el paso cerrado (§2.4), que no cabe en mensajes JSON de 64 KB a 10 000 por segundo. Se empaqueta como `.paquete` de `"kind": "module"` (como los módulos de IA de Rodaje), con la fuente exacta y el script de compilación en la release, igual que `rodaje-codificadores-gpl`.
- **Repositorio propio** `Dathinel/qemu-unicomp`, rebasado sobre lcgamboa, para lo que falte **(verificar en F0 qué trae ya)**: notificar cada cambio de LEDC en vez de sondearlo cada 50 ms, leer las resistencias internas de cada pin (pull-up y pull-down de 45 kΩ), el temporizador de cuanto (§2.4), un eFuse con calibración del ADC conocida y, más adelante, la cámara por I2S para el ESP32-CAM (§6.4). Los arreglos se ofrecen aguas arriba.
- **Imagen**: `arduino-cli compile --output-dir` da el `.bin` de la aplicación, el arranque y la tabla de particiones; `esptool merge_bin` (incluido en el núcleo esp32) los une en una flash de 4 MB. QEMU no acepta los modos de flash QIO y QOUT: se compila con DIO [F14].
- **Límites conocidos** de lcgamboa [F3]: una instancia por proceso (bien: un proceso por micro), SSID fijos sin contraseña en modo estación (se parchea en el fork para leer el SSID del montaje), sin Bluetooth, sin táctil capacitivo, sin DAC, flash de 4 MB y un mapa fijo de pines de ADC. Lo que no se emula **se dice en la tarjeta de la placa** (§2.7) y el inspector lo marca: «el DAC de G25 no se emula: la salida queda al aire».
- **MicroPython** en el ESP32 emulado: es el mismo firmware que en la placa real, con el REPL por UART0 **(verificar en F0 que arranca en el QEMU de lcgamboa)**.

### 2.3 La frontera de cosimulación

El MNA avanza con paso fijo de 100 µs; el micro, por instrucciones. La frontera no muestrea pines cada 100 µs (un servo a 50 Hz con 100 µs de resolución tendría saltos de 18°, y la ISR del anemómetro, que mide el periodo entre flancos, se equivocaría un 1 % a 113 Hz). Lo que cruza son **eventos con sello de tiempo** y **descriptores**.

#### Pines

| Sentido | Qué ve el MNA | Qué ve el micro |
|---|---|---|
| Salida digital | Fuente Thevenin (el `Driver` de `modelos.md`): `VOH` o `VOL` detrás de la resistencia de salida del pin según su intensidad de accionamiento (ESP32: niveles 0–3 de 5/10/20/40 mA, ~25–200 Ω equivalentes **(verificar con la hoja)**). El cambio entra en el paso del MNA que contiene su sello | — |
| Entrada | `McuInputs` como hoy (10 GΩ), más pull-up o pull-down interno de 45 kΩ si el firmware lo activó (leído del registro) | Un **evento de flanco** con el sello exacto en que la tensión cruza el umbral (`VIH` 0,75·VDD, `VIL` 0,25·VDD con histéresis), interpolado dentro del paso del MNA. Dispara la interrupción en ese instante de su reloj |
| Alta impedancia | El pin se quita del sello (abierto) | — |
| Corriente | El MNA conoce la corriente de cada pin: `PartFailures` ya avisa con > 40 mA (D-013) | — |

#### ADC

El firmware llama a `analogRead` o `analogReadMilliVolts`; la retrollamada de lectura entrega el valor en ese instante. Como el mundo va por delante (§2.4), el coordinador ya tiene la tensión del pin en cada paso del cuanto: se **interpola al sello** de la lectura y se convierte con la curva de la placa:

- la conversión ideal de hoy (`McuAdc.Read`), más la **no linealidad** fuera de 0,15–2,45 V (curva por atenuación en la tarjeta de la placa);
- el ruido del ADC (σ ≈ 6–10 cuentas en el ESP32 **(verificar)**, apagable);
- la **calibración por eFuse**: `analogReadMilliVolts` corrige con los coeficientes del eFuse. El eFuse emulado lleva una calibración típica conocida y la retrollamada invierte esa corrección, así el firmware lee los milivoltios del pin y no una cuenta cruda mal calibrada.

La prueba es la de la estación: el promedio de 64 lecturas de G32 a 25 °C cae en ±2 mV de lo que da el MNA (`EstacionMeteoTests`).

#### PWM

Un periférico de PWM (LEDC del ESP32, temporizadores del AVR, PWM del RP2040, el PCA9685) publica un **descriptor** `{frecuencia, ciclo de trabajo, fase, sello}` cada vez que cambia, y no un tren de flancos.

- **Quien lee el descriptor** (servo, LED, motor por puente H, zumbador) obtiene el ancho de pulso exacto.
- **El MNA** recibe el valor medio (ciclo × VOH) para cargas lentas (LED con su brillo, motor), y el tren conmutado solo si la red tiene algo rápido que lo necesite (un filtro RC que el alumno quiere ver en el osciloscopio): entonces el pin pasa a modo «conmutado», con los flancos al paso del MNA, y se avisa de la resolución (100 µs).
- `analogWrite`, `ledcWrite`, `tone` y `Servo.write` acaban todos en LEDC, así que una sola retrollamada cubre todo el ESP32.

#### Buses

Todos **por transacción**, nunca bit a bit, pero con **comprobación eléctrica** contra el MNA antes de cada transacción:

| Bus | Transacción | Comprobación eléctrica (si falla: NACK o bytes 0xFF, y aviso con la causa) |
|---|---|---|
| I²C | `start`, `addr+rw`, bytes, `stop`, entregados al `IDeviceModel` con esa dirección; la retrollamada síncrona de lcgamboa devuelve el byte leído [F4] | SDA y SCL con pull-up (en reposo > 0,7·VDD); el dispositivo alimentado dentro de su rango; tiempo de subida `R·C` < 1 µs a 100 kHz y < 300 ns a 400 kHz, con C del cable estimada por su largo (≈ 50 pF/m) más 10 pF por dispositivo; dos dispositivos con la misma dirección; niveles 5 V contra 3,3 V |
| SPI | Byte a byte en los dos sentidos, entregado al dispositivo cuyo CS está bajo | Un solo CS activo; alimentación; niveles; MISO compartido sin triestado |
| UART | Bytes con su sello y su velocidad; al monitor serie, a otro micro o a un módulo (GPS, HC-05) | Baudios iguales a ambos lados (si no: basura, como en la placa); TX con TX |
| 1-Wire | Reset, presencia y slots de bit en «modo fino» (§2.4): el firmware los hace por bit-bang con temporizaciones de µs | Pull-up de 4,7 kΩ; alimentación parásita |
| Pulso (HC-SR04, DHT22) | El dispositivo agenda sus flancos de respuesta con sello | — |

#### Interrupciones

Un flanco de entrada llega al módulo con su sello; el módulo agenda en QEMU un temporizador de reloj virtual en ese instante que levanta el nivel del GPIO, y la interrupción salta como en la placa. La latencia de entrada de la ISR la pone el propio firmware emulado (prólogo, FreeRTOS), no la frontera.

### 2.4 Sincronización de tiempos (sustituido por §2.4 (rev. F1))

> **Sustituido el 16-nov** por el [§2.4 (rev. F1)](#24-rev-f1-sincronización-de-tiempos-y-protocolo-con-el-módulo), tras las medidas de F0. Se deja como estaba, para la historia; donde los dos digan cosas distintas, manda la revisión.

**Regla: el mundo va un cuanto por delante; el micro, detrás con sus entradas sabidas.**

```text
cuanto k = [t, t+Q]
1. Mundo:  MNA (pasos de 100 µs) y física (pasos de 1 ms) avanzan de t a t+Q con las salidas del micro de antes de t.
           Registra flancos de entrada (sello interpolado) y la tensión de cada pin analógico en cada paso.
2. Micro:  recibe esa lista y corre de t a t+Q; las interrupciones caen en su sello, el ADC lee la tensión interpolada.
           Devuelve sus salidas (cambios de pin, descriptores PWM, transacciones de bus) con sello.
3. Mundo:  aplica las salidas en el cuanto k+1, cada una en su sello desplazado Q.
```

- **Entradas exactas, salidas con retraso Q.** Es la elección correcta para lo que se mide con micros en el aula: periodos por ISR, ADC, `pulseIn`. El retraso de salida (≤ 1 ms por defecto) no se ve en un LED, un servo o un motor.
- **Cuanto adaptable**, `Q` entre 2 µs y 1 ms:
  - por defecto 1 ms (240 000 ciclos del ESP32, 10 pasos del MNA, 1 de física);
  - el coordinador lo acorta hasta el siguiente evento agendado (el eco del HC-SR04, un temporizador de un dispositivo);
  - **modo fino** (Q = 2 µs) durante 2 ms tras un cambio de salida en una red que tiene un dispositivo rápido (1-Wire, DHT) o que vuelve a una entrada de un micro. Así una lectura del DS18B20 (≈ 10 ms de conversación por segundo) cuesta unas 5000 sincronizaciones extra por lectura, y el resto del tiempo nada.
- **Sincronización barata.** Barrera en memoria compartida con espera activa breve (≈ 1 µs) y después un evento de Windows; a 1000 cuantos por segundo el coste es despreciable, y en modo fino se mide en F1 (meta: < 3 µs por cuanto y micro, **(medir)**).
- **QEMU en tiempo virtual**: `-icount shift=N,sleep=off` (con `sleep=off`, al quedar inactiva la CPU el reloj salta al siguiente temporizador en vez de esperar, y dos corridas iguales dan la misma traza [F8]). El módulo para la vCPU en `t+Q` con un temporizador de reloj virtual y espera la barrera. `shift` se elige para que 1 instrucción ≈ 1 ciclo de 240 MHz (≈ 4,17 ns) **(verificar el valor y su efecto en `delayMicroseconds`)**.
- **Varios micros**: cada proceso corre su cuanto en paralelo con los demás (son independientes dentro del cuanto); la radio entre ellos entrega en el borde del cuanto (§2.5).
- **Pausa y depurador**: si un micro se para en un punto de parada, no llega a la barrera y el coordinador congela el mundo entero: el reloj virtual se detiene, el 3D y los instrumentos se quedan quietos, y «Continuar» lo suelta (§3.6).
- **Tiempo real**: el coordinador hace dormir al mundo si va por delante del reloj de pared multiplicado por la velocidad elegida, como `LiveSimulation.Loop` hoy. Si un motor no da abasto, todo va más lento junto y la barra lo marca; nunca se saltan pasos.
- **Determinismo**: mismas entradas → misma traza (QEMU con `icount`, Jolt determinista, MNA determinista, Wasm determinista). El ruido (ADC, cámara, sensores) sale de un generador con semilla guardada en el montaje. Es lo que permite pruebas automáticas de firmware (§3.8).

### 2.4 (rev. F1) Sincronización de tiempos y protocolo con el módulo

Sustituye al §2.4 de arriba desde el 16-nov, con lo medido en F0 (`experimentos.md` §13 y «Resultado de F0» al final). Es el contrato entre los **dos lados de F1**, que se programan a la vez:

- **lado C#**: `Unicomp.Core.Cosim` (coordinador, anillos, barrera, frontera eléctrica) y el transporte de Windows en la App;
- **lado C/QEMU**: los parches del fork de lcgamboa y el módulo `native\unicomp-mcu-esp32` (GPL-2.0-or-later, proceso aparte).

Convenciones: «debe» es obligatorio y su incumplimiento es un fallo; todos los enteros son **little-endian** y están alineados a su tamaño; los tiempos son **ns virtuales del micro** (`u64`, 0 = arranque de QEMU); las tensiones, **µV** (`i32`); los números de pin, **GPIO** del ESP32 (0–39), no patas de la placa.

#### 2.4.1 Qué se conserva y qué cambia

| Punto del §2.4 original | Ahora | Por qué (F0) |
|---|---|---|
| El mundo va un cuanto por delante; entradas exactas, salidas con retraso | **Se conserva**, con el retraso definido exacto: el de la corrida (§2.4.2) | — |
| `-icount shift=N,sleep=off` | **Se conserva con `shift=2`** (4 ns por instrucción, `delayMicroseconds` exacto). TCG libre queda prohibido para simular | TCG libre desvía los tiempos de +11 % a +213 % |
| El módulo para la vCPU con un temporizador de reloj virtual | **Sustituido** por un presupuesto de icount hasta la parada, dentro del hilo de la vCPU (§2.4.3) | El temporizador pasa por el bucle principal: 40–43 µs por cuanto |
| Cuanto adaptable de 2 µs a 1 ms; se acorta hasta el siguiente evento agendado | **Cuanto normal fijo de 1 ms**; no se acorta por eventos (el mundo ya los tiene, van con sello). **Modo fino** solo para lazos rápidos, con escalera y criterio (§2.4.4) | Con entradas sabidas, acortar no gana exactitud; la barrera con evento cuesta 17–19 µs |
| «Si un motor no da abasto, la barra lo marca» | **Peor caso de diseño: 0,15×**, que es lo normal para un `loop()` que no duerme; la interfaz lo explica (§2.4.5) | 0,15–0,27× medido con la estación |
| Barrera en memoria compartida | **Fijada campo a campo** (§2.4.6), con llamadas síncronas para I²C | I²C de lcgamboa es síncrono por transacción |

#### 2.4.2 El ciclo

```text
T_m0 = donde quedó el micro (CTRL_M.reachedNs)     T_w = objetivo de la corrida k (CTRL_W.targetNs)

fase W (hilo del mundo)   el MNA (100 µs) y la física (1 ms) avanzan hasta T_w con las salidas del micro ya recibidas;
                          escribe en W2M las entradas con sello en [T_m0, T_w) y la pista analógica que cubre [T_m0, T_w];
                          publica la corrida k
fase M (cada micro)       QEMU corre de T_m0 a T_w; aplica cada entrada en su sello; las llamadas I²C se atienden en el
                          acto contra el mundo; escribe sus salidas en M2W con sello; publica «k hecha»
vuelta a W                el mundo lee M2W y agenda cada salida con sello s en el instante s + L, con L = T_w − T_m0
```

- **Retraso de la corrida `L = T_w − T_m0`.** Es Q (1 ms) en el caso normal. Toda salida cae en `[T_w, T_w + L]`, nunca en el pasado del mundo, y conserva su espaciado relativo. Si la siguiente corrida es más corta, las salidas que caen más allá esperan en la cola del mundo.
- **W y M van en serie** para un micro (W de k+1 necesita las salidas de M de k). Varios micros corren su fase M **en paralelo**, cada uno en su proceso, hasta el mismo `T_w`.
- **Corte anticipado.** Si M2W se llena, el micro termina la corrida en el instante actual `T' < T_w` (`endReason = 1`). El mundo no avanza: vuelve a soltarlo hasta el mismo `T_w` (corrida de resto, con `L = T_w − T'`). Es determinista porque el llenado lo es.
- **Base de tiempo.** Cada micro tiene su origen: la hora del mundo en que se abrió (`offset`). Sello del micro = hora del mundo − `offset`. Cargar firmware nuevo abre un proceso nuevo con un `offset` nuevo.
- **Lo que no es determinista y se dice:** el tráfico de SLIRP con el PC y lo que el usuario teclea o arrastra en vivo (entra sellado en la frontera `T_w` del momento). Los escenarios del §3.8 no usan ninguna de las dos cosas: con la red `isolated` y sin reenvíos el módulo no monta SLIRP (la Wi-Fi va a un concentrador sin nadie más), y con SLIRP va sin IPv6 (sus anuncios de router salen de un `g_rand` sin semilla). **Con SLIRP montado la traza no es determinista aunque nadie se conecte** (medido: 1 de 10 corridas de 3 s con el 3333 reenviado sale distinta; SLIRP corre en el bucle principal y entrega según el reloj de pared): es el modo de la App cuando reenvía el 3333, y por eso las pruebas de determinismo y los escenarios abren el micro sin reenvíos.
- **Las corridas no dependen del tramo pedido** (revisión de F1): `Advance(hasta)` no recorta la corrida en curso; si el tramo acaba antes, el mundo se queda a mitad de la fase W y la sigue en la llamada siguiente. En la App el tramo sale del reloj de pared, y recortar la corrida cambiaba la traza del micro de una ejecución a otra. Por lo mismo, el cuanto del modo fino sale solo de la holgura: sin núcleo libre cambia la barrera (evento en vez de espera activa), no el cuanto.

#### 2.4.3 (a) El corte del cuanto: presupuesto de icount en el hilo de la vCPU

El módulo fija una **parada** en ns virtuales. QEMU corre como mucho hasta ella con el presupuesto de instrucciones de icount, y al llegar llama al módulo **desde el hilo de la vCPU**, sin temporizador, sin despertar el bucle principal y sin `qemu_notify_event`. La misma parada sirve para las entradas: el módulo la pone en el sello de la siguiente entrada y, al final, en `T_w`.

**Parche `0001-unicomp-parada.patch`** (sobre `885a6e7`):

| Pieza | Archivo del fork | Cambio |
|---|---|---|
| P1 | `include/sysemu/unicomp.h`, `system/unicomp.c` (nuevos), `system/meson.build` | API y estado: `int64_t unicomp_stop_ns` (`INT64_MAX` = sin parada), la tabla de ganchos y el contador de tiempo dormido |
| P2 | `accel/tcg/tcg-accel-ops-icount.c`, `icount_get_limit` | Antes de `icount_round(deadline)`: `deadline = MIN(deadline, MAX(unicomp_stop_ns − qemu_clock_get_ns(QEMU_CLOCK_VIRTUAL), 0))` si hay parada |
| P3 | `accel/tcg/icount-common.c`, `icount_start_warp_timer` | Con `sleep=off` y las CPU dormidas, el salto del reloj no pasa de la parada: `deadline = MIN(deadline, unicomp_stop_ns − clock)` (también si no hay temporizadores, `deadline < 0`). Si el salto llega justo a la parada, despierta la vCPU con `qemu_cpu_kick(first_cpu)`. Suma lo saltado a `unicomp_idle_ns` |
| P4 | `accel/tcg/tcg-accel-ops-rr.c`, `rr_cpu_thread_fn` | Tras `icount_handle_deadline()` y antes de `icount_percpu_budget()`, con el BQL tomado: si `now ≥ unicomp_stop_ns`, pone la parada a `INT64_MAX`, suelta el BQL, llama a `stop_wait(now)`, toma el BQL y llama a `stop_apply(now)` |
| P5 | `accel/tcg/tcg-accel-ops-rr.c`, `rr_wait_io_event` | La espera ociosa sale también si la parada se alcanzó: `while (all_cpu_threads_idle() && !unicomp_stop_reached())` |

```c
// include/sysemu/unicomp.h  (lo exporta libqemu-xtensa.dll; el módulo lo carga con GetProcAddress)
typedef struct UnicompHooks {
    uint32_t size;                                   // sizeof(UnicompHooks): versión de la tabla
    void (*stop_wait)(int64_t now_ns);               // hilo de la vCPU, SIN el BQL: barrera y lectura de W2M
    void (*stop_apply)(int64_t now_ns);              // hilo de la vCPU, CON el BQL: aplica entradas, fija la siguiente parada
    int  (*adc_convert)(int unit, int channel, int atten, int64_t now_ns);   // parche 0002; devuelve 0–4095
    void (*pad_changed)(int gpio, int64_t now_ns);   // parche 0002
    void (*ledc_changed)(int channel, int64_t now_ns);                       // parche 0002
    void (*reset)(int reason, int64_t now_ns);       // parche 0002
} UnicompHooks;
void    qemu_unicomp_register(const UnicompHooks *hooks);  // antes de qemu_init
void    qemu_unicomp_set_stop(int64_t ns);                 // desde stop_apply o antes de qemu_init; ns ≥ ahora
int64_t qemu_unicomp_now_ns(void);                         // QEMU_CLOCK_VIRTUAL
int64_t qemu_unicomp_idle_ns(void);                        // ns virtuales saltados con las CPU dormidas
uint64_t qemu_unicomp_instructions(void);                  // icount_get_raw()
```

- **Exactitud.** icount corta los bloques traducidos a la instrucción, así que la parada se cumple con `parada ≤ ahora < parada + 2^shift` ns (4 ns). Una entrada con sello `s` se aplica en `s' ∈ [s, s + 4 ns)`. `reachedNs` es el `now` real del gancho, nunca menor que `targetNs`.
- **Dos núcleos.** El ESP32 tiene dos CPU en un solo hilo de vCPU (round-robin, obligatorio con icount). El reloj virtual suma las instrucciones de las dos; la parada se mira en la cabecera del bucle, cuando ninguna está ejecutando. No hace falta nada más.
- **CPU dormidas.** Con `waiti` en los dos núcleos, el salto de `sleep=off` (en el hilo del bucle principal) llega exactamente a la parada y despierta la vCPU (P3 y P5): la barrera se hace siempre en el mismo hilo.
- **El BQL.** `stop_wait` corre sin él, para que el bucle principal (SLIRP, gdbstub) siga mientras el micro espera al mundo. Con el reloj virtual quieto no vence ningún temporizador virtual. `stop_apply` corre con él porque `qemu_irq_raise` y la UART lo necesitan.
- **(Verificar en la prueba del parche)** que levantar una interrupción en `stop_apply` no dispare «Raised interrupt while not in I/O function» (`icount_handle_interrupt`). Si lo hace, P4 pone `cpu->neg.can_do_io = true` alrededor de la llamada.
- **Terminar.** Con la orden de cierre (§2.4.6, «Cierre»), `stop_wait` vuelve sin corrida nueva y `stop_apply` pone la parada en `now`: no se ejecuta ni una instrucción más mientras QEMU se apaga.

**Otros parches del fork**, todos en `native\qemu-esp32\parches\`:

| Parche | Contenido | Ronda |
|---|---|---|
| `0002-unicomp-ganchos-es.patch` | Lo de §2.4.7: conversión del ADC al arrancar la muestra (`esp32_sens.c`, escritura de `SENS_MEAS1/2_START_SAR`, y los registros de atenuación `SENS_SAR_ATTEN1/2`, que hoy no se guardan), estado eléctrico de cada pad (`qemu_unicomp_pad_state`: IO_MUX, `GPIO_PINn`, `GPIO_ENABLE`, `GPIO_FUNCn_OUT_SEL`, RTC_IO), aviso de cambios de LEDC (`qemu_unicomp_ledc_state`), aviso de reinicio y reflejo de una salida en su propia entrada | F1.2–F1.3 |
| `0003-unicomp-wifi-ap.patch` | softAP con clave (WPA2 aceptado sin cifrar o clave ignorada), SSID y clave del montaje | F1.6 |
| `0004-unicomp-netdev.patch` | Netdev propio que entrega las tramas de `esp32_wifi` a los anillos con sello exacto (registros `NET_*`) | F8 |

**El script.** `build\compilar-qemu-esp32.ps1` (con su `.sh`), después del `checkout -f` del commit fijado:

1. aplica cada `native\qemu-esp32\parches\*.patch` en orden de nombre con `git apply --check` y después `git apply`; si uno no aplica, para con el nombre del parche;
2. escribe `parches.txt` junto a los binarios, con el SHA-256 de cada uno;
3. compila el módulo (`native\unicomp-mcu-esp32\*.c`) con el gcc de MSYS2 y `-O2 -Wall -Wextra -Werror -DUNICOMP_PARCHES="<16 hex del SHA-256 de los parches concatenados>"`;
4. deja el conjunto en `.entorno\qemu-esp32\modulo\`: `unicomp-mcu-esp32.exe`, `libqemu-xtensa.dll` (tras `strip`), las 10 DLL de MSYS2, `esp32-v3-rom.bin`, `esp32-v3-rom-app.bin`, `adc-esp32-vref1100.csv` (§2.4.7) y las licencias (`COPYING` de QEMU y las de cada DLL, como en `LICENCIAS.md`).

Los dos `sed` de `meson.build` siguen en el `.sh`. El módulo carga la DLL con `LoadLibrary` y `GetProcAddress`, como `anfitrion.c`.

**Lo que se mide antes de F1.3** (evidencia en `docs/evidencia/f1-cuanto/`, equipo en reposo, tres corridas y mediana):

| Medida | Meta |
|---|---|
| Coste del corte sin barrera, por cuanto, a Q = 2, 5, 10, 20, 50 y 1000 µs (contra «sin parada» en la misma ventana) | < 3 µs |
| Barrera con espera activa, ida y vuelta | < 1 µs |
| Barrera con espera breve y evento, a las mismas Q | se anota (F0: 17–19 µs) |
| `reachedNs − targetNs` en 10⁶ cortes | en [0, 4) ns siempre |
| `perifericos.ino` (duerme) con cortes de 1 ms | ≥ 5× tiempo real, como sin parada |
| Determinismo: dos corridas de 10 s de la estación con las mismas entradas | M2W idéntico byte a byte (SHA-256) |

Para el determinismo, el módulo pasa `-seed` a QEMU (el RNG del ESP32 usa `qemu_guest_getrandom`). **Verificado en la revisión de F1: no bastaba** (3 de 22 corridas iguales daban otro M2W). El **parche 0004** (`0004-unicomp-determinismo.patch`) quita las fuentes que había en el fork: (1) con `sleep=off` el salto del reloj virtual lo daba también el bucle principal, desde otro hilo y según el reloj de pared: ahora lo da solo el hilo de la vCPU (`unicomp_warp`); (2) un `cpu_exit` llegado de otro hilo cambiaba qué CPU corría primero en la vuelta siguiente: cada vuelta con presupuesto nuevo empieza por la primera CPU y sin salidas pendientes; (3) `rand()` sin semilla en el RSSI de `esp32_wifi.c` y en los sensores táctiles de `esp32_sens.c`: generador propio con semilla fija; (4) `QEMU_CLOCK_REALTIME` en el sello de las balizas y respuestas de sondeo (`esp32_wlan_packet.c`): reloj virtual. Fuera de QEMU, el módulo quita SLIRP de la red aislada y su IPv6 de las demás (§2.4.2). Evidencia: 30 corridas de 3 s de la estación con el mismo SHA-256 de M2W (`docs/evidencia/f1-cuanto/determinismo.txt`) y la prueba `Diez_corridas_con_tramos_distintos_dan_la_misma_traza` (con QEMU y por la simulación en vivo).

#### 2.4.4 (b) El modo fino

Un cuanto de 1 ms retrasa 1 ms la reacción del mundo a una salida del micro. Casi nunca importa: las entradas son exactas, I²C va por llamada síncrona, y el eco del HC-SR04 o los bits del DHT22 los agenda el dispositivo con sello. Importa en un **lazo rápido**: el micro cambia un pin, el mundo tiene que responder y el micro lee la respuesta en menos de Q (el pulso de presencia y los slots de bit del 1-Wire, el arranque del DHT, un pin unido a otra entrada de un micro).

**Holgura.** Cada modelo de dispositivo con lazo rápido declara su holgura `H` en µs: el retraso extra que tolera la biblioteca real entre la salida del micro y la respuesta. Lo fija el modelo en F4, con su prueba contra la biblioteca. Órdenes de magnitud:

- slot de lectura del 1-Wire: la biblioteca `OneWire` muestrea unos 13 µs después de bajar la línea, así que `H` ≈ 8 µs;
- presencia del 1-Wire: `H` ≈ 40 µs;
- arranque del DHT22: la biblioteca espera unos 55 µs y el sensor responde a 20–40 µs, así que `H` ≈ 15 µs;
- una red que une una salida de un micro con una entrada de un micro: `H` = 20 µs por omisión, editable en la red.

**Cuándo entra.** El coordinador pasa a modo fino al recibir un `PIN_STATE` de un pin cuya red tiene holgura, y sale 2 ms virtuales después del último. El MNA de ese tramo avanza con paso Q_fino (refactoriza al entrar y al salir); la física sigue a 1 ms.

**Qué cuanto y qué barrera:**

| Q_fino | Barrera | Cuándo |
|---|---|---|
| 50 µs | espera breve (2000 vueltas) y evento | 50 ≤ H |
| 20 µs | espera breve y evento | 20 ≤ H < 50 |
| 10, 5 o 2 µs (el mayor ≤ H) | **espera activa** en los dos lados (`CTRL_W.flags` bit 0) | H < 20 y hay un núcleo libre |
| 20 µs, con aviso | espera breve y evento | H < 20 y no hay núcleo libre: «el DS18B20 de la red T necesita reaccionar en 8 µs; este equipo no tiene un núcleo libre para la espera activa y la conversación puede fallar» |

- **El criterio.** La barrera con evento cuesta 17–19 µs pase lo que pase. A 20–50 µs es un 40–90 % de sobrecarga, que se acepta en una ventana corta, y no ocupa CPU mientras espera. Por debajo de 20 µs sería más del 100 %: solo la espera activa (meta < 1 µs, más el corte) mantiene el coste, a cambio de **un núcleo ocupado entero** mientras dure la ventana. Se elige la holgura primero (es la condición dura) y el coste después.
- **Núcleo libre:** `Environment.ProcessorCount − (micros + 1 mundo + 1 render + 2 de Jolt) ≥ 1`.
- **Coste esperado de una lectura del DS18B20 por segundo:** unos 10 ms de slots a 5 µs son 2000 cuantos; a ~2–4 µs cada uno, 4–8 ms de pared, menos del 1 %.
- **Se ajusta con las medidas de §2.4.3.** El umbral de 20 µs y la escalera se corrigen con las cifras de F1.1 (barrera en proceso con el micro falso, a 2, 5, 10, 20 y 50 µs, con espera activa y con evento) y de F1.2 (con QEMU).
- **Si la espera activa a 2–5 µs no baja de 3 µs por cuanto**, el 1-Wire pasa a **respuesta agendada en el módulo**: el modelo deja en el módulo los próximos bits que va a contestar, y el módulo los pone en el pin en cada flanco de bajada con su retraso. Es la salida de F4, no de F1.
- **En F1 la estación no usa modo fino** (no tiene lazos rápidos). Se construye y se prueba con el micro falso y con un firmware de lazo (`G4` unido a `G5`).

#### 2.4.5 (c) El peor caso: 0,15× del tiempo real

Con `shift=2`, un firmware cuyo `loop()` no duerme va a **0,15–0,27×** (F0; la estación es así), y la cifra baja cuando el render y la física compiten por la CPU, cosa que en Unicomp pasa siempre. **Se diseña con 0,15× como peor caso**, y se trata como lo normal para esos firmwares, no como una avería. Un firmware que duerme (`delay` en `loop`) va a ~6×, y el mundo lo frena a ×1.

**Lo que se mantiene:** los tiempos que ve el firmware, los instrumentos, el serie y las pruebas son **exactos en tiempo virtual**; solo va más lento. Nunca se saltan pasos. La alternativa de un `shift` mayor (0,65× con `shift=5`, pero cada instrucción cuenta 32 ns y un bucle con contador ya no da lo de la placa) queda como opción avanzada de la tarjeta de la placa («Velocidad de la CPU emulada»), con su explicación, nunca por omisión.

**Lo que muestra la interfaz:**

- **Barra de simulación:** «×0,15». Es el cociente de tiempo virtual entre tiempo de pared en una ventana deslizante de 1 s, refrescado cada 250 ms, con dos cifras significativas. De ×0,95 en adelante dice «Tiempo real». Entre 0,5 y 0,95, en el color normal. Por debajo de ×0,5, en el color de atención, con un consejo que nombra al que limita.
- **Quién limita.** El coordinador suma por ventana el tiempo de pared de la fase W (con las llamadas que atendió) y el de la fase M de cada micro (de soltarlo a «hecha», sin las llamadas). Gana el mayor: «Limita U1 (ESP32): su firmware no duerme. La emulación da ×0,15» o «Limita el circuito: ×0,6». «No duerme» se afirma si `idleVirtualNs` (§2.4.6) es menos del 10 % del tiempo virtual de la ventana.
- **Primera vez por sesión**, una barra informativa en Montaje: «El firmware de U1 no duerme, así que la emulación del ESP32 va a ×0,15 del tiempo real. Lo que mide el firmware y lo que marcan los instrumentos es exacto; solo va más lento. Si `loop()` espera con `delay()`, la simulación va más rápido.» Con «No volver a mostrar».
- **Tarjeta del micro** en el inspector: velocidad propia, CPU del invitado ocupada (`1 − idleVirtualNs/virtual`) e instrucciones por segundo.
- **Todo sigue al tiempo virtual:** las marcas del monitor serie, el osciloscopio, la animación 3D (va a cámara lenta) y, desde F6, el audio: sigue al tiempo virtual con el tono proporcional a la velocidad (a ×0,5, una octava más grave, §6.4) y se **calla por debajo de ×0,25** (revisión de F6, hallazgo 7).
- **Hacia fuera:** un cliente TCP conectado a la estación por el reenvío del 3333 recibe una trama cada 6,7 s de pared a ×0,15. La tarjeta del micro lo dice.
- **Plazos de pared que dependen de esto:** la autoprueba de F1.8 simula 10 s y se le dan 120 s de pared; ningún vigilante de Unicomp mide el avance del micro en tiempo de pared, sino su latido (§2.4.6).

**Cambia en otras secciones** (marcado allí): §8.3, la estación con su firmware real pasa de «tiempo real con ≥ 30 % de margen» a «≥ 0,15× con `loop()` activo y tiempo real si el firmware duerme», y la sincronización en modo fino pasa a las metas de §2.4.3.

#### 2.4.6 (d) El protocolo entre Unicomp y el módulo

**Dónde está el módulo.** `unicomp-mcu-esp32.exe` y su carpeta (§2.4.3, paso 4). Unicomp lo busca, en este orden:

1. la carpeta de Preferencias › Micros y física › «Módulo del ESP32», si está puesta y contiene el exe;
2. `%UNICOMP_ENTORNO%\qemu-esp32\modulo\`;
3. `.entorno\qemu-esp32\modulo\` del árbol de desarrollo, buscado hacia arriba desde el exe.

Si no lo encuentra, el micro queda en gris con «Falta el módulo del ESP32» y un botón a Preferencias. El `.paquete` `"kind": "module"` y su carpeta de instalación los define la sesión de Rodaje; cuando existan, irán primero en esta lista.

**Un proceso por micro.** Unicomp lo abre con el `ModuleProcess` de Rodaje (enlazado desde `externo/rodaje`, D-016), dentro de un Job Object propio con «matar al cerrar» (el de Rodaje está en `Rodaje.App`; se escribe propio con el mismo patrón). **No** se usa el `ModuleManager` de Rodaje: su cierre por inactividad a los 2 min mataría un micro en pausa. La vida del proceso la lleva el coordinador.

##### Control: protocolo de módulos v1 de Rodaje

Tubería, marco, saludo, `ping`, `log`, `shutdown`, errores y límites, tal cual `externo/rodaje/docs/protocolo-modulos.md`. El módulo es C; su lector de JSON es propio, solo para estos mensajes, y valida como dice ese documento (UTF-8 estricto, 32 niveles, campos obligatorios).

- `hello`: `app` = `unicomp`, `appVersion` = la de la App, `minProtocol` = `maxProtocol` = 1.
- `welcome`: `module.id` = `unicomp-mcu-esp32`, `version` = `mayor.menor.parche` del módulo, `device` = `cpu`, una función: `{"id":"open","name":"Abrir el micro","cancellable":false,"reportsProgress":false}`.

**`invoke` `open`**, una sola vez por proceso:

```json
{"type":"invoke","id":1,"function":"open","parameters":{
  "layoutMajor":1,"layoutMinor":0,
  "region":"Rodaje.Mod.3f1c0d9a8b7e4c2a9d6f5e4b3a2c1d0e","regionBytes":344064,
  "eventMicro":"Rodaje.Mod.3f1c0d9a8b7e4c2a9d6f5e4b3a2c1d0e.m","eventWorld":"Rodaje.Mod.3f1c0d9a8b7e4c2a9d6f5e4b3a2c1d0e.w",
  "flash":"C:\\Users\\…\\Unicomp\\micros\\U1\\flash.bin",
  "icountShift":2,"seed":"0x00000000000004d2",
  "mac":"24:0A:C4:00:00:01","adcVrefMv":1100,"adcNoiseCounts":0.0,"traceAdc":false,
  "network":{"mode":"isolated","forwards":[{"host":13333,"guest":3333}]}
}}
```

| Parámetro | Regla |
|---|---|
| `layoutMajor`, `layoutMinor` | Los de la cabecera de la región; el módulo los compara con ella y con los suyos |
| `region`, `regionBytes` | La región ya creada y rellena por Unicomp (`ModuleClient.CreateRegion`); el módulo la abre con `OpenFileMappingW(FILE_MAP_ALL_ACCESS, FALSE, L"Local\\" + region)` y comprueba el tamaño |
| `eventMicro`, `eventWorld` | Eventos con nombre de reinicio automático, creados por Unicomp como `Local\<nombre>`; el módulo los abre con `OpenEventW(EVENT_MODIFY_STATE \| SYNCHRONIZE, …)` |
| `flash` | Imagen unida de exactamente 4 194 304 B, copia de trabajo de ese micro; QEMU escribe en ella (NVS), así que se conserva entre corridas del mismo montaje hasta «Borrar flash» |
| `icountShift` | 0–10; F1 usa 2 |
| `seed` | `u64` en hexadecimal (texto, para no perder bits en JSON); va a `-seed` y al ruido del ADC |
| `mac`, `adcVrefMv` | El módulo escribe el eFuse en `%TEMP%\unicomp-mcu-esp32-<pid>.efuse` (como `efuse.py`: MAC con su CRC8 y `ADC_VREF`) y lo borra al salir. F1 solo admite 1100 mV (la tabla del ADC es para ese valor); otro da `invalid-parameters` |
| `adcNoiseCounts` | σ del ruido en cuentas, ≥ 0; 0 = sin ruido |
| `traceAdc` | Si `true`, cada conversión deja un `ADC_CONV` en M2W |
| `network.mode` | `isolated` (`-nic user,…,restrict=on`), `forward` (con los reenvíos) o `internet` (sin `restrict`). Siempre hay `-nic user,model=esp32_wifi,net=192.168.4.0/24`: sin él la estación aborta (F0). Los reenvíos son `hostfwd=tcp:127.0.0.1:<host>-192.168.4.1:<guest>`; Unicomp elige puertos libres |

El módulo arma él solo la línea de QEMU, la misma de F0 (`docs/evidencia/f0-qemu`):

```text
-M esp32-picsimlab -m 4M -nographic -monitor none -serial null -L <carpeta del módulo>
-drive file=<flash>,if=mtd,format=raw -drive file=<efuse>,if=none,format=raw,id=efuse
-global driver=nvram.esp32.efuse,property=drive,value=efuse -global driver=timer.esp32.timg,property=wdt_disable,value=true
-icount shift=<icountShift>,sleep=off -seed <seed en decimal> -nic user,model=esp32_wifi,net=192.168.4.0/24[,restrict=on][,hostfwd=…]
```

Responde **cuando el micro llegó a la barrera 0** (`CTRL_M.doneSeq` = 0, `state` = 1):

```json
{"type":"result","id":1,"value":{"layoutMinor":0,"module":"0.1.0","qemu":"9.2.2","fork":"885a6e7","patches":"9c1e…","stopGranularityNs":4,"adcTable":"arduino-esp32 3.3.12, vref 1100"}}
```

`layoutMinor` es el mayor que entiende el módulo; Unicomp no usa nada por encima. `stopGranularityNs` = 2^shift.

**Errores de `open`** (`error` con `id`; después el módulo sale con código 3):

| Código | Cuándo |
|---|---|
| `invalid-parameters` | Falta un campo, un valor fuera de rango o un segundo `open` |
| `layout-incompatible` | Magia, `major` distinto, `minor` mayor que el suyo, tamaños o desplazamientos que no cuadran (§«Cabecera») |
| `flash-invalid` | El archivo no se abre o no mide 4 MiB |
| `qemu-failed` | `qemu_init` falla; el mensaje lleva la causa que imprimió QEMU |

**Después de `open` no hay más llamadas en F1**: todo va por la región. El módulo manda `log` para avisos de QEMU (`warn`) y para el fallo que lo hará salir (`error`).

**Cierre.** Con `shutdown`, o si la tubería se cierra, el hilo de control pone `state` = 4, despierta la vCPU (`SetEvent(eventMicro)`) y pide `qemu_system_shutdown_request`. QEMU cierra los discos (la NVS queda en `flash`) y el proceso sale con 0 en menos de 2 s (el plazo de Rodaje). Unicomp manda `shutdown` al cerrar el montaje, al parar la simulación o antes de cargar firmware nuevo, que abre un proceso nuevo.

**Vigilancia** (lado C#):

- espera la barrera con `WaitForMultipleObjects` sobre el evento del mundo **y el handle del proceso**, así que un módulo muerto se ve en el acto: el montaje queda en rojo con «El micro U1 se cerró (código N)» y la cola de su salida de errores;
- además mira el latido (`CTRL_M.heartbeat`, que el hilo de control sube cada 100 ms de pared): sin cambios en 5 s con `state` = 2 da «El micro U1 no responde», con «Cerrarlo».

Un bucle infinito del firmware no cuenta como cuelgue: con icount sigue llegando a las barreras.

##### Memoria compartida: mapa (layout 1.0)

Una región por micro. La crea Unicomp (rellena a cero), escribe la cabecera **antes** de `open` y nunca la cambia después.

| Sección | Desde | Bytes | Escribe | Lee |
|---|---|---|---|---|
| `HDR` cabecera | `0x00000` | `0x100` | Unicomp, antes de `open` | módulo |
| `CTRL_W` control del mundo | `0x00100` | `0x40` | Unicomp (hilo del mundo) | módulo |
| `CTRL_M` control del micro | `0x00140` | `0x40` | módulo (vCPU; `heartbeat`, el hilo de control) | Unicomp |
| `CALL_REQ` petición síncrona | `0x00180` | `0x40` | módulo (vCPU) | Unicomp |
| `CALL_RSP` respuesta síncrona | `0x001C0` | `0x40` | Unicomp (mundo) | módulo |
| `STATS` contadores | `0x00200` | `0x100` | módulo | Unicomp |
| `PINS` estado de los pines | `0x00300` | `0x100` | módulo | Unicomp |
| reserva | `0x00400` | `0xC00` | nadie (cero) | — |
| `ANALOG` pista analógica | `0x01000` | `0x2000` | Unicomp | módulo |
| reserva | `0x03000` | `0x1000` | nadie | — |
| `W2M` anillo mundo → micro | `0x04000` | `0x10000` | Unicomp (productor) | módulo (consumidor) |
| `M2W` anillo micro → mundo | `0x14000` | `0x40000` | módulo (productor) | Unicomp (consumidor) |
| **Total** | | **`0x54000` = 344 064 B** | | |

Cada bloque de control ocupa su propia línea de caché de 64 B: ningún campo de un lado comparte línea con uno del otro.

**Cabecera `HDR`:**

| Desp. | Tipo | Campo | Valor en 1.0 |
|---|---|---|---|
| `0x00` | u32 | `magic` | `0x534D4355` (los bytes `55 43 4D 53`, «UCMS») |
| `0x04` | u16 | `layoutMajor` | 1 |
| `0x06` | u16 | `layoutMinor` | 0 |
| `0x08` | u32 | `regionBytes` | `0x54000` |
| `0x0C` | u32 | reservado | 0 |
| `0x10` | u32 ×4 | `offCtrlW`, `offCtrlM`, `offCallReq`, `offCallRsp` | `0x100`, `0x140`, `0x180`, `0x1C0` |
| `0x20` | u32 ×4 | `offStats`, `offPins`, `offAnalog`, `analogBytes` | `0x200`, `0x300`, `0x1000`, `0x2000` |
| `0x30` | u32 ×4 | `offW2m`, `w2mBytes`, `offM2w`, `m2wBytes` | `0x4000`, `0x10000`, `0x14000`, `0x40000` |
| `0x40` | u32 | `analogMaxSamples` | 64 |
| `0x44` | u32 | `analogPins` | 18 |
| `0x48`–`0xFF` | | reservado | 0 |

El módulo acepta otros desplazamientos y tamaños si se cumple todo esto (si no, `layout-incompatible`):

- secciones dentro de `regionBytes` y sin solaparse;
- los bloques de 64 B alineados a 64;
- `w2mBytes` y `m2wBytes` potencias de dos, de al menos 16 KiB y 64 KiB;
- `analogPins` = 18 y `analogBytes ≥ 0x40 + 18·analogMaxSamples·4`.

Vector de conformidad, los 72 primeros bytes de la cabecera 1.0 (el resto, cero):

```text
55 43 4D 53 01 00 00 00 00 40 05 00 00 00 00 00   00 01 00 00 40 01 00 00 80 01 00 00 C0 01 00 00
00 02 00 00 00 03 00 00 00 10 00 00 00 20 00 00   00 40 00 00 00 00 01 00 00 40 01 00 00 00 04 00
40 00 00 00 12 00 00 00
```

**`CTRL_W`** (lo escribe solo el hilo del mundo):

| Desp. | Tipo | Campo | Significado |
|---|---|---|---|
| `0x00` | u64 | `runSeq` | k de la corrida soltada; 0 al crear |
| `0x08` | u64 | `targetNs` | `T_w` de esa corrida; múltiplo de 2^shift, > `reachedNs` |
| `0x10` | u64 | `w2mHead` | bytes escritos en W2M desde el principio (monótono) |
| `0x18` | u64 | `m2wTail` | bytes de M2W ya consumidos |
| `0x20` | u32 | `flags` | bit 0 `SPIN`: espera activa en los dos lados (modo fino); bit 1 `TRACE_ADC` (copia de `traceAdc`, se puede cambiar entre corridas); el resto, 0 |
| `0x24` | u32 | `worldSleeping` | 1 mientras el mundo duerme en su evento |
| `0x28`–`0x3F` | | reservado | 0 |

**`CTRL_M`** (lo escribe solo el módulo):

| Desp. | Tipo | Campo | Significado |
|---|---|---|---|
| `0x00` | u64 | `doneSeq` | última corrida terminada; 0 = barrera inicial |
| `0x08` | u64 | `reachedNs` | instante en que terminó (`T_m0` de la siguiente) |
| `0x10` | u64 | `m2wHead` | bytes escritos en M2W |
| `0x18` | u64 | `w2mTail` | bytes de W2M consumidos |
| `0x20` | u32 | `endReason` | 0 llegó a `targetNs`; 1 M2W lleno (corte anticipado) |
| `0x24` | u32 | `microSleeping` | 1 mientras la vCPU duerme en su evento |
| `0x28` | u32 | `state` | 0 arrancando, 1 en la barrera, 2 corriendo, 3 parado por el depurador (F3), 4 terminando, 5 error |
| `0x2C` | u32 | `errorCode` | con `state` = 5: 1 registro W2M malformado, 2 pista analógica que no cubre la corrida, 3 objetivo inválido |
| `0x30` | u64 | `heartbeat` | +1 cada 100 ms de pared (hilo de control) |
| `0x38` | | reservado | 0 |

**`STATS`** (módulo; consistente cada vez que publica `doneSeq`):

| Desp. | Tipo | Campo |
|---|---|---|
| `0x00` | u64 | `instructions` (de `qemu_unicomp_instructions`) |
| `0x08` | u64 | `runs` |
| `0x10` | u64 | `internalStops` (paradas para entradas) |
| `0x18` | u64 | `calls` |
| `0x20` | u64 | `adcConversions` |
| `0x28` | u64 | `m2wFullEnds` |
| `0x30` | u64 | `unknownRecords` (W2M de tipo desconocido, saltados) |
| `0x38` | u64 | `waitWallNs` (pared esperando al mundo, acumulado) |
| `0x40` | u64 | `idleVirtualNs` (de `qemu_unicomp_idle_ns`) |
| `0x48` | u32 ×3 | `uartBaud[0..2]` (lo que dice `QEMU_INTERNAL_UARTn_BAUD`) |
| `0x54` | u32 ×3 | `uartRxDropped[0..2]` |
| `0x60`–`0xFF` | | reservado |

**`PINS`** (módulo): `u32 pin[40]` en `0x300`, en la codificación de `PIN_STATE` (abajo), consistente al publicar `doneSeq`. Los GPIO que no existen (20, 24, 28–31) y los de la flash (6–11) valen `0xFFFFFFFF`. Sirve para el inspector y para comprobar que el mundo no perdió ningún cambio.

**`ANALOG`** (Unicomp; escrita en la fase W, antes de soltar la corrida):

| Desp. | Tipo | Campo |
|---|---|---|
| `0x00` | u64 | `t0Ns`: instante de la muestra 0 |
| `0x08` | u32 | `dtNs`: separación, > 0 (100 000 con el MNA normal; Q_fino en modo fino) |
| `0x0C` | u32 | `count`: muestras por pin, 2 ≤ `count` ≤ `analogMaxSamples` |
| `0x10`–`0x3F` | | reservado |
| `0x40` | i32 [18][`analogMaxSamples`] | tensión del pin respecto a la masa del micro, en µV; `INT32_MIN` = pin al aire (sin camino de continua) |

- **Orden de las 18 filas:** 0–7 = ADC1, canales 0–7 (G36, G37, G38, G39, G32, G33, G34, G35); 8–17 = ADC2, canales 0–9 (G4, G0, G2, G15, G13, G12, G14, G27, G25, G26).
- **Cobertura:** `t0Ns ≤ T_m0` y `t0Ns + (count−1)·dtNs ≥ T_w`; si no, el módulo para con `state` = 5 y `errorCode` = 2.
- **Valor en el instante `s`:** con `i = ⌊(s − t0)/dt⌋` y `f = (s − t0 − i·dt)/dt`, `v = uv[i] + f·(uv[i+1] − uv[i])` en doble precisión. Si alguno de los dos vale `INT32_MIN`, el pin está al aire.
- Unicomp rellena las 18 filas siempre; un pin sin red va al aire.

##### Los anillos

Productor y consumidor únicos. `head` y `tail` son posiciones en bytes que solo crecen (`u64`), y la posición real es `pos mod capacidad`.

- **Cabecera de registro**, 16 B:
  - `+0` `u64 t` (sello en ns del micro);
  - `+8` `u16 kind`;
  - `+10` `u16 bytes`: tamaño total del registro con su cabecera, múltiplo de 16, de 16 a 4096;
  - `+12` `u32 a`: argumento corto.
- **Un registro nunca cruza el final del anillo.** Si no cabe hasta el final, el productor escribe antes un `PAD` (`kind` 0, `bytes` = lo que falta hasta el final, siempre múltiplo de 16) y sigue desde el principio.
- **Espacio libre:** `capacidad − (head − tail)`. El productor necesita espacio para el `PAD` posible más el registro.
- **Orden de memoria:** el productor escribe los registros y después publica `head` con escritura de liberación; el consumidor lee `head` con lectura de adquisición, procesa y publica `tail` con liberación. En C# son `Volatile.Read` y `Volatile.Write`; en C, `__atomic_load_n(…, __ATOMIC_ACQUIRE)` y `__atomic_store_n(…, __ATOMIC_RELEASE)`.
- **Los sellos no decrecen** dentro de un anillo.
- **W2M** solo lleva sellos en `[T_m0, T_w)` de la corrida que se suelta; el módulo los lee todos al empezarla.
- **M2W** se lee entero en la fase W siguiente.
- **Si W2M no tiene sitio**, el mundo acorta su `T_w` hasta el último sello que cupo.
- **Validación** (los dos lados desconfían del otro). Un registro con `bytes` fuera de rango o no múltiplo de 16, más largo que lo publicado, con un sello que retrocede o fuera de la corrida, o con un campo fuera de rango (GPIO > 39, UART > 2, `count` incoherente) es un fallo del otro lado:
  - el módulo pone `state` = 5, manda `log` `error` y sale con 3;
  - Unicomp cierra el proceso y pone el micro en rojo con «El micro U1 mandó datos inválidos».
  - Un `kind` desconocido con tamaño válido se salta y se cuenta (`unknownRecords`, y en Unicomp un aviso único).

**W2M (mundo → micro):**

| `kind` | Nombre | `a` | Carga | El módulo… |
|---|---|---|---|---|
| `0x0000` | `PAD` | 0 | relleno | lo salta |
| `0x0101` | `PIN_LEVEL` | bits 0–7 GPIO, bit 8 nivel | — | en `t` fija el nivel que ve el buffer de entrada (`qemu_picsimlab_set_pin` con el mapa identidad de `anfitrion.c`) |
| `0x0102` | `UART_RX` | bits 0–7 UART (0–2), bits 8–19 `n` (1–4080) | `n` bytes, relleno a 16 | entrega el byte i en `t + i·frameNs` con `frameNs = round(10·10⁹/baud)` y el baud actual del invitado; si `uart_can_receive` da 0 en ese instante, el byte se pierde y suma `uartRxDropped` (como un FIFO real desbordado) |
| `0x0103` | `EN_LEVEL` | bit 0 nivel de EN | — | en el flanco de subida pide `qemu_system_reset_request`. Mientras EN está bajo, el firmware sigue en el emulador (simplificación de F1: el mundo avisa si EN pasa más de 1 ms bajo) |
| `0x0104` | `NET_RX` (layout 1.3, F8) | interfaz (0 = Wi-Fi) | `i32 rssiDbm`, `u32 n` (14 a 1518), `u64` reservado, `n` bytes de la trama Ethernet de `esp32_wifi` (ESP-NOW o su ACK; el canal va en el byte 12) | parche 0010: `qemu_unicomp_net_rx` la pasa a la tarjeta de red en el instante `t`, con el RSSI que verá el programa |

La corrida 1 debe llevar un `PIN_LEVEL` con `t` = 0 para cada GPIO que exista. Con ellos el módulo fija los niveles iniciales y el registro de arranque (`strap_mode`, formato de `GPIO_STRAP_REG` del TRM, desde G0, G2, G4, G5, G12 y G15) **antes de la primera instrucción**. G0 bajo arranca en modo descarga, como la placa.

**M2W (micro → mundo):**

| `kind` | Nombre | `a` | Carga |
|---|---|---|---|
| `0x0000` | `PAD` | 0 | relleno |
| `0x0201` | `PIN_STATE` | estado del pin (abajo) | — |
| `0x0202` | `PWM` | bits 0–7 GPIO, bits 8–11 canal LEDC, bit 12 modo (0 rápido, 1 lento) | `u64 periodPs`, `u64 highPs`, `u64 phasePs`, `u32 bits` de resolución, `u32 flags` (bit 0 activo, bit 1 nivel de reposo, bit 2 invertido) |
| `0x0203` | `UART_TX` | bits 0–7 UART, bits 8–19 `n` (1–4064) | `u32 baud`, `u32 frameNs`, `u64` reservado, `n` bytes. El byte i empieza en el hilo en `t + i·frameNs`: el módulo calcula el inicio de cada byte como `máx(escritura, fin del anterior)` y junta en un registro los que salen seguidos |
| `0x0204` | `ADC_CONV` (con `TRACE_ADC`) | bits 0–7 fila (0–17), bits 8–9 atenuación, bits 16–27 cuenta | `i32 uv` usado, `i32` reservado, `u64` reservado |
| `0x0205` | `RESET` | motivo: 1 encendido, 2 EN, 3 por software, 4 otro | — ; le siguen `PIN_STATE` de todos los pines con el mismo `t` |
| `0x0206` | `NOTICE` | código: 1 ADC en pin al aire, 2 UART desbordada, 3 periférico no emulado tocado | texto UTF-8 de hasta 240 B; Unicomp lo enseña como aviso del micro (una vez por código y pin) |
| `0x0207` | `NET_TX` (layout 1.3, F8) | interfaz (0 = Wi-Fi) | `i32` 0, `u32 n`, `u64` reservado y la trama, como en `NET_RX`: el sello es el instante en que el controlador la entregó a la antena |

**`PIN_STATE`:** todo el estado eléctrico de un pin en un `u32`. El módulo lo emite cuando cambia cualquiera de sus bits, con el sello exacto de la escritura que lo cambió (`qemu_unicomp_now_ns` dentro de la retrollamada de E/S).

| Bits | Campo |
|---|---|
| 0–7 | GPIO |
| 8–9 | modo: 0 entrada (salida apagada), 1 salida GPIO, 2 salida de periférico, 3 analógico (pad en función RTC/ADC, entrada digital apagada) |
| 10 | drenador abierto (`GPIO_PINn_PAD_DRIVER`) |
| 11 | nivel: el de `GPIO_OUT` en modo 1; el de reposo de la señal en modo 2 (UART TX 1, I²C 1, LEDC según su `idle_lv`) |
| 12 | pull-up (`FUN_WPU`, o `RUE` del RTC_IO en pads RTC) |
| 13 | pull-down (`FUN_WPD` o `RDE`) |
| 14 | entrada habilitada (`FUN_IE`) |
| 15 | 0 |
| 16–17 | intensidad (`FUN_DRV` o `DRV` del RTC_IO), 0–3 |
| 18–26 | señal de salida: 0–255 = la de la matriz GPIO (`GPIO_FUNCn_OUT_SEL`; las funciones directas del IO_MUX se traducen a su señal equivalente), 256 = GPIO simple |
| 27–31 | 0 |

La regla la aplica el módulo con lo que da `qemu_unicomp_pad_state`:

- salida apagada → modo 0;
- pad analógico → modo 3;
- salida encendida y señal 256 → modo 1;
- salida encendida y señal < 256 → modo 2.

Además, una lectura de `GPIO_IN` de un pin en modo 1 o 2 devuelve su propio nivel de salida en el acto (parche 0002), como el pad real; el mundo solo manda `PIN_LEVEL` para ese pin si el nivel real difiere (pin sobrecargado o en corto).

**Vectores de conformidad** (bytes exactos; los dos lados tienen una prueba que los produce y los lee):

```text
PIN_STATE  t=1 000 000  G27 entrada, pull-up, IE, intensidad 2, señal 256  (a = 0x0402501B)
  40 42 0F 00 00 00 00 00  01 02  10 00  1B 50 02 04
PIN_LEVEL  t=2 500 000  G27 a 0  (a = 0x0000001B)
  A0 25 26 00 00 00 00 00  01 01  10 00  1B 00 00 00
UART_TX    t=5 000 000  UART0, "A\n", 115 200 baud, frameNs = 86 806  (a = 0x00000200, bytes = 48)
  40 4B 4C 00 00 00 00 00  03 02  30 00  00 02 00 00
  00 C2 01 00  16 53 01 00  00 00 00 00 00 00 00 00
  41 0A 00 00 00 00 00 00  00 00 00 00 00 00 00 00
```

##### La barrera

Dos eventos con nombre de reinicio automático: `eventMicro` (lo señala el mundo para despertar al micro) y `eventWorld` (al revés). La espera es **breve y después evento**, o **activa** con `SPIN`.

- **La espera:** hasta 2000 vueltas con `YieldProcessor` / `Thread.SpinWait(1)` mirando la condición. Si sigue falsa (y no hay `SPIN`): poner su `…Sleeping` a 1 con un intercambio atómico (barrera completa), volver a mirar la condición y esperar el evento. Al despertar, `…Sleeping` vuelve a 0 y se mira otra vez (un despertar de más no hace daño).
- **El aviso:** se publica el dato con un **intercambio atómico** (`Interlocked.Exchange` / `InterlockedExchange64`, barrera completa: en x64 una escritura normal seguida de una lectura puede reordenarse) y después, si el otro tiene `…Sleeping` = 1, se señala su evento. Es lo de `anfitrion.c` de F0.

Mundo, corrida k:

```text
fase W: avanzar hasta T_w; escribir W2M y ANALOG; W.targetNs = T_w; W.flags = …
Interlocked.Exchange(W.runSeq, k); si M.microSleeping: eventMicro.Set()
mientras M.doneSeq != k:
    si REQ.seq != último atendido: atender la llamada (abajo) y seguir
    esperar (condición: doneSeq == k o hay llamada nueva; además el handle del proceso y el latido)
leer M.reachedNs, M.endReason, STATS y PINS; consumir M2W hasta M.m2wHead; Volatile.Write(W.m2wTail, …)
```

Módulo, en `stop_wait(now)` al llegar a `targetNs` (o al cortar por M2W lleno):

```text
cerrar el UART_TX pendiente; escribir STATS y PINS; M.reachedNs = now; M.endReason = …; M.state = 1
InterlockedExchange64(M.doneSeq, k); si W.worldSleeping: SetEvent(eventWorld)
esperar (condición: W.runSeq == k+1 o cierre pedido; sin dormir si W.flags.SPIN)
M.state = 2; k = k+1; leer W.targetNs (comprobar > reachedNs y múltiplo de 2^shift; si no, state=5/errorCode 3)
leer los registros W2M nuevos y publicar M.w2mTail
```

En `stop_apply(now)`: aplicar todas las entradas con sello ≤ `now`; fijar la parada en el sello de la siguiente entrada, o en `targetNs` si no hay más (o antes, si M2W no tiene sitio para un registro de 4096 B más su `PAD`).

**Pausa:** el mundo no suelta la siguiente corrida y el micro duerme en su evento (sin `SPIN`). **Depurador (F3):** si gdb para la vCPU, no llega a la barrera; el módulo pone `state` = 3 y el mundo congela todo sin dar el micro por colgado.

##### Llamadas síncronas (I²C)

lcgamboa entrega cada evento de I²C (inicio, dirección, byte escrito, byte leído, fin) de forma síncrona, desde el hilo de la vCPU y con el BQL tomado, y espera la respuesta en el acto. El dispositivo vive en Unicomp, así que cada evento es una **llamada**: el micro pide y espera, y el mundo, que en la fase M solo espera, la atiende.

**`CALL_REQ`** (módulo): `+0x00 u64 seq` (+1 por llamada), `+0x08 u64 t` (sello), `+0x10 u32 kind`, `+0x14 u32 a`, `+0x18 u32 b`.
**`CALL_RSP`** (mundo): `+0x00 u64 seq` (eco de la atendida), `+0x08 u32 status` (0 atendida, 1 `kind` desconocido), `+0x0C u32 value`.

- El micro escribe la petición y hace `InterlockedExchange64(REQ.seq, n)`. Si el mundo duerme, le señala su evento. Espera (breve y evento) a `RSP.seq == n` y usa `value`.
- El mundo responde con `Interlocked.Exchange(RSP.seq, n)` y despierta al micro si duerme.
- Si la fase M anterior tuvo llamadas, el mundo hace espera activa toda la fase siguiente: una transacción del AHT20 son unas 10 llamadas, y a 17–19 µs por evento no se paga.

| `kind` | `a` | `b` | `value` |
|---|---|---|---|
| 1 `I2C` | bits 0–7 bus (0–1), bits 8–15 dirección de 7 bits, bits 16–23 evento de QEMU: 0 `START_RECV` (el maestro va a leer), 1 `START_SEND` (va a escribir), 3 `FINISH`, 4 `NACK` (el maestro no reconoce el último byte leído), 5 byte escrito, 6 byte pedido | con 5, el byte | con 0, 1 y 5: 0 ACK, 1 NACK. Con 6: el byte (0–255). Con 3 y 4: 0 |
| 2 `SPI` | reservado para F4 (`picsimlab_spi_event`) | | |

- Ejemplo: `START_SEND` a 0x38 en el bus 0, `a = 0x00013800`; el AHT20 presente responde 0.
- **El inicio repetido** llega como otro `START_*` sin `FINISH` en medio, y así se le pasa al dispositivo.
- **La comprobación eléctrica** del §2.3 (pull-ups, alimentación, dos direcciones iguales, niveles) la hace el mundo en cada `START_*`, con el estado del circuito interpolado en `t`. Si falla, NACK (y 0xFF en las lecturas siguientes de esa transacción), con un aviso que nombra la causa.
- **Tiempo del dispositivo.** La cara digital de un `IDeviceModel` trabaja en el tiempo del micro (el `t` de la llamada), aunque el mundo ya esté en `T_w`: el tiempo de conversión del AHT20 (80 ms) se cuenta desde el `t` del comando. Lo que una llamada cambia hacia el circuito (p. ej. un PCA9685 que cambia una salida) se agenda en `t + L`, como cualquier salida del micro.
- **Simplificaciones declaradas:** la transacción dura 0 ns de tiempo virtual (QEMU no modela la velocidad del bus: un firmware ve `Wire` más rápido que en la placa); el osciloscopio no ve los bits de SDA y SCL; dos micros en el mismo bus I²C no se emulan (la validación del montaje lo dice).

##### Dueños de cada campo

| Qué | Escribe | Cuándo |
|---|---|---|
| `HDR` entero | Unicomp | una vez, antes de `open` |
| `CTRL_W.runSeq`, `targetNs`, `flags` | hilo del mundo | en la fase W; `runSeq` lo último |
| `CTRL_W.w2mHead` | hilo del mundo | al terminar de escribir W2M |
| `CTRL_W.m2wTail` | hilo del mundo | al consumir M2W |
| `CTRL_W.worldSleeping` | hilo del mundo | al dormir y al despertar |
| `CTRL_M.doneSeq`, `reachedNs`, `endReason`, `state`, `errorCode` | vCPU del módulo | en `stop_wait`; `doneSeq` lo último |
| `CTRL_M.m2wHead` | vCPU | al publicar registros (como mucho en cada `stop_wait`) |
| `CTRL_M.w2mTail` | vCPU | tras leer W2M al empezar la corrida |
| `CTRL_M.microSleeping` | vCPU | al dormir y al despertar |
| `CTRL_M.heartbeat` | hilo de control del módulo | cada 100 ms |
| `CTRL_M.state` = 3 o 4 | hilo de control | depurador (F3) y cierre |
| `CALL_REQ` | vCPU | en la retrollamada de E/S; `seq` lo último |
| `CALL_RSP` | hilo del mundo | al atender; `seq` lo último |
| `STATS`, `PINS` | vCPU | antes de publicar `doneSeq` |
| `ANALOG` | hilo del mundo | en la fase W, antes de `runSeq` |
| registros de W2M | hilo del mundo | en la fase W |
| registros de M2W | vCPU | durante la fase M |

Ningún otro hilo escribe en la región. Leer un campo del otro lado fuera de su momento es legal, pero solo vale lo publicado antes de la última secuencia.

##### Versiones

- **Protocolo de control:** el de Rodaje, versión 1.
- **Región:** `layoutMajor.layoutMinor`.
  - Una versión menor **solo añade**: tipos de registro, bits de `flags` o campos en zona reservada (que valía 0).
  - Unicomp usa como mucho el menor que dijo el módulo en `open`.
  - El módulo rechaza un menor de la región más alto que el suyo.
  - Cambiar un desplazamiento, un tamaño fijo o un significado sube el mayor.
- **Ganchos:** `UnicompHooks.size` dentro del fork. El módulo y su DLL van siempre juntos en la misma carpeta, y `patches` del resultado de `open` dice con qué parches se compiló.

##### Reparto de las pruebas de conformidad

Los dos lados deben poder trabajar sin el otro:

- **C#:** un micro falso en proceso que implementa este mismo protocolo sobre un `byte[]` (F1.1), con las pruebas de flancos con sello, determinismo en diez corridas, corte anticipado, llamada síncrona, modo fino y los vectores de arriba.
- **C:** `tools\qemu-anfitrion\mundo-prueba.c`, un «mundo» mínimo que hace de editor: crea la tubería, la región y los eventos, abre el módulo, saluda, llama a `open`, suelta corridas con entradas guionadas y comprueba las salidas. Lleva las medidas de §2.4.3 y los mismos vectores.
- **Juntos:** `EstacionFirmwareTests` (F1.3).

#### 2.4.7 (e) La frontera de pines eléctrica

Lo eléctrico lo calcula el mundo (MNA) con lo que dicen `PIN_STATE` y `PWM`; lo del chip (eFuse, registros, tablas del ADC) lo calcula el módulo. Datos: hoja del ESP32 v5.3 (`D:\cosas uni\Sensores\estacion_meteorologica\datasheets\ESP32.pdf`), Tabla 5-3 (p. 52) y la lista de intensidades de salida del Apéndice A.

**Referencias.** `VDD` = tensión del pin de 3V3 del micro menos la de su GND en el MNA, en cada paso. Si baja, bajan las salidas y los umbrales.

**Salida (modo 1, o 2 con push-pull): fuente Thevenin.** Nivel alto: `VDD` detrás de `R_alto[intensidad]`. Nivel bajo: GND detrás de `R_bajo[intensidad]`.

| Intensidad (`FUN_DRV`) | Corriente nominal | `R_alto` | `R_bajo` |
|---|---|---|---|
| 0 | ~5 mA | 132 Ω | 141 Ω |
| 1 | ~10 mA | 66 Ω | 70,7 Ω |
| 2 (por omisión) | ~20 mA | 33 Ω | 35,4 Ω |
| 3 | ~40 mA | 16,5 Ω | 17,7 Ω |

- **De dónde salen:** con intensidad 3, `VOH ≥ 0,8·VDD` a `IOH` = 40 mA da (3,3 − 2,64)/0,040 = 16,5 Ω, y `VOL` = 0,495 V a `IOL` = 28 mA da 17,7 Ω. Cada nivel menor dobla la resistencia, como la lista de intensidades (5/10/20/40 mA).
- **Simplificación declarada:** es lineal. El pad real limita su corriente, así que en un corto el MNA da más corriente que la placa (100 mA con intensidad 2); el aviso de > 40 mA de `PartFailures` (D-013) sale igual.
- Las cifras van a la tarjeta de la placa como `logic.driveOhms: { "high": [132, 66, 33, 16.5], "low": [141, 70.7, 35.4, 17.7] }`.

**Drenador abierto** (bit 10, o I²C en modo 2): con nivel 0, GND detrás de `R_bajo`; con nivel 1, alta impedancia.

**PWM** (modo 2 con una señal de LEDC): por omisión, el valor medio: Thevenin con `d·V_alta + (1−d)·V_baja` y `d·R_alto + (1−d)·R_bajo`, con `d = highPs/periodPs`. En modo «conmutado» (§2.3), los flancos al paso del MNA. Un cambio de ciclo entra en el siguiente borde de periodo, como el LEDC real (**verificar** `duty_start` en el TRM).

**Entrada (modo 0) y alta impedancia:**

- 10 GΩ a GND (`McuInputs`, como hoy);
- pull-up de 45 kΩ a `VDD` si el bit 12 está puesto, y pull-down de 45 kΩ a GND si está el 13 (Tabla 5-3: `RPU` = `RPD` = 45 kΩ típicos);
- **G34–G39 no tienen pull-ups ni pull-downs** (solo entrada): el mundo ignora esos bits y avisa una vez («G34–G39 no tienen pull-up interno»);
- se ignoran la fuga (50 nA) y la capacidad del pin (2 pF), declarado.

Los pulls siguen activos con el pin en salida (como en el chip): van en paralelo con la fuente Thevenin. En modo 3 (analógico), alta impedancia con los pulls que diga `PIN_STATE`.

**Cambiar de modo, de nivel o de pulls** reestampa el MNA desde el instante `s + L`. Unicomp calcula el estado de **todos** los GPIO que existen, estén conectados o no: un pin suelto con pull-up debe leer 1.

**Del voltaje al nivel lógico** (lo que va en `PIN_LEVEL`), solo para pines con la entrada habilitada (bit 14):

- **Umbrales con histéresis:** sube a 1 cuando `V > 0,75·VDD` (`VIH`) y baja a 0 cuando `V < 0,25·VDD` (`VIL`); en medio conserva el nivel. En `t` = 0, sin historia: 1 si `V ≥ 0,5·VDD`.
- **Sello:** el cruce del umbral interpolado en el paso del MNA, `s = t_i + h·(V_umbral − V_i)/(V_{i+1} − V_i)`, redondeado hacia abajo al ns. Si el nodo lo conmuta un dispositivo con salida digital agendada (el comparador del KY-024, un sensor de pulsos) y el camino hasta el pin no tiene capacidades, el sello es el del dispositivo, exacto.
- **Un pin al aire** (solo los 10 GΩ) da 0 V y lee 0, con el aviso «entrada al aire» en el inspector.

**Pines especiales:**

- **G6–G11** (flash): no existen para el montaje; conectarlos da aviso.
- **G1 y G3** (UART0 al puente USB de la placa): conectarlos a otra cosa da aviso.
- **Arranque:** G0, G2, G4, G5, G12 y G15 se leen en `t` = 0 (corrida 1).
- **EN** es una red del montaje: su nivel lógico va como `EN_LEVEL`.
- **Alimentación:** por debajo de 3,0 V de `VDD`, aviso «fuera de la hoja» (Tabla 5-2). Por debajo del umbral del detector de caída del IDF (**verificar** el valor por omisión del núcleo 3.3.12), el mundo baja EN.

**ADC con la calibración por eFuse.** Reparto: el mundo da la tensión (pista `ANALOG`) y el módulo hace la cuenta que el firmware lee.

1. **Conversión con sello.** El parche 0002 llama a `adc_convert(unit, channel, atten, now)` en la escritura que arranca la conversión (`SENS_MEAS1_START_SAR` o `SENS_MEAS2_START_SAR`; **verificar** los bits con el TRM), y guarda el resultado en `ADC_values`. Las lecturas del registro devuelven ese valor, así que una conversión es un solo instante y una sola cuenta, aunque el IDF lea el registro dos veces. La atenuación sale de `SENS_SAR_ATTEN1/2` (2 bits por canal), que el parche empieza a guardar.
2. **La tabla.** El IDF del firmware convierte la cuenta a mV con los coeficientes del eFuse. El módulo no imita esa fórmula: **la mide**. `tools\qemu-anfitrion\barrido_adc\barrido_adc.ino` recorre, para ADC1 y ADC2 y las cuatro atenuaciones, las 4096 cuentas: el módulo en modo barrido devuelve la cuenta siguiente en cada conversión y el firmware imprime `analogReadMilliVolts`. Sale `native\unicomp-mcu-esp32\adc-esp32-vref1100.csv` (columnas `raw`, `adc1_a0`…`adc1_a3`, `adc2_a0`…`adc2_a3`; texto para que se revise en un diff), con el núcleo y el Vref en la cabecera. Como comprobación, con ADC1 a 11 dB debe reproducir los cuatro puntos de F0 (100 → 223, 1500 → 1350, 1900 → 1673, 2000 → 1753 mV), que cuadran con `mV = ((52 798·raw + 32 768) >> 16) + 142` (ajuste lineal del IDF con Vref = 1100 mV). Si el IDF corrige por tabla por encima de raw 2880 (~2,46 V), la tabla medida ya lo lleva. Se regenera al cambiar de núcleo esp32.
3. **La inversa.** Con `V` = tensión interpolada en `now` (en mV, en doble precisión) y la columna `T` de esa unidad y atenuación:
   - se juntan las cuentas que dan el mismo mV en un punto (mV, media de esas cuentas);
   - `x` = interpolación lineal de `V` entre puntos consecutivos; si `V` queda por debajo del primero, 0; por encima del último, 4095;
   - la cuenta es `raw = clamp(round_half_even(x + σ·z), 0, 4095)`, con `z` normal estándar.
   Así `analogReadMilliVolts` devuelve la tensión del pin a ±1 mV sin ruido, y `analogRead` da la cuenta cruda que daría un chip con ese Vref (con su desplazamiento: un firmware que hace `raw·3,3/4095` se equivoca, como en la placa).
4. **Ruido.** σ = `adcNoiseCounts`, **0 por omisión** hasta medirlo en la placa de Daniel (F1.3: 1000 lecturas de un divisor fijo). `z` sale de xoshiro256\*\* sembrado con splitmix64(`seed`), por Box-Muller en doble. Es determinista con la misma semilla y el mismo orden de conversiones.
5. **Al aire** (`INT32_MIN`): cuenta uniforme en 0–4095 del mismo generador y un `NOTICE` 1, una vez por pin.
6. **ADC2 con Wi-Fi.** En la placa falla; el emulador lee igual (simplificación declarada). El aviso lo da la tarjeta de la placa (§2.7). La no linealidad del chip real fuera de 0,15–2,45 V no se modela en F1: el mismo punto queda como tabla opcional por atenuación en la tarjeta, cuando haya medidas.

**Pruebas de la frontera:**

- en el módulo, con `mundo-prueba`: de 150 a 2450 mV en pasos de 1 mV, `|T[raw(V)] − V| ≤ 1 mV` en las ocho columnas utilizables;
- en Unicomp: `EstacionFirmwareTests` del §9.2, F1.3 (±0,2 °C a 10, 25 y 60 °C; G35 da 3,30 V ± 10 mV);
- G4 con `INPUT_PULLUP` y sin red lee 1;
- `digitalWrite(4,1); digitalRead(4)` da 1 en la lectura inmediata;
- un LED en G2 con 220 Ω e intensidad 2 consume la corriente que da el MNA con 33 Ω.

#### 2.4.8 Reparto de F1 entre los dos implementadores

| Tarea | Lado C# | Lado C/QEMU |
|---|---|---|
| F1.1 | `Unicomp.Core.Cosim`: constantes del mapa (una prueba contra las tablas y los vectores de §2.4.6), anillos sobre `Span<byte>`, barrera y llamadas detrás de una interfaz de transporte, coordinador con fases W/M y retraso `L`, escalera del modo fino, micro falso en proceso; mide la barrera a 2, 5, 10, 20 y 50 µs | Parche 0001, script, `mundo-prueba.c`; medidas del §2.4.3 |
| F1.2 | Transporte de Windows en la App: región con `ModuleClient.CreateRegion`, eventos `Local\…`, `ModuleProcess` y Job Object, búsqueda del módulo y la entrada de Preferencias, vigilancia | Módulo: control por la tubería (`open`, `shutdown`, `log`), región, ganchos, eFuse, línea de QEMU; parche 0002 sin el ADC |
| F1.3 | Frontera eléctrica (§2.4.7) en el MNA, pista analógica, flancos con sello | ADC del parche 0002, `barrido_adc`, tabla, inversa y ruido |
| F1.4 | Llamadas I²C con la comprobación eléctrica; AHT20 y BMP280 por descriptor | Gancho de `picsimlab_i2c_event` a `CALL_REQ` |
| F1.5–F1.8 | Como el §9.2 | Parche 0003 (Wi-Fi) para F1.6 |

El Core no lleva nada de Windows (D-017): la lógica de anillos, barrera y coordinador trabaja sobre memoria y una interfaz de transporte; la región con nombre, los eventos y el proceso van en la App.

#### 2.4.9 Lo que queda abierto

- Las cifras del corte en el hilo de la vCPU y de la espera activa (§2.4.3): medidas en F1.2 (≈ 5 µs el corte solo y 4,5 µs con la barrera activa a 2 µs; «Resultado de F1.2, lado C», al final). No bajan de 3 µs: el 1-Wire irá con respuesta agendada en el módulo (F4).
- Los detalles del fork marcados **(verificar)**: los bits de `SENS_*`, `rand()` en los modelos, `can_do_io` en la parada, `duty_start` del LEDC, el umbral de caída del IDF y el formato de `GPIO_STRAP_REG`.
- La holgura de cada dispositivo con lazo rápido (F4) y, si hace falta, la respuesta agendada del 1-Wire en el módulo.
- El ruido real del ADC y la no linealidad del chip real: hacen falta medidas en la placa de Daniel.
- El empaquetado como `.paquete` y su carpeta de instalación: los hace la sesión de Rodaje.

### 2.5 Wi-Fi y ESP-NOW

- **Wi-Fi hacia el PC.** Red de usuario de QEMU (SLIRP) con reenvío de puertos: el `WiFiServer` de la estación en el 3333 queda en `127.0.0.1:<puerto libre>` del PC, y un navegador o el programa del alumno se conectan. El modo punto de acceso funciona [F1]; para el modo estación el SSID y la contraseña los fija el montaje («red del aula»), no la lista fija de lcgamboa (parche en el fork).
- **ESP-NOW y radio entre micros.** Cada módulo usa `-nic socket` contra un **concentrador de radio** que vive en Unicomp (no la multidifusión directa entre procesos de [F1]), para que la entrega sea en tiempo virtual y con modelo de canal:
  - la trama sale con su sello y se entrega en el borde del cuanto siguiente;
  - pérdidas por distancia entre las antenas del 3D (modelo log-distancia, RSSI que el firmware lee), paredes como atenuación fija por material **(simplificación declarada)**;
  - MAC única por micro en su eFuse [F1].
- **nRF24 (E01-ML01DP5)**: es un dispositivo SPI con su mapa de registros (`IDeviceModel` propio) que habla por el mismo concentrador en 2,4 GHz, canal y dirección de tubería; el `receptor_e01` de la estación es la prueba.
- **Internet**: apagado por defecto (un montaje no debe depender de la red); casilla «permitir salida a internet» por montaje.

### 2.6 Licencias

- QEMU es GPL-2.0 (partes GPL-2.0-only). **No puede enlazarse dentro de un programa GPLv3.** Como programa aparte que se comunica por una interfaz documentada y genérica (pines, buses, tiempos), es una obra agregada; `docs/legal.md` lo anota con la misma reserva que Rodaje hace en `protocolo-modulos.md` sobre la intimidad de la comunicación. El módulo propio (`native\unicomp-mcu-esp32`) se licencia GPL-2.0-or-later para poder enlazar QEMU.
- simavr (GPL-3.0) solo en pruebas; avr8js y rp2040js (MIT) solo como referencia y oráculo, sin copiar código (regla de código propio).
- Renode (MIT) por proceso.
- `arduino-cli` (GPL-3.0) [F15], `arduino-language-server` (AGPL-3.0) [F15] y `clangd` (Apache-2.0 con excepción LLVM) por proceso, descargados en el paquete de la cadena (§3.3), con su licencia.
- Núcleos de Arduino y bibliotecas: los baja `arduino-cli` desde sus índices; Unicomp no los redistribuye.

### 2.7 La tarjeta de capacidades por placa

`catalogo.json` v3 gana un bloque `mcu` por placa (de `build\electrico.json`, como `params` hoy), y el inspector la enseña como una ficha («Tarjeta de la placa»):

```json
"mcu": {
  "chip": "ESP32-D0WD-V3", "cores": 2, "clockMHz": 240, "flashMB": 4, "sramKB": 520, "psramMB": 0,
  "engine": { "kind": "qemu-esp32", "machine": "esp32", "fqbn": "esp32:esp32:nodemcu-32s", "micropython": "ESP32_GENERIC" },
  "logic": { "vdd": 3.3, "vih": 0.75, "vil": 0.25, "pinMaxMa": 40, "pinTotalMa": 1200, "pullOhms": 45000 },
  "adc": { "bits": 12, "units": [ { "id": "ADC1", "pins": ["G32","G33","G34","G35","G36","G39"] },
                                  { "id": "ADC2", "pins": ["G0","G2","G4","G12","G13","G14","G15","G25","G26","G27"], "conflict": "wifi" } ],
           "atten": [ { "db": 11, "min": 0.15, "max": 2.45, "curve": "esp32-11db" } ], "noiseCounts": 8 },
  "pwm": { "kind": "ledc", "channels": 16, "maxBits": 20, "rule": "freq * 2^bits <= 80e6" },
  "buses": { "i2c": 2, "spi": 2, "uart": 3, "i2s": 2, "can": 1, "oneWire": "bitbang" },
  "radio": { "wifi": true, "espNow": true, "ble": false },
  "pins": { "G34": { "inputOnly": true }, "G12": { "strap": "flash-voltage" }, "G6": { "flash": true } },
  "notEmulated": [ "dac", "touch", "ble", "hall-interno" ]
}
```

- **Lo que hace con ella Unicomp:**
  - el autocompletado del IDE sabe qué pines hay;
  - los avisos: `analogRead` en un pin de ADC2 con Wi-Fi activo («ADC2 no lee con Wi-Fi encendido: use G32–G39»), salida en G34–G39 (solo entrada), pin de arranque (G12 alto: arranca a 1,8 V la flash), pines de la flash (G6–G11), suma de corrientes, frecuencia y resolución de LEDC imposibles, más memoria de la que hay (del informe de `arduino-cli`);
  - lo no emulado sale en gris en la ficha y con aviso si el firmware lo usa.
- **Memoria y límites**: el tamaño del sketch y de las globales (`compilacion.txt` de la estación: 962 356 B de 1 310 720) va a la barra del IDE con colores, como el Arduino IDE.

## 3. El IDE dentro de la app

### 3.1 Dónde vive

Una pestaña nueva **«Código» (Ctrl+4)** al lado de Montaje, Esquema y Mecánica, con un panel por micro del montaje (pestañas U1, U2) y un modo dividido (Código más Montaje) para ver el circuito mientras corre. Doble clic en un micro del 3D abre su código. Cada micro tiene su **proyecto**: carpeta de sketch dentro del `.unicomp` (`codigo/U1/estacion_meteo/…`) o enlazada a una carpeta del disco (la de Daniel en `D:\cosas uni\…`, sin copiarla), con la placa (FQBN), el lenguaje y las opciones de compilación.

### 3.2 El editor de código

| Opción | A favor | En contra | Veredicto |
|---|---|---|---|
| **Monaco por WebView2** (el editor de VS Code; lo usa el Arduino IDE 2 por Eclipse Theia [F16]) | El mejor editor que hay, gratis | Exige el runtime de WebView2: AtlasOS lo quita (la máquina de Daniel usa AtlasOS) y el runtime fijo pesa 370 MB (`plan.md`); dos mundos de interfaz (temas, atajos y accesibilidad por duplicado); Rodaje lo evitó | Descartado |
| **Scintilla** (Notepad++, SciTE) como ventana hija Win32, o su adaptación a WinUI (WinUIEdit) [F17] | Maduro (25 años), Lexilla resalta C++ y Python, IME | La ventana hija tapa lo que WinUI dibuje encima (diálogos de contenido, la InfoBar, el autocompletado y los valores en línea con el tema de la app); WinUIEdit se declara «no listo para producción» [F17]; accesibilidad limitada | Plan B si F2 se desborda |
| AvalonEdit, otros de WPF | Maduros | WPF, no WinUI 3, y reflexión | Descartado |
| **Control propio** (`CodeEditor`) sobre DirectWrite en el árbol XAML | Mismo tema en caliente, atajos por id, acabado y accesibilidad que el resto; AOT limpio; nada tapa nada; la inteligencia viene del LSP, así que el control solo edita y pinta | Es el trabajo más largo del IDE (≈ 2,5 semanas) | **Elegido** |

**Lo que hace el control propio** (`Views/Code/CodeEditor`, núcleo de texto en Core con pruebas):

- **Texto:** tabla de piezas con deshacer por grupos; codificación UTF-8 y finales CRLF/LF como venga el archivo.
- **Pintado:**
  - líneas con DirectWrite, virtualizado por línea visible;
  - margen con números, puntos de parada y plegado;
  - minimapa y guías de sangría;
  - subrayado ondulado de errores y advertencias;
  - resalte por tokens semánticos del LSP, más un léxico propio rápido de C++ y Python para el primer pintado.
- **Edición:**
  - multicursor y selección en columna;
  - buscar y reemplazar con expresiones regulares, en el archivo y en el proyecto;
  - ir a la definición, renombrar, formatear (`clang-format`), comentar y pliegues.
- **IME y accesibilidad:** IME por `CoreTextEditContext` (Text Services Framework); UI Automation con `ITextProvider` para Narrador.
- **Rendimiento:** archivos de 10 000 líneas a ≥ 60 fps al desplazar, y escribir sin retraso perceptible (< 16 ms por tecla).

### 3.3 C++ de Arduino

- **`arduino-cli`** está instalado en la máquina de Daniel dentro del Arduino IDE: `C:\Program Files\Arduino IDE\resources\app\lib\backend\resources\arduino-cli.exe` (versión 1.6.0, 10-nov-2026), junto a `arduino-language-server.exe`, `clangd.exe` y `clang-format.exe`. Los núcleos están en `%LOCALAPPDATA%\Arduino15\packages` (esp32 3.3.12, más `arduino`). La estación se compiló con esa cadena (`compilacion.txt`).
- **Paquete descargable de la cadena**, `unicomp-cadena-arduino` (`"kind": "module"`, `"protocol": 0`, como los codificadores GPL de Rodaje): `arduino-cli`, `arduino-language-server`, `clangd` y `clang-format` (≈ 90 MB descomprimidos, medidos aquí).
  - Los núcleos los baja `arduino-cli core install` a una carpeta de datos propia (`--config-file` de Unicomp, `%LOCALAPPDATA%\Unicomp\arduino`). Lo que usa el ESP32 clásico, medido aquí, ronda **1,85 GB** instalado: compilador Xtensa 1,4 GB, bibliotecas precompiladas 179 MB, núcleo 78 MB, `esptool` 63 MB y `xtensa-esp-elf-gdb` 126 MB (las del S3, 323 MB más). El núcleo 3.x baja además el compilador RISC-V (2,4 GB) y las bibliotecas de C3, C5, C6, H2 y P4 (≈ 250 MB cada una), que el ESP32 clásico no usa (**verificar** si se pueden omitir).
  - Si ya hay una instalación del Arduino IDE, la app lo detecta y ofrece **reutilizarla** (sus `Arduino15` y su carpeta de bibliotecas), sin bajar nada.
- **Compilar** (Ctrl+R, como el Arduino IDE): `arduino-cli compile --fqbn … --output-dir … --warnings all --build-property compiler.cpp.extra_flags=-fdiagnostics-format=json`.
  - Los diagnósticos JSON de GCC van al editor como subrayados y a la lista de problemas. Las líneas ya apuntan al `.ino` original por las directivas `#line` del preprocesado de Arduino.
  - El tamaño del programa sale de la tarjeta (§2.7).
  - Compilación incremental por la caché de `arduino-cli`.
- **Autocompletado y errores mientras se escribe:** `arduino-language-server` (que arranca `clangd`) por LSP sobre stdio, como el Arduino IDE 2 [F16][F15]. El control pide `completion`, `hover`, `signatureHelp`, `definition`, `references`, `rename`, `semanticTokens` y `publishDiagnostics`.
- **Bibliotecas:** el gestor (buscar, instalar versión, actualizar, ejemplos) es una página propia sobre `arduino-cli lib search/install/list` en JSON. Las del proyecto quedan anotadas con su versión en el proyecto (`sketch.yaml`, que `arduino-cli` entiende) para que otro alumno compile igual. La estación usa RF24 1.6.2.
- **Subir:**
  - al **micro emulado**: compilar → unir imagen → reiniciar el módulo con la flash nueva (en < 2 s tras compilar);
  - al **micro real**: `arduino-cli board list` para el puerto, `upload -p COMx` con barra de avance, y el aviso de «mantenga pulsado BOOT» si se queda en `Connecting...` (`FIRMWARE.md`).

### 3.4 MicroPython (Thonny)

- **Intérprete:** el firmware oficial de MicroPython para la placa (paquete descargable por placa, con su licencia MIT), cargado en el micro emulado o grabado en el real (`esptool` del núcleo).
- **REPL:** una consola con historial, autocompletado del propio REPL (tabulador), Ctrl+C para interrumpir y Ctrl+D para reiniciar en blando.
- **Archivos:** el panel «Archivos del micro» (como Thonny) sube y baja `main.py`, `boot.py` y bibliotecas por el **REPL en crudo** (Ctrl+A, modo pegar), con un cliente propio en C# del protocolo que usan `mpremote` y Thonny. Lo mismo vale para la placa real por su puerto serie. Ejecutar (F5) manda el archivo abierto sin guardarlo en la flash.
- **Editor:**
  - resaltado propio;
  - autocompletado y errores por **`jedi-language-server`** con un Python embebido (paquete descargable, ≈ 15 MB **(medir)**) y los *stubs* de MicroPython por placa (`machine`, `network`, `espnow`);
  - **Ruff** (MIT, un solo ejecutable) para el estilo.
  - **(Verificar en F7** la calidad del autocompletado con los *stubs*; si no alcanza, `basedpyright`, que exige Node.)
- **Depurar:** sin gdb (es un intérprete); puntos de parada por `sys.settrace`, como Thonny, cuando el puerto lo admita **(verificar en el ESP32)**; si no, paso a paso por líneas con el REPL.

### 3.5 Monitor y trazador serie

- **Monitor:** velocidad, fin de línea, marcas de tiempo (virtuales, no de pared), filtro, buscar, guardar a archivo y enviar texto o bytes en hexadecimal. Una pestaña por micro.
- **Trazador:** el mismo formato que el del Arduino IDE (`valor`, `nombre:valor`, separados por comas o tabuladores), hasta 8 series con escala automática, pausa y CSV. Se pinta con el código del osciloscopio que ya existe (`ScopeTrace`). El firmware de la estación imprime sus tramas y se trazan solas.
- **Hacia fuera:** el UART del micro emulado también está en un socket TCP local, así que pyserial (`serial_for_url("socket://127.0.0.1:4001")`), Thonny o PuTTY lo abren sin puerto COM virtual (un controlador de puerto COM virtual exige un controlador de núcleo firmado: fuera).

### 3.6 Depurador

- **ESP32:** el gdbstub de QEMU (`-s`) más `xtensa-esp-elf-gdb`, que viene con el núcleo esp32 (`packages\esp32\tools\xtensa-esp-elf-gdb`). Unicomp habla **GDB/MI** con él (propio, sin DAP), con el ELF que deja `arduino-cli compile` con símbolos (`-Og` en el perfil «Depurar»).
- **AVR y RP2040 (núcleos propios):** un gdbstub propio en el núcleo (protocolo remoto de GDB) con `avr-gdb` y `arm-none-eabi-gdb` de sus núcleos de Arduino. **STM32:** el gdbstub de Renode.
- **Lo que ofrece:**
  - puntos de parada en el margen, condicionales y con contador;
  - paso a paso por encima, por dentro y hacia fuera;
  - ejecutar hasta el cursor;
  - pila de llamadas por hilo de FreeRTOS **(verificar con el GDB de Espressif)**;
  - variables locales y globales con su tipo, expresiones vigiladas, registros, memoria en hexadecimal y periféricos (los registros de GPIO y LEDC con sus campos, por SVD de Espressif);
  - valores en línea dentro del editor mientras está parado.
- **Lo propio de Unicomp:** al pararse el micro **se para el mundo** (§2.4), así que se puede mirar el multímetro, el osciloscopio y el 3D en el instante exacto del punto de parada. Y un **punto de parada por pin**: «parar cuando G27 baje».
- **Placa real:** depuración por JTAG (OpenOCD, en el núcleo) queda en Después; subir sí, depurar no.

### 3.7 Otros lenguajes después

Por orden de interés en el aula, y solo si un curso lo pide: **ESP-IDF en C** (CMake con `idf.py`, misma imagen, mismo emulador), **CircuitPython** (RP2040, igual que MicroPython), **Rust** (`esp-hal`, con `cargo` del sistema), **Lua** (NodeMCU). Cada uno entra como una «cadena» (`ILanguageToolchain`: compilar o preparar, imagen, servidor LSP, depurador) sin tocar el resto.

### 3.8 Pruebas del firmware

Como todo es determinista (§2.4), un montaje puede llevar **escenarios**: estímulos con tiempo («a 2 s la NTC pasa a 40 °C», «el viento sube a 150 km/h») y aserciones sobre el serie o sobre pines («antes de 3 s el serie imprime `T=40.0±0.3`»). Corren de fondo sin interfaz (`Unicomp.exe --escenario`), sirven a las pruebas de Unicomp y al alumno para su informe («esperado contra medido»).

## 4. Comportamientos abiertos y extensibles

### 4.1 Lo que hay y lo que falta

Hoy los behaviors son clases de C# cableadas (`ModuleBehaviors.Create` por la etiqueta `behavior` de `electrico.json`, `modelos.md`), todas eléctricas (estampan en el MNA). Falta el lado **digital** (registros, buses), el **físico** (par, posición, luz, distancia) y el **visual** (animación, pantalla).

### 4.2 Un modelo de dispositivo en cuatro caras

```csharp
public interface IDeviceModel                      // Core, sin WinUI; versión de la interfaz: 1
{
    DeviceInfo Info { get; }                       // id, versión, pines que usa y sus papeles
    void Attach(IDeviceHost host);                 // tiempo, agenda de eventos, parámetros, semilla, registro
    // Eléctrica: lo de hoy (Element del MNA); opcional
    Element? Electrical(ElementContext ctx);
    // Digital: pines con sello y buses por transacción; todo opcional
    void OnPin(PinEvent e);  void OnPwm(PwmDescriptor d);
    I2cResponse OnI2c(I2cTransaction t);  byte OnSpi(byte mosi);  void OnUart(ReadOnlySpan<byte> b);  OneWireResponse OnOneWire(OneWireSlot s);
    // Física: actuadores y sensores contra el mundo (§5)
    void Physics(PhysicsContext ctx, double dt);
    // Visual: estado que el 3D pinta (ángulo del eje, texto de la pantalla, píxeles)
    DeviceVisual Visual { get; }
    // Estado para la pestaña del componente y para guardar o deshacer
    DeviceState Snapshot();  void Restore(DeviceState s);
}
```

- Un dispositivo implementa solo las caras que necesita: el servo usa eléctrica (consumo según par), digital (PWM), física (par contra el eje) y visual (giro del brazo); el AHT20 usa eléctrica (consumo y pull-ups, el `module-load` de hoy) y digital (I²C).
- El **coordinador** llama a cada cara en su momento del cuanto (§2.4) y siempre en el mismo orden (por referencia), para que sea determinista.
- Las magnitudes físicas que un sensor lee salen del mundo (temperatura y luz del estímulo de hoy, distancia por rayo en la física, aceleración del cuerpo al que va pegado) y se pueden fijar a mano en la pestaña (§4.4), como el `Stimulus` de D-011.

### 4.3 Tres maneras de escribir uno

| Nivel | Para qué | Cómo | Aislamiento | AOT |
|---|---|---|---|---|
| **1. Propio en C#** | Los del catálogo oficial y todo lo que toca el MNA o la física con fineza (servo, paso a paso, PCA9685, motores) | Clase en `Unicomp.Core.Devices`, compilada con la app, con sus pruebas | El de la app | Sí |
| **2. Descriptor** (`device.json`) | Sensores y periféricos por registros (el 70 % de los I²C y SPI): AHT20, BMP280, MPU6050, PCF8574, DS3231 | JSON validado: pines, dirección (con el pin que la cambia), **mapa de registros** (dirección, ancho, reinicio, R/W/W1C, campos), **valores ligados** a magnitudes con fórmulas (`raw = (T + 45) / 175 * 2^20`), autoincremento, tiempos de conversión y la bandera de ocupado, comandos (`0xAC` mide), animaciones (`"servoArm": "angle"`) | Es dato, no código: entra en un **paquete de contenido** como hoy los de Rodaje | Sí: evaluador propio de expresiones (el de las variables del CAD, `diseno-cad.md` §4.4) |
| **3. WebAssembly** | Lo que no cabe en un descriptor y viene de terceros o del alumno: el VL53L0X (su firmware de rango por API de ST), un GPS NMEA, un controlador de pantalla raro | Un módulo `.wasm` que exporta la **ABI de dispositivo v1** (`dev_init`, `dev_pin`, `dev_i2c`, `dev_spi`, `dev_tick`…) y llama solo a lo que el anfitrión le da (`host_time`, `host_schedule`, `host_set_pin`, `host_param`, `host_log`, `host_framebuffer`). Se escribe en C, Rust, Zig o AssemblyScript, como los chips propios de Wokwi, que se hacen en C compilado a Wasm con API de pines, I²C, SPI, UART, tiempo, atributos y framebuffer [F18] | Memoria aislada, sin sistema de archivos ni red (sin WASI), **combustible** por llamada (un bucle infinito se corta y el dispositivo queda en rojo), determinista (NaN canónicos) | Sí: **Wasmtime** por su API C (`wasmtime.h`) con `LibraryImport` propio; no `wasmtime-dotnet` (sin AOT confirmado) [F19] |

- **C# compilado en caliente no es posible** con Native AOT: no hay JIT que cargue el ensamblado que Roslyn produciría. Un C# de terceros tendría que compilarse a Wasm (`componentize-dotnet`, experimental) [F20]; queda como opción, no como camino.
- **Lua** (MIT, pequeño) se descartó: sin tipos, aislarlo bien exige trabajo propio, y no aporta lo que Wasm ya da (cualquier lenguaje, aislamiento y combustible).
- **Paquetes:** un dispositivo de nivel 2 o 3 va en un `.paquete` `"kind": "component"` (el `ItemKind` de P0.1) con su `device.json`, su `.wasm` si lo trae, su GLB y su ficha de catálogo. La regla de Rodaje «un paquete de contenido nunca trae código» se mantiene para los descriptores; el `.wasm` es la **única excepción**, y la cubren el aislamiento y la firma del índice (`descarga.md` de Rodaje). Los de terceros sin firmar se instalan con un aviso, como en Rodaje.
- **Versiones:** `device.json` lleva `formatVersion` y `abi` (la del Wasm). Unicomp lee todas las versiones anteriores y rechaza las nuevas con el mensaje «este componente es de una Unicomp más nueva», como `montaje.json`.

### 4.4 La pestaña del componente

Al elegir una pieza con comportamiento, el inspector gana la pestaña **«Comportamiento»**, y en la pestaña Código el componente aparece en el árbol del micro al que está conectado:

- **Sensor I²C** (AHT20, BMP280, MPU6050, VL53L0X): tabla viva del **mapa de registros**, con dirección, nombre, valor en hexadecimal y en binario por campos, la última escritura del firmware resaltada, y el **registro de transacciones** del bus (`W 0x38 [AC 33 00]`, `R 0x38 → 1C 6B …`) con su sello, filtro y exportación. Las magnitudes físicas, con su deslizador (temperatura, presión, aceleración, distancia), y la opción de **dejarlas al mundo** (la distancia del VL53L0X sale del rayo en la física).
- **Pantalla** (LCD 1602, SSD1306): la imagen que muestra, ampliada, y el estado del controlador (modo, cursor, la DDRAM y la CGRAM del HD44780; la GDDRAM y los comandos del SSD1306).
- **Actuador** (servo, paso a paso, motor): ancho de pulso o pasos recibidos, posición, par pedido contra el disponible y gráfica en el tiempo.
- **Código del comportamiento:** para los de nivel 2, el `device.json` editable con validación en vivo; para los de nivel 3, el proyecto Wasm con su compilación (si la cadena está instalada). «Duplicar como componente propio» copia uno oficial para modificarlo sin tocar el original.

### 4.5 Componentes que lo necesitan, con prioridad

Prioridad 1: lo usa una prueba de fuego. Prioridad 2: lo usa el aula seguro. Prioridad 3: después.

| Prio | Componente | Proyecto | Nivel | Caras | Notas del modelo |
|---|---|---|---|---|---|
| 1 | **AHT20 + BMP280** (`AHT20_BMP280`) | Estación | 2 | Eléctrica, digital | Registros y comandos reales; el BMP280 con su tabla de calibración (`dig_T1…`) para que la compensación del firmware dé la temperatura del estímulo |
| 1 | **Servo SG90 y MG996R** | Monedas (6) | 1 | Todas | Pulso 0,5–2,5 ms → ángulo objetivo; control PD interno con par máximo (SG90 ≈ 0,18 N·m, MG996R ≈ 0,9–1,1 N·m a 6 V **(verificar con su hoja)**) y velocidad sin carga (0,1 s/60°); banda muerta; consumo `I = I0 + kt·τ` hasta la corriente de bloqueo (0,65 / 2,5 A, `electrico.json`); sin pulso, libre o con retención según el modelo |
| 1 | **PCA9685** | Monedas | 2 (+1 para la salida) | Digital, eléctrica | Registros MODE1/MODE2, PRE_SCALE (frecuencia = 25 MHz / (4096·(pre+1))), LEDn_ON/OFF de 12 bits, `ALL_LED`, SLEEP con su espera de 500 µs; salida = descriptor PWM por canal |
| 1 | **A4988 y TMC2208** + **NEMA 17** | Monedas (2) | 1 | Todas | STEP/DIR/EN, micropasos por MS1–3 (A4988) o por pines CFG y UART (TMC2208), límite de corriente por el potenciómetro (Vref); el motor: par de retención (17HS4401: 0,4 N·m **(verificar)**), curva par-velocidad y **pérdida de pasos** si la carga pide más (se avisa); sonido de los pasos |
| 1 | **28BYJ-48 + ULN2003** | Monedas | 1 | Todas | Secuencias de 4 y 8 fases por IN1–IN4, reductora 1:64 (aprox.) |
| 1 | **Motor TT 1:48 con encoder H206** y **TB6612FNG** | Monedas (carro) | 1 | Todas | El puente H ya existe (`hbridge`); el motor DC gana su curva (§5.3) y el disco de 20 ranuras da flancos con sello al H206 |
| 1 | **VL53L0X** | Monedas (3) | 3 (Wasm propio) | Digital, física | Su API de ST escribe decenas de registros sin documentar; el modelo responde lo que la API espera y da la distancia del **rayo** en la física (cono de 25°, alcance 2 m, ruido según reflectancia del material). XSHUT para cambiar la dirección |
| 1 | **FC-51, TCRT5000** | Monedas | 1 | Eléctrica, física | Rayo corto contra la física (presencia y reflectancia), salida por comparador como el KY-024 |
| 1 | **KY-003 / KY-024 con imán** | Estación, monedas | 1 (ya existe) | + física | El campo deja de venir del estímulo en Hz y sale del **imán del cuerpo** en la física (§5.3) |
| 1 | **Pulsador, final de carrera** | Ejemplo de Daniel, monedas | 1 (ya existe) | + física | Se cierra por **contacto** (§5.3) además de con el ratón |
| 1 | **Webcam 720p y 1080p con anillo** | Monedas | 1 | Visual | Cámara virtual (§6) hacia el PC |
| 1 | **DS18B20** (falta en el catálogo) | Monitor de estrés | 1 | Eléctrica, digital | 1-Wire en modo fino (§2.4): ROM de 64 bits con CRC, *scratchpad*, conversión de 750 ms a 12 bits, alimentación parásita |
| 1 | **E01-ML01DP5 (nRF24L01+)** | Estación (opcional) | 1 | Digital, radio | Registros, FIFO, ACK automático, canal; por el concentrador de radio (§2.5) |
| 2 | **MPU6050** (`GY-521_MPU6050`) | Aula | 2 | Digital, física | Registros, escalas, DLPF, FIFO (sin el DMP); aceleración y giro del **cuerpo** al que va pegado, más ruido y sesgo |
| 2 | **LCD 1602** (paralelo e I²C con PCF8574) | Aula | 1 | Digital, visual | Controlador HD44780 completo (4 y 8 bits, CGRAM, cursor, desplazamiento) y su ROM de caracteres A00; **pinta en el 3D** sobre la cara de la pantalla del GLB (textura dinámica), con contraste por el potenciómetro V0 y luz de fondo por su corriente |
| 2 | **OLED SSD1306** | Aula | 1 | Digital, visual | I²C y SPI, modos de direccionamiento, contraste, inversión, desplazamiento; framebuffer 128×64 como **textura emisiva** en el 3D |
| 2 | **Zumbador activo y pasivo** | Aula | 1 | Eléctrica, audio | Audio real (§6.5) |
| 2 | **Micrófono** (módulo analógico tipo KY-037 o MAX9814; falta en el catálogo) | Hoja de ruta | 1 | Eléctrica, audio | Fuente de tensión con la señal (§6.5) |
| 2 | **HC-SR04** | Aula, monedas | 1 | Digital, física | Eco agendado por rayo (velocidad del sonido por temperatura) |
| 2 | **DHT11/22, DS3231, HC-SR501, joystick, teclado 4×4** | Aula | 2 o 1 | — | Del catálogo, sin modelo hoy |
| 3 | **ESP32-CAM / OV2640** | — | 1 + fork de QEMU | Visual, digital | §6.4 |
| 3 | GPS, HC-05, MAX7219, WS2812, módulos de relé por I²C | — | 2 o 3 | — | Cuando un curso los pida |

El conjunto se probará igual que hoy: teoría a mano por dispositivo (`DevicesTests`) más el **firmware real** que los usa (las bibliotecas de Arduino del fabricante corren en el micro emulado contra el modelo), que es la prueba que de verdad importa.

## 5. Física

### 5.1 El motor

| | **Jolt 5.7** [F21][F22] | Bullet 3 [F23] | PhysX 5.6 [F24] | Rapier [F25] | MuJoCo 3 [F26] |
|---|---|---|---|---|---|
| Licencia | MIT | zlib | BSD-3 (con el código GPU desde 2025) | Apache-2.0 | Apache-2.0 |
| Lenguaje y API para C# | C++; **API C `joltc` (MIT)**, usada por JoltPhysicsSharp (.NET 9 y 10) [F22] | C++; API C solo la de pybullet | C++ sin API C: envoltorio propio de cientos de funciones | Rust; sin API C oficial: envoltorio con `cbindgen` | **C nativa** |
| Determinismo | **Siempre determinista desde 5.7**; entre x64 y ARM64 en doble precisión [F21] | Local | Local; GPU no | Local, y entre plataformas con `enhanced-determinism` [F25] | Local (un hilo) |
| Mallas no convexas | Estáticas como `MeshShape`; dinámicas, convexas o compuestas | Sí | Sí (estáticas) | Sí | Por SDF o descomposición convexa [F26] |
| Mecanismos | Bisagra, deslizadera, fija, punto, **engranaje** (`GearConstraint`), **piñón y cremallera**, trayectoria; **motores** de posición y velocidad en las uniones [F21] | Bisagras y motores; sin engranaje | Articulaciones de robótica, motores | Uniones y motores | El mejor para robótica: actuadores, sensores de contacto, rango, acelerómetro |
| Mantenimiento 2026 | Muy activo (5.7.0, 14-nov); dentro de Godot | Sin versión desde ≈ 2022 [F23] | Activo, orientado a Omniverse | Activo | Activo (3.14, sep-2026) [F26] |
| Peso | **1,95 MB** (`joltc.dll` con Jolt 5.7.0, medido en F0.5) | ~3 MB | > 30 MB con GPU | ~3 MB | ~5 MB |

**Elegido: Jolt** por su API C ya hecha, MIT, determinismo garantizado, mallas estáticas no convexas (canaletas, embudos, paredes de las cintas sin descomponer) y los mecanismos que salen de las relaciones del CAD (engranaje, cremallera). MuJoCo fue el segundo: su modelo de actuadores y sensores es ideal para servos, pero las mallas no convexas dinámicas y la escena de monedas (muchos contactos de cuerpos libres y planos) son terreno de Jolt; y los sensores que MuJoCo trae son, en Unicomp, comportamientos (§4) que se calculan igual con rayos y velocidades de Jolt. Bullet queda fuera por mantenimiento y PhysX por peso y por la API.

**Cómo entra:** `build\compilar-jolt.ps1` compila `joltc` (etiqueta fijada, con `JPH_DOUBLE_PRECISION` apagado y `JPH_CROSS_PLATFORM_DETERMINISTIC` encendido) en `.entorno\jolt`; `JoltWorld : IPhysicsWorld` en C# con `LibraryImport` propio sobre `joltc.h` (no JoltPhysicsSharp, salvo que F0 lo encuentre AOT limpio y entonces se enlaza tal cual). La DLL va en el instalador: es pequeña y la física es parte del montaje, no un extra.

### 5.2 De la mecánica a los cuerpos

`Mechanics` (D-015) y el CAD (D-014) ya tienen lo que la física necesita; la física solo **lee** (igual que D-001):

| Viene de | Se vuelve |
|---|---|
| `MechPart` (lámina, perfil, comercial, importada, modelada) | Un cuerpo: forma de colisión por la teselación de OCCT o la malla importada (convexa si lo es; si no, **descomposición convexa propia** para los dinámicos y `MeshShape` para los fijos), masa e inercia exactas de OCCT (`BRepGProp`) con la densidad de `materiales.json` (y el relleno en impresión 3D), fricción y restitución por **par de materiales** (tabla nueva en `materiales.json`: PLA–PLA, PLA–acero, goma–PLA, MDF–MDF, con fuente) |
| `Bodies[]` (piezas electrónicas) | Cuerpo con la masa del catálogo (`massGrams`) y su caja; el servo y los motores además con su eje |
| `Supports[]` `Fixed` | Cuerpo estático |
| `Mates[]` del ensamblaje (`diseno-cad.md` §4.6) | Restricciones: concéntrica + coincidente = bisagra; deslizante = deslizadera; fija = fija; engranaje y cremallera; límites de distancia y ángulo como topes de la unión |
| `Joints[]` de fabricación | `Bolted` y `Glued` = fija (y el esfuerzo de la unión se lee de la fuerza de la restricción, para las comprobaciones de `diseno-mecanica.md`); `Bearing` = bisagra con fricción; `Contact` = nada (lo resuelve el contacto) |

- **Subensamblajes rígidos** = un solo cuerpo compuesto (menos cuerpos y más estable).
- **Valores por defecto con aviso:** sin material, densidad 1,5 g/cm³ y fricción 0,5, y se avisa como en `diseno-mecanica.md`.
- **Lo que la física devuelve a la mecánica:** las fuerzas máximas en uniones y apoyos durante la marcha pueden alimentar las cargas de `Loads[]` («usar las fuerzas de la simulación»), como un estudio de movimiento.

### 5.3 Actuadores y sensores entre física y electrónica

Cada uno es un `IDeviceModel` con cara física (§4.2). El par se aplica a los dos cuerpos de la unión (acción y reacción), así que la caja también sufre el par del servo.

| Pieza | Electrónica → física | Física → electrónica |
|---|---|---|
| **Servo** | Ángulo objetivo del pulso; motor de posición en la bisagra con PD propio limitado al **par máximo según la tensión** del MNA (el par escala con V/Vnom) y a la velocidad sin carga | Consumo por el par que de verdad hace (con carga bloqueada, corriente de bloqueo: el buck XL4015 la ve y, si cae por debajo de 4,8 V, el servo se reinicia y se avisa: «MG996R tira la alimentación al bloquearse») |
| **Motor DC** (`Motor` del MNA) | Par = kt·(I) con la corriente del MNA | Fuerza contraelectromotriz = ke·ω con la velocidad de la física; constantes de la curva de la hoja (tensión, velocidad sin carga, corriente y par de bloqueo) |
| **Paso a paso** | Cada paso es una posición objetivo del rotor, sostenida por un resorte de par = par de retención·sin(error eléctrico) | Si la carga pasa del par, el rotor se queda atrás: **pasos perdidos** contados y avisados |
| **Botón, final de carrera** | — | Un **sensor de contacto** (forma fantasma en la punta del émbolo) con recorrido y fuerza de accionamiento (≈ 1,6 N el 6×6, `(verificar con la hoja)`); cierra el contacto eléctrico del modelo de hoy (D-008) |
| **Imán y Hall** | — | Campo del dipolo del imán (los cuerpos con `Iman_N35_6x3` o `Iman_N50_5x3`) en la posición del sensor, con su orientación; sustituye al rotor de imanes del KY-024 cuando hay física (el estímulo en Hz sigue para el montaje sin mecánica) |
| **Rueda con encoder** | — | Ángulo de la rueda → flancos de las ranuras del disco (20 en `Disco_encoder_20`) con **sello exacto** (interpolado en el paso) hacia el H206 y la ISR |
| **Banda transportadora** | El rodillo motriz (paso a paso o motor) | La banda es un cuerpo cinemático con **velocidad de superficie** igual a ω·r del rodillo, que mueve por fricción lo que lleva encima (monedas, vasos); deslizamiento si la fricción no alcanza |
| **Sensores de distancia** (VL53L0X, HC-SR04, FC-51, TCRT5000) | — | Rayo o cono contra la escena de Jolt, con la reflectancia del material |
| **MPU6050** | — | Aceleración y velocidad angular del cuerpo al que va fijo, más la gravedad |

### 5.4 El ciclo completo del ejemplo de Daniel

«Un servo mueve una madera que pulsa un botón que activa el Arduino», de principio a fin, con un ESP32 (o un Uno cuando llegue F9):

1. **Montaje:** el alumno arma en Montaje el ESP32, el SG90 con su alimentación de 5 V, el pulsador 6×6 a G27 con `INPUT_PULLUP` y un LED. En Mecánica pone una base de MDF (fija), el servo atornillado a la base (`Bolted`), una paleta de madera de 60 × 10 × 3 mm atornillada al brazo del servo y el pulsador en la base, a 40 mm del eje. Las relaciones del ensamblaje dejan a la paleta un grado de libertad: el giro del servo.
2. **Código:** en la pestaña Código escribe un sketch que mueve el servo de 0° a 90° cada 2 s con `ESP32Servo` y enciende el LED mientras el botón esté pulsado (por interrupción). Compila (Ctrl+R) y Simular sube la imagen al micro emulado.
3. **Cuanto a cuanto:**
   1. el firmware escribe LEDC: descriptor de 50 Hz con 1,5 ms;
   2. el servo lo recibe (con el retraso de un cuanto, 1 ms) y fija 90° como objetivo;
   3. la física gira la bisagra con el par del servo; la paleta barre;
   4. a unos 60° la paleta toca el émbolo, el contacto empuja; con más de 1,6 N el sensor del botón cierra;
   5. el MNA ve el contacto cerrado: G27 baja de 3,3 V a 0 V, y el cruce de umbral se registra con su sello interpolado dentro del paso;
   6. el micro, en el cuanto siguiente, recibe el flanco con ese sello: salta la ISR, enciende el LED;
   7. el LED se enciende en el MNA y en el 3D;
   8. la paleta se detiene contra el botón: el servo está bloqueado, la corriente sube hacia la de bloqueo, el aviso «el servo empuja contra un tope» sale si dura más de 1 s.
4. **Lo que se ve:** el 3D en movimiento, el LED, el osciloscopio en G27 con el rebote si el modelo del botón lo trae (rebote de 0,5–5 ms, parámetro), el monitor serie y la gráfica del ángulo y del par en la pestaña del servo.
5. **Prueba de aceptación (F5):** este montaje viene de ejemplo (`servo-boton.unicomp`) y su escenario (§3.8) exige que el LED encienda entre 0,25 y 0,45 s después de la orden del servo, igual en diez corridas (determinismo).

### 5.5 Pasos de integración y tiempo real

| Motor | Paso | Por qué |
|---|---|---|
| MNA | 100 µs (el de hoy) | Validado contra ngspice |
| Física | **1 ms**, 2 pasos de colisión por paso, CCD (`LinearCast`) en monedas y piezas finas | Monedas de 1,5–2 mm a 0,3 m/s recorren 0,3 mm por paso: sin túnel con CCD; los servos responden en decenas de ms |
| Micros | Cuanto adaptable de 2 µs a 1 ms (§2.4) | — |
| Render | Lo que dé la pantalla (≥ 60 fps) | Lee la última instantánea; nunca bloquea al mundo |
| Cámara virtual | Sus fps (15–60) en tiempo virtual | §6 |

El mundo hace sus pasos en este orden y siempre igual: **física (1 ms) → MNA (10 × 100 µs, con las fuerzas y posiciones de la física al principio del milisegundo) → micros (su cuanto)**. La física lee las salidas eléctricas del milisegundo anterior (par del motor, ángulo del servo), un retraso de 1 ms, muy por debajo de las constantes mecánicas.

## 6. Cámara y audio virtuales

### 6.1 La cámara

Es un objeto de la escena (en Mecánica, como una pieza; las webcams del catálogo la llevan dentro, en la lente del GLB) con las propiedades de la cámara de Blender más las del sensor real:

- **Lente:** distancia focal en mm y tamaño del sensor (o campo de visión), profundidad de campo (f/número y distancia de enfoque) y distorsión de Brown-Conrady (k1, k2, p1, p2) para que la calibración con tablero de ajedrez del alumno dé números reales.
- **Sensor:**
  - resolución y fps (640×480 a 1920×1080);
  - exposición y ganancia automática o fija;
  - balance de blancos;
  - **ruido** (de disparo y de lectura, según la ganancia);
  - desenfoque de movimiento con el tiempo de exposición;
  - *rolling shutter* opcional;
  - compresión JPEG con su calidad (los artefactos que ve OpenCV).
- **Luz:** las luces de la escena (§7) más el anillo LED de la `Webcam_1080p_anillo` como luz de verdad, encendida por su corriente en el MNA.
- **Vista:** «Mirar por la cámara» (Ctrl+0 en el teclado numérico, como en Blender) pone la vista 3D en ella, con el marco del sensor; en la pestaña del componente, la imagen en vivo.

**Render:** el D3D propio pinta la escena en una textura de la resolución pedida en tiempo virtual, a sus fps (pasada aparte, sin interfaz ni rejilla), con el PBR de hoy; la distorsión, el ruido y el JPEG son pasadas de *compute shader*. La copia a CPU va por texturas de *staging* en anillo (2–3 cuadros de retraso, sin parar la GPU).

### 6.2 Hacia el programa de visión del PC

El proyecto de las monedas usa dos webcams USB al PC con OpenCV y ArUco (`inventario-monedas.md`). El programa del alumno corre **fuera** de Unicomp, sin cambios:

1. **MJPEG por HTTP local** (F6): `http://127.0.0.1:8090/U7.mjpg`; OpenCV lo abre con `cv2.VideoCapture(url)` sin instalar nada. Es lo más simple y llega primero.
2. **Cámara virtual de Windows** (F13): `MFCreateVirtualCamera` registra una cámara que cualquier programa enumera como webcam («Unicomp U7 Windows Virtual Camera»), con duración de sesión y solo para el usuario actual, sin administrador; exige Windows 11 (compilación 22000) y una fuente de medios COM propia [F27]. Así `cv2.VideoCapture(1)` del código real de las monedas funciona tal cual. La fuente COM es una DLL nativa pequeña (`unicomp_vcam.dll`, C++) que lee los cuadros de memoria compartida.

El tiempo: el programa del PC corre en tiempo de pared; la cámara entrega cuadros al ritmo virtual. Si la simulación va a ×0,6, el programa recibe cuadros más lentos, igual que con una webcam lenta.

### 6.3 Hacia el micro (ESP32-CAM, OV2640)

El ESP32-CAM lee el OV2640 por el periférico de cámara I2S en paralelo con DMA, que **ningún QEMU emula**. Hacerlo es trabajo en C dentro del fork (registros de I2S en modo cámara, DMA a PSRAM) más el modelo del OV2640 (SCCB por I²C, sus registros, JPEG por hardware). Ninguna de las tres pruebas de fuego lo usa: va en la prioridad 3 (§4.5) como ronda aparte cuando un curso lo pida, con la misma cámara virtual como fuente.

### 6.4 Audio

**Entradas** (el micrófono del catálogo, módulo analógico; y una entrada I²S tipo INMP441 en la prioridad 3):

| Fuente | Cómo |
|---|---|
| Senoidal, cuadrada, barrido, ruido blanco y rosa | Generador con frecuencia, amplitud y nivel en dB SPL |
| Archivo WAV o MP3 | Media Foundation (sin FFmpeg), en bucle o una vez |
| **Micrófono real del PC** | Captura WASAPI compartida, con selector de dispositivo y medidor; ajuste de privacidad de Windows respetado |
| Sonido de la escena | El de los motores y zumbadores simulados, con atenuación por distancia (para «aplaudir y que encienda» o detectar un motor) |

La señal pasa por el modelo del módulo (sensibilidad en mV/Pa, ganancia, AGC del MAX9814, polarización a VCC/2) y entra al MNA como fuente de tensión. **Límite declarado:** a 100 µs por paso el MNA muestrea a 10 kHz, así que la banda útil es de 5 kHz (voz y tonos sí; ultrasonidos no). Si un montaje lo necesita, el paso se acorta solo para esa red (paso local) **(después de F6)**.

**Salidas:**

- **Zumbador activo:** con alimentación suena su tono (≈ 2,3 kHz, de la hoja) por WASAPI, con volumen según la corriente.
- **Zumbador pasivo o altavoz:** si lo excita un PWM (`tone`, LEDC), se sintetiza la onda **del descriptor** (frecuencia y ciclo exactos, cuadrada con banda limitada) en vez de remuestrear el MNA, que a 10 kHz no la representa; si no, se remuestrea la corriente del MNA a 48 kHz.
- **Ritmo:** la salida va al ritmo virtual con un búfer de 50–100 ms; a ×0,5 suena a la mitad de tono (lo honesto) o, con la opción «mantener tono», con estiramiento temporal.
- **Ajustes:** el ajuste Sonido de D-008 sigue mandando, apagado por defecto.

## 7. Herramientas de Blender que valen la pena

### 7.1 Qué es del CAD y qué es de mallas

| Necesidad | Dónde | Por qué |
|---|---|---|
| Piezas para fabricar (impresas, cortadas, mecanizadas) con cotas, tolerancias, planos | **CAD paramétrico** (`diseno-cad.md`, OCCT) | Exactas, con historia y planos |
| Componentes nuevos para la biblioteca (un sensor que no existe, una placa) | **CAD** para el cuerpo (cajas, agujeros, chaflanes) + **mallas** para el detalle (serigrafía como textura, cables, formas orgánicas) | Lo exacto por un lado y lo visual por otro |
| Formas orgánicas o decorativas (una mascota, un rótulo en relieve, terreno) | **Mallas** | No tienen cotas |
| Reparar o simplificar una malla importada | **Mallas** (Manifold, `diseno-cad.md` decisión 2) | — |
| Materiales, luces, cámara, render y animación del montaje | **Escena**, común a las dos | Sirven al informe y a la cámara virtual |

### 7.2 Lo que entra en Unicomp (ronda F12)

- **Edición de mallas básica** en un contexto «Malla» dentro de Mecánica (como el contexto Pieza del CAD):
  - vértice, arista y cara con G, R y S como en Blender;
  - extruir (E), insertar cara (I), bisel (Ctrl+B), cortar en bucle (Ctrl+R), unir, separar y suavizado;
  - selección por enlace y simetría en X.
  - Datos por medio arista propios en Core, con pruebas.
- **Modificadores no destructivos** en pila:
  - espejo y matriz (lineal y circular);
  - subdivisión (Catmull-Clark) y solidificar;
  - booleana (por Manifold) y bisel;
  - diezmar (para la física y la cámara).
- **Materiales PBR**: color base, metálico, rugosidad, normal, emisión y transparencia, con texturas, en un editor de material sencillo (sin nodos). Biblioteca de materiales que coincide con `materiales.json` (el PLA rojo se ve como PLA rojo).
- **Luces:** puntual, foco, de área y sol, con sombras (mapas de sombra en el D3D propio; hoy hay una luz sin sombras) e iluminación ambiental por HDRI.
- **Cámara** (§6.1), con encuadre para el informe.
- **Animación por fotogramas clave:**
  - línea de tiempo con claves de posición, rotación, visibilidad y propiedades de componentes;
  - curvas de interpolación;
  - **«Animar el montaje»** genera solo el explosionado y el ensamblado paso a paso desde las relaciones y los pasos de la guía.
- **Render y vídeo:**
  - imagen fija a PNG a cualquier resolución con antialias y sombras;
  - vídeo MP4 (H.264 por el codificador de Media Foundation de Windows) de la animación o de una simulación grabada, para el informe y la exposición.

### 7.3 Blender como herramienta externa opcional

Daniel tiene Blender 5.1 y su servidor MCP. **Sí conviene, como externo y opcional**, nunca como dependencia:

- **«Abrir en Blender»** (si `blender.exe` está instalado; la ruta en Preferencias): exporta la pieza o la escena a GLB, abre Blender con un guion de arranque (`blender --python unicomp_puente.py archivo.glb`) que añade un botón «Devolver a Unicomp»; al guardar, Unicomp reimporta el GLB y conserva los pines, anclas y `extras` (es el mismo camino de `exportar-biblioteca.py`).
- **«Render de calidad con Cycles»:** `blender -b escena.glb --python render.py` en segundo plano, con la cámara, luces y materiales de Unicomp, para la portada del informe. La app muestra el avance y el resultado.
- **El servidor MCP de Blender no lo usa la app**: es para los agentes (Claude) que construyen la biblioteca, como hoy. La app habla con Blender por la línea de órdenes, que no exige nada más.
- Blender es GPL; ejecutarlo como programa aparte no afecta la licencia de Unicomp.

## 8. Rendimiento y arquitectura de hilos

### 8.1 Hilos y procesos

```text
Proceso Unicomp.exe
 ├ Interfaz (WinUI)                 1 hilo    eventos, edición, editor de código
 ├ Render (D3D11)                   1 hilo    3D a la pantalla; lee instantáneas
 ├ Mundo (coordinador)              1 hilo    física (Jolt) + MNA + dispositivos + barrera con los micros; nunca asigna
 │   └ Jolt JobSystem               2 hilos   islas de contacto en paralelo
 ├ Núcleos AVR / RP2040 propios     dentro del hilo del mundo (son baratos) o 1 hilo cada uno si hay varios
 ├ Cámaras virtuales                1 hilo    staging, ruido y JPEG en GPU, servidor MJPEG
 ├ Audio (WASAPI)                   1 hilo    tiempo real del sistema (MMCSS)
 └ LSP, compilación, gdb            procesos hijos
Procesos de micro (uno por ESP32 o STM32)   1 hilo de vCPU cada uno
```

- **Instantáneas inmutables** del mundo al final de cada tramo (como `SimulationSnapshot` hoy, cada 16 ms de pared) para render, instrumentos e interfaz; nadie lee el estado vivo fuera del hilo del mundo.
- **Prioridades:** el hilo del mundo y los micros en `AboveNormal`, el audio en MMCSS «Pro Audio», la interfaz normal.
- **Sin asignaciones** en el bucle del mundo: anillos de eventos preasignados, `stackalloc`, objetos reutilizados; prueba de 0 recolecciones en un minuto simulado (F1).

### 8.2 El proyecto de las monedas como caso de dimensionamiento

2 ESP32, 6 servos (por el PCA9685), 2 NEMA 17, 1 28BYJ-48, 2 motores TT con encoder, 3 VL53L0X, 2 webcams, unos 150 hilos y unos 60 cuerpos.

| Parte | Coste estimado por segundo simulado | Núcleos (Ryzen 7 7435HS de Daniel: 8 núcleos, 16 hilos, 24 GB) |
|---|---|---|
| 2 ESP32 en QEMU con `icount` | Lo desconocido: entre 0,3× y 1,5× tiempo real cada uno **(medir en F0 con la estación)** | 2 |
| MNA de ~120 nodos | Con la LU **densa** de hoy, ~120³/3 ≈ 0,58 M multiplicaciones por factorización ≈ 0,3 ms: **3× más lento que tiempo real** si refactoriza cada paso. Con **LU dispersa** (orden AMD calculado al rearmar, factorización numérica por paso) se estima en 20–40 µs por paso | 0,3–0,4 |
| Física: 60 cuerpos, ~200 contactos, 1 kHz | ~50–100 µs por paso **(medir)** | 0,1 |
| Dispositivos y buses | ~20 000 transacciones I²C por segundo (3 VL53L0X a 30 Hz, PCA9685) a < 1 µs | < 0,05 |
| 2 cámaras 1280×720 a 30 fps | GPU ~1 ms por cuadro; JPEG en CPU ~4 ms por cuadro **(medir)** | 0,25 |
| Render a pantalla | 0,1–1 ms por cuadro | 0,1 |
| **Total** | | **≈ 3–4 núcleos**: cabe en el equipo de Daniel con margen; en un portátil de 4 núcleos va más lento que tiempo real, y lo dice (decisión 10) |

**Consecuencia para el plan:** el **MNA disperso** es una tarea de F4 (antes de juntar los 150 hilos), con la estación como prueba de que no cambia ni un milivoltio y una escena sintética de 200 nodos como medida. Además, **saltarse** los dispositivos cuyo estado no cambió (un servo quieto no estampa nada nuevo) y particionar el circuito en islas sin conexión eléctrica (la estación fija y el carro son dos circuitos: dos MNA en paralelo).

### 8.3 Presupuestos (a `experimentos.md`)

| Escena | Objetivo |
|---|---|
| La estación con su firmware real | ~~**Tiempo real** con ≥ 30 % de margen en el equipo de Daniel~~ **≥ 0,15×** con `loop()` activo (peor caso de diseño) y tiempo real si el firmware duerme (§2.4 (rev. F1), punto c) |
| `servo-boton.unicomp` | Tiempo real; LED a 0,25–0,45 s, idéntico en diez corridas |
| Las monedas completas | ≥ 0,5× tiempo real en el equipo de Daniel; ≥ 60 fps de pantalla mientras corre |
| Compilar la estación (incremental) | ~~< 10 s~~ **en torno a 10 s** sin cabecera precompilada (10,5 s medidos el 20-nov con la CPU al 11–17 %; 7,3–7,4 s con la cabecera que se quitó, `experimentos.md`); subir al emulado < 2 s |
| Editor de código, 10 000 líneas | ≥ 60 fps al desplazar; < 16 ms por tecla |
| Arranque del micro emulado | < 1,5 s del clic a la primera línea del serie **(medir)** |
| Sincronización en modo fino | ~~< 3 µs por cuanto y micro~~ corte en el hilo de la vCPU < 3 µs y espera activa < 1 µs por cuanto; con evento, lo medido (§2.4 (rev. F1), §2.4.3 y §2.4.4) |
| Recolecciones de basura en el hilo del mundo | 0 por minuto simulado |

## 9. Plan por rondas

Cada ronda va en su rama `micros/<ronda>`, con un commit por tarea y sus pruebas, verificación independiente y revisión de bloque al cerrar, como las C y las M. Lo mecánico (modelar las placas que faltan en Blender, mapas de registros desde las hojas de datos, *stubs*, tablas de pares de materiales) va a la Cuadrilla.

### 9.1 Dependencias y paralelismo

```text
F0 decidir y medir ─┬─► F1 ESP32 estación ─┬─► F2 IDE ─► F3 depurador
                    │                      ├─► F4 comportamientos + MNA disperso ─┬─► F6 cámara y audio
                    │                      ├─► F7 MicroPython (con F2)            ├─► F8 radio
                    │                      └─► F9 AVR ─► F10 RP2040 ─► F11 STM32  │
                    └─► F5 física (con M1.1; las relaciones con C4) ◄─────────────┘
                        F12 escena tipo Blender (con C0.5 Manifold)
                    todo ─► F13 monedas (con M2, C4, C6) y acabado
```

- **En paralelo con C0, C1, P0 y M1 desde ya:** F0, y después F1 y F2. No tocan el CAD ni la mecánica: F1 es Core (`Cosim/`) y un módulo nativo; F2 es la pestaña Código.
- **F5** empieza con cuerpos simples (cajas de catálogo y láminas de M1) en cuanto exista `Mechanics` (M1.1); las relaciones del ensamblaje llegan con C4, y hasta entonces las uniones se ponen a mano en la física.
- **F12** usa Manifold (C0.5) y la escena del render; va en paralelo con C3–C8.
- **F13** espera a M2 (las piezas de las monedas importadas), C4 (ensamblajes) y F4–F8.

### 9.2 Rondas

#### F0: decidir y medir (1 semana)

| # | Tarea | Terminado cuando |
|---|---|---|
| F0.1 | Compilar `libqemu-xtensa.dll` de lcgamboa en MSYS2 (`build\compilar-qemu-esp32.ps1`, etiqueta fijada) y un anfitrión mínimo en C | La imagen unida de `estacion_meteo` (compilada con `arduino-cli`, DIO) arranca y escribe sus tramas por UART |
| F0.2 | Inventario real de lo que emula para ese firmware: `analogReadMilliVolts` con 11 dB, `attachInterrupt` en G27, `Wire` a 100 kHz contra un esclavo falso, `WiFi.softAP` + servidor en el 3333 con reenvío, `Preferences` (NVS), `ledcWrite`, pull-ups internos | Tabla en `experimentos.md`: funciona, funciona con parche o no |
| F0.3 | Velocidad con `-icount shift=N,sleep=off` y con TCG libre; sobrecarga de una barrera por cuanto (1 ms y 2 µs) | Cifras en `experimentos.md`; si el ESP32 no llega a 0,5× tiempo real con `icount`, se replantea el §2.4 antes de F1 |
| F0.4 | MicroPython `ESP32_GENERIC` arranca y da su REPL | Sí o no, con la causa |
| F0.5 | `joltc` compilado; un cubo cae en un exe AOT con `LibraryImport`; Wasmtime (API C) ejecuta un `.wasm` con combustible en un exe AOT; tamaño de cada DLL | 0 advertencias de AOT; tamaños en `experimentos.md` |
| F0.6 | Licencias: QEMU (GPL-2) por proceso, `arduino-cli`, `arduino-language-server` (AGPL), Jolt, Wasmtime, Renode, MicroPython | `docs/legal.md` y `LICENCIAS.md` revisados |

#### F1: el firmware real de la estación (3 semanas) — primera ronda útil

El protocolo con el módulo y el reparto entre el lado C# y el lado C/QEMU están en el §2.4 (rev. F1), §2.4.6 y §2.4.8.

| # | Tarea | Terminado cuando |
|---|---|---|
| F1.1 | `Unicomp.Core.Cosim`: coordinador, reloj virtual, cuanto adaptable, anillos de eventos, barrera en memoria compartida; `IMcuEngine` | Pruebas con un micro falso en proceso: flancos con sello exacto, determinismo en diez corridas |
| F1.2 | Módulo `unicomp-mcu-esp32` (C, GPL-2.0-or-later) con el protocolo de Rodaje para el control y la memoria compartida para el paso; empaquetado como `.paquete` de módulo | Abre, carga la imagen, corre por cuantos, cierra limpio; matar el proceso deja el montaje en rojo («el micro U1 se cerró») sin tumbar la app |
| F1.3 | Frontera de pines (Thevenin, entradas, pull-ups, alta impedancia), ADC interpolado con calibración por eFuse, interrupciones por flanco | `EstacionFirmwareTests`: a 10, 25 y 60 °C la temperatura que imprime el firmware cae a ±0,2 °C de la de `prueba_firmware.py` con las tensiones del MNA; G35 da 3,30 V ± 10 mV |
| F1.4 | I²C por transacción con comprobación eléctrica; AHT20 y BMP280 por descriptor (nivel 2; adelanta el formato de F4) | El escaneo del firmware encuentra 0x38 y 0x77; T, HR y presión siguen al estímulo; quitar los pull-ups da NACK y el aviso con la causa |
| F1.5 | KY-024: el DO entra como flancos con sello | El firmware mide 20 y 150 km/h con un error ≤ 1 % (la ISR con `dt_previo/3`) |
| F1.6 | Monitor serie mínimo y Wi-Fi con reenvío del 3333 | Las tramas se ven en la app y en un `nc 127.0.0.1 <puerto>` |
| F1.7 | Compilar con el `arduino-cli` que haya (el del Arduino IDE de Daniel) desde un botón de la App, sin editor todavía | Del clic a la estación corriendo, < 15 s **con el sketch ya compilado** (caché de Unicomp o compilación del Arduino IDE); si `arduino-cli` tiene que compilar, lo que él tarde (medido: +16,6 s con su caché caliente, ≈ 90 s en frío). El «< 15 s la primera vez» original no se puede garantizar: ver «Revisión de F1» |
| F1.8 | Autoprueba: abrir la estación, compilar, simular 10 s, comparar el serie | En `-Autoprueba`, de fondo |

**Demostración de F1:** Daniel abre la estación, pulsa Simular y ve en el monitor serie su firmware de verdad leyendo la NTC, la LDR y el viento simulados; gira el dial de temperatura en el 3D y el número cambia en el serie.

#### F2: el IDE (4 semanas)

| # | Tarea | Terminado cuando |
|---|---|---|
| F2.1 | Núcleo de texto en Core (tabla de piezas, deshacer por grupos, búsqueda) | Pruebas de edición y de 10 000 líneas |
| F2.2 | `CodeEditor` (DirectWrite, margen, plegado, multicursor, IME por TSF, UI Automation) | Presupuestos del §8.3; Narrador lee la línea |
| F2.3 | Cliente LSP propio (JSON-RPC por stdio) con `arduino-language-server` + `clangd` | Autocompletado de `Wire.` y de los pines de la placa; error en línea al escribir |
| F2.4 | Pestaña Código: proyectos por micro, placa, compilar con diagnósticos JSON, tamaño contra la tarjeta | Un error de sintaxis en la estación sale subrayado en su línea del `.ino` |
| F2.5 | Gestor de placas y de bibliotecas sobre `arduino-cli` (JSON); `sketch.yaml` con versiones | Instalar RF24 1.6.2 y compilar `USAR_E01 = 1` |
| F2.6 | Paquete `unicomp-cadena-arduino` y detección de una instalación existente | Instalación limpia sin el Arduino IDE compila la estación |
| F2.7 | Monitor y trazador serie completos; el UART por socket | El trazador dibuja las tramas de la estación |
| F2.8 | Subir a la placa real por USB | Prueba a mano de Daniel con su NodeMCU-32S |
| F2.9 | Tarjeta de la placa (§2.7) en el catálogo, el inspector y los avisos | `CatalogJsonTests` comprueba las tres placas; los avisos de ADC2 con Wi-Fi y de G34 como salida salen |

#### F3: depurador (1,5 semanas)

GDB/MI con `xtensa-esp-elf-gdb`; puntos de parada, pasos, variables, vigilados, pila por tarea de FreeRTOS, registros de periféricos; el mundo se congela con el micro; punto de parada por pin. **Terminado cuando:** parar en la ISR del viento enseña `dt_previo` correcto y el osciloscopio quieto en ese instante.

#### F4: comportamientos y MNA disperso (4 semanas)

`IDeviceModel` v1, descriptores con su evaluador, anfitrión Wasm (Wasmtime) con combustible, pestaña Comportamiento con el mapa de registros y el registro de transacciones, paquetes `component`. Dispositivos: servo SG90 y MG996R (sin física aún: el ángulo anima el brazo del GLB), PCA9685, A4988 y TMC2208 con NEMA 17, 28BYJ-48, LCD 1602 (los dos), SSD1306 en textura, DS18B20 con modo fino, HC-SR04, zumbador (visual; el audio en F6), MPU6050 por descriptor. **MNA disperso** con AMD. **Terminado cuando:** la biblioteca `Adafruit_PWMServoDriver` sin cambios mueve los 6 servos de un montaje de prueba; `LiquidCrystal_I2C` escribe «Hola» en el 3D; `DallasTemperature` lee el DS18B20; la estación da los mismos milivoltios con el MNA disperso; un dispositivo Wasm con un bucle infinito se corta sin colgar nada.

#### F5: física (4 semanas)

Jolt; cuerpos y uniones desde `Mechanics` (y desde C4 cuando exista); tabla de pares de materiales; actuadores y sensores del §5.3; banda transportadora; CCD; arrastrar cuerpos con el ratón durante la simulación (con un resorte, como Blender). **Terminado cuando:** `servo-boton.unicomp` pasa su escenario (§5.4) diez veces igual; una moneda de 1000 COP sobre una banda a 0,2 m/s no atraviesa la canaleta en 10 000 corridas cortas; el KY-024 de la estación gira con un rotor en la física y da los mismos Hz que el estímulo.

#### F6: cámara y audio (2 semanas)

Cámara virtual (§6.1) con MJPEG local; «mirar por la cámara»; fuentes de audio y salida por WASAPI; zumbador activo y pasivo con audio real; micrófono analógico (pieza nueva en el catálogo). **Terminado cuando:** un guion de Python con OpenCV detecta un marcador ArUco puesto en la escena a ±1 mm de su posición real a 30 cm; `tone(G25, 440)` suena a 440 Hz medidos con FFT; un aplauso en el micrófono del PC enciende un LED por umbral en el firmware. **Hecha el 20-nov en `ronda/f6`** (con el aplauso inyectado por la `IAudioSource` en las pruebas y el micrófono del PC como fuente de la App): «Resultado de F6».

#### F7: MicroPython y REPL (2 semanas)

Paquete del firmware por placa, REPL, archivos del micro por REPL en crudo (emulado y real), `jedi-language-server` con *stubs*, ejecutar el archivo abierto, depuración por líneas si el puerto lo permite. **Terminado cuando:** el canal de temperatura del monitor de estrés escrito en MicroPython (`onewire`, `ds18x20`) lee el DS18B20 simulado en el ESP32 emulado, y el mismo archivo sube a la placa real de Daniel. **Hecha el 20-nov en `ronda/f7`** (la placa real, sin probar con hardware): «Resultado de F7».

#### F8: radio (2 semanas)

Concentrador de radio con tiempo virtual y pérdidas por distancia; Wi-Fi estación con SSID del montaje; ESP-NOW entre dos ESP32; nRF24 (E01) por SPI. **Terminado cuando:** `estacion_meteo` con `USAR_E01 = 1` y `receptor_e01` se hablan en dos ESP32 emulados; dos ESP32 con ESP-NOW intercambian 1000 mensajes con la latencia y la pérdida configuradas.

#### F9: AVR (3 semanas)

Núcleo ATmega328P y ATmega2560 propio en C#, exacto por ciclo (temporizadores 0/1/2, ADC, USART, TWI, SPI, interrupciones externas y de cambio de pin, EEPROM), gdbstub; simavr como oráculo de trazas en las pruebas; placas Uno, Nano y Mega en la biblioteca (Cuadrilla) con su tarjeta. **Terminado cuando:** los ejemplos de Arduino (`Blink`, `AnalogReadSerial`, `Servo/Sweep`, `Wire` con el AHT20) dan la misma traza de pines que simavr y el ejemplo de Daniel corre con un Uno.

#### F10: RP2040 (3 semanas)

Núcleo Cortex-M0+ doble propio en C#, periféricos (GPIO, ADC, PWM, I²C, SPI, UART, temporizador, USB CDC para el REPL; PIO al final), MicroPython y Arduino-Pico; placa Pico en la biblioteca. **Terminado cuando:** MicroPython da su REPL y el ejemplo de PIO del parpadeo funciona, contrastado con rp2040js.

#### F11: STM32 (1,5 semanas)

Renode como módulo de proceso con su consola de control; adaptador de pines y buses a la frontera; Blue Pill (F103) y una Nucleo F4 en la biblioteca. **Terminado cuando:** `Blink` y un I²C contra el AHT20 corren en una Blue Pill compilada con el núcleo STM32 de Arduino.

#### F12: escena tipo Blender (4 semanas)

Lo del §7.2 y el §7.3. **Terminado cuando:** se modela de cero en Unicomp la carcasa de un sensor que no existe en la biblioteca (cuerpo en CAD, detalle en mallas, material PBR), entra al catálogo del alumno, se anima el montaje de la estación en 10 s de vídeo MP4 y se saca un render en Cycles por Blender si está instalado.

#### F13: el organizador de monedas y acabado (3 semanas)

Todo junto en el proyecto de las monedas (`inventario-monedas.md`): los dos ESP32 con su firmware real y ESP-NOW, los 6 servos por el PCA9685, los 2 NEMA 17 con las cintas, el carrusel con el 28BYJ-48 y el Hall, los VL53L0X, el carro con sus encoders, las dos webcams como **cámaras virtuales de Windows** para el programa de visión real del proyecto (ArUco), la física de unos 60 cuerpos, y los presupuestos del §8.3. Acabado: atajos reasignables de la pestaña Código, preferencias (página «Micros y física»), recorrido de primera vez, guía «Tu primer firmware», autoprueba completa de fondo y puntos nuevos en `pruebas-a-mano.md`. **Terminado cuando:** una moneda echada en la tolva sale clasificada en su tubo, contada por el firmware real, con el programa de visión real corriendo fuera de Unicomp, a ≥ 0,5× tiempo real en el equipo de Daniel.

### 9.3 Cambios en otras rondas

- **M1.1** reserva en `Mechanics` el sitio de las cámaras, las luces y las bandas (cuerpos cinemáticos), para no subir la versión de `montaje.json` dos veces.
- **C4** expone las relaciones como restricciones para F5, y su «estudio de movimiento» pasa a usar la física cuando hay contacto (la cinemática pura sigue para lo demás).
- **P0.1** añade `ItemKind.Component` con `device.json` y `.wasm` (excepción documentada en `formato-paquete.md` de Rodaje, commit en Rodaje con su prueba).
- **`materiales.json`** (M0.2) gana la tabla de pares de fricción y restitución con fuente.

### 9.4 Tamaño

| Ronda | Semanas de agente |
|---|---|
| F0 | 1 |
| F1 | 3 |
| F2 | 4 |
| F3 | 1,5 |
| F4 | 4 |
| F5 | 4 |
| F6 | 2 |
| F7 | 2 |
| F8 | 2 |
| F9 | 3 |
| F10 | 3 |
| F11 | 1,5 |
| F12 | 4 |
| F13 | 3 |
| **Total** | **≈ 38**, con un margen honesto hasta **45** por lo que F0 descubra en el QEMU de lcgamboa (si hay que añadirle mucho, F1 crece) y por el editor propio (F2) |

Con dos o tres ramas en paralelo (F2 ∥ F4 ∥ F5 tras F1; F9–F12 en paralelo entre sí), el camino crítico hasta las monedas (F0 → F1 → F4 → F5 → F6 → F8 → F13) son unas 19 semanas de calendario.

## 10. Preguntas para Daniel

Todo lo demás se decide con la opción recomendada de cada apartado (lenguaje, emuladores, motor de física, editor propio, niveles de comportamiento, cámara por MJPEG y luego virtual, Blender como externo). Quedan dos que dependen de sus cursos y de su presupuesto de disco, no de un criterio técnico:

1. **Orden de las placas después del ESP32** (rondas F9–F11). Las tres pruebas de fuego son ESP32; las demás son para el aula.
   - **a) (recomendada)** Uno y Nano → Pico → STM32 (Blue Pill). Es el orden en que las ven los cursos de iniciación.
   - b) Pico antes que AVR, si en la universidad ya se enseña con MicroPython.
   - c) Solo ESP32 por ahora; las demás cuando un profesor las pida (ahorra unas 7,5 semanas).
2. **El emulador del ESP32 en el instalador.** El módulo pesa unos 45 MB (la DLL de QEMU y el anfitrión) y la cadena de Arduino para el ESP32, unos 1,85 GB instalada.
   - **a) (recomendada)** El módulo del ESP32 dentro del instalador (los tres proyectos lo usan; sube `dist\` otros ~45 MB sobre lo de la pregunta 1 de `diseno-cad.md`), y la cadena de Arduino, MicroPython, AVR, RP2040 y Renode como paquetes descargables (o reutilizando el Arduino IDE si ya está).
   - b) Todo descargable: el instalador no crece, pero simular el micro exige bajar el módulo la primera vez.

## Fuentes

- [F1] QEMU de lcgamboa (rama `picsimlab-esp32`; biblioteca dinámica, Wi-Fi estación y punto de acceso, ESP-NOW por `-nic socket`, GPL-2.0/LGPL-2.1): https://github.com/lcgamboa/qemu
- [F2] QEMU de Espressif para ESP32 (periféricos emulados, imagen unida, gdb): https://github.com/espressif/esp-toolchain-docs/blob/main/qemu/esp32/README.md
- [F3] Velxio, integración del QEMU de lcgamboa (retrollamadas `picsimlab_write_pin`, `picsimlab_i2c_event`, `qemu_picsimlab_set_apin`, LEDC por `get_internals`; DLL de ~43 MB; una instancia por proceso; arduino-esp32 3.3.10): https://raw.githubusercontent.com/davidmonterocrespo24/velxio/master/docs/ESP32_EMULATION.md
- [F4] Velxio (AGPLv3, usa avr8js, rp2040js y QEMU para ESP32): https://www.cnx-software.com/2026/04/04/velxio-open-source-self-hosted-arduino-raspberry-pi-and-esp32-simulator/ ; PICSimLab (I²C, SPI y ADC en el ESP32 DevKitC): https://github.com/lcgamboa/picsimlab/releases
- [F5] Versiones del QEMU de Espressif (`esp-develop-9.2.2-20261109`, binarios mingw64, LEDC desde 7.2.0-20230223): https://github.com/espressif/qemu/releases
- [F6] simavr (GPL-3.0; último empuje mayo-2025): https://github.com/buserror/simavr ; https://awesome.ecosyste.ms/projects/github.com%2Fbuserror%2Fsimavr
- [F7] avr8js (MIT): https://github.com/wokwi/avr8js
- [F8] `-icount ... sleep=off` (tiempo virtual que salta al siguiente temporizador; determinista pero no exacto por ciclo): https://patchwork.ozlabs.org/project/qemu-devel/patch/1432912446-9811-3-git-send-email-victor.clement@openwide.fr/ ; cosimulación con cuanto e `icount` (Xilinx): https://xilinx-wiki.atlassian.net/wiki/spaces/A/pages/862421112/Co-simulation ; trazas idénticas con `icount` (2026): https://arxiv.org/pdf/2608.07143
- [F9] rp2040js (MIT; MicroPython y CircuitPython con REPL; gdbserver en 3333): https://github.com/wokwi/rp2040js
- [F10] RP2040 en Renode, comunitario, con PIO externo en C++: https://osrtos.com/projects/renode-rp2040-simulation
- [F11] Placas y periféricos de Renode (familias STM32): https://renode.readthedocs.io/en/latest/introduction/supported-boards.html
- [F12] Renode (MIT, .NET ≥ 10, Windows, consola por puerto `-P`, `pyrenode3`): https://github.com/renode/renode
- [F13] STM32 en el QEMU oficial (sin GPIO ni I²C): https://www.qemu.org/docs/master/system/arm/stm32.html
- [F14] qemu-ESP32 en PICSimLab (sin modos de flash QIO ni QOUT): https://lcgamboa.github.io/picsimlab_docs/0.9.1/qemuESP32.html
- [F15] Licencia de `arduino-cli` (GPL-3.0 con opción comercial): https://github.com/arduino/arduino-cli ; `arduino-language-server` (AGPL-3.0): https://pkg.go.dev/github.com/arduino/arduino-language-server
- [F16] Arduino IDE 2 sobre Eclipse Theia y Monaco, con LSP: https://blogs.eclipse.org/node/7147 ; https://blog.arduino.cc/2022/09/14/its-here-please-welcome-arduino-ide-2-0/
- [F17] WinUIEdit (Scintilla para WinUI 3, «no listo para producción»): https://github.com/BreeceW/WinUIEdit
- [F18] Chips propios de Wokwi (C u otro lenguaje compilado a WebAssembly; API de pines, analógico, tiempo, UART, I²C, SPI, atributos y framebuffer): https://docs.wokwi.com/chips-api/getting-started
- [F19] API C de Wasmtime (archivos precompilados con biblioteca dinámica): https://docs.wasmtime.dev/c-api/ ; https://github.com/bytecodealliance/wasmtime
- [F20] componentize-dotnet (C# a Wasm, experimental): https://github.com/bytecodealliance/componentize-dotnet
- [F21] Versiones de Jolt (5.7.0: simulación siempre determinista; engranaje; motores): https://github.com/jrouwe/JoltPhysics/releases
- [F22] JoltPhysicsSharp y `joltc` (MIT; .NET 9 y 10): https://github.com/amerkoleci/JoltPhysicsSharp ; https://github.com/amerkoleci/joltc
- [F23] Bullet 3 (versiones): https://github.com/bulletphysics/bullet3/releases
- [F24] PhysX 5.6 con el código GPU bajo BSD-3: https://www.cgchannel.com/2025/04/nvidia-open-sources-physxs-gpu-simulation-code ; https://nvidia-omniverse.github.io/PhysX/physx/5.6.1/docs/MigrationTo56.html
- [F25] Determinismo de Rapier (`enhanced-determinism`): https://rapier.rs/docs/user_guides/rust/determinism/
- [F26] MuJoCo (Apache-2.0, API C, SDF no convexos; 3.14 en septiembre de 2026): https://github.com/google-deepmind/mujoco ; https://mujoco.readthedocs.io/en/3.11.0/changelog.html
- [F27] `MFCreateVirtualCamera` (Windows 11, compilación 22000; fuente de medios COM; sesión y usuario actual sin administrador): https://learn.microsoft.com/en-us/windows/win32/api/mfvirtualcamera/nf-mfvirtualcamera-mfcreatevirtualcamera
- Medido en la máquina de Daniel (15-nov): `arduino-cli` 1.6.0 dentro del Arduino IDE; núcleo esp32 3.3.12; tamaños de `esp-x32` (1,4 GB), `esp-rv32` (2,4 GB), `esp32-libs` (179 MB), de `arduino-cli.exe` (40 MB), `arduino-language-server.exe` (18 MB), `clangd.exe` (27 MB); Blender 5.1 en `C:\Program Files\Blender Foundation`; Ryzen 7 7435HS (8 núcleos, 16 hilos), 24 GB.
- Unicomp: `experimentos.md` §10 (11 µs por paso de la estación), `Editor/LiveSimulation.cs` (tramos de 50 ms, paso de 100 µs), `Simulation/Micro.cs`, `modelos.md`, `inventario-monedas.md`, `inventario-monitor-estres.md`. Rodaje: `docs/protocolo-modulos.md`, `docs/formato-paquete.md`.

## Respuestas de Daniel (15-nov-2026)

1. Orden de placas después del ESP32: **Uno y Nano, luego Pico, luego STM32** (la opción recomendada).
2. Módulo del ESP32: **fuera del instalador, descargable**, porque la app está creciendo en peso. Cuando esté hecho, Daniel decide si queda integrado o como descarga opcional.

## Resultado de F0 (fecha 2026-11-15)

Las seis tareas tienen resultado y un segundo agente repitió cada informe; donde no coincidieron, manda el verificador (detalle y cifras en `experimentos.md` §13). Todas las medidas de tiempo se tomaron con el equipo cargado por otros procesos (del 32 al 100 % de CPU): **ninguna es de un equipo en reposo**.

**Hecho:**

- **F0.1, compilación.** `libqemu-xtensa.dll` de lcgamboa (`885a6e7`) con MSYS2 UCRT64, sin `--enable-debug` (`-O2 -g`): 63,7 MB, 13,4 MB tras `strip`, más 10 DLL de MSYS2 (6,3 MB, medidas con `ntldd -R`; filas en `LICENCIAS.md`). Script `build\compilar-qemu-esp32.ps1`; anfitrión mínimo en C, `tools\qemu-anfitrion` (GPL-2.0-or-later, proceso aparte). La imagen unida de `estacion_meteo` arranca y escribe sus tramas. Hace falta un eFuse con MAC y `ADC_VREF`, y `-nic user,model=esp32_wifi` (sin él, la estación aborta en bucle).
- **F0.2, periféricos.** Funcionan: ADC, `attachInterrupt` (50,00 Hz exactos con icount), NVS, LEDC por sondeo, Wi-Fi softAP abierto con reenvío, I2C por transacción. No funcionan: WPA2 en el AP, pull-ups internos, aviso de cambios de LEDC; el I2C no se probó contra un sensor con registros.
- **F0.3, velocidad.** Con icount los tiempos del invitado son exactos (`delayMicroseconds(1000)` = 1000 µs); en TCG libre se desvían con la carga (+11 % a +213 %; anemómetro de 41 a 47 Hz). Con shift=2 la estación (`loop()` sin dormir) va a **0,15–0,27×** según la carga, y un firmware que duerme a ~6×. El cuanto como temporizador de QEMU cuesta **≈ 40–43 µs** y la barrera con evento **≈ 17–19 µs** por cuanto a 2 µs (confirmado a ±6 %).
- **F0.4, MicroPython 1.29.0** `ESP32_GENERIC`: arranca y responde en el REPL.
- **F0.5, motores.** `joltc.dll` (Jolt 5.7.0 estático, con un parche propio a joltc porque sigue en 5.6.0): 1,95 MB, solo KERNEL32. `wasmtime.dll` v50.0.1: 20,27 MB (0,68 MB la de `min\`). Los dos en exes Native AOT con `-warnaserror` y 0 advertencias; el cubo cae como Euler semiimplícito y el combustible corta el bucle infinito. Confirmado desde cero, salvo los tiempos.
- **F0.6, licencias.** Como estaba: 24 de 24 verificadas; QEMU en proceso aparte es obligatorio.

**Bloqueado o sin medir:**

- La barrera a 1 ms: no concluyente por la carga del equipo.
- Toda cifra de tiempo con el equipo en reposo (velocidad de icount, pasos de Jolt, combustible por segundo, cargas en frío).
- La variante `--enable-debug` del script del fork.
- Que «Jolt es determinista»: solo se compiló con `CROSS_PLATFORM_DETERMINISTIC`, sin prueba de dos corridas bit a bit.
- `THIRD-PARTY-wasmtime.txt` (`cargo about`): no hay Rust instalado. Hace falta para distribuir, no para F1.
- La compilación de QEMU no es reproducible bit a bit (MSYS2 y pacman sin fijar versión) y necesita una unidad `subst Q:` porque la ruta de `.entorno` tiene espacios.

**¿Replantear el §2.4? Sí, antes de F1.2**, en tres puntos (hecho el 16-nov: §2.4 (rev. F1)):

1. **El corte del cuanto.** «El módulo para la vCPU en `t+Q` con un temporizador de reloj virtual» no sirve: ese temporizador pasa por el bucle principal de QEMU y cuesta ≈ 40 µs, veinte veces la meta de < 3 µs. El corte tiene que hacerse dentro del hilo de la vCPU (presupuesto de icount hasta `t+Q` y barrera en ese hilo), con un parche en el fork.
2. **El modo fino.** La barrera con espera breve y evento cuesta ≈ 17–19 µs a 2 µs. O espera activa pura mientras dure el modo fino (un segundo núcleo ocupado: se cuenta en el presupuesto de CPU), o un cuanto fino de 20–50 µs. Hay que decidirlo midiendo en F1.1.
3. **El tiempo real.** Con shift=2 un firmware con `loop()` activo va a 0,15–0,27×: «la barra lo marca» deja de ser la excepción y pasa a ser lo normal para esos firmwares, y la cifra baja cuando el render y la física compiten por la CPU. Se diseña con 0,15× como peor caso. La alternativa, un shift mayor con la velocidad de CPU declarada en la tarjeta de la placa, cambia lo que mide un bucle con contador; queda como opción, no como defecto. El `shift=2` del §2.4 se confirma (1 instrucción ≈ 4 ns, `delayMicroseconds` exacto).

El resto del §2.4 se sostiene: icount obligatorio (TCG libre falla en tiempos), entradas exactas con salidas retrasadas Q, y el combustible de Wasmtime corta por instrucciones, así que es determinista. Del §5.1 se sostiene Jolt vía joltc. Lo que no entra es el peso de Wasmtime: 122,8 + 20,27 + 1,95 = 145,0 MB, más que los 140 aprobados; decisión para F4 (DLL `min\` con `.cwasm`, descarga opcional o subir el presupuesto).

**Recomendación para F1:**

1. **F1.1 puede empezar ya** (`Unicomp.Core.Cosim` con un micro falso): el cuanto es un parámetro. Que mida el coste de su barrera en proceso a 2, 20 y 50 µs, con espera activa y con evento, para cerrar el punto 2.
2. **Antes de F1.2**, en el fork: el corte del cuanto en el hilo de la vCPU (punto 1) y repetir la velocidad y la barrera (a 2 µs y a 1 ms, en la misma ventana) con el equipo en reposo y las corridas en `docs/evidencia/`.
3. **Antes de F1.6**, parches del fork: WPA2 en el AP o clave ignorada, clave del softAP fijada por el montaje, pull-ups (IO_MUX y RTC_IO), aviso de cambios de LEDC; y un esclavo I2C con registros en el anfitrión para probar sensores de verdad.
4. **Antes de F5 y de las pruebas de firmware de §3.8**: la prueba de determinismo de Jolt (dos corridas bit a bit, con y sin hilos).
5. **Antes de F4**: la decisión del peso de Wasmtime y `THIRD-PARTY-wasmtime.txt`.

## Estado de F1, lado C# (16-nov, rama `micros/f1-cs`)

Hecho, con el micro falso en proceso (`Unicomp.Core.Cosim.FakeMicro`) y con un módulo falso por proceso (`tests\Unicomp.FakeMcuModule`, que habla el protocolo de Rodaje y la región igual que hablará `unicomp-mcu-esp32`):

- **F1.1** `Unicomp.Core.Cosim`: mapa 1.0 con los vectores de conformidad, anillos con `PAD` y validación, `SharedMemoryMcu` (el lado del mundo de la barrera, las llamadas y la vigilancia), `IMcuEngine`, coordinador con fases W/M, retraso L, corridas de resto, escalera del modo fino y la barra «×0,15». Medida de la barrera en `experimentos.md` §15.
- **F1.2 (cliente)** `Services\Micros` en la App: el protocolo de módulos de Rodaje enlazado desde `externo/rodaje`, `ModuleMcu` (región con `CreateRegion`, eventos `Local\…`, `open` con sus parámetros, espera de la barrera 0), Job Object propio, búsqueda del módulo (Preferencias › Micros y física, `UNICOMP_ENTORNO`, `.entorno` hacia arriba). Matar el proceso deja el micro en rojo («El micro U1 se cerró (código -1)») y la simulación sigue con sus pines al aire.
- **F1.3** `McuPins` (Thevenin por intensidad, pulls de 45 kΩ salvo G34–G39, drenador abierto, PWM medio, EN con su pull-up), `CircuitMcuPort` (histéresis 0,75/0,25·VDD, flancos con el cruce interpolado, pista analógica de las 18 entradas, caída de tensión a EN, avisos de pines) y la integración en `LiveSimulation` (`IMcuHost`).
- **F1.4** `I2cBus` con la comprobación eléctrica y dispositivos de descriptor de nivel 2 (`Cosim\Devices\*.device.json`: BMP280 por registros con la compensación de Bosch despejada por bisección, AHT20 por comandos con CRC).
- **F1.5** el comparador del KY-024 da el instante exacto de cada conmutación (`ITimedSwitch`) y el flanco en G27 lleva ese sello: el firmware portado mide 20 y 150 km/h dentro del 0,01 %.

Decisiones propias (para revisar con el lado C):

1. **Retraso en las corridas de resto.** Con L = T_w − T′ (§2.4.2) y con el paso a modo fino, una salida de la corrida siguiente podía caer antes que una de la anterior. El mundo agenda cada salida en `máx(s + L, la anterior del mismo micro)`: nunca se desordenan, y en el caso normal es exactamente s + L.
2. **Sello de un dispositivo que conmutó en el paso anterior.** El comparador decide al aceptar el paso y su salida se ve en el MNA un paso después; si ese paso es el primero de una corrida, el sello se adelanta al inicio de la corrida (≤ 100 µs, una vez por milisegundo).
3. **Comprobación del I²C:** primero la alimentación del dispositivo direccionado (un módulo sin VDD tira el bus a través de sus pull-ups y el aviso de «falta el pull-up» confundiría), después dirección única y por último SDA y SCL. El largo del cable es un supuesto de 0,3 m (`I2cBus.CableMeters`) hasta que la frontera reciba el del 3D, y el bus se supone a 100 kHz.
4. **Magnitudes de los dispositivos** (T, HR, P del AHT20+BMP280): las declara el descriptor y se cambian con `LiveSimulation.SetQuantity`; el catálogo no se tocó (la pieza sigue sin `sensor`).
5. **Estado eléctrico en las llamadas:** el del final de la fase W (no interpolado al sello de la llamada).

Queda, en orden: F1.6 (monitor serie en la App: `LiveSimulation.Serial` ya guarda lo que sale por UART; y la Wi-Fi con el reenvío del 3333, que `ModuleMcu.ForwardedPort` ya elige), F1.7 (compilar con `arduino-cli` y dar la imagen a `ModuleMcuHost.SetFirmware`, que hoy no llama nadie en la App), F1.8 (autoprueba), `EstacionFirmwareTests` con QEMU (lado C), la barra informativa de «primera vez por sesión» y la tarjeta del micro en el inspector (§2.4.5), «Cerrarlo» para un micro que no responde y el `.paquete` del módulo (sesión de Rodaje).

## Resultado de F1.2, lado C (16-nov-2026)

Rama `micros/f1-c`. Cifras en `experimentos.md` §16 y evidencia en `docs/evidencia/f1-cuanto/`; prueba de humo `tools\qemu-anfitrion\humo.ps1`.

**Hecho:**

- **Parche 0001** (P1–P5 del §2.4.3) y **parche 0002** (lo del §2.4.7 que el módulo necesita para F1.2, más el ADC con sello de F1.3), en `native\qemu-esp32\parches\`. El script los aplica tras el `checkout -f` (antes limpia lo no versionado de `accel`, `hw`, `include` y `system`), escribe `parches.txt`, compila el módulo con la huella de los parches y deja el conjunto en `.entorno\qemu-esp32\modulo\`: `unicomp-mcu-esp32.exe`, la DLL tras `strip`, las 10 DLL de MSYS2, las dos ROM y `COPYING-QEMU.txt`.
- **Módulo** `native\unicomp-mcu-esp32` (`modulo.c`, `json.c`; `region.h`, la cabecera del ABI, en MIT como dice `LICENCIAS.md`): todo el §2.4.6 salvo lo de «Pendiente».
- **`tools\qemu-anfitrion\mundo-prueba.c`**: el mundo mínimo del reparto de pruebas, con los vectores de conformidad (`--vectores`), la validación de M2W (tamaños, sellos que no decrecen, `reachedNs − targetNs` en [0, 4)), el SHA-256 de M2W para el determinismo y las medidas (`medir-f1.sh`). Firmwares de prueba nuevos: `flancos.ino` (flancos con sello) y `conmuta.ino` (llenar M2W).
- **Verificado** lo que el §2.4.3 y el §2.4.9 marcaban:
  - levantar la interrupción de un GPIO en `stop_apply` no dispara «Raised interrupt while not in I/O function» (miles de flancos, sin tocar `can_do_io`);
  - `GPIO_STRAP` va en el orden MTDI, G0, G2, G4, MTDO, G5 (bits 5 a 0): con los niveles de la placa sale `boot:0x13`, como en la real;
  - con `-seed` el determinismo se cumplió en dos corridas de 10 s de la estación (`esp32_sens` usa `rand()` solo para los sensores táctiles, que la estación no lee); **corregido en la revisión de F1**: dos corridas no lo demostraban, 3 de 22 salían distintas, y las fuentes están en el §2.4.3 (parche 0004);
  - los bits de `SENS_SAR_MEAS_START1/2` (canal en 19–30, `START_SAR` en 17, hecho en 16) y la atenuación en `SENS_SAR_ATTEN1/2` (0x34 y 0x38, 2 bits por canal) dan las lecturas exactas.

**Diferencias con el §2.4 (rev. F1)**, que el lado C# tiene que saber:

1. **Entradas entre `T_w` y `reachedNs`.** El micro para entre 0 y 3 ns después del objetivo: icount corta por instrucciones de 4 ns y los saltos de `sleep=off` dejan el reloj fuera de los múltiplos de 4. Una entrada con sello en `[T_w, reachedNs)` no cabe en `[T_m0, T_w)` de la corrida siguiente: **va en la corrida siguiente con sello `T_m0`**, que es donde se aplica (`s' ∈ [s, s + 4 ns)`, lo que el §2.4.3 ya promete). Sin esto se pierden los flancos que caen justo en la frontera (la primera versión de `mundo-prueba` perdía todos los de 50 Hz, que caen en múltiplos de 1 ms).
2. **La parada sigue puesta durante `stop_wait`** (P4 no la pone a `INT64_MAX` antes de la barrera): con las dos CPU dormidas, el salto de reloj de `sleep=off` del bucle principal adelantaría el reloj mientras el micro espera al mundo. P3 no salta nada si la parada ya se alcanzó (solo despierta la vCPU), y `stop_apply` fija siempre la siguiente.
3. **`qemu_unicomp_cut()`**, nuevo en la API: parada en «ahora» y `cpu_exit` de la CPU en curso. Es el corte anticipado desde una retrollamada de E/S cuando M2W se llena: la corrida termina justo después de esa instrucción, con `endReason` = 1. Lo que no cupo espera en el módulo y sale primero en la corrida de resto. Una corrida de resto puede terminar sin avanzar (`reachedNs` = `T_m0`) si lo pendiente aún no cabe: el mundo vuelve a soltarla.
4. **`UART_TX` en una corrida posterior.** Si la línea está ocupada, el primer byte de un registro empieza después de `reachedNs`: el registro se publica en la corrida en la que empieza. Todo registro de M2W de una corrida tiene sello en `[T_m0, reachedNs]`.
5. **`RESET`** solo cuando se reinicia el chip o el PRO CPU (motivo 1 al encender, 2 por EN, 3 por software, 4 por un perro guardián); el arranque reinicia el APP CPU solo y eso no se avisa. Tras `RESET` van los `PIN_STATE` de todos los pines con el mismo sello. En la barrera 0, M2W ya trae el `RESET` 1 y los `PIN_STATE` iniciales en `t` = 0.
6. **EN:** el mundo manda `EN_LEVEL` = 1 en la corrida 1 para que el módulo conozca el nivel de partida. El reinicio va en el flanco de subida, y la vCPU no corre ni una instrucción entre ese flanco y el reinicio (el `RESET` 2 sale con el sello del flanco).
7. **`welcome`** lleva además `module.name` = «ESP32 emulado» (el protocolo de Rodaje lo pide). El resultado de `open` dice en `adcTable` que la inversa es provisional.
8. **API del parche 0002:**
   - `qemu_unicomp_pad_state(gpio, regs[4])`: habilitación y niveles de salida y de entrada; `GPIO_FUNCn_OUT_SEL`; `IO_MUX`; `GPIO_PINn`;
   - `qemu_unicomp_ledc_state(canal, out[4])`: `conf0`, frecuencia de su temporizador, ciclo en milésimas de %, resolución;
   - `qemu_unicomp_set_strap` y `qemu_unicomp_uart_can_receive`.
   Los avisos de pad salen de las retrollamadas de PICSimLab que ya había (`pout`, `pdir` y `psync` con los códigos 0x2000 y 0x4000) y de la escritura de `GPIO_PINn`.

**Medido** (`experimentos.md` §16):

- la estación a **0,30×** con cuantos de 1 ms (0,22× con el equipo más cargado); el cuanto de 1 ms cuesta un 1–2 %;
- un cuanto de 2 µs, 4,5–4,7 µs con la barrera (F0: 58–62 µs);
- el corte solo, **≈ 5 µs: no baja de los 3 µs** de la meta, así que, según el §2.4.4, el 1-Wire irá con respuesta agendada en el módulo (F4); el modo fino de 20–50 µs con evento queda como estaba;
- `perifericos.ino` a 6,6–6,8× (meta ≥ 5×);
- `reachedNs − targetNs` en [0, 3] ns en más de 1,5 × 10⁶ cortes, y M2W idéntico en dos corridas de 10 s.

**Pendiente (lado C):**

- **ADC (F1.3):** la tabla medida con `barrido_adc` (`adc-esp32-vref1100.csv`) y su inversa por puntos. Hoy la cuenta sale de la inversa del ajuste lineal del IDF (`esp_adc_cal`, Vref 1100 mV), con los coeficientes de ADC1 también para ADC2. El ruido (xoshiro256\*\* con splitmix64 y Box-Muller) y el `NOTICE` 1 de pin al aire ya están.
- **RTC_IO:** el fork no lo modela (es un `unimp`), así que los pull-ups y pull-downs de los pads RTC (G0, G2, G4, G12–G15, G25–G27, G32–G39) y el modo 3 (analógico) no salen en `PIN_STATE`; las salidas de G32 y G33 tampoco (el modelo de GPIO solo tiene `GPIO_ENABLE` para 0–31). Es un modelo nuevo para el parche 0002, en F1.3 con la frontera eléctrica.
- **Funciones directas del IO_MUX:** solo U0TXD en G1 se traduce a su señal; las demás se tratan como GPIO.
- **`NOTICE` 3** (periférico no emulado tocado): falta enganchar los `unimp` del fork.
- **Coste sin paradas** del módulo frente al anfitrión de F0 (del −4 al −20 %, causa no aislada) y todas las cifras con el equipo en reposo.
- **Parche 0003** (WPA2 o clave ignorada en el softAP, F1.6): la estación usa clave y su 3333 aún no responde; con `wifi_ap.ino` (AP abierto) el reenvío funciona.
- **El `.paquete`** del módulo y su carpeta de instalación (sesión de Rodaje). Hasta entonces Unicomp lo busca en `.entorno\qemu-esp32\modulo\` o en la ruta de Preferencias (§2.4.6).

## Resultado de F1 (unión de los dos lados, 16-nov-2026)

Rama `micros/f1` (une `micros/f1-cs` y `micros/f1-c`). El firmware real de la estación (`estacion_meteo.ino`, compilado con el `arduino-cli` del Arduino IDE) corre en QEMU dentro de `unicomp-mcu-esp32` y en paso cerrado con el MNA de la estación armada por su guía. Cifras en `experimentos.md` §17.

**Criterios de la tabla de F1:**

| # | Cumplido con | Resultado |
|---|---|---|
| F1.3 | `EstacionFirmwareTests.F1_3_…` (App, con QEMU) | 10, 25 y 60 °C: el firmware imprime 10,09 / 25,05 / 60,06 °C y `prueba_firmware.py` (sus `rNtcDe` y `tempDeR` en float32) con las tensiones del MNA da 10,071 / 25,057 / 60,073 °C: a menos de 0,03 °C. `vT` cae a ±1 mV de GPIO32 y el 3V3 por G35 da 3300 mV |
| F1.4 | `F1_4_…` | `# I2C: 0x38 0x77`, `BMP280 en 0x77, chip-ID 0x58`, `AHT20 en 0x38`; T, HR y P siguen a `SetQuantity` (31,5 °C, 72,5 %, 905,4 hPa) |
| F1.5 | `F1_5_…` | 20,0 y 150,0 km/h (13,78 y 103,35 Hz), con la ISR real (`dt_previo/3`) y los flancos con sello del comparador |
| F1.6 | `F1_6_…` y la pestaña Micro del banco | «cal?» por el monitor contesta; por `127.0.0.1:<puerto>` llegan la cabecera y las tramas del 3333 con la clave del softAP (parche 0003) |
| F1.7 | Botón «Compilar y cargar» (Ctrl+R) y Simular | **Criterio corregido en la revisión** (no se daba por cumplido «< 15 s la primera vez»): 9,4–14,9 s del clic a la primera salida serie con la imagen ya compilada (también la del Arduino IDE), según la carga del equipo; +16,6 s si `arduino-cli` compila con su caché caliente, ≈ 90 s en frío (§17) |
| F1.8 | Línea `micro:` de la autoprueba | La estación por su guía, compilada por la misma acción del botón, 10 s simulados y el serie comparado con el MNA, el monitor y el 3333 |

**Lo que hizo falta para unir los dos lados** (cada uno con su prueba):

1. **Sello mínimo de W2M.** El micro para hasta 3 ns después de `T_w` y el módulo rechaza (y se cierra) con un sello por debajo de su `T_m0`; el coordinador daba a un flanco de principio de corrida el instante del mundo, que podía quedar 0–3 ns antes. Ahora cada entrada lleva `máx(sello, reachedNs)`: es la diferencia 1 del lado C, que el lado C# no aplicaba.
2. **Pines de arranque.** El primer `PIN_LEVEL` (t = 0) se leía del MNA sin resolver (todo a 0 V y VDD = 0, así que «alto»): el registro de arranque salía `0x3f`. Ahora `PinState.Reset` lleva los pulls de la hoja en G0, G5 y G15 (arriba) y G2, G4 y G12 (abajo), y el mundo da un paso del MNA antes de abrir los micros (descontado del primer tramo): sale `boot:0x13`, como la placa.
3. **EN en la corrida 1** (`EN_LEVEL` con t = 0), como pide la diferencia 6; el micro falso reinicia solo en el flanco de subida, como el módulo.
4. **RX0 sin conectar** lo lleva el puente USB de la placa en reposo alto: ni aviso de «al aire» ni flancos.
5. **El exe AOT** corre en globalización invariante: los textos de la cosimulación pedían la cultura «es-ES», que ahí lanza, y el hilo de la simulación moría al publicar la velocidad. Van con `SpanishNumbers.Culture` y una prueba impide volver a pedir culturas. El hilo suelta además 1 ms entre tramos cuando hay micros (va siempre por detrás y la interfaz no llegaba a tomar el candado).
6. **Rearmar** abre otro proceso con la misma imagen: espera a que el anterior la suelte.

**Nuevo:**

- **Parche 0003** (`native\qemu-esp32\parches\0003-unicomp-wpa2-softap.patch`): la estación del PC hace el lado del suplicante del saludo WPA2-PSK de 4 vías (PMK por PBKDF2-SHA1, PTK por PRF-384, MIC con HMAC-SHA1, con la cripto de QEMU) con la clave de la propiedad `esp32_wifi.softap-password`; como el cifrado por hardware del MAC no está emulado, las tramas van en claro con su cabecera CCMP (la que el invitado deja para el hardware se quita al salir y se pone al entrar). Sin clave el AP abierto sigue igual. El módulo la recibe en `network.softApPassword` y la App la saca del sketch (`WiFi.softAP("red", "clave")`, con literal, constante o `#define`).
- **Monitor serie** (pestaña Micro del banco, Ctrl+Mayús+M): el texto de la UART se publica tras cada tramo y se lee sin el candado de la simulación; lo escrito entra por `LiveSimulation.SendSerial` al principio de la corrida siguiente, a la velocidad de la línea (la de lo último que el micro escribió por esa UART). Se guardan los últimos 48 K caracteres y se enseñan 16 K. La pestaña dice el puerto: «TCP 127.0.0.1:N → 3333 del micro».
- **Compilar** (`ArduinoCli`, `MicroBench`): `arduino-cli compile --fqbn … --format json` sin `--output-dir` (con él el núcleo 3.x escribe `build\` dentro de la carpeta del sketch), la imagen unida se lee de la carpeta de compilación que da el JSON (la misma del Arduino IDE para ese sketch: lo compilado allí cuenta) y se guarda en una caché por la huella del sketch (placa, nombres y contenido de sus fuentes). El programa de cada micro es `ComponentInstance.Firmware` (la carpeta del sketch, se guarda en el montaje y se deshace); Simular compila antes de arrancar si el sketch cambió. Preferencias › Micros y física tiene la ruta de `arduino-cli`.

**Decisiones propias:**

- La clave del softAP sale del texto del sketch; si se arma en tiempo de ejecución no se encuentra y el 3333 de un AP con clave no responde (shortcut anotado en `ArduinoCli.SoftApPassword`). La alternativa del §2.5, que la fije el montaje, queda para cuando el montaje tenga «red del aula».
- Un micro cargado desde un sketch solo se emula mientras su componente siga teniendo ese programa: otro montaje con un M1 sin programa no hereda la imagen.
- La imagen de cada micro es una copia propia por carga (el módulo guarda la NVS en ella); las de otras sesiones de más de un día se borran.

**Pendiente** (la lista al día está al final de «Revisión de F1»):

- F1.7 «< 15 s la primera vez»: se cumple si el sketch ya estaba compilado (en Unicomp o en el Arduino IDE); si `arduino-cli` tiene que compilar, solo él tarda 16,6 s con caché caliente y ≈ 90 s en frío en este equipo. Bajarlo pide tener `arduino-cli daemon` vivo (se ahorra su arranque de 3,8 s) o compilar en segundo plano al abrir el montaje: tarea aparte.
- Velocidad en la App: ×0,12–0,16 con la estación (×0,2 en las pruebas); el primer segundo va a ×0,05.
- Lo de interfaz del §2.4.5 (barra de «primera vez», tarjeta del micro en el inspector, «Cerrarlo» con `ModuleMcuHost.Micro(ref).Kill`, el micro en gris), el trazador serie y el resto del §3.5 (velocidad, fin de línea, marcas de tiempo, guardar, hexadecimal, socket TCP del UART).
- Los pendientes del lado C (tabla medida del ADC, RTC_IO, IO_MUX, `NOTICE` 3, coste sin paradas) y el `.paquete` del módulo (sesión de Rodaje).

## Revisión de F1 (16-nov-2026): arreglos tras la revisión independiente

Un revisor encontró tres fallos importantes y nueve menores, y dio por no demostrados dos criterios. Lo que quedó:

| # | Hallazgo | Arreglo | Prueba |
|---|---|---|---|
| 1 | El micro emulado no era determinista (3 de 22 corridas iguales con otro M2W; reproducido: 4 SHA en 22) | Parche 0004 (salto de `sleep=off` solo en el hilo de la vCPU, orden fijo de las CPU por vuelta, `rand()` y reloj real fuera de la Wi-Fi y de `esp32_sens`); red aislada sin SLIRP y SLIRP sin IPv6; en C#, las corridas no dependen del tramo pedido ni el cuanto fino del número de núcleos (§2.4.2, §2.4.3) | 30 corridas de 3 s con el mismo SHA-256, y otras 48 con seis procesos a la vez (`docs/evidencia/f1-cuanto/determinismo.txt`); queda un residuo en el contador de instrucciones (ver «Pendiente real»); `EstacionFirmwareTests.Diez_corridas_con_tramos_distintos_dan_la_misma_traza` (QEMU, por `LiveSimulation`, tramos al azar); `El_mismo_montaje_da_la_misma_traza_con_y_sin_nucleo_libre` |
| 2 | Una excepción en el hilo «Simulación» tumbaba `Unicomp.exe` | En la ruta de los micros, `CosimCoordinator.Abort`: los micros quedan en rojo («Error interno del micro U1: …») y el circuito sigue; un micro que no se puede unir, `Reject`. Cualquier otra excepción del hilo para la simulación con el aviso `SIMULACION_ERROR` y la causa (`LiveSimulation.Failure`) | `CosimRobustnessTests` (error interno, micro que no se une, excepción en el hilo) |
| 3 | El latido lo subía el hilo de control del módulo: una vCPU colgada seguía «latiendo» y `Await` no acababa nunca | El latido lo sube la vCPU en cada parada (`hk_stop_wait`, `hk_stop_apply`); mientras el mundo atiende una llamada el plazo no cuenta. Sin latido en 5 s: `Hung`, se mata el proceso, micro en rojo y el mundo sigue. La pestaña Micro avisa desde 1 s («U1 no responde…») y tiene «Cerrarlo» | `ModuleMcuTests.Un_modulo_que_no_avanza_queda_en_rojo_por_no_responder_y_el_mundo_sigue` (módulo falso con el proceso vivo y el micro parado); `Una_llamada_larga_no_cuenta_como_micro_colgado` |
| 4 | Cortes sin avanzar sin tope; datos del hijo sin validar | Tope de 64 cortes seguidos sin avanzar (`InvalidData`); un `doneSeq` que no es ni la corrida suelta ni la anterior es dato inválido; el resultado de `open` se lee con `TryGet` | `Un_modulo_que_corta_sin_avanzar…`, `Un_doneSeq_adelantado…`, `Un_resultado_de_open_con_tipos_raros…` |
| 5 | Avisos sin tope | Los de la frontera y del bus I²C van por clave sin cifras (uno por causa, con el texto al día); `NOTICE` con tope de 32 por micro y 18 por código; 128 en el coordinador | `Los_avisos_del_micro_tienen_tope`, `Un_aviso_del_bus_con_una_tension_que_cambia_es_uno_solo` |
| 6 | Un `.efuse` por sesión en `%TEMP%` | Van en `%TEMP%\unicomp-mcu-esp32\<pid>.efuse`; el módulo borra el suyo al salir y, al abrir, los de procesos que ya no existen. El anfitrión espera hasta 5 s a que los micros salgan solos antes de cerrar el Job Object; las copias de la imagen de sesiones muertas se borran al cargar | `Matar_el_modulo_a_mitad_de_la_estacion…` (QEMU), `Cerrar_el_anfitrion_deja_salir…`, `Las_copias_de_la_imagen_de_sesiones_muertas_se_borran` |
| 7 | Comas en las rutas de `-drive` | Se doblan (`qemu_opt_path`) | Por lectura; sin prueba automática (pide una carpeta con coma y el módulo real) |
| 8 | `GetInt32`/`GetUInt32` fuera del `catch` | `TryGet` con comprobación de tipo en `ModuleMcu` y `ArduinoCli.Parse` | `ArduinoCliTests`, `Un_resultado_de_open_con_tipos_raros…` |
| 9 | La interfaz esperaba con el candado tomado | Abrir espera fuera del candado (`WaitMicros`, `IMcuEngine.WaitReady`); rearmar no espera al proceso anterior (lo espera el nuevo en su arranque); `Adc` y `Node` leen la instantánea; con micros el tramo dura ≈ 50 ms de pared a la velocidad medida. **Queda:** un micro que deja de latir retiene el candado hasta 5 s (lo corta «Cerrarlo», que no pasa por el candado) | Las de arriba |
| 10 | Pruebas con poco valor | Con el `unicomp-mcu-esp32` real: matar el proceso, determinismo y sin pull-ups | `EstacionFirmwareTests` |
| 11 | La ruta personal del sketch compilada en el exe | `McuModuleLocator.StationSketch`: `UNICOMP_ESTACION_FIRMWARE` o `.entorno\estacion\estacion_meteo` (un enlace, fuera de git); sin él, la autoprueba dice «micro: omitida, falta el sketch…» y las pruebas con QEMU se omiten (`probar.ps1` las cuenta) | — |
| 12 | Licencias de la carpeta del módulo | `compilar-qemu-esp32.sh` copia `LICENSE` y `COPYING.LIB` de QEMU, `licencias\<paquete>` de cada DLL de MSYS2 con `paquetes-msys2.txt` (versiones exactas), `fuentes\` (los parches y el módulo) y `LEEME-FUENTES.txt` con el commit del fork, la huella de los parches y la oferta de código fuente. Para publicar sigue haciendo falta lo de `legal.md` (el `-fuente.tar` y aclarar la licencia de las ROM) | — |

**Criterios que el revisor dio por no demostrados:**

- **F1.4, sin pull-ups:** `Sin_pull_ups_el_firmware_real_no_encuentra_los_sensores_y_el_bus_dice_la_causa` (QEMU): con el módulo AHT20+BMP280 sin sus resistencias, el firmware real imprime «I2C: ningun dispositivo» y «AHT20: no encontrado en 0x38», y el aviso `MICRO_BUS` nombra el pull-up y el NACK.
- **F1.7:** el criterio «< 15 s la primera vez» **no se cumple en general y se corrigió en la tabla del §9.2**: 9,4–14,9 s con el sketch ya compilado, +16,6 s si `arduino-cli` compila con su caché caliente y ≈ 90 s en frío. No se añadió la compilación en segundo plano al abrir el montaje: dos `arduino-cli` a la vez sobre la misma carpeta de compilación y el consumo de CPU al abrir piden su propio diseño (queda para F2, con `arduino-cli daemon`).

**Pendiente real de F1:**

- Determinismo con SLIRP montado (el 3333 reenviado, que es como abre la App): 1 de 10 corridas distinta. Arreglarlo pide entregar la red en el hilo de la vCPU a tiempo virtual; hasta entonces los escenarios del §3.8 van con la red aislada.
- Determinismo con la red aislada: la traza (M2W, serie, instante final) sale igual en 78 de 78 corridas de `mundo-prueba` (30 seguidas y 48 con seis procesos a la vez) y en la prueba con QEMU, pero **el contador de instrucciones sale 1 más alto en una de cada ~30** (1 de las 30 seguidas y 1 de 10 en la prueba con el equipo cargado: un salto de reloj de `sleep=off` 4 ns más corto, sin efecto visible en la traza). Queda alguna dependencia del reloj de pared dentro de QEMU sin localizar (sospecha: un `cpu_exit` llegado de otro hilo que acorta el turno de una CPU); la prueba exige la traza idéntica y admite ±4 instrucciones, y lo dice.
- Lado C: tabla medida del ADC (hoy la ideal), RTC_IO, IO_MUX, `NOTICE` 3 y el coste sin paradas.
- Interfaz del §2.4.5: la barra de «primera vez por sesión» y la tarjeta del micro en el inspector (con el micro en gris). «Cerrarlo» ya está en la pestaña Micro; falta en la tarjeta.
- El resto del §3.5 (trazador serie, velocidad, fin de línea, marcas de tiempo, guardar, hexadecimal).
- El `.paquete` del módulo: lo hace la sesión de Rodaje.
- Sin prueba automática: las comas en las rutas (hallazgo 7) y el borrado del `.efuse` al cerrar la ventana de la App (se prueba con el anfitrión).

## Resultado de F2, primera mitad (F2.1, F2.2 y F2.4): hecha el 16-nov en `micros/f2-ide`

**Hecho:**

- **F2.1** (`Unicomp.Core.Code`): `TextBuffer` (tabla de piezas con los saltos de línea indexados por búfer: línea de un desplazamiento y principio de línea por búsqueda binaria), `CodeDocument` (UTF-8 con o sin BOM y CRLF/LF como venga, Windows-1252 si no es UTF-8; deshacer por grupos que junta escribir y borrar por palabras; cada cambio sale con su rango de antes y la versión, lo que pide `didChange`), `CodeEditing` (varios cursores, columna, Ctrl+D, pares, sangría tras «{», comentar, mover y duplicar líneas, portapapeles por líneas) y `TextSearch` (regex .NET, palabra entera, mayúsculas, reemplazar todo en un paso, buscar en el proyecto). Además el léxico de C++ de Arduino con su estado entre líneas, el resaltado incremental, el plegado, los diagnósticos y el tamaño del JSON de `arduino-cli` (`CompileReport`) y los programas dentro del montaje (`CodeWorkspace`, `codigo/U1/…`, con `Fqbn` por micro en `ComponentInstance`).
- **F2.2** (`Views/Code/CodeEditor`): control propio con Direct2D y DirectWrite sobre un `SwapChainPanel` (sin ventana hija); margen con números, puntos de parada y plegado; guías de sangría, minimapa, llave pareja y subrayado ondulado de diagnósticos; IME por `CoreTextEditContext`; UI Automation con `ITextProvider`/`ITextRangeProvider` (`CodeEditorAutomationPeer`). Presupuestos del §8.3 cumplidos con margen (`experimentos.md` §19). Las teclas que son del editor no llegan a los atajos de la ventana (`KeyFocus.Code`).
- **F2.4** (`Views/Code/CodeView`, Ctrl+5): proyecto por micro dentro del montaje o enlazado, archivos en pestañas, placa (FQBN, con `board listall`), Verificar y Compilar y cargar (Ctrl+R, el mismo camino y la misma caché que el banco), problemas, salida, tamaño contra la placa y buscar y reemplazar. **Criterio cumplido:** el error de sintaxis escrito en el editor sale subrayado en `estacion_meteo.ino:481` (autoprueba, línea `codigo`).
- **API para el LSP (F2.3):** `ICodeIntelligence` (autocompletado con sus caracteres de disparo, ayuda, firma, definición, renombrar), `CodeFile.SetDiagnostics(fuente, …)` (cada fuente sustituye solo los suyos) y `SetSemanticTokens`; el control ya enseña lista, ayuda, firma y renombrar, y abre otros archivos por `NavigateRequested`/`EditsRequested`. Sin LSP manda `WordIntelligence`.

**Decisiones de esta ronda:**

- Los diagnósticos vienen de `builder_result.diagnostics` de `arduino-cli --format json`, no de `-fdiagnostics-format=json` de GCC (el §3.3 lo pedía, pero hace entrar en pánico al detector de bibliotecas de `arduino-cli` 1.6; medido).
- La pestaña es **Ctrl+5**: Ctrl+4 ya es Mecánica (D-015).
- Por dentro el documento es todo `\n`; el final de línea mayoritario del archivo es el que se escribe al guardar (un archivo con finales mezclados queda con uno solo).
- Un sketch enlazado con cambios se guarda al compilar, con Ctrl+S, al guardar el montaje y al cerrar o cambiar de montaje (como el Arduino IDE 2 con «guardado automático»); uno de dentro del montaje es parte del montaje y lo marca como cambiado al editar.
- Los avisos del compilador van en «Ninguno» de serie: comparte la caché de compilación con «Compilar y cargar» del banco.

**Pendiente:**

- **Compilar la estación en < 10 s (incremental): no se cumple** (22,7–24,4 s con `arduino-cli compile` aun sin cambios). Casi todo es el arranque de `arduino-cli`, la búsqueda de bibliotecas y el enlazado: pide `arduino-cli daemon` (gRPC) con la instancia viva, que encaja con F2.5/F2.6.
- Verificado solo por la API: el IME con un IME de verdad (japonés) y Narrador hablando (la autoprueba no puede teclear ni oír); hace falta la prueba a mano de Daniel. Que TSF entregue también las letras normales por `TextUpdating` está cubierto con una deduplicación (la primera letra que llega por los dos caminos se escribe una vez), sin probar con teclado real.
- Del §3.1: el modo dividido Código más Montaje (el doble clic en un micro del 3D ya abre su código).
- Del §3.2: arrastrar y soltar texto dentro del editor, renombrar y borrar archivos del sketch desde sus pestañas, y la búsqueda en el proyecto con reemplazo.
- Lo de las rondas siguientes de F2: F2.3 (LSP), F2.5 (gestor de placas y bibliotecas, `sketch.yaml`), F2.6 (paquete de la cadena), F2.7 (monitor y trazador completos), F2.8 (subir a la placa real), F2.9 (tarjeta de la placa en el catálogo).
## Resultado de F2, segunda mitad (F2.3, F2.5–F2.9): hecha el 16-nov en `micros/f2-ide`

**Cifras:** 2590 pruebas (2139 Core + 451 App), 0 advertencias; autoprueba completa en verde con la línea `serie` (trazador con las 13 series de la estación, 8 visibles, T_C con su tiempo de `t_ms`; 2 tramas por la UART en 127.0.0.1:4001). Un trazador con el registro de arranque del ESP32 delante del encabezado salía con series basura («configsip», «len»): al llegar un encabezado CSV seguido de una fila de números con tantas columnas, lo anterior se olvida (prueba; un mensaje de texto suelto, como «Leyendo sensores», no borra las series).

**Hecho:**

- **F2.3, cliente LSP propio** (`Unicomp.Core.Code.Lsp`): `JsonRpcConnection` (cabeceras `Content-Length` por stdio, peticiones con `$/cancelRequest`, notificaciones y peticiones del servidor) y `LspClient` (`initialize`, `didOpen`/`didChange` incremental desde `CodeDocument.Changed`, `didSave`, completion, hover, signatureHelp, definition, rename, publishDiagnostics), todo con `LspJsonContext` (generador de fuente). En la App, `ArduinoLanguageServer` arranca `arduino-language-server -clangd … -cli … -cli-config … -fqbn …` en el Job Object de los micros y `CodeIntelligenceHub` es lo que ve el editor: el LSP cuando está listo (4 s de paciencia por petición) y, mientras, las palabras de Arduino; dentro del pin de `pinMode`/`analogRead`/… pone delante los pines de la placa con su ADC, táctil y arranque (`BoardPins`). Una lista recortada de clangd (las 100 mejores) se vuelve a pedir al seguir escribiendo. **Criterio:** `ArduinoLanguageServerTests` contra el servidor y el clangd del Arduino IDE 2 con la estación: `Wire.` da `begin` y `requestFrom` (métodos de `TwoWire`), `digitalRead(A6` da la macro de la variante, `analogRead(` da los pines de la tarjeta y una llamada a una función que no existe sale como error en su línea **sin compilar**, y se va al borrarla.
- **Errores falsos de clangd:** con el núcleo ESP32 3.3.12 el clangd 14 del IDE marca `isnan` sin declarar y `HardwareSerial` que no es `Print` en código que GCC compila (medido con la estación). `DiagnosticBaseline`: lo que clangd dice de un archivo que se sabe que compila (compiló aquí o su imagen está en la caché propia o en la del IDE) queda de base por mensaje y texto de la línea y no se enseña; tras cada compilación buena se rehace. Lo que escribe el alumno sí sale aunque la línea se mueva.
- **F2.5, gestor de placas y bibliotecas** (Proyecto › Gestor de bibliotecas / de placas): buscar en lo instalado o en el índice, instalar una versión, quitar y «Actualizar índices», todo con `arduino-cli … --format json` (`ArduinoPackages` lee `core list/search`, `lib list/search/examples` y `board list`). **`sketch.yaml`**: «Fijar las versiones» compila con `--dump-profile` y escribe el perfil de la placa con la plataforma (y su índice si es de terceros) y las bibliotecas que de verdad se usaron, más `default_fqbn`; al compilar, lo usado se compara con lo fijado y cada diferencia sale en Problemas («[sketch.yaml] RF24: el proyecto fija 1.6.2 y está instalada la 1.7.0»). **Criterio:** `ArduinoE01Tests` compila la estación con `USAR_E01 = 1` con la RF24 1.6.2 ya instalada y deja `sketch.yaml` con `esp32:esp32 (3.3.12)` y `RF24 (1.6.2)` (113,7 s en frío la primera vez, medido a mano; no se instaló nada).
- **F2.6, detección de la cadena** (`ArduinoToolchain`): Preferencias (el exe o su carpeta; si está dentro del IDE cuenta como el IDE), el Arduino IDE 2 para todos y para el usuario (con su `~\.arduinoIDE\arduino-cli.yaml`, así se usan sus mismos núcleos, bibliotecas y bloc), el paquete `unicomp-cadena-arduino` y el PATH. Cada orden de `arduino-cli` lleva `--config-file` cuando lo hay. Preferencias › Micros y física dice de dónde sale, con qué configuración y si hay autocompletado y formato.
- **F2.7, monitor y trazador** (pestañas «Monitor serie» y «Trazador» de la pestaña Código, un micro a la vez, el que se ve): velocidad (con el aviso y «Cambiar a…» si no es la del micro: con otra velocidad no se enseña nada, como en la placa real), fin de línea, marcas de tiempo **virtuales** (cada línea con el instante simulado de su primer carácter: `SerialLog`), filtro, Seguir, Limpiar, Guardar y enviar texto o bytes en hexadecimal. El trazador (`SerialPlot`) lee el formato del Arduino IDE 2 (`valor` o `nombre:valor`, por comas, espacios o tabuladores) y el CSV con encabezado de la estación (la x sale de `t_ms`), con hasta 8 series visibles de 32, escala automática, ventana de 5 s a «Todo», pausa y CSV. **El UART por socket:** `SerialSocketBridge` abre la UART0 de cada micro con programa en `127.0.0.1:4001` y siguientes (solo local); lo que manda el cliente entra por su RX. **Criterio:** la línea `serie` de la autoprueba: con la estación corriendo, el trazador tiene sus series (T_C con su tiempo de `t_ms`) y las dibuja, el monitor enseña la última línea y por el puerto de la UART llegan tramas (`autoprueba-trazador.png`).
- **F2.8, subir a la placa real:** Proyecto › «Subir a la placa real (USB)…»: `board list` con el puente reconocido por VID (CP210x, CH340, FTDI, USB de Espressif), compilar y `upload` con la salida de esptool línea a línea (barra con su porcentaje), el aviso de mantener BOOT a los 4 s de «Connecting…» y un texto por fallo (no entra en modo de carga, puerto ocupado, sin placa). Su prueba es a mano (punto 120 de `pruebas-a-mano.md`).
- **F2.9, tarjeta de la placa:** el bloque `mcu` del §2.7 para las tres placas (`build\electrico.json`, datos de Gemini sacados de `pins_arduino.h` y `boards.txt` instalados; `exportar-biblioteca.py` lo copia) y `McuCard` en Core. La usan la ficha «Tarjeta de la placa» del inspector (lo no emulado en gris), la placa por omisión de cada pieza (la de 30 pines compila ya para `esp32doit-devkit-v1`), el autocompletado de pines y **`BoardLint`**, los avisos del código («[placa]» en Problemas, medio segundo después de dejar de escribir): salida o pull-up en G34–G39, `analogRead` de ADC2 con Wi-Fi («use G32–G39»), sin ADC, pines de la flash, G12 de arranque, UART0 con `Serial`, LEDC imposible (frecuencia × 2^bits > 80 MHz), DAC/táctil/BLE no emulados. En la simulación, el puerto del micro avisa también si el programa pone G34–G39 como salida. **Criterio:** `CatalogJsonTests.Las_tres_placas_traen_su_tarjeta` y `BoardLintTests` (ADC2 con Wi-Fi y G34 como salida).

**Decisiones de esta ronda:**

- **Sin `semanticTokens`:** con esa capacidad del cliente, el `arduino-language-server` del Arduino IDE 2.3 no contesta a `initialize` (medido); los colores siguen siendo los del léxico propio y `DecodeTokens` queda para otro servidor.
- `initialize` tarda: el servidor no contesta a `didOpen` hasta tener la base de compilación (≈ 60 s en frío con el ESP32); se esperan hasta 5 min y mientras manda `WordIntelligence`. clangd 14 no da `labelDetails`: la firma viene en la etiqueta y se separa con `filterText`.
- Compilar sigue sin `--profile`: con un perfil, `arduino-cli` instala sus propias copias de la plataforma y las bibliotecas (descarga). `sketch.yaml` fija y avisa; compilar con exactamente lo fijado queda para cuando el gestor lo pueda instalar.
- El monitor y el trazador completos van en la pestaña Código; la pestaña Micro del banco se queda con su monitor sencillo de F1.
- Con otra velocidad en el monitor no se enseña texto (en la placa real sería basura): se avisa y se ofrece cambiarla.

**Paquete `unicomp-cadena-arduino` (lo prepara la sesión de Rodaje):** módulo de Rodaje (`"kind": "module"`, `"protocol": 0`, como los codificadores GPL) que se instala en `%LOCALAPPDATA%\Unicomp\modulos\unicomp-cadena-arduino\` (Unicomp lo busca ahí y en `.entorno\cadena-arduino`). Contenido, plano en esa carpeta:

| Archivo | De dónde | Licencia | Tamaño (medido) |
|---|---|---|---|
| `arduino-cli.exe` | arduino/arduino-cli 1.6.0, Windows x64 | GPL-3.0 | 39,7 MB |
| `arduino-language-server.exe` | arduino/arduino-language-server (el del IDE 2.3) | AGPL-3.0 | 17,8 MB |
| `clangd.exe` | LLVM 14 (el que trae el IDE) | Apache-2.0 con excepción LLVM | 26,2 MB |
| `clang-format.exe` | LLVM 14 | Apache-2.0 con excepción LLVM | 2,1 MB |
| `arduino-cli.yaml` | lo escribe Unicomp al instalar (`ArduinoToolchain.WritePackageConfig`) | — | — |
| `LICENCIAS.txt` | los textos de las tres licencias | — | — |

Total ≈ 86 MB. El `arduino-cli.yaml` pone los datos en `%LOCALAPPDATA%\Unicomp\arduino\datos` (núcleos), el bloc en `…\arduino\bloc` (bibliotecas), la descarga en `…\datos\staging` y el índice del ESP32 (`https://espressif.github.io/arduino-esp32/package_esp32_index.json`). Tras instalar el paquete, el primer «Compilar» sin núcleo dice que falta y el gestor de placas instala `esp32:esp32` (≈ 1,85 GB, §3.3). El paquete no lleva núcleos ni bibliotecas. `legal.md` debe nombrar las tres licencias antes de publicarlo (AGPL del servidor de lenguaje: se distribuye sin modificar, con su fuente enlazada).

**Pendiente:**

- **Compilar la estación en < 10 s (incremental): sigue sin cumplirse** (§8.3); hace falta `arduino-cli daemon` (gRPC) con la instancia viva, que el servidor de lenguaje también aceptaría (`-cli-daemon-addr`). Sin cliente gRPC propio en esta ronda.
- **Instalar RF24 1.6.2 desde el gestor** no se probó (no se descarga nada en las rondas); ya estaba instalada y la estación compila con ella. La prueba de instalar va a mano (punto 128).
- **«Instalación limpia sin el Arduino IDE compila la estación»** (criterio de F2.6): depende del paquete de Rodaje y de bajar el núcleo (≈ 1,85 GB); la detección y la configuración propia están y tienen prueba, la instalación limpia no se pudo hacer aquí.
- La prueba a mano de Daniel: subir a la NodeMCU-32S (F2.8), el IME y Narrador con teclado y voz reales, el UART desde pyserial (puntos 120–129 de `pruebas-a-mano.md`).
- El modo dividido Código más Montaje, arrastrar texto en el editor, renombrar y borrar archivos desde sus pestañas y reemplazar en todo el proyecto (de la primera mitad).
- `dist\biblioteca\catalogo.json` de este árbol lleva el bloque `mcu` fundido a mano desde `electrico.json` (sin Blender); al unir a `main`, `build\exportar-biblioteca.py` lo regenera con el campo nuevo.
- Avisar de ADC2 con Wi-Fi también en la simulación (hoy solo en el código): el módulo tendría que decir cuándo lee el ADC2 con la radio encendida.

**Revisión de la ronda (16-nov, `micros/f2-ide`):** 2593 pruebas (2140 Core + 453 App), 0 advertencias, autoprueba con salida 0. Revisión propia del diff entero (la de lectura por la Cuadrilla no se pudo lanzar: Gemini, ChatGPT y Devin sin cuota). Arreglado, cada cosa con su prueba:

- **Aviso de BOOT al subir:** esptool escribe «Connecting....» punto a punto sin saltar de línea, así que leyendo por líneas el aviso no salía nunca mientras esperaba. Ahora se lee la línea a medias y un reloj aparte avisa a los 4 s aunque no llegue nada más (`ArduinoCliTests.La_subida_avisa_de_BOOT_…`, con un arduino-cli falso que imita a esptool sin placa en modo de carga).
- **Trazador:** cualquier línea de dos palabras («Leyendo sensores», «WiFi conectado») se tomaba por un encabezado CSV y borraba todas las series en cada vuelta del `loop`. El encabezado solo vale si le sigue una fila de números con tantas columnas. La ventana de tiempo empieza en el primer dato hasta llenarse (antes los primeros 30 s salían apretados a la derecha) y los números del eje van con coma decimal.
- **`BoardLint`:** quitaba los sufijos `u`/`l` también a los nombres, así que `LED_AZUL` o `PANEL` no se resolvían y sus avisos no salían.
- **JSON-RPC:** un `Content-Length` que no es un número (o no cabe en un `int`) mataba el hilo lector sin cerrar la conexión y las peticiones se quedaban colgadas; un mensaje con un campo de tipo raro, o que un oyente no sabe leer, cerraba el servidor entero. Ahora lo primero cierra la conexión y lo segundo se salta.
- **Paquete de la cadena sin `arduino-cli.yaml`:** `WritePackageConfig` no lo llamaba nadie, así que con el paquete recién instalado `arduino-cli` habría usado el `Arduino15` del usuario. Se escribe la primera vez que se detecta el paquete.

Quedan, menores: «Pausa» del trazador no sigue al cambiar de micro; cerrar el diálogo de subida no cancela la subida; `ArduinoToolchain.Detect` mira el disco en cada uso de `MicroBench.Cli`; la prueba LSP con «digitalRead(A» acepta A0 o la lista recortada (la de «A6» es la que vale).

## Resultado de F4, primera mitad: hecha el 17-nov en `micros/f4-comportamientos`

Primera mitad de la ficha F4 (§9.2): `IDeviceModel` v1, descriptores con su evaluador, anfitrión Wasm con combustible, pestaña Comportamiento, paquetes `component` (formato y carga local) y MNA disperso. Los dispositivos (servo, PCA9685, A4988, LCD, SSD1306, DS18B20, HC-SR04, zumbador, MPU6050) son la segunda mitad y entran sin tocar el núcleo: una fábrica en `BuiltInDevices.All` (C#) o un `*.device.json` (descriptor o Wasm). Cifras en `experimentos.md`, «F4. MNA disperso y combustible de Wasm».

**Qué hay (`Unicomp.Core.Devices`):**

- **`IDeviceModel` v1** con las cuatro caras del §4.2 como miembros opcionales (métodos por defecto de la interfaz): `Electrical` (un `Element`), `OnPin`, `OnPwm`, `OnI2c` (evento a evento: inicio, byte escrito, byte pedido, fin, como lo entrega lcgamboa), `OnSpi`, `OnUart`, `OnOneWire`, `OnTimer`, `Physics(IPhysicsContext, dt)` (contrato con nombres para F5: `TryRead("distance")`, `Apply("torque")`), `Visual` (valores con nombre, texto y framebuffer RGBA), `Registers` (el mapa vivo para la pestaña), `Snapshot`/`Restore` y `Fault`. `DeviceInfo` lleva pines con papel y pin de la pieza, alimentación, dirección I²C, holgura de lazo rápido (§2.4.4) y magnitudes con su rango.
- **`IDeviceHost`**: tiempo del mundo de la llamada, semilla determinista (FNV de pieza y modelo), parámetros de `electrico.json`, magnitudes de la pieza (compartidas por sus chips), agenda (`Schedule` → `OnTimer`), salidas (`SetPin` alto, bajo o alta impedancia) y registro de transacciones (2000 por modelo).
- **`DeviceBank`** (`CircuitSimulation.Devices`): al armar el circuito crea los modelos de cada pieza desde `DeviceRegistry`, añade su cara eléctrica y un `DevicePinDriver` con sus salidas (50 Ω a VDD o a GND, o al aire), y en cada paso del MNA (`LiveSimulation` llama a `Advance`) pasa los flancos de sus entradas con histéresis (0,3–0,7 de su VDD) y dispara la agenda en orden (tiempo y llegada). El PWM del micro llega a los pines PWM o de entrada del mismo nodo (`CircuitMcuPort.ApplyPwm`) y la holgura declarada por un modelo pasa a `CircuitMcuPort.Slack` del GPIO al que va. Un modelo que lanza, o que falla al crearse, queda en rojo con el motivo y el resto sigue.
- **`I2cBus`** atiende a cualquier modelo del banco con dirección I²C (antes solo a los descriptores) y apunta cada transacción, con el instante de su inicio, en el registro del dispositivo; uno en rojo da NACK y su motivo como aviso `MICRO_BUS`.
- **Descriptores** (formato 1 sin subirlo: los campos nuevos son opcionales y una Unicomp de F1 los ignora): campos de bits, valor de reinicio, acceso `w1c`, `addressPin` (SDO del BMP280, AD0 del MPU6050), `pins` con papel, SPI en modo `registers` (CS activo bajo, `spiReadBit`) y `mode: wasm` con `wasm` y `abi`. La última escritura del firmware queda marcada para la pestaña. El BMP280 lleva los nombres de su calibración y los campos de `ctrl_meas`, `config` y `status`.
- **Wasm** (`Devices.Wasm`, Wasmtime 50.0.1 por su API C con `LibraryImport` propio, cargado por `NativeLibraries` desde `wasmtime\`): un motor con combustible, NaN canónicos y pila de 512 KiB; un almacén por dispositivo con memoria de 16 MiB, una instancia, sin WASI; enlazador con las funciones `host_*` del módulo `unicomp` (se buscan por el dato del almacén, con un `GCHandle` débil); módulos compilados en caché por SHA-256. **ABI de dispositivo v1** documentada en `WasmDevice` y en `docs\guia\dispositivos.md`. Un bucle sin fin agota los 5·10⁶ de combustible de la llamada en ≈ 8 ms: trampa, dispositivo en rojo, NACK. Prueba de fuego: la estación con el firmware de prueba y un dispositivo Wasm colgado en 0x40 sigue encontrando 0x38 y 0x77 y leyendo 25 °C.
- **Paquetes `component`** (`Devices.Packages`): `paquete.json` con el formato 1 de Rodaje (mismas reglas de id, versión semántica, textos, repositorio https), `kind: component` y `unicomp` en `apps`; elementos `device`, `part` (una ficha del catálogo) y `model`; rutas dentro del paquete, UTF-8 estricto, 1 MB por JSON y 8 MB por `.wasm`; tipos desconocidos se omiten con nota; si un id está dos veces gana la versión mayor; uno roto no impide los demás. La app los lee al arrancar de `<datos>\complementos\paquetes` y avisa de los no firmados.
- **Pestaña Comportamiento** (sección del inspector, §4.4): modelos de la pieza (lista si hay varios), cabecera con nivel, dirección y hoja de datos, motivo en rojo, magnitudes con deslizador (la temperatura, la humedad y la presión del AHT20+BMP280 se cambian por fin desde la app), mapa de registros en hexadecimal y en binario por campos con la última escritura resaltada, y registro de transacciones con sello, filtro por palabras y exportación a CSV. Autoprueba: línea `comportamiento:` dentro de la de `micro`.
- **MNA disperso** (`SparseLu`): orden de mínimo grado (el grado exacto que AMD aproxima; con cientos de incógnitas se calcula en milisegundos y solo al cambiar el patrón), Gilbert-Peierls con pivoteo parcial que prefiere la diagonal (umbral 10⁻³) y, en cada paso, refactorización con los mismos pivotes como `klu_refactor` (si un pivote se queda pequeño, vuelve a pivotar). El `Stamper` registra el patrón la primera vez que se sella cada posición y solo limpia esas. `Simulator.Solver`: `Auto` (dispersa desde 20 incógnitas), `Dense` o `Sparse`. **La estación da los mismos milivoltios** (0,000 µV de diferencia en todos los nodos en 20 ms); **la escena de 200 nodos, 1587 → 164 µs por paso (9,7×)**.

**Decisiones de la ronda (para Daniel):**

- **Peso de Wasmtime (resuelto en D-019: presupuesto de 145 MB):** se usa la DLL completa (20,27 MB), no la de `min\`. La mínima solo carga `.cwasm` precompilados, que van atados a la versión exacta de Wasmtime: cada actualización rompería los paquetes de terceros y obligaría a recompilarlos. El presupuesto pasa de 140 a 145 MB si se aprueba; la alternativa es cachear en disco el `.cwasm` que compila la DLL completa la primera vez (ahorra los 11 ms de compilar, no el peso).
- **Mínimo grado exacto en lugar de AMD:** misma calidad de orden; AMD solo se justifica por velocidad con decenas de miles de nodos. Queda como `shortcut` en el código.
- **I²C evento a evento** en `OnI2c` (no la transacción entera): es lo que entrega lcgamboa de forma síncrona y lo que necesita un dispositivo que contesta según lo escrito.
- `dev_tick` no está en la ABI v1: un dispositivo pide su próximo instante con `host_schedule` y recibe `dev_timer`; llamar a todos los módulos en cada paso del MNA costaría 1,35 µs por dispositivo y paso.

**Pendiente (segunda mitad y lo que no cupo):**

- Los dispositivos de la ficha (servo SG90 y MG996R, PCA9685 con `Adafruit_PWMServoDriver`, A4988/TMC2208 con NEMA 17, 28BYJ-48, LCD 1602 en paralelo y por PCF8574, SSD1306 en textura, DS18B20 con modo fino, HC-SR04, zumbador, MPU6050 por descriptor) y sus pruebas de fuego con las bibliotecas de verdad.
- **SPI, UART hacia dispositivos y 1-Wire desde el micro emulado:** la API y los descriptores ya los atienden (`OnSpi`, `OnUart`, `OnOneWire`), pero el transporte desde QEMU (`picsimlab_spi_event`, la recepción de UART de un periférico y la respuesta agendada del 1-Wire en el módulo) es código del módulo del ESP32, que solo toca F3. **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**
- La pestaña Comportamiento no edita el `device.json` ni compila el proyecto Wasm, ni tiene «Duplicar como componente propio» (§4.4): va con la segunda mitad, cuando haya un componente propio que guardar.
- Las magnitudes del deslizador viven en la simulación: no se guardan en `montaje.json` y vuelven a su valor de fábrica al rearmar el circuito. Hará falta un campo opcional en v4 (`quantities` por pieza) cuando lo pida un montaje.
- Instalar desde un `.paquete` (zip, índice y firma) es de Rodaje (P0); aquí solo la carga desde la carpeta.
- `Physics` y `Visual` no los llama todavía nadie: F5 (física) y el 3D (el brazo del servo, la pantalla) los conectarán.
- Al unir a `main`: `build\obtener-wasmtime.ps1` deja `native\bin\wasmtime` (no descarga si el zip ya está en `.entorno\wasmtime`); sin la DLL, las pruebas `[WasmFact]` salen omitidas y los dispositivos Wasm no se cargan (avisan).
- `THIRD-PARTY-wasmtime.txt` (`cargo about`) sigue sin hacerse: no hay Rust en el equipo.

**Hallado al probar con QEMU:** con la LU dispersa, `EstacionFirmwareTests.Diez_corridas_con_tramos_distintos_dan_la_misma_traza` daba la misma traza M2W pero 42 instrucciones de diferencia entre corridas. La refactorización reutiliza los pivotes de la factorización anterior y el óhmetro (el bus I²C en cada inicio, la App en cada tramo) factorizaba con la misma LU, así que la marcha dependía de cuándo se midiera: redondeos de 10⁻¹⁶ en el ADC que cambian el camino del firmware. El óhmetro tiene ahora su propia LU dispersa y las diez corridas dan las mismas instrucciones (`SparseMnaTests.Medir_resistencias_entre_pasos_no_cambia_ni_un_bit_la_marcha`, que fallaba antes).

## Resultado de F4, segunda mitad: hecha el 17-nov en `micros/f4-comportamientos`

Los dispositivos de la ficha F4, como modelos propios en C# (`Unicomp.Core.Devices.BuiltIn`, una línea por pieza en `BuiltInDevices.All`) y el MPU6050 por descriptor. Ningún cambio en `montaje.json`. **Pruebas de fuego con el ESP32 emulado** (`DispositivosF4Tests`, sketches en `guias\firmware`):

| Criterio de la ficha | Estado |
|---|---|
| `Adafruit_PWMServoDriver` sin cambios mueve los 6 servos | **Con el protocolo de la biblioteca, sí:** los seis SG90 quedan a 0,00 / 29,84 / 59,89 / 89,94 / 119,99 / 150,04° (pedidos 0…150). La biblioteca no está en el bloc de Daniel: el sketch usa la de verdad con `__has_include` y, sin ella, una copia de lo que manda la 3.0 (mismos registros, orden y cuentas). Falta instalar `Adafruit PWM Servo Driver Library` (y `Adafruit BusIO`) y volver a pasar la prueba. |
| `LiquidCrystal_I2C` escribe «Hola» en el 3D | **Sí**, con la 2.0.0 del bloc sin tocar: el LCD dice «Hola / Unicomp F4», el 3D pinta su pantalla (autoprueba `pantallas:`, `autoprueba-lcd.png`). |
| `DallasTemperature` lee el DS18B20 | **El modelo, sí; la biblioteca, no está.** Con 1-Wire a mano (las franjas de OneWire 2.3) el ESP32 emulado lee 23,5 y −10,125 °C. Ver «modo fino» abajo: con `DallasTemperature` sin cambios fallaría el primer reinicio de cada conversación. |
| La estación da los mismos milivoltios con el MNA disperso | Sí (primera mitad, `SparseMnaTests`). |

**Qué hay:**

- **Servo** SG90 y MG996R: pulso de 500–2400 µs (2500 el MG996R) a 0–180°, 0,1 y 0,17 s/60°, banda muerta de 10 y 5 µs; entiende el `PwmDescriptor` (LEDC del micro, PCA9685) y flancos sueltos. El cable de la biblioteca es un solo pin: hace de señal (pendiente: los tres hilos).
- **PCA9685**: registros del §7.3, auto-incremento, PRE_SCALE solo dormido, RESTART, fases con vuelta, todo encendido y apagado, ALL_LED, INVRT, OE; dirección por el parámetro `direccion`, oscilador por `oscilador` (25 MHz).
- **Salidas PWM de un modelo** (`IDeviceHost.SetPwm`, nuevo y opcional): en el MNA el valor medio con la misma resistencia de Thevenin; a los modelos del nodo, el descriptor exacto. El servo no depende del paso del MNA.
- **Flancos exactos:** `CircuitMcuPort` entrega a los modelos de un nodo cada salida del micro con su instante (`DeviceBank.DeliverDrive`), aunque el pulso dure menos que el paso; y `DevicePinDriver` es `ITimedSwitch`: el micro ve el flanco de ECHO del HC-SR04 o la presencia del DS18B20 con el sello del modelo.
- **A4988 / TMC2208** (tabla de micropasos de cada hoja, EN, SLEEP y RESET; pull-ups y pull-downs internos en la cara eléctrica) y **ULN2003 + 28BYJ-48** (secuencia a medios pasos, 64·63,68395 por vuelta, pasos perdidos por encima de 1000/s). El ángulo sale como `angle@PIN`: el 3D gira el eje del motor que cuelga de esa salida.
- **HD44780** (tabla 6 completa, 4 y 8 bits con la secuencia de la fig. 24, CGRAM, ROM A00 de la tabla 4) en **LCD paralelo** y en la **mochila PCF8574** (RS P0, RW P1, E P2, luz P3, D4–D7 P4–P7; lectura cuasi bidireccional). **SSD1306** (byte de control, tabla 9, los tres direccionamientos, remapeo, COM, inversión, contraste, bomba de carga).
- **DS18B20** a nivel de franja (umbral de 35 µs con el retraso del cuanto incluido), ROM con CRC de Maxim, SEARCH/ALARM SEARCH, MATCH, conversión de 93,75–750 ms, bloc y EEPROM. Holgura 8 µs.
- **HC-SR04** (ráfaga de 200 µs, 2·d/c con c de la temperatura del aire, 38 ms sin eco; con física, la `distance` de F5) y **zumbadores** (activo a 2300 Hz; pasivo a la frecuencia del PWM, para F6).
- **MPU6050** por descriptor (ChatGPT): rangos y escalas, temperatura, SLEEP de fábrica, DEVICE_RESET, AD0.
- **3D:** `LiveSimulation.DeviceVisuals()` (copia sin esperar al hilo de la simulación); `DeviceScene` parte el GLB en lo fijo y lo que gira (`…_cuerno`, `…_eje` y lo que cuelga) y halla la pantalla (`…_Area`, `…_Pixeles`); `SceneRenderer.DrawImage` pinta la imagen como textura con el pipeline de los rótulos.

**Hallado y arreglado:** `I2cBus` medía el tiempo de subida con el óhmetro de circuito apagado, que quita las fuentes: un pull-up de 4,7 kΩ a 3V3 sin más carga en el riel salía de 227 MΩ y el bus daba NACK (la estación pasaba porque su riel tiene cargas). `Simulator.MeasureResistance(…, shortSources: true)` mide hasta la masa de alterna (`PullUpOhmmeterTests`, que antes fallaba).

**El modo fino y el 1-Wire (para F3):** con el cuanto de 1 ms, la primera salida de una conversación sale con L ≈ 1 ms y las siguientes, ya en modo fino, con L ≈ 5 µs; como las salidas no se desordenan (`máx(s + L, la anterior)`), el reinicio de 480 µs llegaba al mundo recortado a ≈ 56 µs y el micro leía su propio nivel bajo como presencia. El sketch de prueba sube DQ 1,2 ms antes de cada reinicio para entrar en modo fino antes (en la placa real no hace nada). Con `OneWire` sin cambios hace falta lo del §2.4.4: **corte de la corrida en el módulo al primer PIN_STATE de un pin con holgura**, o la respuesta agendada en el módulo. Es código del módulo del ESP32 (F3).

**Pendiente:**

- Descargar `Adafruit PWM Servo Driver Library` (+ `Adafruit BusIO`), `OneWire` y `DallasTemperature` al bloc y volver a pasar `DispositivosF4Tests` (los sketches las usan solas si están). **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**
- Corte por pin con holgura o respuesta agendada del 1-Wire en el módulo (F3), para `DallasTemperature` sin el «despertar» del sketch. **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**
- Biblioteca 3D: los tres hilos del servo (S, +, −), el DS18B20 (hoy no hay GLB; las pruebas usan un TO-92 con sus pines) y el cable del NEMA 17 y del 28BYJ-48 por hilos (hoy un JST de un pin: el giro llega por `angle@PIN`). **Hecho el 17-nov (biblioteca y acoplamiento):** los servos (y los de `Empujador`, `Prensa_leva` y `Tubo_tapas`) van con `S`, `+` y `-` en su conector JR; el `DS18B20` en TO-92 y la `DS18B20_sonda` son piezas de la biblioteca con el modelo `ds18b20` y las pruebas usan la de TO-92; el NEMA 17 va por `A+`, `A-`, `B+` y `B-`, y el zócalo del ULN2003 por `A`…`D` y `COM` (el ULN2003 publica `angle@A`). Ver `biblioteca.md`, «Piezas del 17-nov».
- Corriente de las bobinas de los motores y par del servo: con F5. (El servo ya consume en el MNA, 17-nov; las bobinas de los paso a paso siguen sin estamparse.)
- El desplazamiento continuo del SSD1306 no anima; el LCD en paralelo no saca el bus al leer (LiquidCrystal no lee).
- Pestaña Comportamiento: editar el `device.json`, compilar el proyecto Wasm y «Duplicar como componente propio» (siguen de la primera mitad).
- SPI y UART hacia dispositivos desde QEMU (F3). **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**
- El DS18B20 tampoco está en el catálogo de la biblioteca (`dist\biblioteca\catalogo.json`): en la app no se puede colocar hasta que la biblioteca traiga su ficha y su GLB. **Hecho el 17-nov (biblioteca y acoplamiento):** está, en TO-92 y en sonda.
- El 3D no pinta todavía `on`/`frecuencia` de los zumbadores ni `led1`–`led4` del ULN2003 (se publican en `Visual`).

**Revisión (17-nov):** arreglados OE alto del PCA9685 con INVRT (la salida queda baja, §7.4), el SSD1306 por páginas (vuelve a la columna 0 tras la 127; el nibble alto de columna es de 3 bits: 0x18 escribía fuera de la GDDRAM y dejaba el modelo en rojo), el cursor del HD44780 con la pantalla desplazada, un servo restaurado a medio camino y la LU dispersa tras una factorización singular (limpia su vector de trabajo y solo toma la diagonal si está en el alcance de la columna). Guía de usuario «Dispositivos que trae Unicomp» (Devin, revisada). La línea `pantallas:` de la autoprueba fallaba con el equipo cargado: el plazo de 60 s de «Compilar y cargar» incluye la compilación en frío (48 s) y el arranque de QEMU; ahora solo exige que compile, y la espera a «lcd listo» es la suya. Autoprueba con salida 0: «Hola|Unicomp F4» a los 1,5 s simulados, una pantalla pintada, `autoprueba-lcd.png` con el texto bien orientado respecto a la serigrafía del módulo. En `probar.ps1` completo con las otras rondas corriendo falló solo `Diez_corridas_con_tramos_distintos_dan_la_misma_traza` (M2W idéntica, contador de instrucciones +2985): es la fuga del reloj de pared en el fork de QEMU que describe F3; sola pasa.

## Resultado de F5, primera mitad: hecha el 17-nov en `micros/f5-fisica`

**Hecho:**

- **Jolt por una DLL propia** (`native\unicomp_jolt`, API en C como `unicomp_occt`; `build\compilar-jolt.ps1` ya no usa joltc ni su parche): mundo con JobSystem de 0 a 64 hilos (2 en la App), formas (caja, esfera, cilindro, casco convexo, malla, compuesto), cuerpos con masa, centro e inercia propios, CCD, uniones (fija, bisagra, deslizadera, seis grados, engranaje, piñón y cremallera, distancia), motores de velocidad y de posición, impulsos de las uniones, arrastre y rayos. API en el SI y, dentro, mm y g (`experimentos.md`, «F5. Física con Jolt»). `PhysicsWorld` en C# con `LibraryImport`, AOT y sin reflexión. **Determinista**: la misma traza bit a bit con 0, 2 y 4 hilos (cierra el punto 4 de la recomendación de F0).
- **Cuerpos y uniones desde `Mechanics` y C4** (`PhysicsScene`): un cuerpo por subensamblaje rígido o pieza (`AssemblySolver.BodyOf`); casco convexo si se mueve y la malla tal cual si está fijo; masa de la lista de materiales (`MechanicsBom.UnitMass`, D-001: relleno FDM y comerciales incluidos) con la inercia exacta de la malla; fijo por la relación Fija o el apoyo empotrado, rótula por el apoyo articulado; relaciones → bisagra (concéntrica + coincidente), cilíndrica, deslizadera (dos planos cruzados, o concéntrica con la orientación fija), plana, rótula, fija (bloqueo o sin grados), topes por los límites de ángulo y de distancia (con el sentido medido), engranaje y piñón-cremallera sobre sus bisagras; uniones de fabricación (atornillada, pegada, remachada, ranura = fija) donde no hay relaciones; suelo bajo lo más bajo; las piezas que empiezan metidas una en otra (interferencias de C4.4) no chocan entre sí; avisos `FISICA_*`.
- **Tabla de pares** en `build\materiales.json` («pairs»: 32 pares con fricción cinética y estática, restitución y fuente, y `goma-nbr`; la hizo Gemini y está revisada: todo `aprox` hasta abrir cada fuente). Va al `ContactListener` de la DLL.
- **Reloj**: `PhysicsClock` da los pasos de 1 ms antes del MNA de su milisegundo, con el reloj virtual en ns enteros; `LiveSimulation.Physics` lo llama en cada paso del MNA, con micros (por el coordinador) o sin ellos, y rearmar la reinicia.
- **CCD** para lo que mide menos de 5 mm en alguna dirección (monedas, láminas finas).
- **Arrastre con el ratón** durante la simulación: un muelle de 5 Hz con amortiguamiento crítico hacia un ancla que sigue al ratón (el de Blender y los ejemplos de Jolt); sin simulación arrastra el resolvedor de siempre.
- En la App, la casilla **Física al simular** de Mecánica (campo opcional `mechanics.physics` de `montaje.json` v4, sin subir la versión): la escena se arma fuera de la interfaz y el 3D pinta sus marcos a 60 Hz. Autoprueba: línea `fisica`. Guía `docs\guia\fisica.md` (Devin).

**Cifras:** 2832 pruebas (2377 Core, una omitida a propósito, + 455 App; 38 nuevas en `tests\Unicomp.Core.Tests\Physics`), 0 advertencias; la estación, 88 µs por paso de física.

**Pendiente (segunda mitad y lo que no cupo):**

- Los actuadores y sensores del §5.3 (servo con el par según la tensión del MNA, motor DC, paso a paso, botón y final de carrera, imán y Hall, encoder, distancia por rayo, MPU6050), la banda transportadora y los criterios de aceptación de F5 (`servo-boton.unicomp` diez veces igual, la moneda sobre la banda en 10 000 corridas, el KY-024 con un rotor en la física): necesitan el `IDeviceModel` de F4.
- La descomposición convexa propia de las piezas cóncavas que se mueven: hoy van con su envolvente convexa.
- Las piezas electrónicas (`Bodies[]`) con la caja y la masa del catálogo: falta saber a qué van atadas.
- Las copias (`Copies`) de una pieza no entran; un cuerpo compuesto lleva el material de su primera pieza; tornillo y leva no tienen unión en Jolt; paralela, perpendicular y ángulo solas no pasan.
- Devolver a la mecánica las fuerzas de las uniones como cargas (`JointImpulse` ya está en la API).
- Las cifras con el equipo en reposo y la escena de las monedas.

## Resultado de F5, segunda mitad: hecha el 17-nov en `micros/f5-fisica`

**Hecho:**

- **Dispositivos con cara física** (`IPhysicsDevice`, `src\Unicomp.Core\Physics\Actuators.cs` y `Sensors.cs`): la escena los llama en orden fijo antes y después de cada paso de 1 ms y antes de cada paso de 100 µs del MNA (lo que un sensor fecha dentro del milisegundo entra en su paso); `PhysicsClock` acopla la escena con el circuito simulado al rearmarlo. Servo con el pulso del descriptor PWM (`McuPins.PulseOn`), par y velocidad por V/Vnom, corriente por el par y aviso de bloqueo; motor DC (`DcMotor.DrivenSpeed`: la fem sale de la física); paso a paso con pasos perdidos; pulsador y final de carrera por contacto con su fuerza; imanes y Hall (campo de dipolo, `IMagneticField` en el 49E y el A3144, sustituye al estímulo); disco de encoder; distancia por rayos con la reflectancia del material; acelerómetro y giróscopo; banda transportadora (velocidad de superficie nueva en `unicomp_jolt`, API 2); rotor de un estudio con sensor (el viento).
- **Acoplamiento en la App** (`PhysicsCoupling`): campo opcional `device` de cada pieza mecánica (`montaje.json` v4, sin subir la versión) con la referencia de la pieza del circuito que es; servo, pulsador, final de carrera, motor DC y sensor Hall se acoplan solos, y los motores de los estudios con sensor giran su eje.
- **Los tres criterios de terminado:** `guias\servo-boton.unicomp` (con su programa) pasa su escenario de §5.4 diez veces igual hasta el nanosegundo (LED a 333,5 ms de la orden); la moneda de 1000 COP sobre la banda a 0,2 m/s no atraviesa la canaleta en 10 000 corridas; el KY-024 de la estación con su rotor en la física da los Hz del estímulo a 0,02 %.
- Las piezas fijas convexas van como sólidos y no como malla. Reflectancia infrarroja en `materiales.json` (Gemini, revisada). Guía de los dispositivos en `docs\guia\fisica.md` (Devin).

**Cifras:** 15 pruebas nuevas en `tests\Unicomp.Core.Tests\Physics` (53 en esa carpeta); la tabla de `experimentos.md` («F5. Física con Jolt», segunda mitad).

**Pendiente:**

- ~~Pasar estos dispositivos a la cara física del `IDeviceModel` de F4 al unir y acoplar desde la App el paso a paso, el encoder, los sensores de distancia y el MPU6050~~: hecho en `main` (abajo, «Tras unir»).
- El servo del catálogo tiene un solo pin (`CABLE`): para el consumo en el MNA, la caída del buck al bloquearse y el par según la tensión real hay que partirlo en señal, V+ y GND (`electrico.json` y `exportar-biblioteca.py`, que corre con Blender). Hoy usa la tensión nominal y su corriente solo se informa. **Hecho el 17-nov (biblioteca y acoplamiento):** tres pines (`S`, `+`, `-`); la cara eléctrica del modelo es una carga del `+` al `-` (`QuiescentLoad` con la corriente cambiable) de 10 mA en reposo y, con física, la corriente que da el par del eje (`current` de `ServoDrive`); `PhysicsCoupling` le da a `ServoDrive` el `+` y el `-` si están cableados, así que el par y el reinicio por debajo de 3,5 V salen de la tensión real (`BuiltInDeviceTests.El_servo_consume_de_su_mas_lo_que_pide_su_eje`, `PhysicsCouplingTests.The_servo_takes_the_voltage_of_its_wired_plus`). `servo-boton.unicomp` cablea solo `S`, como antes.
- `ESP32Servo` no está instalada (sin red): el programa del ejemplo usa `ledcAttach`/`ledcWrite`; el escenario corre con el micro falso y, desde la revisión, también con QEMU. **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**
- ~~La estación no lleva el 49E del KY1 como pieza con `device`~~: hecho en `main` (abajo, «Tras unir»).
- El émbolo del pulsador no sale en el 3D (no es una pieza); el acoplamiento es explícito al milisegundo (ver `experimentos.md`): con inercias por debajo de b·dt/2 un motor DC oscila.

**Tras unir (17-nov, `main`): un solo modelo por dispositivo y el acoplamiento desde la App.**

- **Los dispositivos de F5 son la cara física de los de F4.** `IPhysicsDevice.Component` dice de qué pieza del circuito es la cara física; tras cada paso de 1 ms la escena llama a `Physics(IPhysicsContext, dt)` de sus modelos (`DeviceBank.Physics`, desde el hilo del mundo, en el orden de la escena, con el instante del MNA en que empezó el paso). El contexto da lo que mide el dispositivo en el SI (`angle`, `distance`, `reflectance`, `acceleration.x`, `angularVelocity.x`…), lo que pide el modelo (`target`) y los flancos fechados del paso (`Edges("slot")`, nuevo y opcional en `IPhysicsContext`, pasados al reloj del MNA). Un solo servo: `Devices.BuiltIn.Servo` entiende el pulso (recorrido, banda muerta; su `ServoSpec` lleva ahora también el par, la tensión nominal y las corrientes) y pide el ángulo; `ServoDrive` es solo el lazo contra el eje (par por V/Vnom, corriente, bloqueo), y con física el brazo del 3D es el de la física. Fuera `Physics.ServoSpec` y la lectura del pulso por `McuPins.PulseOn` (quitada). Un solo paso a paso: el driver de F4 (A4988, TMC2208, ULN2003) cuenta los micropasos y pide su ángulo (`StepperDrive.Target`, que toma por cero el ángulo del driver al acoplarse) y `angle@PIN` enseña el eje de la física. Los descriptores ganan `physics` en cada magnitud (formato 1 sin subirlo): el MPU6050 lee `acceleration.*` y `angularVelocity.*` de su pieza en g y °/s.
- **Modelos nuevos con su salida eléctrica:** H206 (D0 en el instante exacto de cada ranura por la agenda), FC-51 (OUT bajo con obstáculo dentro de `alcance`, 10 cm; reflectancia < 0,1 no se ve), módulo TCRT5000 (AO analógica por un divisor de 10 kΩ y DO con `umbral`; curva de la fig. 7 de Vishay) y VL53L0X en 0x29 (lo que usa la biblioteca de Pololu: identidad, páginas de 0xFF, espera de SPAD, SYSRANGE_START sencillo y seguido, 33 ms, RESULT_INTERRUPT_STATUS y la distancia en 0x1E; 8190 sin blanco). Sin física, la distancia y la reflectancia son magnitudes de la pestaña.
- **`PhysicsCoupling`** acopla además el paso a paso (`device` en la caja del motor: el NEMA 17 o el 28BYJ-48 buscan el driver conectado a sus bobinas, o el propio driver), el H206 (el disco de su bisagra), los cuatro sensores de distancia (rayo por el +Y de la pieza; sin cuerpo en la escena, desde su `Pose`) y el MPU6050.
- **La estación lleva el 49E** («49E del KY-024», `device` = KY1, en la ranura del disco a r = 25 mm y 3,6 mm bajo los imanes, eje sensible hacia abajo) en `StationMechanics` y en `guias\estacion-mecanica*.unicomp`; `AcceptanceTests` usa esa pieza y no un punto a mano.
- **Hallado y arreglado:** (1) `MagneticProbe.FieldAt` no giraba los imanes hacia atrás: el MNA pregunta por instantes anteriores al final del paso de física (τ < 0) y `angle > 0 ? … : Identity` los dejaba quietos, así que el campo era constante en cada milisegundo y DO bajaba siempre en el borde de un milisegundo (intervalos de 8 y 9 ms exactos; con el 49E en su sitio, 113,43 Hz por 113,68 del estímulo). La prueba del KY-024 pasaba porque su 49E puesto a mano empezaba bajo un imán. (2) El rayo de un sensor que es un cuerpo salía de dentro de su propia caja y se veía a sí mismo a 0 mm (ahora avanza hasta salir de ella). (3) Una pieza importada sin malla que es una pieza del circuito (el 49E) daba «falta su malla» y bloqueaba la fabricación de la estación: no se fabrica, solo pone el punto del sensor.
- **Pruebas nuevas:** `Devices\PhysicsFaceTests` (7: servo, driver, MPU6050 por descriptor, H206, FC-51, TCRT5000 y VL53L0X con la secuencia de `readRangeSingleMillimeters()` de Pololu) y `Unicomp.App.Tests\Physics\PhysicsCouplingTests` (4: el TMC2208 con un generador de pulsos gira el eje del NEMA 17 22,5° sin perder pasos; el H206 cambia D0 40 veces por vuelta; techo a 48 mm sobre los cuatro sensores y el MPU6050 en reposo, leídos por sus pines y por I²C; la estación de la guía con un KY-024: AO sigue a los imanes de la física, un pulso por imán).

**Pendiente tras unir:**

- **Modelo 3D del SS49E** (TO-92S): la biblioteca no lo trae; el 49E de la estación es una pieza importada sin malla (no se ve). Lo mismo para poner en Mecánica los módulos de distancia, el H206 y el GY-521 con su caja: hoy hace falta una pieza que haga de ellos. **Hecho el 17-nov (biblioteca y acoplamiento):** `SS49E` en la biblioteca (con el `behavior` `hall-linear`, que `MagneticProbe` también acopla) y es la malla del 49E de las dos estaciones; las carcasas `Carcasa_HC-SR04`, `Carcasa_VL53L0X`, `Carcasa_FC-51`, `Carcasa_TCRT5000`, `Carcasa_H206` y `Carcasa_GY-521` (`mecanica\sensores`) vienen en la convención de `PhysicsCoupling` y se importan en Mecánica como `.glb` (`MechanicsImport` lee GLB).
- `guias\estacion-mecanica.unicomp` no trae circuito: al simularla sola, la física avisa `FISICA_SIN_PIEZA` (KY1 no está) y el rotor no gira por el viento. El anemómetro sale de la física en un montaje con la mecánica y el circuito de la estación juntos (lo hace `PhysicsCouplingTests` con un KY-024 suelto).
- VL53L0X: comprobado con la secuencia de Pololu a mano, no con la biblioteca en QEMU (no está instalada); la de Adafruit (API de ST entera) sin probar. Sin calibraciones ni estado de la medida. **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**
- Por verificar con la hoja: la polaridad de D0 del H206, el alcance y el umbral de negro del FC-51, la curva del TCRT5000 por debajo de 2,5 mm, el cono del FC-51 y del TCRT5000, y la inercia del rotor del 28BYJ-48 reflejada a la salida (estimada).
- El recorrido del SG90 es ahora el de F4 (500–2400 µs, el de las bibliotecas Servo y ESP32Servo) y no el de 500–2500 de F5; el ángulo pedido llega al eje en el paso siguiente (1 ms de retraso).
- `uj_raycast` no puede ignorar un cuerpo: el sensor avanza de medio en medio milímetro para salir del suyo (`shortcut` en `RangeSensor`).
- La banda transportadora sigue sin acoplarse sola desde la App. **Hecho el 17-nov (biblioteca y acoplamiento):** campo opcional `belt` de la pieza mecánica (`MechPart.Belt`: dirección en el marco de la pieza y `speed` en mm/s, o `roller` y `rollerRadius` para ω·r del rodillo; `montaje.json` v5 sin subir la versión); `PhysicsCoupling` la convierte en `ConveyorBelt` (`PhysicsCouplingTests.The_belt_is_coupled_from_the_assembly_and_carries_what_is_on_it`). Falta editar `belt` y `device` desde el inspector.

**Revisión (17-nov, misma rama):**

- El escenario de §5.4 corre también con `servo_boton.ino` compilado y en QEMU (`tests\Unicomp.App.Tests\Micros\ServoBotonQemuTests.cs`): orden a 0,865 s, botón a 1,1915 s, LED a 1,1926 s (327,6 ms), paleta a 61,8°. Hizo falta poner el ejemplo en la NodeMCU-32S: con `ESP32_DevKit_38P` (fqbn `esp32:esp32:esp32`, flash QIO) QEMU no arranca («Failed to set QIE bit»). En QEMU `INPUT_PULLUP` no sube G27 (pad RTC: el módulo solo lee los pulls del IO_MUX), así que la prueba pone el pull-up de 45 kΩ por fuera. Las dos cosas son del módulo del ESP32 (pendiente de F3). **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**
- Arreglado: el 49E fechaba el campo con un reloj propio que se desfasaba si la física se colgaba con la simulación en marcha (ahora usa el del MNA y la sonda guarda la diferencia); al descolgar la física (`PhysicsClock.Detach`) el Hall vuelve a su estímulo, el motor DC gira solo y el pulsador se abre; el servo acumula el ángulo (antes saltaba de 180° a −180°); una relación que solo orienta ya no anula la unión de fabricación; `device` sigue al renombrado y la pieza colgada o sin modelo avisa (`FISICA_SIN_PIEZA`, `FISICA_SIN_MODELO`); el Hall acoplado lee la posición de su pieza en la escena, no la `Pose` guardada; en la App, el mundo se libera si el acoplamiento lanza y una escena armada de un montaje que ya cambió no se instala (la clave incluye estudios, materiales y mallas); `SetSurfaceVelocity` rechaza NaN. La prueba de la moneda informaba siempre 0 mm: el centro baja hasta 0,93 mm (en reposo, 1 mm).

## Resultado de F3 (depurador): hecha el 17-nov en `micros/f3-depurador`

**Cifras:** criterio cumplido con QEMU y gdb de verdad (revisión: `DepuradorTests` 72 557 µs con periodo 72 571 µs; autoprueba 65 657 µs con 65 963 µs, mundo quieto en t = 0,695968 s); números en `experimentos.md` («F3. Depurador, tabla del ADC y compilar por el daemon»). Pruebas nuevas: `CosimDebugTests` (micro falso), `MiParserTests` (66, de libro y con líneas reales, Devin), `ProtobufTests`, `DepuradorTests` y `ArduinoDaemonTests` (con QEMU, gdb y `arduino-cli`), y la línea `depurador:` de la autoprueba (`autoprueba-depurador.png`).

**Criterio de terminado:** `DepuradorTests.F3_parar_en_la_ISR_del_viento_ensena_dt_previo_y_el_osciloscopio_quieto`: la estación de su guía con su firmware real, a 20 km/h; punto de parada en `dt_previo = dt;` (dentro de `isrViento`) con la condición `dt_previo > 0` y saltando 3; gdb para en `isrViento (estacion_meteo.ino:101)`, `dt_previo` vale 72 557 µs (el periodo es 72 571 µs) y el mundo queda quieto: la instantánea y el osciloscopio no avanzan, y la traza de G27 acaba en el paso del MNA anterior al flanco de bajada que disparó la ISR (el siguiente, que el mundo ya calculó, se deja fuera). Lo mismo por la interfaz (F5 en la pestaña Código) en la autoprueba.

**Decisión: GDB/MI con `xtensa-esp-elf-gdb` (el de Espressif), no un cliente propio del protocolo remoto.** Viene con el núcleo esp32 de Arduino (`packages\esp32\tools\xtensa-esp-elf-gdb\17.1_20260402`), así que está donde está la cadena, y entiende los símbolos y la información de depuración del ELF (tipos, variables, `#line` del `.ino`, ventanas de registros del Xtensa) que un cliente propio tendría que reescribir. Se usa la variante sin Python (`xtensa-esp-elf-gdb-no-python.exe`: no depende del Python del equipo) con `XTENSA_GNU_CONFIG` = `lib\xtensa_esp32.so`; sin esa configuración gdb espera los registros de otro Xtensa y no entiende al gdbstub de QEMU («Remote 'g' packet reply is too long»). Unicomp habla GDB/MI propio (`Unicomp.Core.Debug`: lector, sesión con fichas, depurador), sin DAP.

**Hecho:**

- **Parche 0005 del fork** (`native\qemu-esp32\parches\0005-unicomp-depurador-rtcio.patch`): aviso de la VM parada o en marcha al módulo (`run_state`); un punto de parada para las dos CPU en la misma frontera de instrucción (si no, el hilo de turnos seguía ejecutando la otra CPU hasta que el bucle principal paraba la VM, según el reloj de pared); punto de parada pedido por el módulo (`qemu_unicomp_debug_break`, tras la instrucción en curso o al aplicar un flanco de entrada); y con una parada pedida y la VM aún sin parar, el hilo de turnos no hace la barrera del mundo ni salta el reloj (`unicomp_debug_pending`; sin ella el micro quedaba en la barrera y el mundo lo daba por colgado).
- **Módulo, layout 1.1** (sin cambiar la región: un menor solo añade): `debug.gdbPort` en `open` (`-gdb tcp:127.0.0.1:N`), `state` = 3 mientras gdb tiene parada la VM con su instante en `CTRL_M.haltedNs` (0x38), y el registro W2M `DEBUG` (0x0105): `a` = 1 parar en `t`; `a` = 2 máscaras de puntos de parada por pin (u64 bajadas, u64 subidas), que valen para entradas (al aplicar el `PIN_LEVEL`) y para salidas (al cambiar el nivel de un pin en modo 1 o 2). Unicomp sigue escribiendo la cabecera 1.0 y usa lo de 1.1 si el módulo dice `layoutMinor` ≥ 1.
- **El mundo se congela con el micro:** el coordinador retoma la fase M donde quedó y no avanza el mundo mientras un micro está en `state` = 3 (`CosimCoordinator.Halt`); la simulación publica la instantánea **en el instante de la parada** (tensiones interpoladas entre los dos pasos del MNA que la rodean, de un anillo de 64 pasos sin asignar memoria) y cuántas muestras del osciloscopio y del multímetro calculó ya el mundo de más (va como mucho una corrida por delante): las vistas las dejan fuera. «Pausar» (F6) para el micro al principio de su próxima corrida, en un instante exacto.
- **Punto de parada por pin:** «Parar cuando… G27 baja» en el panel Puntos de parada (baja, sube o cambia), exacto en el instante del flanco, de entrada o de salida.
- **Pestaña Código:** botón «Depurar» (F5: compila, con «Optimizar para depurar (-Og)» si se marca, carga, rearma el micro con su gdbstub, conecta gdb, pone los puntos de parada del margen y sigue); barra con Continuar (F5), Pausar (F6), Detener (Mayús+F5), Reiniciar (Ctrl+Mayús+F5), Paso por encima (F10), Paso por dentro (F11), Salir (Mayús+F11) y Hasta el cursor (Ctrl+F10), con el estado («Parado en isrViento (estacion_meteo.ino:101): punto de parada 1 · t = 0,693109 s, el mundo quieto»); margen con F9, y en el clic derecho «Condición…» y «Saltar las primeras veces…»; la línea parada con banda y flecha; paneles Variables (locales del marco y globales del sketch, desplegables por objetos de gdb), Vigilados, Pila (las dos CPU con sus marcos y las tareas de FreeRTOS: estado, prioridad, núcleo, pila libre por los 0xA5 que nunca se pisaron, y dónde espera cada una), Puntos de parada y Periféricos (GPIO, IO_MUX, RTC_IO, SENS, I2C0/1, TIMG0/1 y LEDC con sus campos, de `build\perifericos-esp32.json`, que genera `build\generar-perifericos-esp32.py` desde las cabeceras del núcleo; los registros con efectos al leerse, como las FIFO de I²C, no se leen). Las teclas son del grupo Depurar, que en la pestaña Código manda sobre las de Simular.
- **Pendientes de F1 y F2 que iban aquí:**
  - **Tabla del ADC** medida con `barrido_adc` (la calibración del núcleo corriendo en el emulador con el eFuse de 1100 mV) en `native\unicomp-mcu-esp32\adc-esp32-vref1100.csv` e inversa por puntos en el módulo; ADC2 ya no usa los coeficientes de ADC1.
  - **RTC_IO** como banco de registros en el fork (antes `unimp`): pulls, intensidad y función RTC de los pads RTC salen en `PIN_STATE`, y el modo 3 (analógico) también; `GPIO_OUT1`/`ENABLE1` para las salidas de G32 y G33.
  - **IO_MUX:** funciones directas de salida de UART0/UART2 (TX, RTS), VSPI y HSPI (reloj, datos, CS0).
  - **Interfaz del §2.4.5:** ficha «Micro emulado» en el inspector (velocidad propia, CPU del invitado ocupada, instrucciones por segundo de pared, parado por el depurador, caído en gris y «Cerrarlo») y el aviso de primera vez por sesión con «No volver a mostrar».
  - **Compilar con `arduino-cli daemon`:** cliente gRPC propio (HTTP/2 sin TLS de `HttpClient` y protobuf mínimo con los números de campo del `.proto` de arduino-cli 1.x; Grpc.Net y Google.Protobuf no están y usan reflexión) con la instancia creada e iniciada una vez por sesión; lo usan Compilar, Verificar, Simular y Depurar, y si falla vuelve a la línea de órdenes.

**Decisiones de esta ronda:**

- El módulo nuevo va a `.entorno\qemu-esp32\modulo-f3` (`build\compilar-qemu-esp32.ps1 -Modulo modulo-f3`) y las pruebas lo eligen con `UNICOMP_MODULO_ESP32`: así no se pisó el módulo de las otras rondas mientras corrían sus pruebas. **Al unir hay que rehacer `.entorno\qemu-esp32\modulo`** con el script (o copiar `modulo-f3` encima): el módulo nuevo es compatible con el C# de antes, y la App de F3 funciona con el viejo (sin depurador: lo dice).
- La caché de compilación guarda el ELF junto a la imagen, y una imagen sin su ELF (las de antes de F3) se vuelve a compilar una vez. «Optimizar para depurar» compila con `--optimize-for-debug` en su propia carpeta de compilación y con otra imagen en la caché, así cambiar de una a otra no recompila el núcleo.
- Una parada por pin o por «Pausar» le llega a gdb como `SIGTRAP` (la VM la para el módulo, no un punto de gdb); la barra la dice como «punto de parada por pin» o «pausa».
- Detener la depuración quita los puntos de parada, desconecta gdb (`-target-detach`: QEMU deja correr la VM) y lo cierra; la simulación sigue con el micro sin depurador.

**Pendiente:**

- **< 10 s incremental (§8.3): hecho en reposo (17-nov; el 20-nov se quitó la cabecera precompilada que daba los 7,3–7,4 s de aquí y queda en torno a 10 s: ver la «Tercera revisión» más abajo; «Compilar la estación incremental» de `experimentos.md`):** un cambio de una línea en la estación, 7,3–7,4 s por la compilación rápida (`ArduinoCli.Quick.cs`: .ino.cpp con los prototipos de arduino-cli movidos de línea, el .o del sketch con la cabecera precompilada del principio y el enlace y la imagen con las órdenes de la última compilación completa) frente a 28 s por el daemon; con el equipo al 9–29 % (la otra sesión trabajando), 7,7–9,7 s; con la carga fuerte de F3 sin medir (se estima ~20 s: el enlace, 4,4 s en reposo, es ya más de la mitad). Una compilación fallida ya no borra la receta: arreglar el error vuelve por la vía rápida (8,0 s). `skip_libraries_discovery` no vale: sin la detección no se compilan ni enlazan las bibliotecas. Lo de antes: Con cuatro rondas a la vez, el mismo cambio tardó 110 s por la línea de órdenes y 54 s por el daemon en una corrida, y 62 s frente a 86 s en otra: la carga del equipo varía más que lo que se ahorra; el reparto (arranque de arduino-cli 12,7 s, detección de bibliotecas 11 s, prototipos 13 s, enlace 13 s con el equipo cargado) dice que el daemon quita el arranque y la carga de índices, pero detección, prototipos y enlace siguen. Si en reposo no baja de 10 s, el paso siguiente es `skip_libraries_discovery` (campo 28 de `CompileRequest`) cuando los `#include` del sketch no cambian.
- **Pila completa de las tareas de FreeRTOS que no corren:** se ve dónde espera cada una (el PC de su marco de cambio de contexto), no su pila entera; desenrollarla pide poner a gdb los registros guardados de la tarea (ventanas del Xtensa).
- **Valores en línea en el editor** mientras está parado (§3.6), **memoria en hexadecimal** como panel propio (hoy por `ReadMemoryAsync` y los periféricos), **registros de la CPU** en un panel y **vigilados de hardware** (watchpoints): no entraron.
- **Determinismo con SLIRP montado:** sigue como en F1 (1 de 10 corridas distinta con el 3333 reenviado). Arreglarlo pide que SLIRP entregue la red en el hilo de la vCPU a tiempo virtual (un temporizador de `QEMU_CLOCK_VIRTUAL` en lugar del bucle principal), que toca el núcleo de red de QEMU; no se hizo. **Además, `EstacionFirmwareTests.Diez_corridas_con_tramos_distintos_dan_la_misma_traza` falla con el módulo de F3:** la traza (M2W, serie, instante final) sale igual en todas las corridas, pero el contador de instrucciones de la segunda corrida sale 4 631–4 643 más alto en tres repeticiones (la primera da exactamente lo mismo que el módulo de F1, 497 675 398); con el módulo de F1 y el equipo igual de cargado la diferencia fue de 14 (también fuera del ±4 de la prueba). Es repetible, así que no es solo la carga: algo de 0005 (RTC_IO deja de leer 0 y el firmware toma otros caminos, o las guardas nuevas del hilo de turnos) agranda la dependencia del reloj de pared que ya había. **Hay que encontrarlo antes de unir**; la prueba no se relajó. **El contador de instrucciones: arreglado en la ronda del emulador (17-nov, parche 0006); SLIRP sigue igual.**
- **Cierre del módulo:** una de nueve corridas con un firmware ocioso no salió en 5 s con el equipo cargado (el Job Object lo mata al cerrar la App); repetir en reposo con el módulo de F1 y el de F3. **Medido en la ronda del emulador (17-nov): 12 de 12 salen en 6–11 ms; la que se colgó no se reprodujo.**
- `NOTICE` 3 (periférico no emulado tocado), el coste sin paradas del módulo y el `.paquete` del módulo (sesión de Rodaje), como en F1. **El `NOTICE` 3, hecho en la ronda del emulador (17-nov); el coste sin paradas y el `.paquete` siguen.**
- Prueba a mano de Daniel (puntos nuevos de `pruebas-a-mano.md`): depurar con ratón y teclado, el menú del margen, Periféricos desplegados, la ficha del micro y el aviso de primera vez.

### Revisión de F3

Revisión escéptica del diff (propia y una de lectura de Gemini, nivel medio; Codex no tenía cuota). Arreglado en la rama:

- **El osciloscopio de la interfaz enseñaba lo que el mundo calculó después de la parada:** `OscilloscopeView` tomaba la traza entera; la prueba y la autoprueba usaban `SamplesAhead` pero la vista no (se ve en la captura de antes: el flanco de bajada de G27 y 8 ms en bajo tras él). Ahora la vista recorta igual.
- **Las variables locales que son estructuras no se desplegaban:** `LocalsAsync` armaba `-var-create --thread 1-frame 0 …` (un `Replace(" -", "")` se comía el espacio de `--frame`) y gdb contestaba error. Prueba nueva con un gdb falso (`McuDebuggerTests`).
- **Fuga de objetos de gdb:** cada parada creaba de nuevo los objetos de las locales y de los vigilados sin borrar los anteriores; ahora se borran (`ReleaseVarsAsync`) antes de rellenar los paneles.
- **Paneles con la parada anterior:** una parada que llegaba mientras se rellenaban los paneles (F10 seguido) se perdía; ahora se vuelven a rellenar al acabar.
- **Aciertos contados dos veces:** `*stopped` sumaba uno y `=breakpoint-modified` ya trae la cuenta de gdb.
- **El lector MI podía tumbar la App:** una lista cortada (`^done,stack=[`) lanzaba `IndexOutOfRangeException` en el hilo lector y una ficha de más de 19 cifras `OverflowException`; los dos dan ahora una línea que no es MI. Los caracteres fuera del BMP (dos `char`) salían como dos U+FFFD.
- **La barra cambiaba el nombre de la función:** «pausa» se sustituía en todo el texto («pausar_motor» → «punto de parada por pinr_motor»); ahora solo el porqué.
- **Depurar una copia del sketch no paraba nunca:** la caché de compilación va por contenido, así que una copia del sketch en otra carpeta usa la misma imagen, pero el ELF trae las rutas de la carpeta con la que se compiló y gdb contestaba «No source file named …» al punto de parada (la autoprueba falló así tres veces, con «0 puntos de parada» y el error tapado por la barra de estado). Ahora la caché guarda junto al ELF la carpeta de la que salió (`.elf.carpeta`; una caché sin ella se recompila una vez) y la sesión le dice a gdb `set substitute-path` si el sketch está en otra; el error de un punto de parada se queda en el texto de la barra y el primer `-break-insert` tiene 2 min (gdb lee entonces la información de depuración entera).
- **El daemon no se usaba nunca:** `arduino-cli daemon` sin `--daemonize` sale en cuanto se cierra su entrada estándar, y sin una entrada redirigida (la App no tiene consola, las pruebas tampoco) salía al instante; además el mensaje gRPC iba en HTTP/1.1 (`DefaultRequestVersion` no vale para un `HttpRequestMessage` propio) y el daemon cortaba la conexión. Las dos cosas caían en silencio a la línea de órdenes, así que las cifras «por el daemon» de arriba (54–86 s) eran de la línea de órdenes. Arreglado: medido de nuevo con el equipo cargado, el mismo cambio tarda 48,1 s por la línea de órdenes y 46,2 s por el daemon; la meta de < 10 s sigue sin cumplirse y sin medir en reposo.
- **El daemon no veía lo instalado:** cargó plataformas y bibliotecas al crear su instancia; tras instalar o quitar una (gestor de placas o de bibliotecas) se cierra y la compilación siguiente arranca otro. `ArduinoDaemonTests` exige que el daemon arranque (si no, la prueba pasaba igual por la línea de órdenes).
- `DepuradorTests` se omite (en vez de fallar) con un módulo sin el parche 0005, como las demás con QEMU cuando falta el módulo.

Rechazado de la revisión de Gemini, tras comprobarlo: el daemon no va sin Job Object (`ArduinoDaemon.Job` lo pone la ventana); `-break-condition` va sin comillas a propósito (gdb pasa el resto de la línea a `condition`; entre comillas sería una cadena); `CosimSpeedMeter.Micros` ya no divide por cero; la prueba de determinismo no se relajó (sigue en ±4); y su explicación de las +4 631 instrucciones (unas 4,8 instrucciones de más por barrera) no cuadra con las medidas de abajo. Tampoco es cierto que `arduino-cli daemon` escuche en todas las interfaces: dice «escuchando ahora en 127.0.0.1:N» y así sale en la tabla de conexiones.

**El contador de instrucciones no depende de los tramos, depende del reloj de pared.** Medido con `Diez_corridas_con_tramos_distintos_dan_la_misma_traza` y módulos mezclados (las 10 corridas, la traza M2W idéntica en todas): con el exe de F1 y la DLL de F3, la corrida 4 sale +5 544 y las 1–3 (tramos de 1–40, 1–80 y 1–120 pasos, muy distintos de los de 500 de la 0) salen iguales a la 0; con el exe y la DLL de F3 sin la tabla del ADC, la corrida 0 (siempre los mismos tramos de 500 pasos) sale 497 675 425 en una invocación y 497 675 398 en las demás. O sea, la misma corrida con los mismos tramos da cuentas distintas según la carga: es la fuga del reloj de pared que ya tenía F1 (±1, y +14 con carga), más grande con la DLL de F3 (que la provoca sin el exe nuevo, así que está en el fork, no en `modulo.c`). Candidatos para la próxima sesión, con el fork instrumentado (cada salto de `unicomp_warp` y cada presupuesto de `icount_percpu_budget` a un registro por corrida, y comparar dos corridas iguales): `icount_get_limit` también mira los temporizadores de `QEMU_CLOCK_REALTIME`, y el bucle principal puede correr temporizadores de `QEMU_CLOCK_VIRTUAL` a destiempo. En las corridas completas de `probar.ps1` de la revisión con el módulo de F3 salió +15 en una y dentro de ±4 en la otra. **Sigue siendo lo que hay que cerrar antes de unir** (o decidir que el criterio de §2.4.2 es la traza y no la cuenta). **Causa y arreglo en la ronda del emulador (17-nov): el reinicio del APP CPU que pide el arranque, parche 0006.**

Queda, menor y en el fork (pide recompilarlo): `unicomp_vm_state` avisa de «parado por el depurador» con cualquier parada de la VM (también un pánico del invitado), debería mirar que el estado sea `debug` o `paused`; RTC_IO no vuelve a sus valores de reinicio tras un reinicio del chip (como el resto del GPIO del fork, que no tiene reinicio). En la interfaz: un vigilado no se puede quitar. **Hecho en la ronda del emulador (17-nov), ver su «Resultado».**

## Resultado de la ronda del emulador, 17-nov (`main`)

El módulo y el fork del ESP32, y lo que cuelga de ellos. Parches nuevos del fork: `0006-unicomp-reinicio-sincrono`, `0007-unicomp-pines-de-bus`, `0008-unicomp-flash-qio` y `0009-unicomp-menores` (huella en `parches.txt` del módulo); el módulo habla el **layout 1.2** (solo añade: Unicomp sigue escribiendo la cabecera 1.0 y usa lo de 1.2 si `open` dice `layoutMinor` ≥ 2). `.entorno\qemu-esp32\modulo` está rehecho con todo (el de F3 queda en `modulo-f3`).

**1. El contador de instrucciones bajo carga (parche 0006).** Con el fork instrumentado (cada vuelta del hilo de turnos con su presupuesto, la fecha límite de `QEMU_CLOCK_VIRTUAL` y de `QEMU_CLOCK_REALTIME` y la parada; cada ejecución de una CPU con lo que ejecutó y por qué salió; cada salto de `unicomp_warp`; cada temporizador con el hilo que lo corre; cada `cpu_exit` e interrupción con el hilo que la manda), dos corridas iguales solo divergían en un sitio: el arranque reinicia el APP CPU con `qemu_system_reset_request`, que para la CPU que lo pide (`cpu_stop_current`) y deja el reinicio al bucle principal. Mientras el bucle principal llegaba, la otra CPU seguía ejecutando: 0 o 1 instrucción en reposo (el ±1 del 3 % de las corridas de F1), 17 con 0–4 ms de retraso inyectado antes de `pause_all_vcpus`, miles con el equipo cargado (+4 631 en F3). Ningún temporizador de `QEMU_CLOCK_VIRTUAL` corría fuera del hilo de la vCPU (con icount, `qemu_clock_run_all_timers` ya los salta) y no había temporizadores de `QEMU_CLOCK_REALTIME` (fecha límite −1 en todas las vueltas): los dos candidatos de la revisión de F3 no eran. El parche para todas las CPU en la frontera de instrucción al pedir el reinicio, y hasta que el bucle principal lo hace el hilo de turnos no corre temporizadores, ni la barrera, ni salta el reloj; por si acaso, `icount_get_limit` ya no mira `QEMU_CLOCK_REALTIME`. La primera versión esperaba mientras hubiera «alguna CPU parada»; un paso de gdb deja paradas las demás CPU, así que la que daba el paso recibía presupuesto 0 y `DepuradorTests` no paraba nunca (lo cazó la suite completa): ahora es una bandera del reinicio pedido (`unicomp_reset_pending`), que borra `qemu_system_reset`. `Diez_corridas_con_tramos_distintos_dan_la_misma_traza` exige ahora la cuenta exacta (antes ±4): 497 264 213 instrucciones en las diez, también con el retraso inyectado. La traza de referencia cambia (353 llamadas I²C en 2 s en vez de 433; no se buscó por qué) y F1.3–F1.6 dan las mismas cifras que antes.

**2 y 6. 1-Wire, SPI y UART con los dispositivos (layout 1.2, parche 0007).**

- **1-Wire por llamadas** («respuesta agendada en el módulo» del §2.4.4, hecha síncrona como el I²C): el mundo dice al módulo qué GPIO tienen un dispositivo de 1-Wire (registro W2M `BUS_PINS` 0x0106, `a` = 1, u64 de máscara) y el módulo hace de la línea. Cuando el maestro la baja llama al mundo (`CALL_ONEWIRE` = 3, evento 0), que pasa una franja `Read` a `OnOneWire` de los modelos de esa red; cuando la suelta, otra llamada (evento 1, con los ns que estuvo baja) pasa un `Reset` (≥ 300 µs) o un `Write` (menos de 30 µs es un 1). La respuesta (bit 0 baja la línea, bits 8–19 desde cuándo y 20–31 cuánto, en µs: la presencia a los 30 µs durante 120; un 0 leído, 30 µs desde el flanco) la pone el módulo en la entrada del pin en su instante exacto, parando la corrida en cada cambio. La línea suelta lee 1 (el pull-up del bus se da por puesto: `shortcut`). Esas redes ya no piden modo fino, y el banco deja de pasarles los flancos del MNA (nodos síncronos). El DS18B20 implementa `OnOneWire` y su DQ es de papel `OneWire`; con el micro falso sigue el modelo por flancos.
- **SPI por llamadas:** `BUS_PINS` con `a` = 2 dice qué GPIO son CS de un dispositivo SPI. Cada cambio de uno llega al modelo en el acto (`CALL_SPI` = 2, evento 1: bits 16–23 GPIO, bit 24 bajo) y cada byte de `picsimlab_spi_event` es una llamada (evento 0, bits 16–23 el GPIO del CS bajo más 1, `b` el byte de MOSI) que contesta el de MISO del modelo con el CS en esa red. El CS por hardware (`SPI.setHwCs`) no llega al mundo (`shortcut`).
- **UART hacia dispositivos:** lo que sale por el TX de una UART llega a `OnUart` de los modelos cuyo RX está en esa red, y `IDeviceHost.SendUart` (nuevo, opcional) manda bytes a la RX de la UART que lee ese pin, por el `UART_RX` de siempre en la frontera de la corrida siguiente. Para saber qué pin lee cada UART, el `PIN_STATE` de una entrada lleva en su campo de señal la de RX de la UART que la lee (14, 17 o 198, las mismas que su TX), con `qemu_unicomp_in_sel` (0007) y un aviso al módulo cuando cambia `GPIO_FUNCn_IN_SEL`.
- **Hallado:** `GPIO_FUNCn_OUT_SEL` arrancaba en 0 en el fork (en el chip vale 0x100, `SIG_GPIO_OUT_IDX`). La biblioteca OneWire solo escribe en `GPIO_ENABLE` y `GPIO_OUT`, así que su pin sacaba la señal 0 y el módulo veía la línea siempre baja (0007). Y los sketches de F4 **nunca** usaron las bibliotecas aunque estuvieran instaladas: con `#if __has_include(<…>)` el descubrimiento de bibliotecas de arduino-cli no las añade a las rutas (no ve un `#include` que falte). `f4_ds18b20` y `f4_servos_pca9685` las incluyen ya sin más (hacen falta OneWire, DallasTemperature, Adafruit PWM Servo Driver y BusIO en el bloc).
- **Criterio:** `DallasTemperature` sin cambios lee el DS18B20 y la primera lectura de cada conversación vale: 25,0 °C al arrancar, después 23,5 y −10,125; `El_DS18B20_se_lee_por_1_Wire_desde_el_ESP32` exige que ninguna salga −127 ni 85 y que la primera sea la de fábrica. `ModuloEsp32Tests` (sketch `guias\firmware\modulo_esp32`): un dispositivo SPI de prueba contesta «FF BE DF» (sin CS, y el complemento de 0x41 y 0x20) y uno UART devuelve «HOLA» a «hola». Con la biblioteca de Adafruit de verdad, los seis servos del PCA9685 quedan a 0,00 / 29,84 / 59,89 / 89,94 / 119,99 / 150,04°, como con la copia de F4.

**3. Pulls de los pads RTC.** `INPUT_PULLUP` en G27 ya subía el pin con el parche 0005 (el módulo lee los pulls de RTC_IO desde F3; la nota de la revisión de F5 era de antes de unir F3). Lo comprueba `ModuloEsp32Tests` (G27 lee 1 y está a 3,3 V sin nada conectado) y `ServoBotonQemuTests` va sin la resistencia de 45 kΩ de fuera.

**4. Flash QIO (parche 0008).** El modelo de flash del fork (`m25p80`, `gd25q32` con 4 MB) solo atendía el registro de estado 2 de Winbond; el gestor de arranque del IDF, con un GigaDevice 0x4016, pone QE con `WRSR2` (0x31) y lo lee con `RDSR2` (0x35). Ahora GigaDevice lleva QE en el bit 1 del registro de estado 2. `esp32:esp32:esp32` (ESP32_DevKit_38P) arranca: `La_ESP32_DevKit_con_flash_QIO_arranca`.

**5. Menores del fork (parche 0009).** `unicomp_vm_state` solo avisa de «parado por el depurador» con el estado `debug` o `paused`; RTC_IO vuelve a sus valores de reinicio (todo a 0 salvo DRV = 2) en cada reinicio del dominio RTC (encendido, EN, perro guardián del RTC), lo que prueba `ModuloEsp32Tests`: tras pulsar EN, G27 queda sin pull-up (0 V) hasta que `setup()` lo pide otra vez; `NOTICE` 3 cuando el programa toca un periférico no emulado: el contador de pulsos, MCPWM0/1, TWAI y el esclavo SDIO, que ahora son `unimp` (leen 0; antes, un error de bus que tumbaba el programa). Los I2S, los de radio y el del reloj no avisan: el núcleo los toca en cada arranque.

**7. El ejemplo `servo-boton`** usa ESP32Servo (`attach(13, 500, 2400)`, el recorrido del SG90) en `guias\servo-boton.unicomp` y en `ServoButtonExample.cs`; el micro falso hace las mismas cuentas que la biblioteca (map a µs, cuentas de 10 bits truncadas). En QEMU: orden a 0,864 s, botón a 1,1939 s, LED a 331,0 ms de la orden y la paleta a 61,3°, dentro de la tolerancia de antes (55–62°).

**8. VL53L0X:** la biblioteca VL53L0X 1.3.1 de Pololu, instalada con el `arduino-cli` del Arduino IDE, lee la distancia del modelo de F5 sin cambios (`guias\firmware\vl53l0x_pololu`, `El_VL53L0X_se_lee_con_la_biblioteca_de_Pololu`): 500 mm de fábrica y 1234 mm tras cambiar la magnitud, sin tiempos agotados.

**9. Lo que no salió:**

- **Determinismo con SLIRP montado:** sin hacer. Pide que SLIRP entregue en el hilo de la vCPU a tiempo virtual (un temporizador de `QEMU_CLOCK_VIRTUAL` y la cola de `net/slirp.c` fuera del bucle principal), que toca el núcleo de red de QEMU; no hubo tiempo de medirlo con la instrumentación de esta ronda.
- **Cierre del módulo:** 12 de 12 corridas de `mundo-prueba` con un firmware ocioso (2 s simulados) salen en 6–11 ms (8 de ellas en 8 ms), con la otra sesión trabajando a la vez. La que no salió en 5 s en F3 no se reprodujo y sigue sin causa conocida (si pasa en la App, el Job Object mata el proceso al cerrarla).

**Cifras:** 3177 pruebas (2700 Core, una omitida a propósito, + 477 App; nuevas: `ModuloEsp32Tests` con dos y `El_VL53L0X_se_lee_con_la_biblioteca_de_Pololu`), 0 advertencias. `Diez_corridas_con_tramos_distintos_dan_la_misma_traza` pasó tres veces seguidas sola (497 264 213 instrucciones cada vez) y otra dentro de la suite completa, con la otra sesión trabajando a la vez. Autoprueba en verde con el módulo nuevo (micro: la estación a ×0,21; depurador: parado en `isrViento` a los 17,2 s; pantallas: «Hola|Unicomp F4»). Las de `experimentos.md`, «Ronda del emulador».

**Pendiente:**

- El CS por hardware de SPI, y SPI y 1-Wire con el micro falso (sigue el modelo por flancos y el modo fino).
- La línea de 1-Wire suelta lee siempre 1: sin pull-up en el montaje, la placa real leería basura.
- La caché de compilación sigue sin mirar las bibliotecas instaladas (`shortcut` en `ArduinoCli.Fingerprint`): tras instalar una hay que borrar la imagen del sketch. **Arreglado (17-nov): instalar o quitar una placa o una biblioteca desde el gestor invalida la caché (y lo compilado en el Arduino IDE antes de eso); lo instalado fuera de Unicomp también, por la fecha de las carpetas de bibliotecas y de `packages`; editar a mano un archivo dentro de una biblioteca, no.**
- Las cifras con el equipo en reposo; esta ronda se midió con la sesión de Rodaje trabajando a la vez.

## Resultado de F6 (cámara y audio): hecha el 20-nov en `ronda/f6`

Las decisiones que el diseño recomendaba se tomaron sin preguntar (MJPEG local antes que la cámara virtual de Windows, el audio del dispositivo y no el del MNA, el micrófono polarizado a VCC/2) y las desviaciones están abajo, con su motivo.

**Hecho:**

- **Interfaces de plataforma** (`Unicomp.Core.Audio`): `IAudioSink` (bloques mono de 48 kHz, −1..1, en tiempo virtual) e `IAudioSource` (muestras mono de 48 kHz en **pascales**). El motor no sabe nada de Windows: la App pone `WasapiSink` (salida) y `WasapiCapture` (el micrófono del PC), las pruebas ponen `MemoryAudioSink` y fuentes sintéticas. WASAPI es compartido, a 48 kHz mono `float` con `AUTOCONVERTPCM`, con un hilo que llena un búfer de 100 ms cada 10 ms.
- **Motor de audio** (`AudioEngine`): sintetiza la onda **del dispositivo** (§6.4: «no remuestrear el MNA»), con la frecuencia y el ciclo exactos de su descriptor PWM, como cuadrada de banda limitada (PolyBLEP de 2 muestras) y sin continua. `LiveSimulation.Audio` lo llama tras cada paso del MNA (en el mismo punto que `DeviceBank.Advance`), así que un cambio de tono llega con 100 µs de retraso como mucho. El zumbador pasivo suena a la frecuencia del PWM; el activo, a **2300 Hz** (`Buzzer.ActiveHertz`, hoja del TMB12A05) con un volumen que sigue su corriente (a 15 mA, máximo). `Buzzer` es ahora un `ISoundEmitter`. FFT propia (`Fft.PeakFrequency`: Hann, relleno de ceros, interpolación parabólica) para medir lo que suena.
- **Ritmo** (§6.4, «ritmo»): el motor produce a ritmo virtual y `WasapiSink` consume la cola con una razón filtrada (cola entre la prevista de 100 ms), así que a ×0,5 suena a la mitad de tono: con un productor a ×0,5 la razón converge a 0,50. «Mantener tono» (estiramiento temporal) no entró.
- **Micrófono analógico** (`Microphone`, `behavior: microphone`; pieza nueva `Microfono_MAX4466`): sensibilidad de la cápsula (`sens`, 6,3 mV/Pa = −44 dBV/Pa) por la ganancia del módulo (`gain`, 25), montada sobre **VCC/2** (`bias`) detrás de 100 Ω, recortada a 0,1 V de cada riel; sin alimentación no da nada. Lee una `IAudioSource` con un cursor de ventana: las muestras de 48 kHz se promedian en cada paso de 100 µs (filtro de caja, el antialias hacia los 10 kHz del MNA; la banda útil es de 5 kHz, el límite declarado en §6.4). Sin fuente, el estímulo (nuevo `sensor.kind: sound`, dB SPL, 0–130) es un tono de 1 kHz. Fuentes (`AudioSources.cs`): senoidal, cuadrada, barrido, ruido blanco y rosa, un aplauso sintético (`ClapSource`, τ = 8 ms con dos rebotes, 6 Pa de pico), muestras inyectadas (`SampleSource`), WAV propio (PCM de 8/16/24/32 bits y `float`, remuestreado a 48 kHz) y el micrófono del PC. `LiveSimulation.SetAudioSource(ref, fuente)` la pone y sobrevive a rearmar.
- **Cámara virtual** (§6.1, `Unicomp.Core.Camera`): `CameraSpec` (focal, sensor, resolución, fps, distorsión de Brown–Conrady `k1 k2 p1 p2`, ruido de lectura y de disparo, exposición, calidad JPEG) con su inversa de la distorsión; `CameraRenderer` pinta la escena con el mismo sombreado que `Model.hlsl`, z-buffer con interpolación correcta en perspectiva, submuestreo 2×2 y, con distorsión, un lienzo con margen que se remapea con interpolación bilineal; `JpegEncoder` (línea base, 4:4:4, tablas estándar, DCT con `Vector256`); `MjpegServer` (`http://127.0.0.1:<puerto>/<ref>.mjpg`, `.jpg` y `.json` con la matriz de la cámara y `distCoeffs`; solo en el bucle local, con rechazo de `Host` ajenos; sockets y nada más); `CameraService` + `CameraSceneBuilder` (la escena sale de las piezas colocadas con su GLB, la cámara y su pose del pivote `optica` de la pieza; pinta a los fps de su tiempo virtual y **solo si alguien mira**).
- **Piezas** (biblioteca 3D, `componentes\modelar_f6.py` con Blender en lote; `dist\biblioteca` regenerado: 238 piezas): `Microfono_MAX4466`, `Marcador_ArUco_4x4_id7` (tarjeta de 60 mm con el marcador 7 del `DICT_4X4_50`, lado de 40 mm) y el bloque `camera` de `Webcam_720p` (C270: 4,0 mm, sensor de 3,63 × 2,04 mm, 55° en diagonal) y `Webcam_1080p_anillo` (C920: 3,67 mm, 5,19 × 2,92 mm, 78°): la lente es el pivote `optica`, mira hacia −Y del modelo y el arriba de la imagen es −Z. Las webcams ya existían en el catálogo (con la lente dentro del GLB); lo que faltaba era la óptica.
- **App:** «Mirar por la cámara» (Vista, **Ctrl+Num 0**; `OrbitCamera.Through` pone la vista y el campo de la lente y un marco enseña el sensor; mover la vista la suelta), sección **Cámara y audio** del inspector (dirección MJPEG con «Copiar», fuente de audio del micrófono), Preferencias › Simulación (sonido por WASAPI, cámaras, puerto) y la línea `camara` de la autoprueba.
- **Firmware** (`guias\firmware`): `f6_tono` (`tone(25, 440)`) y `f6_aplauso` (el LED de G2 durante 300 ms cuando la lectura de G34 se aparta del medio más de 250 cuentas), compilados con arduino-cli para la NodeMCU-32S y corridos en QEMU.
- **Guion:** `guias\camara\aruco_pose.py` (`cv2.VideoCapture(url)`, `cv2.aruco` con refinado de esquinas a subpíxel, `cv2.solvePnP` con la calibración del `.json`).

**Los tres criterios de terminado** (todos con pruebas que antes no podían pasar: sin el motor de audio el búfer del sumidero queda vacío, y sin la fuente del micrófono el LED no se enciende, lo que se comprobó anulando una y otra a mano; con la focal declarada un 1 % mal el marcador sale a 3,2 mm):

| Criterio | Cómo se mide | Resultado |
|---|---|---|
| ArUco a ±1 mm a 30 cm | un guion de Python con OpenCV 5.1 (`cv2.VideoCapture` del MJPEG, `cv2.aruco`, `solvePnP`) contra la pose conocida del marcador; cámara a 30 cm, JPEG de calidad 85, ruido de sensor | 0,19–0,23 mm sin distorsión; 0,22–0,24 mm con `k1 = −0,12`, `k2 = 0,03`, `p1`, `p2` y el marcador hacia la esquina de la imagen; **0,05 mm por el servicio con la webcam del catálogo** (marcador girado 25°, a 15 mm del eje) |
| `tone(G25, 440)` a 440 Hz | FFT del último segundo del búfer que recibe el `IAudioSink`, firmware real en QEMU | **440,000 Hz** (pico 0,50); con el micro falso, 440 Hz a ±0,1 |
| Un aplauso enciende un LED por umbral | el micrófono oye un `ClapSource` inyectado por su `IAudioSource` a los 2,5 s; firmware real en QEMU | LED a los **10 ms** (el paso de la medida) y apagado a los 310 ms; ni un cuadro encendido antes del aplauso |

**Cifras:** zumbador activo a 2300,00 Hz y pasivo a 440,00 Hz en la FFT; el 5.º armónico de una cuadrada de 6,1 kHz se pliega a 17,5 kHz a −27,7 dB (−14 dB sin PolyBLEP); el MAX4466 a 94 dB SPL y 500 Hz da 221 mV de pico sobre 1,650 V (esperado, 0,223 × 0,99); el JPEG de 640 × 360 a calidad 90 decodificado por OpenCV tiene un PSNR de 47,4 dB, y un cuadro de 720p a calidad 85 pesa unos 35 KB; en Debug, un cuadro de 720p tarda 122 ms en pintarse (submuestreo 2; 74 ms con 1) y 124–156 ms en comprimirse. Las de `experimentos.md`, «F6».

**Pruebas nuevas:** `Unicomp.Core.Tests\Audio` (`AudioTests`, `AudioLiveTests`: FFT, pasivo, activo, aliasing, WAV, micrófono, fuentes, de punta a punta con el micro falso), `Unicomp.Core.Tests\Camera` (`CameraTests`, `CameraServiceTests`, `LibraryF6Tests`: bordes del marcador contra la proyección sin OpenCV, distorsión, JPEG, servidor MJPEG, servicio, y las de OpenCV, que se omiten sin él), `Unicomp.App.Tests\Micros\CamaraAudioQemuTests` (las dos de QEMU) y `Unicomp.App.Tests\Sound\WasapiTests` (con el dispositivo real, solo con silencio; se omiten sin salida de sonido).

**OpenCV:** el equipo no lo traía. Se instaló con `pip install --target .entorno\python-opencv opencv-contrib-python-headless` (sin permisos; OpenCV 5.1.0 con NumPy 2.5.5, en una carpeta nueva del `.entorno` de `main`, que no se tocó por lo demás). Las pruebas lo buscan en `UNICOMP_OPENCV` o en `<UNICOMP_ENTORNO>\python-opencv` y, si falta, **se omiten** (`[PythonFact]`); la de proyección de bordes (`Los_bordes_del_marcador_caen_donde_los_proyecta_la_lente…`: el borde del cuadrado negro medido por interpolación del nivel medio contra la proyección de la lente, 0,03 px) corre siempre y es la «detección equivalente propia».

**Desviaciones del diseño y por qué:**

- **El pintado es en CPU, no con el D3D** (§6.1: «una pasada aparte de D3D con compute shaders»). Es el mismo sombreado y las mismas mallas, pero sin dispositivo ni ventana: se prueba en `Unicomp.Core.Tests`, es determinista bit a bit, no compite con el 3D por la GPU (que tampoco se puede usar en las pruebas de Core) y no necesita *staging*. Cuesta ~0,1–0,3 s por cuadro de 720p a dos hilos (Debug; el AOT bajará): 3–6 cuadros por segundo y no 30. Pasar el rasterizador a la GPU (el `SceneRenderer.RenderToTexture` ya existe) y la distorsión y el JPEG a *compute shaders* es la siguiente ronda de la cámara, con la misma `CameraSpec` y la misma prueba de ArUco.
- **JPEG propio** en vez de WIC: sin dependencias de plataforma, AOT limpio, y OpenCV lo decodifica (PSNR 47 dB).
- **La cámara ve la escena del montaje de circuito** (piezas con su GLB y las protoboards), no la pestaña Mecánica: la pose sale de la pieza colocada (giro sobre Y). La cámara como pieza de Mecánica (con su `device`) queda pendiente.
- **Solo hay selector del dispositivo predeterminado** (sin lista ni medidor de nivel) y no hay MP3 (Media Foundation), la fuente «sonido de la escena», el AGC del MAX9814 ni el micrófono I²S.

**Pendiente / riesgos:**

- No se probó en el equipo de Daniel con el programa de las monedas (dos webcams y ArUco con tablero); la calibración con tablero de ajedrez del alumno (`cv2.calibrateCamera`) devolvería la `distCoeffs` del `.json` si pintáramos un tablero: sin hacer.
- La cámara virtual de Windows (F13, `MFCreateVirtualCamera`) sigue sin hacer; `cv2.VideoCapture(1)` aún no funciona.
- El audio real (WASAPI) se probó con silencio y con el controlador de razón, no escuchándolo: la calidad del tono a ×0,2–×1 con ráfagas de 50 ms del hilo de la simulación (la razón sigue la cola filtrada a 0,5 s) hay que oírla.
- Profundidad de campo, desenfoque de movimiento, *rolling shutter*, balance de blancos y la luz del anillo LED de la `Webcam_1080p_anillo` no entraron.
- `Microfono_MAX4466` no consume corriente en el MNA (0,5 mA reales) y no tiene el recorte de banda de la cápsula (50 Hz–16 kHz).
- Una cámara por MJPEG gasta CPU de la simulación mientras alguien mira; con el montaje grande conviene bajar `Supersample` a 1 (error del ArUco: 0,5 mm en lugar de 0,2).

## Revisión de F6 (20-nov, `ronda/f6-rev`)

Revisión de lectura de Gemini sobre la unión de F6 (`bf322cf`): 12 hallazgos (informe en `mesa-agentes\datos\trabajos\agy-ucf6rev-20261120-070220`). Cada uno se verificó primero con una prueba que fallaba; las pruebas están en `Camera\CameraReviewTests`, `Audio\AudioReviewTests` y `Sound\WasapiTests`. Los commits agrupan los hallazgos que comparten archivos (no se pudo partir el mismo archivo por hallazgo).

| # | Hallazgo | Reproducido | Qué se hizo | Commit |
|---|---|---|---|---|
| 1 | `Host` ausente, con espacio antes de los dos puntos, repetido o `localhost:evil.com` pasaba | Sí (5 de 5 variantes) | `Host` obligatorio y estricto (una sola cabecera, `127.0.0.1`, `localhost` o `[::1]`, y el puerto, si lo lleva, numérico y el del servidor); si no, 403. No se permite HTTP/1.0 sin `Host`: ningún cliente de visión lo necesita (ffmpeg y `urllib` lo mandan) y un navegador siempre lo manda | `18b0db2` |
| 2 | Una referencia con espacios o acentos lanzaba `ArgumentException` en el hilo de la interfaz | Sí | El nombre va codificado (`Uri.EscapeDataString`) en la dirección y escapado en el `.json`; `CameraService.Update` no lanza (`LastError`) y `OnCameraTick` captura y avisa una vez | `18b0db2` |
| 3 | Quitar una cámara dejaba colgados los flujos abiertos | Sí (el cliente no recibía el cierre en 5 s) | `CameraFeed.Close` al quitar, sustituir o cerrar el servidor | `18b0db2` |
| 4 | El servidor no se apagaba sin cámaras ni al desactivarlo; el puerto nuevo no se aplicaba | Sí | Sin cámaras `CameraService` cierra el servidor y suelta el puerto; apagar la casilla o cambiar el puerto cierra el servicio y lo reabre con el ajuste | `18b0db2` |
| 5 | `LongRunning` con `async` no aísla del grupo de hilos | **La afirmación es cierta** (el hilo dedicado acaba en el primer `await`), **pero el síntoma no se reproduce**: con el grupo saturado el servidor responde en menos de 1,5 s también antes del arreglo (las continuaciones de los sockets van por E/S). El timeout de la suite era de carga | Se quitó el `LongRunning` y se corrigió el comentario; sin hilos propios ni sockets bloqueantes | `18b0db2` |
| 6 | El micrófono real llega cortado con la cosimulación lenta (la cola se descarta o se rellena de silencio) | Sí, por análisis (la captura va en tiempo de pared; no hay forma de probarla con un micrófono real) | No se implementó el estiramiento: `AudioInputPolicy` no ofrece el micrófono del PC con micro emulado ni a velocidad distinta de ×1 y la App lo avisa; un WAV, el aplauso o un generador siguen al tiempo virtual | `00482a5` |
| 7 | El diseño decía «se silencia por debajo de ×0,9» y el código llegaba a ×0,05 | Sí (contradicción) | Decisión: el tono proporcional a la velocidad (§6.4) es lo honesto; `WasapiSink.MinRate = 0,25` calla por debajo (más de dos octavas más grave es ruido) y se corrigió el §2.4. A ×0,5 sigue sonando | `00482a5` |
| 8 | `_phases` retenía emisores quitados si la cuenta no bajaba | Sí (solo con un sustituto callado: los callados no tienen fase y la cuenta no sube) | Se depura cada vez que cambia la lista de emisores | `2feb17f` |
| 9 | `Pause` no vaciaba el bloque de audio a medias | Sí | `Pause` llama a `Flush` | `2feb17f` |
| 10 | `Assert.True(Queued > 0 \|\| Underruns >= 0)` es siempre cierta | Sí (tautología) | Ahora exige más de 1000 muestras en cola tras entregar 14 400 | `00482a5` |
| 11 | Las fuentes no vuelven a empezar al rearmar (el aplauso de un solo uso calla) | Sí (el segundo aplauso daba 0,000 V) | `IAudioSource.Rewind` (método por omisión); lo implementan `ClapSource`, `SampleSource` y `SignalSource`, y `LiveSimulation` lo llama al rearmar. El micrófono del PC no lo necesita | `2feb17f` |
| 12 | El volumen por corriente se aplica a cualquier `IsBuzzer`, no solo al activo | Sí (con `maxCurrent` en el pasivo sonaba por debajo del máximo) | Solo el `Buzzer` activo se modula por su corriente | `2feb17f` |

**Pendiente:** estirar o remuestrear la captura del micrófono del PC para poder usarlo con la cosimulación lenta (hoy no se ofrece); la comprobación de `Host` sigue siendo la única defensa contra DNS rebinding (el MJPEG no lleva autenticación: cualquier programa del PC en 127.0.0.1 lo ve).

## Resultado de F7 (MicroPython y REPL): hecha el 20-nov en `ronda/f7`

Las decisiones que el diseño recomendaba se tomaron sin preguntar; están escritas abajo con su motivo.

**Hecho:**

- **Paquete del firmware por placa** (`Unicomp.Core.Code.MicroPython.FirmwareStore`): `ESP32_GENERIC` 1.29.0 de micropython.org (MIT), con su SHA-256 fijado, que se instala desde el gestor de placas con la barra de progreso de `diseno-progreso.md` (descargar, comprobar, guardar; Cancelar) en `%LOCALAPPDATA%\Unicomp\firmware\micropython`, y se lee además de `.entorno\micropython` en desarrollo. Un archivo con otro SHA no se instala ni deja restos; uno instalado y cambiado deja de contar. «Usar en M1» le da al micro un `main.py` de plantilla dentro del montaje. La flash del micro emulado es el `.bin` en 0x1000 de 4 MiB de 0xFF (`BuildFlashImage`); el sistema de archivos lo crea MicroPython al arrancar.
- **REPL en el monitor:** botón «REPL» (Intro manda con «\r», Tab manda lo escrito con «\t» para que complete el micro, flechas por el historial de 200 líneas), «Ctrl+C» y «Ctrl+D» (`ReplConsole`, sin interfaz).
- **Archivos del micro por el REPL en crudo** (`RawRepl` y `ReplFiles`, cliente propio del protocolo de `pyboard.py`, `mpremote` y Thonny): entra con Ctrl+A, manda el programa con el «raw paste» y su ventana de control de flujo (en trozos de 128 bytes si el firmware no lo trae) y lee «salida, Ctrl+D, error, Ctrl+D». Encima, listar (`os.ilistdir`), subir (base64 en trozos de 1 KiB), bajar (hexadecimal), borrar (con carpetas) y ejecutar. El mismo cliente habla con dos canales (`IReplLink`): la UART del micro emulado (`SimulationReplLink`, bytes crudos por `LiveSimulation.UartOutput`) y una placa real por su COM (`SerialPortLink`, Win32 directo, DTR y RTS apagados para no reiniciarla). Panel «Archivos del micro…» en la pestaña Código.
- **Ejecutar el archivo abierto:** F5 en un micro de MicroPython (donde antes iba «Depurar») manda el archivo por el REPL en crudo sin guardarlo en la flash; Ctrl+R («Cargar MicroPython») carga el firmware, espera el REPL, sube los `.py` y reinicia en blando para que corra `main.py`.
- **Jedi:** `jedi-language-server` 0.47.0 con `micropython-esp32-stubs` y `micropython-stdlib-stubs` 1.29.0, instalados con `pip install --target .entorno\python-lsp` (nada en el Python del sistema); `JediLanguageServer` lo lanza con `PYTHONPATH` apuntando a esa carpeta, de modo que los `.pyi` (`machine`, `network`, `onewire`, `ds18x20`…) valen para el autocompletado, la ayuda y la firma; los errores de sintaxis salen al escribir. Colores propios de Python (`PythonLexer`, con cadenas triples de varias líneas). Se lanza con `python -c "from jedi_language_server.cli import cli; cli()"` (el paquete no se puede ejecutar con `-m`).
- **El criterio:** `El_canal_de_temperatura_en_MicroPython_con_onewire_y_ds18x20_lee_el_DS18B20_simulado` sube `guias\firmware\f7_ds18x20\main.py` por el REPL en crudo al ESP32 emulado, reinicia en blando y lee 25,0000, 23,5000 y −10,1250 °C del DS18B20 del banco, sin fallo del dispositivo.

**El arreglo del fork (parche `0012-unicomp-gpio-abierto`):** con `onewire` de MicroPython, `ow.reset()` daba presencia pero `readbit()` leía siempre 1 y `scan()` salía vacío. La causa: MicroPython deja el pin en drenador abierto (ENABLE siempre a 1; suelta la línea con OUT = 1), mientras que la biblioteca de Arduino baja ENABLE al soltar. En `esp32_gpio.c`, al escribir OUT o ENABLE de un pin con salida, el fork avisaba al módulo (`qemu_set_irq`, donde el módulo pone la respuesta del esclavo en la entrada) y *después* copiaba el nivel de salida a `GPIO_IN` («el pad lee su propia salida»), pisando la respuesta del esclavo recién puesta. En la franja de lectura (baja y suelta en ~1–6 µs) el esclavo no llegaba a leerse. El parche hace la copia antes del aviso. Con él, `ReadROM` da la familia 0x28 y la búsqueda de ROM encuentra el sensor. El módulo de esta rama es `.entorno\qemu-esp32\modulo-f7` (las pruebas lo eligen con `UNICOMP_MODULO_ESP32`); **al unir a `main` hay que rehacer `modulo` con `build\compilar-qemu-esp32.ps1`**.

**Decisiones de esta ronda (las recomendadas):**

- El micro de MicroPython se reconoce por su carpeta: al menos un `.py` y ningún `.ino` (`MicroPythonProject.IsProject`); no hay campo nuevo en el `.unicomp` (sin tocar `montaje.json`). Verificar se convierte en «Ejecutar archivo» y Compilar y cargar en «Cargar MicroPython».
- Los archivos viajan por el REPL en crudo, no por `mpremote` ni Thonny (diseño §3.4): un cliente propio de unas 250 líneas, sin Python.
- El firmware se baja desde el gestor de placas (no con el instalador) y el SHA-256 lo fija Unicomp, porque micropython.org no publica ninguno.
- Placa real: Unicomp **no graba** el firmware (la prueba nunca escribe en la flash de la placa salvo un archivo de prueba que borra); eso lo hace `esptool` a mano (la guía lo dice).
- Jedi corre con el Python que haya (`UNICOMP_PYTHON`, `.entorno\python` o el PATH); el «Python embebido» del §3.4 queda como pendiente (la descarga de un Python embebible no estaba autorizada).

**Depurar por líneas: no se puede con este puerto.** El diseño pedía puntos de parada por `sys.settrace` «cuando el puerto lo admita (verificar en el ESP32)». Verificado en el micro emulado: `hasattr(sys, 'settrace')` da `False` en `ESP32_GENERIC` 1.29.0 (el gancho de traza es una opción de compilación, `MICROPY_PY_SYS_SETTRACE`, apagada en este puerto), así que no hay forma de recibir cada línea. Lo que se hizo en su lugar: F5 y «Depurar» en un micro de MicroPython ejecutan el archivo, y el resto de las teclas del depurador avisan de por qué no hacen nada; el paso a paso se prueba a mano línea a línea en el REPL (con «Ctrl+C» para interrumpir). Una depuración de verdad exigiría compilar un firmware propio de MicroPython con esa opción, que no se hizo.

**Placa real: sin probar con hardware.** `MicroPythonPlacaRealTests` sube el mismo `main.py` a una placa por su COM (con otro nombre, lo lee y compara, lo ejecuta 4 s sin guardarlo y lo borra) y **se omite** si no hay puerto o el puerto no contesta como MicroPython. En esta tanda no había placa enchufada (el CP210x de Daniel figura desconectado), así que esa parte quedó solo escrita y verificada contra el REPL emulado, que habla el mismo protocolo. Punto 6 de «MicroPython (F7)» en `pruebas-a-mano.md`.

**Pruebas nuevas** (que antes no podían ni compilar): `RawReplTests` (6, con un REPL de mentira que habla «raw paste» con ventana de 32 bytes y sin él), `FirmwareStoreTests` (6: barra creciente, SHA mal, restos, instalado cambiado, carpeta de desarrollo, flash), `ReplConsoleTests` (6) y `PythonLexerTests` (3) en Core; `MicroPythonTests` (3 con QEMU: REPL, archivos y el DS18B20), `JediLanguageServerTests` (1) y `MicroPythonPlacaRealTests` (1, omitida sin placa) en la App; y la línea `micropython` de la autoprueba. Cifras en `experimentos.md`, «F7».

**Pendiente:**

- **Autoprueba tras unir a `main` (20-nov):** la línea `micropython` pasa con el AOT publicado (REPL a los 12,5 s del clic, `print(1 + 1)` = 2, un archivo sube y baja igual, Jedi completa `machine.` con `Pin`), como `camara`, `audio`, `progreso` y `animacion`; no hay línea `radio` en `main`. **Pero la etapa `depurador` de la línea `micro` (anterior a F7) falló en 4 de 5 corridas con «el depurador no arrancó» a ×0,02 del tiempo real** (pasó una vez); para sacar el resto de líneas se omitió a mano con una variable temporal que no se ha commiteado. ~~Sin causa hallada~~ **Causa hallada y arreglada (20-nov, ronda r3, por lectura; la autoprueba no se volvió a correr):** `StartDebuggingCoreAsync` hace `Live.Reset()` + `Run()` y `McuDebugSession.StartAsync` espera `host.Micro(M1).GdbPort`; hasta que el hilo del mundo abre el micro nuevo, `host.Micro` sigue dando el de antes, ya cerrado (`Fault` = «se cerró»), y `StartAsync` lo tomaba por el de ahora y lanzaba. Con la CPU cargada (×0,02) esa ventana dura segundos; `DepuradorTests` no rearma, por eso pasaban. También afectaba a «Reiniciar» (el micro viejo traía el puerto de la sesión anterior). Ahora se captura el micro de antes y `WaitForMicroAsync` lo ignora (`McuDebugSessionEsperaTests`); el plazo para que aparezca el nuevo pasa de 30 a 60 s.
- **La placa real, sin probar con hardware** (punto 6 de las pruebas a mano): la placa de Daniel no se ha tocado.
- El Python embebido y empaquetar Jedi y los stubs con la instalación (hoy: `pip install --target`).
- `network`, Wi-Fi y demás de MicroPython: solo están probados el REPL, los archivos, `machine`, `onewire` y `ds18x20`.
- ~~Subcarpetas en el proyecto (`lib\`): el proyecto del micro solo sube los `.py` de su carpeta y de `src\`.~~ **Arreglado (22-nov, revisión ucrev4 de Devin):** los `.py` de `lib\` son del proyecto y las carpetas se crean al subir.
- Solo hay paquete de firmware para `ESP32_GENERIC` (las placas que no sean un ESP32 clásico no se emulan).
- Los módulos de las demás ramas (`modulo`, `modulo-f3`, `modulo-f8`…) no llevan el parche 0012: sin él, MicroPython no ve el DS18B20.

### Revisión ucrev4 de F7 (Devin, 22-nov)

Revisión de lectura de Devin sobre `bf322cf..83a3b37` (19 hallazgos de progreso, A1 y F7; `mesa-agentes\datos\trabajos\devin-ucrev4-20261122-120652\final.txt`; no confundir con la «cuarta revisión» de ChatGPT de arriba, que era de la compilación). Los de F7, del 1 al 10; los de A1 están en `diseno-equipo-animacion-plataformas.md` §10.7 y los de las barras en `diseno-progreso.md`. Cada arreglo de lógica lleva su prueba, vista fallar con el código de antes (con `Launch`, `Abort`, `Cancellation` y `WallTimeout` puestos de relleno para que compilara): las 13 nuevas de `RawReplTests` y `ReplFilesTests` fallaron todas.

| # | Hallazgo | ¿Real? | Arreglo | Commit |
|---|---|---|---|---|
| 1 (alta) | El REPL se cuelga sin plazo y Cancelar no lo para | Sí | `RawRepl.Cancellation` y `WallTimeout` en cada espera; un reloj del canal que vuelve atrás (rearmado) falla al momento | `f2ed7cc`, `ec214a2` |
| 2 | Tras F5 el micro se queda en el REPL en crudo | Sí | `RawRepl.Launch` deja el Ctrl+B en la entrada del micro; un fallo deja el REPL normal (`Abort`) | `f2ed7cc`, `ec214a2` |
| 3 | Dos clientes del REPL en crudo a la vez | Sí | `WithRawReplAsync`: un solo cliente; Cargar y Subir ponen `_busy`; el monitor, el menú y «Compilar y cargar» respetan `ReplBusy` | `ec214a2` |
| 4 | «Bajar» guarda un archivo corrupto | Sí | `Get`: tamaño por `os.stat`, líneas «:hex» y «=total»; una línea dañada o una cuenta que no sale es un error y no se escribe nada | `f2ed7cc` |
| 5 | Un fallo a mitad deja el archivo truncado | Sí | `Put` escribe en `.part` y hace `os.rename` al final (sobre littlefs pisa el de antes: probado en QEMU) | `f2ed7cc` |
| 6 | El error de «Archivos del micro» se borra al instante | Sí | `Work` devuelve si fue bien; la lista se rehace sin pisar el estado y solo si fue bien; con el REPL ocupado lo dice y no vacía la lista | `ec214a2` |
| 7 | Los `.py` de subcarpetas no suben | Sí | `Put` crea las carpetas que falten; `SketchFiles.Sources` incluye los `.py` de `lib\` | `f2ed7cc`, `ec214a2` |
| 8 (baja) | El gestor de firmware puede cerrar la App | Sí | Instalar atrapa también `UnauthorizedAccessException`; Quitar atrapa E/S y permisos | `ec214a2` |
| 9 (baja) | Progreso de «Bajar» solo al final; «ñ» partida en la salida | Sí | El avance llega con los datos; la salida que se va enseñando pasa por un `Decoder` UTF-8 | `f2ed7cc` |
| 10 (baja) | SHA-256 de 1,7 MB en cada `Find`; dos `BuildFlashImage` a la vez | Sí (sin medir) | Pendiente (abajo) | — |

**Pruebas:** `RawReplTests` (+5: Cancelar con el reloj parado, plazo de pared, reloj que vuelve a 0, `Launch`/`Abort`, tildes partidas), `ReplFilesTests` (nueva, 9: bajada limpia con impresiones de fondo, cuatro bajadas dañadas, temporal y carpetas, trozo que falla, archivo vacío, `lib\`), `MicroPythonTests` con el firmware real (sustituir un archivo, subir a carpetas que no existen, sin `.part` sueltos; F5 y luego el REPL normal contesta `print(6 * 7)`). Lo de la App (un solo cliente, `_busy`, F5 desde la pestaña Código) va en la autoprueba `micropython`: Ctrl+R por la pestaña Código, durante la subida F5, otro Ctrl+R y «Compilar y cargar» no entran, y tras F5 y Ctrl+C el REPL del monitor contesta.

**Visto al correr la autoprueba (no estaba en la revisión):** tras Ctrl+R (subir `main.py` y reiniciar en blando, que en el ESP32 reinicia el chip) un Ctrl+C que llega mientras el micro arranca se pierde y `main.py` se queda en su bucle, así que F5 o «Archivos del micro» justo después fallaban al entrar. `Enter` repite Ctrl+C y Ctrl+A cada 2 s del canal hasta el plazo (`25e3745`; prueba con el firmware real `Entrar_en_el_REPL_en_crudo_justo_tras_un_reinicio_en_blando…`, vista fallar).

**Límites que quedan:** cancelar a mitad de un «raw paste» manda Ctrl+D (el trozo cortado no compila; un programa de F5 cortado justo en un fin de línea correría a medias); un `.part` de una subida cancelada se queda en la flash hasta la siguiente subida de ese archivo (el de antes sigue entero); un programa de F5 que lee `sys.stdin` se comería el Ctrl+B. Pendientes: el 10 (cachear el SHA por tamaño y fecha y un cerrojo en `BuildFlashImage`) y los dos bajos del arreglo del depurador (cancelar tras el rearmado deja el gdbstub abierto; si el micro no se emula tras rearmar se esperan 2 × `OpenTimeout` con un error genérico): en `pendientes.md`.

## Revisión ucrev1 (19-nov)

Revisión de lectura de ChatGPT sobre `3a3c8a2..935b237` (ocho hallazgos, `mesa-agentes\datos\trabajos\codex-ucrev1-20261119-233907\final.txt`). Cada uno se comprobó escribiendo antes la prueba de la secuencia que describe y viéndola fallar con el código de entonces: **los ocho se reprodujeron** (ninguno era falso), el primero con un matiz sobre el camino por el que ocurre. Un commit por hallazgo. Pruebas nuevas: `CompilacionRapidaRevisionTests` (con `arduino-cli` y el ESP32 de verdad, un sketch pequeño por prueba, de 20 a 60 s cada una), `DesacoplarFisicaTests`, `SoltarPasoAPasoTests`, `SpiCableadoTests` y una variante de `ModuloEsp32Tests` (QEMU).

| # | Hallazgo | ¿Reproducido? | Commit |
|---|---|---|---|
| 1 | La cabecera precompilada no mira sus encabezados | Sí, con un matiz | `89caf90` |
| 2 | Quitar un fuente no invalida la receta rápida | Sí | `27d90e1` |
| 3 | Cambiar `partitions.csv` deja la tabla de antes | Sí | `03937f4` |
| 4 | Desacoplar la física deja a los modelos en modo físico | Sí | `dd5c6b5` |
| 5 | Un driver de pasos deshabilitado sigue reteniendo el eje | Sí | `7731149` |
| 6 | SPI sin comprobar el cableado ni el bus | Sí | `a683281` |
| 7 | La rápida da por buena una imagen que no cabe | Sí | `3830421` |
| 8 | Las cabeceras de fondo no cuentan en el límite de dos compiladores | Sí | `b8203d3` |

- **1. Cabecera precompilada.** *Matiz:* con un encabezado del propio sketch (`config.h`) la secuencia de la revisión no llega a pasar: arduino-cli copia a `build\sketch` cada archivo con un `#line 1 "<ruta>"` delante, la copia nunca coincide byte a byte con el original y la rápida se niega (compila arduino-cli, que rehace la cabecera); es un límite de la rápida que se vio aquí por primera vez (ver «Sin hacer»). El defecto es real con los encabezados de las bibliotecas (`<MiLib.h>` editado a mano: la rápida solo vigila su `library.properties`): si la compilación con la cabecera precompilada gana la carrera, la imagen sale con la constante vieja (la prueba la ve a la tercera vuelta; si la cabecera falla por «PCH allocation failure» gana la compilación sin ella y no hay nada que ver, y se repite). *Arreglo:* la cabecera se compila con `-MD -MF` y su clave (`prefijo.clave`) lleva la huella (ruta, fecha y tamaño) de todo lo que lista el `.d`, transitivos y encabezados del núcleo incluidos; si cambia o falta uno, no se usa y se rehace de fondo. Con el encabezado quieto, la cabecera rehecha se vuelve a usar (la prueba lo exige).
- **2. Fuente borrado.** Con `aux.cpp` definiendo `valor()` y el `.ino` llamándola, borrar `aux.cpp` y verificar daba éxito (el enlace recogía `aux.cpp.o` de la carpeta de compilación). *Arreglo:* la receta pasa a la versión 2 y guarda el inventario de fuentes de la compilación completa; si falta cualquiera, compila arduino-cli (y el enlace falla, como debe).
- **3. Particiones.** La tabla de `merged.bin` seguía con `app0` de 0x140000 tras pasar el CSV a 0x150000. *Arreglo:* la receta guarda la huella de los `.csv`, `.txt`, `.yaml` y `.json` del sketch (los pasos que los leen, `gen_esp32part` y el perfil, quedan antes del enlace y la rápida no los repite); si uno cambia o aparece uno nuevo, compila arduino-cli.
- **4. Desacoplar la física.** El servo no volvía a seguir los pulsos y conservaba la carga del par; el FC-51 no bajaba OUT al acercar el deslizador. El mismo defecto, sin que la revisión lo dijera, estaba en el HC-SR04 (se quedaba con la última distancia de la física) y en el ángulo del eje de los drivers de paso a paso y del ULN2003. *Arreglo:* `IDeviceModel.PhysicsDetached()` (por omisión vacío); `PhysicsScene.Couple(null)` lo lanza (por `DeviceBank.PhysicsDetached`) a los modelos de cada pieza acoplada; el servo sigue desde donde estaba hacia el último pulso (sin pulso, se queda) y vuelve a su consumo en reposo.
- **5. Driver de pasos deshabilitado.** El eje seguía con el par de retención (una carga de 1 mN·m no lo movía con el driver soltando). *Arreglo:* `StepDriver.Physics` pide NaN si no está habilitado (EN alto, SLEEP o RESET bajos), `StepperDrive` lo toma como «suelto» (motor apagado, sin contar pasos perdidos). **Efecto visible:** un A4988 con RESET al aire (la placa no da pasos) ya no retiene el eje, como la placa real (sus salidas quedan apagadas).
- **6. SPI.** El puerto elegía por la red del CS y devolvía la respuesta con SCK, MOSI o MISO sueltos; con HSPI y VSPI y dos CS bajos todo iba al GPIO menor. *Arreglo:* no se podía solo en C#: el pad de MISO es una entrada y el módulo no decía cuál es. `modulo.c` manda con cada byte los GPIO que su bus tiene en SCK, MOSI y MISO (`spi_pads`), y `CircuitMcuPort` lleva los CS bajos por los eventos 1 y elige por bus y redes: sin SCK o MOSI el dispositivo no recibe el byte; sin MISO lo recibe pero la respuesta no llega (0xFF). Un módulo sin los pines sigue eligiendo por el CS más bajo. Módulo rehecho con `build\compilar-qemu-esp32.ps1` (`UNICOMP_TRABAJOS=2`) en `.entorno\qemu-esp32\modulo`. Las pruebas de dos buses y de cada hilo suelto son de puerto (`SpiCableadoTests`, fallaban antes); la de QEMU (`ModuloEsp32Tests`, con cada hilo suelto el firmware lee `SPI=FF FF FF`) se escribió ya con el módulo nuevo.
- **7. Tamaño.** Un array constante de 1,4 MB daba «127 %» como éxito y se guardaba en la caché. *Arreglo:* la rápida devuelve fallo si `SketchSize.Level` es error (programa o globales por encima del máximo), con el mensaje y el tamaño.
- **8. Dos compiladores.** Medido con un contador de procesos `cc1plus`: 3 a la vez (la cabecera de A y los dos de la rápida de B). *Arreglo:* un `SemaphoreSlim(2, 2)` común (`RunCompilerAsync`) para los compiladores del sketch y el de la cabecera; ahora llega a 2 (la rápida de B espera su segundo sitio mientras la cabecera de A lo ocupa: 12 s en vez de 8 esa vez).

**Sin hacer (visto al comprobar):**

- La rápida no se usa con sketches de más de un archivo (`.h`, `.cpp`): arduino-cli antepone `#line 1` a cada copia de `build\sketch` y la comparación byte a byte nunca casa (medido con un `.h`). Habría que comparar quitando esa línea. Hasta entonces los puntos 1 y 2 solo afectan a las bibliotecas y a los fuentes que se borran dejando solo el `.ino`.
- ~~Tras un fallo de tamaño, el `merged.bin` que deja la rápida (como el de arduino-cli con «Sketch too big») sigue en la carpeta de compilación: `BuildAsync` lo daría por válido por `IdeBuild`.~~ **Arreglado (20-nov, ucrev2 hallazgo 3):** `CompileAsync` borra el `merged.bin` de toda compilación que no acaba bien, por las dos vías.
- La huella de la cabecera se calcula tras compilarla: un encabezado que cambia durante esos ~5 s cuenta como el de antes (se arregla en la siguiente completa).
- ~~El ULN2003 con las cuatro bobinas apagadas no suelta el eje (solo se modelan los drivers STEP/DIR).~~ **Arreglado (20-nov, ucrev2 hallazgo 5).**
- SPI con HSPI y VSPI a la vez en firmware real (un dispositivo en cada uno) y el CS por hardware: sin probar en QEMU.
- `CompilacionRapidaRevisionTests` usa el `arduino-cli` y el núcleo ESP32 del equipo: se omite sin ellos.

### Segunda revisión (ucrev2, Devin)

Revisión de lectura de Devin sobre `935b237..35b3b09` (quince hallazgos, `mesa-agentes\datos\trabajos\devin-ucrev2-20261120-011926\final.txt`). Los cinco de gravedad media (1 a 5) y otros tres bajos (8, 11 y 12) se comprobaron igual que los de ucrev1: la prueba de la secuencia primero y vista fallar con el código de entonces; un commit por hallazgo. **Siete se reprodujeron tal cual y uno solo en parte** (el 4: la mitad de los dos puntos embebidos no se reproduce con .NET 10). Los otros siete (6, 7, 9, 10, 13, 14, 15) no se tocaron; ninguno resultó grave al leer el código para arreglar los de arriba.

| # | Hallazgo | ¿Reproducido? | Commit |
|---|---|---|---|
| 1 | La marca «fallo» de la cabecera no lleva sello de dependencias | Sí | `cad22e6` |
| 2 | El límite de dos compiladores no cubre el enlace | Sí (3 `g++` a la vez) | `3e7acbd` |
| 3 | La imagen que no cabe queda como buena en la caché del IDE | Sí | `1c47513` |
| 4 | `DependencyStamp`: rutas relativas y token inválido | Parcial | `52c61e0` |
| 5 | El ULN2003 apagado retiene el eje | Sí | `d8c9dc9` |
| 8 | La prueba de `partitions.csv` no discrimina | Sí (pasaba sin la huella) | `5994e93` |
| 11 | `StepperDrive.Attach` no restablece `Released` | Sí | `3f5dfbd` |
| 12 | `.d` sin dependencias da una huella vacía válida | Sí | `7af7fa6` |

- **1.** El sello del fallo sale del `.d` del `.o` del sketch (`-MMD`, de la compilación completa): con errores GCC no escribe el `.d` de la cabecera, así que no hay otro. Cambiar uno de esos encabezados la reintenta; con todo igual, no. Prueba con un compilador falso (`.cmd`), sin `arduino-cli`.
- **2.** La orden de enlace, la imagen y el tamaño de la receta pasan por `RunCompilerAsync`. Sin bloqueo mutuo: cada proceso toma un sitio y lo suelta al acabar, y las rápidas ya van de una en una (`s_quick`). Un contador de `cc1plus` no lo veía (cada compilación es un `xtensa-esp32-elf-g++` que lanza un `xtensa-esp-elf-g++` y este un `cc1plus`); la prueba cuenta los `xtensa-esp-elf-g++`.
- **3.** Reproducido como decía: «ya compilado en el Arduino IDE: se usa esa imagen» tras el fallo. Borra el `merged.bin` en `CompileAsync` (vale para la rápida, arduino-cli y el daemon). Cierra el pendiente «merged.bin que no cabe» de ucrev1.
- **4.** *Relativas:* reproducido (se sellaban «falta»); ahora se resuelven contra el `directory` de `compile_commands.json`. *Token inválido:* el ejemplo de la revisión (`a:b:c.h`, un `:` embebido) **no** hace fallar a `Path.GetFullPath` ni a `FileInfo` con .NET 10; sí un NUL o una ruta de más de 32 K (cosas que GCC no escribe). Se endureció igual: la huella da null y la cabecera queda como fallida, sin abortar la rápida.
- **5.** Un 28BYJ-48 cuyo ULN2003 no tiene entradas altas (también el recién colocado, con las entradas al aire) ya no retiene el eje.
- **8.** La prueba ahora deja el `partitions.csv` nuevo con la fecha de ayer: sin la huella de datos de `03937f4` el replay se salta `gen_esp32part` (comprobado desactivando la comprobación: falla con `app0` de 0x140000).
- **11 y 12.** Pequeños, con su prueba.

**Los que no se tocaron:**

- **6.** *Aceptado.* `_spiLow` solo cambia con los eventos 1 y no se limpia al soltar el pin de `spi_cs_mask`: un CS que sale de la máscara estando bajo sigue entregando bytes. Requiere que el firmware reasigne el CS a mitad de una transacción; sin prueba aún.
- **7.** *Pendiente (rendimiento).* `spi_pads` pregunta a QEMU por los 40 GPIO en cada byte de SPI; se arreglaría con una caché invalidada al escribir la matriz GPIO. La lógica es correcta; solo cuesta con tráfico denso (SSD1306).
- **9.** *Aceptado.* `UnplacedNotice.Fits` da «cabe» a una pieza sin `Bounds` y no mira el patrón de patas: aviso impreciso, no funcional.
- **10.** *Pendiente (decisión).* Al descolgar la física `distancia` y `reflectancia` se quedan con el último valor físico (el HC-SR04 no); habría que decidir si el deslizador sigue a la física o se restaura.
- **13.** *Aceptado.* Falsos positivos del buscador por cifra («12», «a4», «49»): ya documentados en su commit; refinar a límite de palabra si el repaso con ratón los nota.
- **14.** *Aceptado (preexistente).* Un CS que nace bajo no entrega su primer flanco de bajada a `OnPin`; los modelos SPI actuales usan `DeviceBank.Spi` y no lo notan.
- **15.** *Aceptado.* `Limite` cuenta `cc1plus` de todo el equipo cada 15 ms: margen de falso negativo de la prueba, no del producto (la de `El_enlace_de_la_rapida…` cuenta `g++` cada 20 ms con la misma limitación).

**Lo que Devin no pudo comprobar leyendo:** la numeración de señales de `u_pad_state`/`u_in_sel` de QEMU contra `spi_pads` (VSPI 63–68, HSPI 8–11), el reencolado de `OnTimer` tras `PhysicsDetached` bajo el candado de `LiveSimulation` y el `.d` real con rutas no ASCII o reglas `-MP`. Sin comprobar aquí tampoco.

### Tercera revisión (ucrev3, ChatGPT)

Revisión de lectura de ChatGPT sobre `35b3b09..6f15e94` (seis hallazgos, cinco medios y uno bajo, ninguno alto; `mesa-agentes/datos/trabajos/codex-ucrev3-20261120-023901/final.txt`). Cada uno se comprobó con una prueba vista fallar con el código de entonces, y se buscó el arreglo de diseño y no el parche: **los seis se reprodujeron**, uno (el 3) con un hallazgo de paso. Un commit por hallazgo; el del 5 lleva además un arreglo del commit del 4.

| # | Hallazgo | ¿Reproducido? | Commit |
|---|---|---|---|
| 1 | Cancelar o agotar el tiempo deja el `merged.bin` que no cabe | Sí | `77c842b` |
| 2 | El borrado de una compilación destruye la imagen buena de otra (mismo sketch) | Sí (`S S E E`) | `090ead4` |
| 3 | El reintento por nombre cae en otra fuente homónima | Sí | `7102048` |
| 4 | `IdeBuild` acepta la imagen vieja con un `partitions.csv` de fecha antigua | Sí | `d4cfbfa` |
| 5 | El límite de dos compiladores no cubre las compilaciones completas | Sí | `83955e2` |
| 6 | La marca de fallo de la cabecera depende del `.ino.cpp` regenerado | Sí | `e2653da` |

- **Diseño común (1, 2, 4).** Un cerrojo por carpeta de compilación (`InBuildFolderAsync`, el más exterior: nadie que tenga `s_quick` o un sitio de compilador espera por él) cubre toda la compilación (rápida, arduino-cli o daemon), su limpieza y la copia a la caché (`Keep`) en `CompileAsync`, `BuildAsync` y `VerifyAsync`. La limpieza (borrar `merged.bin` y la huella) va en un `finally` que corre salvo que la compilación acabe bien, también con cancelación, excepción o tiempo agotado. Y «la imagen está al día» deja de ser cuestión de fechas: tras cada compilación buena se escribe `unicomp-rapida\imagen.huella` con la huella del contenido de fuentes y datos (la misma de la caché, calculada **antes** de compilar), `IdeBuild` solo acepta la imagen si esa huella es la de ahora y es posterior a la imagen. **Efecto:** una imagen hecha por el Arduino IDE (sin huella) ya no se aprovecha; la primera compilación tras compilar en el IDE se hace aquí.
- **1.** Los casos de la revisión (cancelar tras generar la imagen) y el del tiempo agotado (el informe salía sin `BuildPath`) pasan ahora por el `finally`. Prueba sin toolchain con un `arduino-cli` falso (`.cmd`).
- **2.** Reproducido con el falso (`S S E E`: dos llamadas al mismo sketch a la vez); con el cerrojo salen en fila. No se pudo reproducir la ventana exacta de `Keep` (depende de tiempos), pero queda cubierta por el mismo cerrojo.
- **3.** Reintento de la ruta entera y luego de cada sufijo por componentes (`src/a/control.cpp`, `a/control.cpp`, `control.cpp`) y validación de dónde puso gdb el punto (un solo archivo, que acabe en el sufijo): si el nombre suelto casa con varias fuentes se borra el punto y falla diciéndolo. **De paso:** el lector de MI no entendía las ubicaciones de un punto con varias (`bkpt={…},{…}`, tuplas sin nombre): la línea no se leía y la orden esperaba hasta el tiempo máximo de 2 minutos; arreglado. **Límite que sigue:** un único homónimo en otra carpeta, sin más pista que el nombre, se acepta (es el caso de las carpetas temporales de sesión, que es justo lo que se quería).
- **4.** La prueba nueva va por `BuildAsync` con arduino-cli de verdad (csv con fecha de ayer; antes devolvía `app0` de 0x140000), y la de `IdeBuild` pasa a la huella.
- **5.** Una completa toma un sitio del límite global mientras dura su llamada (por la línea de órdenes y por el daemon). Cuenta como **uno**: arduino-cli lanza por dentro varios compiladores en paralelo y eso no se reparte desde fuera; el daemon corre fuera de nuestro control y solo se limita en su conjunto. Lo que lanzamos nosotros sí está cubierto. No hay adquisiciones anidadas. La vía del daemon no tiene prueba (hace falta el daemon real).
- **6.** El `.ino.cpp` que reescribe la rápida ya no entra en la huella de la marca de fallo.

**Comprobación de la ronda r3 (20-nov):** una nueva sesión recibió estos seis hallazgos sin saber que ya estaban cerrados; releído el código de `main` (`8713ce7`) y las pruebas, los seis siguen arreglados (`InBuildFolderAsync`, `finally` con `DropImage`, `imagen.huella` en `IdeBuild`, sufijos de ruta con validación en `AddBreakpointAsync`, `s_compilers` en las completas) y la cabecera precompilada ya no existe (el 6 queda sin objeto). No se tocó código por ellos.

**Sobre la fragilidad de la compilación rápida: decidido y hecho (20-nov).** La rápida pasa de 28 s (arduino-cli) a unos 10 s, pero tres revisiones seguidas encontraron defectos y casi todos estaban en la **cabecera precompilada de fondo** (marca, huella de dependencias, reintentos, límite de procesos, `s_precompiling`: unos siete de los 29 hallazgos de ucrev1-3 y la mayoría de las pruebas con procesos) a cambio de ~2 s de unos 8. Se quitó con todo lo que solo la servía: `PrecompilablePrefix`, `PrecompiledSource`, `StartPrecompiledHeader`, `FailedKey`, la huella de dependencias del `.d` (`DependencyStamp`, `Dependencies`) y sus pruebas; el paso del sketch es ahora un solo compilador (la orden tal cual), sin proceso de fondo, y `SaveRecipe` borra los `prefijo*` que dejaron las versiones de antes (decenas de MB). Se conservan la receta, la huella de datos, los prototipos con ctags, el replay del enlace, el cerrojo por carpeta y el límite global de dos sitios (que ahora cubre el .o del sketch, el enlace, la imagen y las completas).

**Cifra medida** (`experimentos.md`, «Sin cabecera precompilada»): un cambio de una línea de la estación, **10,5 s** por la vía rápida (sketch 4,05 s, enlace 4,5 s, imagen y tamaño 1,9 s; CPU al 11–17 %, no en reposo del todo; en reposo la medición de antes sin cabecera daba 10,1–10,3 s). La meta de «< 10 s» (§8.3) queda en «en torno a 10 s». La prueba QEMU de la rápida sigue pasando: la imagen arranca e imprime su línea nueva y es byte a byte la de arduino-cli.

**Pendiente de esta tanda:** los hallazgos 7 (caché de `spi_pads`) y 10 (la magnitud de los sensores ópticos al descolgar la física) de ucrev2 siguen pendientes, sin tocar; la rápida sigue sin usarse con sketches de varios archivos; la vía del daemon del límite global no tiene prueba.

### Cuarta revisión (ucrev4, ChatGPT)

Revisión de lectura de ChatGPT sobre `6f15e94..61a1c03` (cinco hallazgos medios, ninguno alto; `mesa-agentes/datos/trabajos/codex-ucrev4-20261120-034401/final.txt`), que además confirma que la retirada de la cabecera precompilada no dejó restos. Cada uno se comprobó con una prueba vista fallar; **los cinco se reprodujeron** (el 2 solo en su parte determinista: la intercalación exacta de dos procesos no se puede provocar). Un commit por hallazgo.

| # | Hallazgo | ¿Reproducido? | Commit |
|---|---|---|---|
| 1 | Una edición durante la compilación guarda la imagen A bajo la huella de B | Sí | `a907e13` |
| 2 | Dos procesos de Unicomp se borran o certifican la imagen | Parcial | `02437bc` |
| 3 | Un único homónimo de otra carpeta se acepta | Sí | `aa69607` |
| 4 | El borrado fallido del punto ambiguo lo deja activo y fuera de la lista | Sí | `a79e9ad` |
| 5 | Copias del mismo sketch comparten el temporal de la caché | Sí (3 de 3) | `1b33a25` |

- **1.** La huella se calcula una vez, antes de compilar, y se pasa a todo lo que publica (la huella de la imagen, la clave de la caché de `Keep`, `IdeBuild`). Prueba sin toolchain: el `arduino-cli` falso edita el `.ino` y da la compilación por buena.
- **2.** Es alcanzable, pero poco: dos Unicomp (o el de la autoprueba y el de siempre) sobre el mismo sketch. Se hizo lo mínimo: además del semáforo del proceso, la compilación abre en exclusiva `unicomp-rapida\compilando.cerrojo` mientras dura (un `Mutex` con nombre no sirve con `await`: tiene dueño de hilo; el archivo lo suelta el sistema si el proceso se cae y, pasado el máximo de una compilación, se sigue sin él). `imagen.huella` se escribe en un temporal único y se publica con `File.Move` sobre la anterior, y su lectura en `IdeBuild` va dentro del `try`. Pruebas: «otro proceso» es un `FileStream` en exclusiva sobre el cerrojo (la compilación espera) y sobre la huella (`IdeBuild` da null; lanzaba `IOException`). **Sin probar:** la intercalación exacta de dos procesos reales.
- **3.** Si el pedido tiene dos o más componentes, el archivo donde gdb pone el punto tiene que acabar al menos en «carpeta/archivo» del pedido (`a/control.cpp`). El caso de las carpetas temporales de sesión sigue valiendo porque la carpeta del sketch se llama como su `.ino` (`…/<sesión>/codigo/U1/servo_boton/servo_boton.ino`). **Limitación que queda:** otro `a/control.cpp` bajo otra raíz es indistinguible por el nombre, y un pedido de un solo componente se acepta con el nombre suelto.
- **4.** El punto se apunta en la lista nada más ponerlo y se quita por `RemoveBreakpointAsync` (que solo lo saca de la lista cuando gdb lo borra); si el borrado falla, el punto sigue en la lista con su id y el error dice que sigue activo. El gdb falso de la prueba lleva ahora inventario de puntos y borrado que se puede hacer fallar.
- **5.** `Keep` prepara imagen, ELF y carpeta en una carpeta temporal única de la caché (Guid) y los publica por turnos: el ELF y la carpeta primero, la imagen la última (lo que `Cached` toma por «completo»). Con ocho copias a la vez, todas bien; antes, archivo en uso. **Pendiente:** el cerrojo de `Keep` es del proceso; entre dos procesos queda la posibilidad de mezclar ELF y carpeta de dos copias del mismo contenido (los binarios son iguales; solo cambiaría de qué carpeta lee el depurador).
- **Regresión del 2 (visto por la suite completa):** el cerrojo dentro de la carpeta de compilación rompía las compilaciones completas (arduino-cli limpia esa carpeta al empezar y falla con el archivo abierto: `cleaning build path: unlinkat … compilando.cerrojo`); lo vio la suite completa, no las pruebas filtradas. Ahora el cerrojo vive en `%LOCALAPPDATA%\Unicomp\cerrojos\<huella de la ruta>.cerrojo`, fuera de toda carpeta que arduino-cli, el daemon o `DropImage` vacíen, y no queda otro archivo abierto dentro de `unicomp-rapida` durante la compilación (`imagen.huella` solo existe entre compilaciones y ya toleraba que arduino-cli la borrara). Prueba nueva con arduino-cli de verdad: una completa de otra placa sobre una carpeta de compilación ya hecha (la que provoca la limpieza); falló con el mensaje de arriba.

## Resultado de F8 (radio): hecha el 20-nov en `ronda/f8`

Las decisiones recomendadas del diseño se tomaron sin preguntar; las desviaciones y lo que no entró están abajo con su motivo.

**Decisiones (las recomendadas del §2.5):**

1. **El concentrador vive en Unicomp** (`Unicomp.Core.Radio.RadioHub`, uno por simulación armada, colgado del `DeviceBank`) y avanza con el reloj del MNA: las entregas se mezclan con los avisos agendados de los dispositivos **en orden de tiempo** (un nRF24 tiene que ver el fin de su transmisión antes que el ACK que llega después).
2. **Pérdida por RSSI contra sensibilidad**, modelo log-distancia (`n` = 3, 40,2 dB a 1 m) y una curva logística de 1,5 dB: con el margen en cero se pierde la mitad. Cada decisión es un hash de (semilla, número de transmisión, receptor): no depende del orden de las llamadas, y dos corridas con la misma semilla pierden las mismas tramas. Para medir hay una pérdida fija (la misma `p` para todos). Las paredes son una función de pérdida extra por pareja de piezas (**simplificación declarada**: ninguna por omisión).
3. **Las posiciones** salen de las piezas colocadas en el 3D (m) y, si la mecánica sujeta la pieza a un cuerpo (`MechPart.Device`), de ese cuerpo: con la física en marcha, donde lo dejó el último paso (`RadioPositions.FromMechanics`, que la ventana repite en cada tic del reloj de la cámara). *shortcut:* se toma el origen de la pieza y no el punto de su antena, y se supone el mismo origen del mundo para la mesa y la mecánica.
4. **ESP-NOW no usa `-nic socket`**, como decía el §2.5: ese camino entrega por el reloj de pared y rompe el determinismo. El Wi-Fi del módulo lleva ahora dos registros nuevos del **layout 1.3**, `NET_TX` (el micro manda al aire una trama de ESP-NOW o su ACK, con el instante en que el controlador la entregó a la antena) y `NET_RX` (llega una trama con su RSSI, en el instante virtual exacto, por `hk_stop_apply`), y el parche **0010** del fork añade los ganchos (`unicomp_notify_net_tx` tras los dos `qemu_send_packet` de ESP-NOW y `qemu_unicomp_net_rx`, que llama al receptor de la tarjeta). Lo que no es ESP-NOW (DHCP, TCP, beacons) sigue por SLIRP.
5. **La MAC de la tarjeta** es la del eFuse de cada micro (`-nic …,mac=`): en el fork `s->macaddr` valía cero en todas las instancias y ESP-NOW descartaba todo («trama del mismo origen»). La MAC sale del número de la referencia (M9 → `24:0A:C4:00:00:09`): dos micros con el mismo número chocarían.
6. **El ACK de un envío a una MAC** se espera de verdad (parche **0011**): el fork subía la interrupción de fin de transmisión al instante con el estado «sin ACK» y el controlador reintentaba 32 veces en 12 µs cada una; ahora la sube cuando llega el ACK o vence `ack-timeout-ms` (`McuOpenOptions.EspNowAckTimeoutMs`, 40 ms de fábrica: la ida y vuelta por el concentrador cuesta dos cuantos más el doble de la latencia, así que con latencias grandes hay que subirlo).
7. **Wi-Fi estación:** `ap-ssid` (parche 0010) deja al fork una sola red, la del montaje: la que fija `ModuleMcuHost.WifiSsid` o, si no, la que el programa pide con `WiFi.begin("red", …)` (`ArduinoCli.StationSsid`, que lee el sketch). Es abierta: con una clave, el controlador de arduino-esp32 pide WPA2 como mínimo y rechaza una red sin él, así que el programa llama a `WiFi.begin("red")` sin clave (WPA2 de estación sin hacer).
8. **nRF24 (E01-ML01DP5)** como dispositivo C# (`Nrf24`, `IDeviceModel` + `IRadioDevice`, ver F4) con SPI por llamadas del layout 1.2: registros y órdenes de la hoja de Nordic, FIFO de 3, canal, velocidad, direcciones de 3 a 5 bytes en seis tuberías, CRC, identificador de paquete de 2 bits contra duplicados, ACK automático con carga, reintentos con ARD, `OBSERVE_TX`, `RPD` (−64 dBm) e IRQ con máscaras. El tiempo en el aire sale de los bits del paquete y la velocidad. Potencia: la del chip más 20 dB del amplificador del módulo (Ebyte); sensibilidad: −96, −87 y −84 dBm a 250 kbps, 1 y 2 Mbps (*inferido* de los −94, −85, −82 del chip con LNA).

**Pruebas nuevas** (todas fallaban o ni compilaban antes): `Unicomp.Core.Tests.Radio` (`RadioHubTests`: latencia exacta, pérdida fija dentro de ±4σ, determinismo, modelo de canal; `Nrf24Tests`: registros, ACK, reintentos y MAX_RT, IRQ, duplicados, ACK con carga, tiempos), `StationSsidTests` y `RadioQemuTests` con el firmware real en QEMU:

| Criterio de terminado | Cómo se mide | Resultado |
|---|---|---|
| `estacion_meteo` con `USAR_E01 = 1` y `receptor_e01` se hablan en dos ESP32 emulados y el receptor imprime la misma línea CSV | la estación de la guía (M1 y su E01 M4) y un NodeMCU-32S con otro E01 y `receptor_e01`; las tramas del receptor contra las de la estación con el mismo `t_ms` | 5 de 5 tramas llegan, `t_ms` y las tensiones idénticos; el resto, a media cifra del paquete de 32 B (1013,25 → 1013,26 hPa; 1006,8 → 1006,9 lx): **no son idénticas cifra a cifra**, porque el paquete cuantiza (así lo hace el firmware, no el emulador) |
| Dos ESP32 con ESP-NOW intercambian 1000 mensajes con la latencia y la pérdida configuradas | emisor y receptor reales; pérdida 0,2 y latencia 20 ms contra una referencia a 0 | 821 de 1000 recibidos (pérdida 17,9 %, tolerancia ±5 puntos = 4σ) y latencia añadida de **20,102 ms** (tolerancia ±1,5 ms); el concentrador entrega 821 y el receptor cuenta 821 |
| Determinismo | dos corridas, semilla 42, pérdida 0,3, latencia 5 ms | los mismos eventos del concentrador y las mismas cifras en el receptor (106 de 150) |

**Cifras:** las de `experimentos.md`, «F8». Suite completa (`build\probar.ps1` con `UNICOMP_MODULO_ESP32` en `modulo-f8`): 2814 pruebas de Core (1 omitida a propósito) y 544 de App, 0 advertencias, todas en verde (las de QEMU de la estación, el depurador y el servo contra el módulo nuevo incluidas). La autoprueba de la App no se corrió: `medicion-en-curso.txt` existía.

**Desviaciones y lo que no salió:**

- **Latencia mínima efectiva de un cuanto** (1 ms): lo que el micro manda llega al mundo con el retraso `L` de la cosimulación (§2.4.4), así que una latencia configurada menor se cumple como 1 ms más el paso de 100 µs. Además, el emulador entrega cada trama recibida con 5 ms de separación (`INTER_FRAME_TIME` del fork) y a más de 200 mensajes por segundo se forma cola: la prueba manda cada 10 ms.
- **Un nRF24 ve un instante de CE con retraso:** el pin de CE llega por el MNA (sello del micro más `L`), mientras que el SPI llega en su instante: un transmisor empieza a transmitir hasta un cuanto después de subir CE. Las FIFO y los registros sí van en su instante. *shortcut:* el modelo del nRF24 ve los avisos hasta el paso del MNA y las llamadas de SPI con su sello, y un SPI de dentro del mismo tramo puede ver el estado hasta un cuanto adelantado.
- **Sin hacer:** la retrollamada de «fallo» de un envío a una MAC cuando se agotan los reintentos (el controlador reintenta 32 veces, pero no llama a la función de envío: sin causa conocida, y sí llega el «éxito» con ACK), colisiones entre transmisiones simultáneas, BLE, WPA2 en la estación, la pantalla de ajustes del aire (latencia, pérdida fija, semilla, paredes: hoy son `LiveSimulation.RadioConfig`), un SSID por montaje guardado en el `.unicomp` (hoy lo da el programa o el anfitrión), el canal de ESP-NOW en el concentrador (lo descarta el propio `esp32_wifi` del módulo) y el RSSI exacto: el fork le suma 0–9 dB de su generador.
- **`receptor_e01` no estaba en `.entorno\estacion`**: vive en `firmware\receptor_e01` del proyecto de la estación; se copió ahí (una carpeta, sin tocar nada más) y las pruebas lo buscan también en `UNICOMP_RECEPTOR_E01`.

## Revisión de F8 (20-nov, revisión de lectura de Gemini, 11 hallazgos)

Cada hallazgo se probó antes de tocar nada. Los de QEMU se arreglaron con una sola recompilación (parche **0013**, aparte del 0012 de F7).

| # | Hallazgo | ¿Se reproduce? | Qué se hizo |
|---|---|---|---|
| 1 | Una trama de red puede no caber en W2M y deja al micro en `McuFault` | **Sí, pero no por lo que dice el informe:** `HasRoom` reserva 640 B de pines **más** `RecordReserve` (4112 B), así que una trama sola (1552 B) cabe; lo que rompe es una **ráfaga** en un paso (60 tramas de 1518 B: «W2M lleno», `InvalidData`) | `Slot` guarda las tramas que no caben (`IMcuEngine.HasNetRoom`) y las pasa en el paso siguiente o la corrida siguiente, ya con el anillo vaciado. `CosimRadioTests` |
| 2 | `qemu_unicomp_net_rx` obligatoria en `load_qemu`: una libqemu anterior mata al módulo | **Sí por lectura** (estaba en `names[]`); no hacía falta una prueba que fallara, la que hay lo comprueba | `net_rx` es opcional: sin ella el módulo habla el layout 1.2, avisa por `stderr`, no pasa `ap-ssid` ni `ack-timeout-ms` y `SupportsNet` queda en falso. `Un_modulo_nuevo_con_una_libqemu_anterior_arranca_sin_radio` (el módulo nuevo con la `libqemu` de la carpeta `modulo` de antes: arranca, el escaneo Wi-Fi corre, sin fallos) |
| 3 | RSSI 0 dBm no se aplica y deja basura | **Sí:** a 0,2 m (RSSI +0,3 dBm → 0) el firmware leía **−20,8 dBm** en vez de unos +4 | Parche 0013: bandera `unicomp_net_rssi_valid` en lugar de usar 0 como «sin valor»; ahora **4,2 dBm**. `Un_RSSI_de_0_dBm…` |
| 4 | `MeanLatency` es una tautología | **Sí:** `Delivery.Time − Packet.End` es la latencia configurada por construcción | `RadioStats` mide ahora el **retraso de entrega** (`MeanLag`: cuánto después de su hora nominal llegó cada trama: 0,079 ms con 20 ms configurados) y se quitó la afirmación de «20,000 ms exactos»; la latencia que vale es la medida entre los relojes de los micros (20,102 ms). Pruebas de `RadioHubTests` ajustadas |
| 5 | El parche dice conservar «Espressif» y sustituye el AP 0 | **El comentario sí; el código es lo que se quería.** En las fuentes del fork el AP 0 es «PICSimLabWifi» (canal 1, BSSID …:56), no Espressif; `ap-ssid` renombra el 0 y deja `nb_aps = 1` | Se corrigió el comentario (0013) y la prueba de Wi-Fi comprueba el canal 1 y el BSSID de lo que ve el escaneo |
| 6 | `StationSsid` ignora los `/* */` | **Sí** (la expresión solo quitaba `//`) | Se quitan los comentarios de bloque; dos casos nuevos en `StationSsidTests` |
| 7 | La carga del ACK no se retiene hasta un PID nuevo | **Sí:** con el ACK perdido, el reintento (mismo PID) recibía un ACK vacío (`[0,0,0]` en vez de `AA BB CC`) | `_ackSent` por tubería: un duplicado repite la carga que ya se mandó; un PID nuevo la suelta. La prueba pedía ARD de 1500 µs: con 500 µs el ACK con carga a 250 kbps no cabe en el plazo (como en el chip) |
| 8 | `Reset()` no vacía FIFO ni filtros | **No:** `Reset()` es privado y solo lo llama el constructor; el banco crea los modelos de nuevo en cada rearmado y no hay `Restore` | Sin cambios |
| 9 | La semilla depende del índice del receptor | **Sí** (añadir un nodo delante cambiaba las pérdidas de los demás) | El hash usa el id del nodo (FNV-1a); prueba nueva con un nodo de más registrado antes. Las cifras de F8 cambiaron (821 recibidos en vez de 814 con la misma semilla) y el determinismo sigue valiendo |
| 10 | Aserción de pérdida ±8σ | **Sí** | La probabilidad sale del modelo (0,513 a 380 m) y la banda es ±4σ de una binomial de 400 |
| 11 | Aserción de reintentos a la mitad | **La causa del informe no:** el emisor imprime `EMISOR_FIN` a los 500 ms, pero la prueba sigue 12 s después; los 4 mensajes completan **128 = 4 × 32** transmisiones | La aserción es ahora la igualdad con 128 |

**Sin cambios de comportamiento nuevos más allá de lo anterior.** Lo de la retrollamada de «fallo» tras agotar los reintentos (§ «Resultado de F8») sigue sin hacer.

## Resultado de F9 (AVR): hecha el 22-nov en `ronda/f9`

Las decisiones del diseño se tomaron sin preguntar; las desviaciones van abajo con su motivo.

**Hecho:**

- **Núcleo ATmega328P propio en C#** (`Unicomp.Core.Avr`): la CPU AVRe+ con todas las instrucciones del 328P, decodificadas una vez a una tabla, sus ciclos del manual, las banderas, la pila (el retorno con el byte alto en la dirección baja, como lo lee gdb) y las interrupciones (4 ciclos de entrada, la de vector más bajo primero, una instrucción tras SEI y RETI). Los periféricos van por **eventos en el ciclo exacto** (un evento por desborde, comparación, fin de conversión o de trama; entre eventos, lo que se lee se calcula al vuelo): temporizadores 0/1/2 en todos sus modos WGM con el preescalador común, doble búfer de OCR, OCnx por comparación y el PWM como descriptor (`PwmDescriptor`); ADC (13/25 ciclos de su reloj, AVcc y 1,1 V); USART con FIFO de 2 y DOR; TWI maestro con los estados de TWSR; SPI maestro; INT0/INT1 y PCINT0–2; EEPROM (3,4 y 1,8 ms); SLEEP; el pin RESET y el detector de caída a 2,7 V. `IntelHex` lee lo que deja arduino-cli.
- **`AvrMcu : IMcuEngine`** en el propio proceso: la corrida es síncrona en `Await` y el mundo es el mismo de F1 (`CosimCoordinator`, `CircuitMcuPort`, `McuPins`). Tiempos del micro en ns = ciclos·62,5 (granularidad 1 ns). Las llamadas de I²C, SPI y 1-Wire son las del layout 1.2 del ESP32, así que `I2cBus`, el SPI con su comprobación de cableado y el 1-Wire de F4 valen sin cambios.
- **La frontera por familia** (`McuFamily`): nombres de pines (D0–D13 = 0–13, A0–A7 = 14–21), 5V y RESET, filas de la pista analógica (los 8 canales y AVcc en la fila 8), puente USB en D1/D0, tensión mínima y caída, estado de arranque de los pines. `CircuitMcuPort`, `McuPins`, `CircuitAnalysis` e `I2cBus` la usan en lugar de dar el ESP32 por hecho. El AVR usa las señales U0TXD/U0RXD e I2CEXT0 del ESP32 para que la frontera reconozca su UART y su I²C.
- **gdbstub** (`AvrGdbStub`): protocolo remoto de gdb por TCP con el mapa de `avr-gdb` (r0–r31, SREG, SP, PC en bytes; flash en 0, SRAM en 0x800000, EEPROM en 0x810000), puntos de parada, paso, Ctrl+C y puntos de parada por flanco de pin; el mundo se congela con el micro como en F3.
- **Placas Uno R3 y Nano** (`Placa_Uno_R3`, `Placa_Nano`): `build\modelar-placas-avr.py` las modela con los helpers de la biblioteca (medidas de los planos de referencia: cabeceras a 0,1 in y el salto de 0,16 in del Uno; dos filas de 15 a 0,6 in del Nano, que entra en la protoboard), `exportar-biblioteca.py` las exporta (limpias de marcas: «Arduino» no sale en el catálogo y el FQBN lo pone `ArduinoCli.Fqbn`) y su tarjeta (motor `avr`, ADC de 10 bits, UART, pines con sus nombres de Arduino) va en `electrico.json`. Para las pruebas, `tests\Unicomp.Core.Tests\Datos\catalogo-f9.json`.
- **App:** «Compilar y cargar» con el FQBN de la placa, la imagen es el HEX en la caché de siempre, el anfitrión de micros abre el AVR en el proceso, el banco y la pestaña Código lo cuentan como micro, los avisos del código entienden sus pines (`analogRead(0)` es A0). Línea **`avr`** de la autoprueba. Guía `docs\guia\avr.md`.

**Criterio de terminado** (sin simavr en el equipo: el oráculo son los valores calculados de los registros y los tiempos, escritos en cada aserción):

| Ejemplo | Cómo se mide | Resultado |
|---|---|---|
| `Blink` | flancos de D13 en el chip y la corriente del LED en el MNA | flancos cada 16 000 172 ciclos (1000,011 ms; delay(1000) con micros() de 4 µs da 1000,000–1000,020); en el montaje, el LED a 0,002/1,002/2,002/3,002 s |
| `AnalogReadSerial` | divisor 10 k/4,7 k en A0 | 1,5986 V de 5,000 V → ⌊1,5986·1024/5⌋ = 327 en las 58 líneas de 0,3 s (9615 baudios: UBRR = 207 con U2X) |
| `Servo/Sweep` | flancos de D9 | un pulso cada 20,000 ms ± 10 µs; ancho = map(ángulo, 0, 180, 544, 2400) µs −3/+8 µs (el tic de 0,5 µs y la ISR del Timer0 que retrasa la del Timer1: el temblor de Servo.h también en la placa); el ángulo sube y baja un grado cada 15 ms |
| `Wire` con el AHT20 | el AHT20 de descriptor (F4) en A4/A5 y uno de mentira por las llamadas | secuencia `W38 BE 08 00 P W38 AC 33 00 P R38 r×7 P`, 80,0–80,5 ms entre orden y lectura; en el montaje, HR = 62,5 % y T = 31,25 °C puestas → «62.50 31.25» |
| Ejemplo de Daniel (§5.4) con un Uno | `guias\servo-boton.unicomp` con U1 cambiado por la placa Uno (servo en D9, botón en D2 por INT0, LED en D13) y la física de Jolt | LED 325,2 ms después de empezar la rampa (0,25–0,45 como con el ESP32) y la paleta a 60,9° (55–62) |

**Velocidad** (equipo de desarrollo cargado con otra ronda y Rodaje, pruebas en Release): bucle de 3 instrucciones a 150–240 M instrucciones/s; **Blink solo en el chip a ×7,0 del tiempo real (86 M instrucciones/s)**; Blink en el montaje con el MNA, ×1,6 (3,3 s en 2,0 s, con `Advance` de 2 ms); en Debug, ×0,7–1,4. La compilación por niveles del JIT dejaba el despacho en código instrumentado a la mitad (×3,2): `Execute` va con `AggressiveOptimization` (en la app AOT no hay niveles). El §1.1 estimaba 6–20×: se cumple por abajo. **En la app publicada (AOT), la línea `avr` de la autoprueba corre el Uno con su montaje a ×7,53 del tiempo real** (37 M instrucciones en 3 s simulados).

**Pruebas nuevas** (todas fallaban o no compilaban antes): `AvrCpuTests` (9: banderas, ciclos de llamadas, saltos de dos palabras, LD/ST, MUL, interrupciones tras SEI, puntos de parada, HEX, ns↔ciclos), `AvrPeripheralTests` (9: Timer1 CTC, PWM de los tres temporizadores, ADC, USART con y sin FIFO llena, TWI con NACK, SPI con CS, INT0 y PCINT, EEPROM), `AvrSketchTests` (3), `AvrCosimTests` (7, con los avisos del código del Uno), `AvrServoBotonTests` (1), `AvrGdbStubTests` (1) en Core; `AvrMicroTests` (2) en la App. Las de arduino-cli se omiten sin él (`AvrFact`).

**Desviaciones y pendientes:**

- **Sin simavr:** no estaba instalado y no se descargó; las trazas se comparan con los valores calculados de la hoja. Contrastar con simavr queda pendiente (instalarlo con permiso).
- ~~**Sin ATmega2560 ni placa Mega**~~ **Hecho en la segunda tanda** (ver «F9, segunda tanda» abajo).
- ~~**Depurador sin avr-gdb**~~ **Hecho en la segunda tanda**: Depurar un Uno con avr-gdb desde el botón Depurar.
- ~~**Placas fuera de la biblioteca de Daniel**~~ **Hecho en la segunda tanda**: los `.blend` están en `Modelado 3D\componentes` y la exportación completa los saca.
- **No emulado** (avisa si se usa): perro guardián, CLKPR, captura de entrada, comparador analógico, TWI y SPI esclavos; tampoco el sincronizador de 1,5 ciclos de PINx, el bloqueo de comparación tras escribir TCNT, el sensor de temperatura del ADC ni la EEPROM entre rearmados.
- **La placa se da por alimentada por USB:** VIN es una entrada de señal, no de alimentación (si no, sin nada en VIN el 5V quedaba a 0 V).
- ~~**Falta un conversor de nivel**~~ **Hecho en la segunda tanda**: el conversor BSS138 de 4 canales; el AHT20+BMP280 de 3,3 V con el Uno a 5 V lee sin avisos.

### Revisión de F9 (22-nov, revisión de lectura independiente, 13 hallazgos)

La Cuadrilla estaba sin cuota (ChatGPT hasta las 13:48, Devin hasta las 14:28, Gemini hasta las 18:29): la revisión la hizo un agente de Claude aparte, sin ver estas notas. No encontró fallos en la CPU (decodificación, banderas y ciclos repasados a mano contra el manual). Cada hallazgo se comprobó leyendo el código; las pruebas están en `AvrRevisionTests` (se escribieron con el arreglo ya hecho: no se vieron fallar antes).

| # | Hallazgo | Gravedad | Qué se hizo |
|---|---|---|---|
| 1 | La corrida 1 daba D6–D11 altos (la regla de la flash del ESP32, G6–G11) y D8 a GND se leía 1 | alta | `IMcuPort.InitialLevel`: solo el ESP32 sube la flash; prueba en el montaje |
| 2 | Un paquete mal formado al gdbstub lanzaba en su hilo y cerraba la app | media | respuesta `E01`; prueba |
| 3 | Si gdb mandaba «c» antes de que el coordinador mirase `Halted`, el micro salía por «datos inválidos» | media | `Halted` sigue verdadero hasta la siguiente `Await`; prueba |
| 4 | Con el depurador, RESET bajo no paraba la CPU | media | `AvrMcu` no pasa por el gdbstub con RESET bajo; prueba |
| 5 | Apagar TXEN con un byte en el búfer dejaba UDRE a 0 | media-baja | UDRE vuelve a 1 (*shortcut*: lo pendiente se corta en el acto); prueba |
| 6 | gdb leía y escribía la E/S en `Data`, donde los periféricos no guardan su estado | media | por `ReadIo`/`WriteIo` salvo UDR0, SPDR y SPSR (con efectos al leerse); prueba |
| 7 | Fase correcta con TOP = OCRnA: al cargar un TOP nuevo no da la vuelta | baja | **pendiente** |
| 8 | SLEEP ignoraba el modo: en Power-down despertaba el Timer0 | baja | máscara de despertar por modo (tabla 9-1); *shortcut*: los temporizadores siguen contando dormidos y sin los 4 ciclos de despertar; prueba |
| 9 | Empezar una trama borraba TXC | baja | ya no; prueba |
| 10 | TCCR1B perdía ICNC1 e ICES1 | baja | se guardan; prueba |
| 11 | Un HEX con un registro de dirección corto lanzaba `IndexOutOfRange` en el constructor | baja | `FormatException` y el micro en rojo; prueba |
| 12 | Un salto fuera de la flash iba a 0 en lugar de dar la vuelta | baja | el PC se enmascara a 14 bits; prueba |
| 13 | `ReachedNs` podía pasarse hasta 62 ns del objetivo (dudoso) | baja | se da el objetivo pedido |

Una segunda pasada de otro modelo queda pendiente (la Cuadrilla sin cuota).

**Suite y autoprueba (22-nov):** suite completa antes de los arreglos de la revisión: Core 2919 superadas y 1 omitida a propósito; App 560 de 568, con 7 fallos: `CodeLogicTests.Solo_el_ESP32_clasico…` (decía que el Uno no se carga: actualizada) y 6 de `EstacionFirmwareTests` por la imagen de la caché borrada a mitad de la corrida («Could not find file …estacion_meteo-….bin»), que pasan las 17 de esas clases corriendo solas. Tras los arreglos: las 117 de `Avr` y `Cosim` en verde. `build\app.ps1 -Autoprueba` en verde, con las líneas `micro`, `depurador`, `micropython` y la nueva `avr`: «Uno compilado y cargado con Ctrl+R en 2.5 s; A0 = 1.599 V → 327 en 30 líneas; LED de D13 cambió 5 veces cada 0,5 s; ×7.53 del tiempo real con el MNA».

### F9, segunda tanda (22-nov): segunda revisión, Mega 2560, depurar con avr-gdb, conversor de nivel

**Segunda revisión de lectura (Devin, 1 media y 13 bajas).** Cada hallazgo se comprobó; los reales tienen su prueba en `AvrRevision2Tests`, que **se vio fallar** (11 de 11) antes del arreglo:

| # | Hallazgo | ¿Real? | Qué se hizo |
|---|---|---|---|
| M1 | Con I = 0 una interrupción habilitada y pendiente no despertaba de SLEEP | sí | despierta y sigue tras SLEEP sin ir al vector (`Wake`) |
| B1 | ADC Noise Reduction (SM = 1) despertaba con todo | sí | máscara de la tabla 10-1 (INT, PCINT, TWI, Timer2, ADC, EE_READY, SPM_READY, WDT) |
| B2 | XCH, LAS, LAC y LAT decodifican como ilegales | **no** | son del núcleo XMEGA; el juego de instrucciones del ATmega328P (resumen de la hoja, §31) no las tiene |
| B3 | Un segundo SEI no difería las interrupciones | sí | cada SEI deja pasar una instrucción |
| B4 | El paso a paso dormido ignoraba el modo | sí | usa el mismo `Wake` |
| B5 | El gdbstub no comprobaba la suma de los paquetes | sí | «-» y no se ejecuta |
| B6 | Los puntos de parada por flanco no saltaban en entradas | sí | `AvrPorts.LevelChanged` (entradas y salidas) |
| B7 | ICF1 en fase y frecuencia correctas en TOP y no en BOTTOM | **no** | la hoja (§16.9.5): «…the OCF1A or ICF1 Flag set when TCNT1 has reached TOP» |
| B8 | TCNT escrito sobre TOP en doble pendiente daba cuentas negativas | sí | *shortcut*: se queda en TOP (el chip sigue hasta MAX) |
| B9 | El SPI no toma MOSI y SCK; CPOL y CPHA no llegan al mundo | **a medias** | MOSI y SCK son «definidos por el usuario» en maestro (tabla 18-1): eso está bien; CPOL/CPHA no viajan en la llamada: simplificación declarada |
| B10 | UMSEL (síncrona, SPI maestro) se comportaba como asíncrona sin avisar | sí | aviso |
| B11 | La pila por debajo de 0x100 no tocaba la E/S | sí | `Push`/`Pop` pasan por la E/S |
| B12 | Los reservados leían lo escrito; PRR no avisaba | sí | los reservados del 328P leen 0; PRR avisa |
| B13 | TWSTA no se borraba tras el START | **no** | la hoja (§22.9.2): «TWSTA must be cleared by software» |
| pendiente 7 | Fase correcta con TOP = OCRnA: al cargar un TOP nuevo no daba la vuelta | sí | en TOP siempre da la vuelta (`TurnAtTop`); con un TOP menor, *shortcut*: se queda en el nuevo TOP |

**ATmega2560 y la placa Mega 2560** (`AvrChip.Atmega2560`, `McuFamily.Mega`, `Placa_Mega_2560`): 256 KiB de flash con PC de 17 bits (llamadas de 5 ciclos y retorno de 3 bytes), 8 KiB de SRAM, la E/S extendida hasta 0x1FF (puertos H, J, K y L, Timer5, USART3), seis temporizadores (los de 16 bits con la comparación C), cuatro USART, INT0–INT5 con EICRB, PCINT0 y PCINT2, el ADC de 16 canales con MUX5 y las referencias de 1,1 y 2,56 V. **La frontera pasa de 40 a 70 números de pin** (D0–D53 = 0–53, A0–A15 = 54–69): `McuFamily.PinCount`, `IMcuPort.PinCount` y `HasPin`, y `PinState` admite hasta 255. *Shortcut*: las máscaras de 1-Wire, CS de SPI y puntos de parada por pin son de 64 bits, así que A10–A15 no van por llamadas ni paran el depurador. Sin hacer: PCINT1 (PE0 y PJ0–PJ6), la UART3 en el monitor (la frontera lleva tres). Pruebas `AvrMegaTests`: Blink en D13 (PB7) a 1000,0–1000,02 ms, Serial1 por D18 a 9615 baudios con la señal de la UART1 de la frontera, un LED en A15 (pin 69) y Serial1 en el monitor del montaje (`LiveSimulation.Serial("U1", 1)`).

**Depurar un Uno con avr-gdb** desde el botón Depurar: `AvrGdb` busca `avr-gdb.exe` (17.2, de la cadena avr-gcc 16.1.0 de ZakKemble, en `.entorno\avr-gcc` o `UNICOMP_AVR_GDB`; GPL-3, externa y no redistribuida: `legal.md`, `LICENCIAS.md`) y `McuDebugSession` lo lanza contra el gdbstub del micro AVR en lugar del gdb de Espressif. El gdbstub para el micro al conectar (como QEMU con `-S`) sin anunciarlo, y «?» espera a la parada. `AvrDepuradorTests` (sketch real, -Og): punto de parada condicional en una línea del `.ino`, el mundo quieto, la variable leída por `-data-evaluate-expression`, un paso por encima (con -Og la línea siguiente puede fundirse con la de después) y seguir; línea **`avr-depurador`** de la autoprueba por F5. El panel Periféricos y las tareas de FreeRTOS son del ESP32 y no se enseñan con un AVR; los puntos de parada por pin de la pestaña Código siguen limitados a los GPIO del ESP32.

**Conversor de nivel lógico** (`Conversor_Nivel_BSS138_4ch`, comportamiento `level-shifter`): por canal un MOSFET N (umbral de 1,3 V), su diodo de cuerpo y los pull-ups de 10 kΩ a LV y a HV (nota AN10441 de NXP). `I2cBus` une las redes LVk y HVk de un conversor como una sola línea del bus. Con el AHT20+BMP280 de 3,3 V en el lado bajo y el Uno a 5 V en el alto, el ejemplo Wire lee «62.50 31.25» **sin ningún aviso**, con 3,3 V en el lado del módulo y 5 V en A4 (`Wire_lee_el_AHT20_de_3_3_V_por_el_conversor_de_nivel_sin_avisos`); el conversor pasa los ceros en los dos sentidos (`El_conversor_de_nivel_pasa_los_ceros_en_los_dos_sentidos`).

**Biblioteca de Daniel:** `build\modelar-placas-avr.py --salida "D:\cosas uni\Modelado 3D"` dejó `Placa_Uno_R3`, `Placa_Nano`, `Placa_Mega_2560` (micros) y `Conversor_Nivel_BSS138_4ch` (modulos) en `componentes\` y los añadió a `INDICE.json` sin tocar lo demás (198 → 202 entradas; copia del índice anterior guardada antes de escribir); la exportación completa (`exportar-biblioteca.py --origen`) da 242 componentes y `revisar-biblioteca` limpio. Sin vistas renderizadas de las piezas nuevas (el script no las hace).

**simavr:** sigue sin instalarse (fuera de esta tanda por decisión); el oráculo sigue siendo la hoja.

**Cierre de la segunda tanda (22-nov):** `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 2965 superadas y 1 omitida a propósito; suite de la App 571 superadas y 1 omitida (la placa real de MicroPython). Para dejarla en verde hizo falta separar la caché de la imagen de la estación en las pruebas (`QemuBench.StationCache`): otra prueba que compilaba otra copia de `estacion_meteo` en la caché común borraba la imagen «vieja» a mitad de la suite (los 6–7 fallos de `EstacionFirmwareTests` que se veían desde el 20-nov). `build\app.ps1 -Autoprueba` en verde con todas sus líneas; las nuevas: «avr: Uno compilado y cargado con Ctrl+R en 4.8 s; A0 = 1.599 V → 327 en 30 líneas; LED de D13 cambió 5 veces cada 0,5 s; ×6.53 del tiempo real con el MNA» y «avr-depurador: F5 con avr-gdb, parado en loop (autoprueba_avr.ino:5) a los 0.2 s con lecturas = 2; mundo quieto en t = 0.200901 s; un paso a la línea 6 con lecturas = 3».

**Pendiente de F9 tras la segunda tanda:** simavr como oráculo; PCINT1 y la UART3 en el monitor de la Mega; puntos de parada por pin y el panel Periféricos con un AVR; las máscaras de 64 bits (A10–A15 de la Mega fuera del 1-Wire y el SPI por llamadas); los relojes de los temporizadores siguen contando dormidos; vistas renderizadas de las piezas nuevas en la biblioteca; una tercera revisión de lectura de lo de esta tanda (Mega, depurar, conversor).


### F9, tercera tanda (22-nov): tercera revisión y lo pendiente de la segunda

**Tercera revisión de lectura (Devin, `devin-ucrevf9c`, 2 medias, 1 media-baja y 6 bajas).** Ninguna se rechaza. Las de lógica tienen su prueba en `AvrRevision3Tests` (Core) o `AvrDepuradorTests` (App), que **se vio fallar** antes del arreglo:

| # | Hallazgo | ¿Real? | Qué se hizo |
|---|---|---|---|
| 1 | Leer o escribir UDR1–UDR3 por el gdbstub de la Mega consumía o mandaba bytes | sí | `AvrChip.SideEffectRegisters`: las UDR de todas las USART del chip, SPDR y SPSR; el gdbstub las lee y escribe en crudo (`Gdb_no_lee_ni_escribe_las_UDR1_a_UDR3_de_la_Mega`) |
| 2 | PCINT1 (PCMSK1) de la Mega sin mapear y sin aviso | sí | PE0 → PCINT8 y PJ0–PJ6 → PCINT9–15 (`PortSpec.PcintBits`, grupo 1 en 0x6C); prueba con D15 (PJ0) |
| 3 | El I²C cruzaba el conversor BSS138 sin LV o HV | sí | `I2cBus` solo une LVk y HVk con LV ≥ 1,5 V y HV ≥ LV − 0,2 V; si la dirección está detrás de un conversor sin alimentar, aviso «El conversor de nivel … no tiene alimentación (LV … V, HV … V): el I²C no lo cruza…». La prueba ata LV a GND: con LV suelto, los pull-ups de 10 kΩ desde HV lo alimentan de verdad (el MOSFET conduce) |
| 4 | Las máscaras de 64 bits aliasaban A10–A15 sobre D0–D5 | sí | máscaras de 128 bits (`UInt128`) en `IMcuPort.OneWirePins`/`SpiCsPins`, `PostBusPinsWide`, `PostPinBreaksWide`, `SetPinBreaks`, el SPI y el gdbstub del AVR. Un DS18B20 con OneWire+DallasTemperature en **A10 y en D7 de la Mega lee 25,0000 °C** (`Un_DS18B20_en_la_Mega_se_lee_por_su_pin`). Al probarlo salió que el 1-Wire del AVR no funcionaba en ningún pin: la biblioteca OneWire de AVR acaba la ranura de escritura con la salida a 1 (`DIRECT_WRITE_HIGH`) sin pasar a entrada, y el nivel que el MNA veía de la línea llegaba una corrida tarde. Ahora la salida a 1 también suelta, y los niveles del mundo en un pin de 1-Wire no entran (como el módulo del ESP32: suelta lee 1 salvo cuando el dispositivo la baja) |
| 5 | Los puntos de parada por pin pasaban por la frontera del ESP32 (D6–D11 «flash», D22–D53 y A0–A15 rechazados) | sí | `McuFamily.IsBoundary` (el ESP32 sin la flash; el AVR todos menos A6 y A7 del 328P) y `McuDebugSession.Family`; la pestaña Código rehace la lista de pines con los nombres de la familia (D0…, A0…). Prueba: Uno con avr-gdb, punto de parada al subir D8, el micro y el mundo paran |
| 6 | `m` truncaba a 4 KiB y fuera de memoria contestaba ceros | sí | se recorta al final del tramo (flash, SRAM o EEPROM) y fuera de todo da `E01` |
| 7 | Comentario de la pila en `AvrCore` desfasado tras B11 | sí | corregido |
| 8 | `AvrChip.AdcGpio` muerto (y mal en la Mega) | sí | borrado |
| 9 | 0x03 dentro de un paquete se sumaba al paquete | sí | es la pausa, como fuera de paquete |

**Lo pendiente de la segunda tanda, cerrado:**
- **UART3 de la Mega en el monitor serie:** la frontera lleva cuatro UART (`CosimCoordinator.Uarts`; la cuarta con la señal 255) y el monitor del banco tiene un selector Serial/Serial1/… con las UART del chip (cuatro la Mega, tres el ESP32, una el Uno y el Nano), que también elige a cuál se manda. Prueba: `Serial3.begin(9600)` de la Mega llega a `LiveSimulation.Serial("U1", 3)` a 9615 baudios.
- **Panel Periféricos con un AVR:** `build\generar-perifericos-avr.py` saca de las cabeceras de avr-libc (`iom328p.h`, `iom2560.h` con `iomxx0_1.h`, resolviendo sus `#if`) los mapas `perifericos-avr328p.json` (14 periféricos, 84 registros) y `perifericos-avr2560.json` (28 y 182): puertos, temporizadores, USART, ADC, SPI, TWI, EEPROM, interrupciones externas y CPU, cada bit con su nombre. Registros de un byte (`PeripheralRegister.Bytes`, 4 por defecto para el ESP32) en el espacio de datos de avr-gdb (0x800000 +); los no legibles son exactamente `SideEffectRegisters`. `PeripheralMap.For(familia)`.
- **Temporizadores dormidos:** en los modos que paran clkI/O (todos menos Idle) los temporizadores se congelan al dormir y siguen desde donde quedaron al despertar (`AvrTimer.Freeze`/`Thaw`). *Shortcut:* el Timer2 asíncrono de Power-save (ASSR, cristal de 32 kHz) no está emulado, así que también para.
- **Vistas de las piezas nuevas:** `modelar-placas-avr.py` hace las dos vistas Workbench de cada pieza (`vistas_componente` de los helpers) y las pone en `INDICE.json`; corrido sobre `D:\cosas uni\Modelado 3D` (las ocho imágenes en `micros\vistas` y `modulos\vistas`).

**Cierre de la tercera tanda (22-nov):** `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 3038 superadas y 1 omitida a propósito; suite de la App 570 superadas, 1 omitida (la placa real de MicroPython) y 1 que falló en la suite completa y pasa sola (`CompilacionRapidaTests.La_estacion_recompila_un_cambio_de_una_linea_por_la_via_rapida`, 3 min 43 s bajo carga frente a 2 min 44 s sola: tiempo, no lógica; no toca nada de F9). `build\app.ps1 -Autoprueba` en verde con todas sus líneas, entre ellas «avr: Uno compilado y cargado con Ctrl+R en 0.1 s; A0 = 1.599 V → 327 en 30 líneas; LED de D13 cambió 5 veces cada 0,5 s; ×7.36 del tiempo real con el MNA» y «avr-depurador: F5 con avr-gdb, parado en loop (autoprueba_avr.ino:5) a los 0.2 s con lecturas = 2; mundo quieto en t = 0.200901 s; un paso a la línea 6 con lecturas = 3».

**Pendiente de F9 tras la tercera tanda:** simavr como oráculo (fuera por decisión); el Timer2 asíncrono; el puerto TCP del monitor sigue siendo solo de la UART0.

### F9, cuarta tanda (23-nov): cuarta revisión

**Cuarta revisión de lectura (Devin, `devin-ucrevf9d`, 1 media y 11 bajas).** Ninguna se rechaza. Pruebas en `AvrRevision4Tests`, todas **vistas fallar** antes del arreglo (12 de 12), salvo la de dos DS18B20 en una línea, que ya pasaba (véase 4):

| # | Hallazgo | Qué se hizo |
|---|---|---|
| 1 (media) | Tras SLEEP, `After()` entraba en cualquier interrupción pendiente: con «cli; …; sei; sleep» y TOV0 ya levantado, Power-down no dormía | dormido, `After()` solo pasa por `Wake()`, que mira la máscara del modo (tabla 9-1 del 328P y 11-1 del 2560). En Idle el desborde sigue despertando |
| 2 | El aviso del conversor sin alimentar solo miraba SDA | mira el puente de SDA y el de SCL; prueba con SDA por un conversor alimentado y SCL por otro con LV a masa |
| 3 | Escribir SPSR por gdb ya no llegaba al registro | SPSR solo tiene efecto al leerse (medio borrado de SPIF): `M` la escribe por su registro (SPI2X) |
| 4 | El pin de 1-Wire leía 0 en reposo hasta la primera transacción; la línea compartida | al pasar a 1-Wire, el pin suelto lee 1 en el acto (el pull-up dado por puesto, como en el módulo del ESP32). Varios dispositivos en la línea ya iban: las llamadas suman lo que contesta cada uno (`Dos_DS18B20_en_la_misma_linea_se_leen`: «2 25.00 25.00»). *Shortcut*, el mismo del módulo del ESP32: lo que tire de la línea sin hablar 1-Wire (otro maestro, un corto) no llega al micro |
| 5 | `INT0_vect_num` salía como campo de UDR3 | el generador descarta los `*_vect*` |
| 6 | SREG, SPL y SPH faltaban en los mapas | el generador sigue `avr/common.h` (con `__AVR_ARCH__` y `XRAMEND` de cada chip): 87 y 185 registros, SREG con sus ocho bits |
| 7 | `m` en `ffffffffffffffff` leía la flash | la dirección se lee sin signo: fuera de rango, `E01` |
| 8 | Un 0x03 entre los dígitos de la suma la rompía | también ahí es la pausa |
| 9 | Dormido, la EEPROM, el ADC y la USART acababan su trabajo | `AvrPeripheral.Freeze`/`Thaw`/`Shift`: con clkI/O parado se paran temporizadores y USART; con el reloj principal y clkADC parados (todo menos Idle y ADC Noise Reduction), también el ADC y la EEPROM. En ADC Noise Reduction el ADC y la EEPROM acaban. *Shortcut*: lo que llega por RX dormido se recibe al despertar en vez de perderse |
| 10 | `SendSerial` a una UART que el chip no tiene devolvía true | `LiveSimulation` y el coordinador saben cuántas UART tiene cada micro (`IMcuPort.Uarts`, `McuFamily.Uarts`) y devuelven false |
| 11 | La señal 255 de un pin del ESP32 lo hacía TX de una «UART3» | solo cuentan las UART de la familia (`CircuitMcuPort.UartPins`) |
| 12 | Al despertar, el preescalador empezaba de nuevo su fase | `AvrTimer` cuenta los tics sin los ciclos que estuvo parado: 500 + 600 ciclos despierto con /1024 dan un tic |

**Cierre de la cuarta tanda (23-nov):** `main` (a93e105) unida; `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 3055 superadas y 1 omitida a propósito; suite de la App 571 superadas y 1 omitida (la placa real de MicroPython); `build\app.ps1 -Autoprueba` en verde con todas sus líneas («avr: … A0 = 1.599 V → 327 en 30 líneas; LED de D13 cambió 5 veces cada 0,5 s; ×7.29 del tiempo real con el MNA», «avr-depurador: … parado en loop (autoprueba_avr.ino:5) … un paso a la línea 6 con lecturas = 3»).

### F9, quinta tanda (23-nov): el reposo, de una vez

**Cambio de diseño.** Tres revisiones seguidas abrían casos nuevos del reposo porque cada periférico se congelaba a su manera (`Next` a `MaxValue` y un `_heldNext` guardado; el temporizador con su propio `_frozen`), y la lista de qué se congelaba la escribía el chip a mano. Ahora hay **un solo punto**:

- `AvrChip` (al dormir y al despertar, por `SleepChanged`) recorre **todos** los periféricos del bucle (`AvrCore.Peripherals`) y para los que la tabla 9-1 del 328P (11-1 del 2560) no deja correr en ese modo: `Runs(p, SM)` = Idle todo; ADC Noise Reduction el ADC y la EEPROM (clkADC y el reloj principal siguen); Power-down, Power-save, Standby y Extended Standby nada con reloj; los puertos (INT, PCINT) siempre, porque no tienen reloj. Un periférico nuevo queda cubierto sin tocar la lista. Un reset dormido despierta antes todos los relojes.
- `AvrPeripheral.Freeze`/`Thaw` no tocan el estado: la CPU simplemente **no atiende** a un periférico parado (`Reschedule` y `Events` lo saltan), su `Next` sigue siendo el suyo (quien pregunte si está ocupado lo ve ocupado), y al volver todo lo que tenía en ciclos se corre lo que estuvo parado (`Next` en la base y `Shift` en cada uno: fin de trama y lo que estaba entrando de la USART, la ventana de EEMPE, `_sampleAt`/`_end` del ADC, `_base` y la fase del preescalador del temporizador). Mientras está parado, el temporizador no corre aunque lo lean.

**Quinta revisión de lectura (Devin, `devin-ucrevf9e`, 3 medias y 6 bajas).** Pruebas en `AvrRevision5Tests`, **vistas fallar** las 8 antes del arreglo (la del temporizador leído, tras ajustar los ciclos para que el error no cayera en el mismo tic):

| # | Hallazgo | Qué se hizo |
|---|---|---|
| media | La TWI no se congelaba: un START en vuelo acababa dormido y su TWINT despertaba en Power-down | la TWI (y el SPI, de la misma familia) están en el punto único: con clkI/O parado no avanzan. *Shortcut*: la detección de dirección como esclava (lo único que despierta) no está emulada |
| media | Un reset dormido dejaba USART, ADC y EEPROM parados para siempre | `AvrChip.Reset` despierta todos los relojes antes de reiniciar |
| media | En ADC Noise Reduction no arrancaba la conversión | la hoja, «ADC Noise Reduction Mode»: «If the ADC is enabled, a conversion starts automatically when this mode is entered» → `AvrAdc.StartOnNoiseReduction`; con ADIE, su fin despierta |
| baja | Leer el temporizador congelado movía su base y rompía la fase | parado, `Sync` y `Ticks` no hacen nada |
| baja | La ventana EEMPE→EEPE corría dormida | `AvrEeprom.Shift` corre `_masterUntil` |
| baja | gdb escribía SPSR pero la leía 0 | `AvrCore.MapPeek`/`PeekIo`: SPSR, SPDR y las UDR se leen sin efectos desde el depurador (la UDR enseña la cabeza de la FIFO) |
| baja | Lo recibido dormido llegaba en ráfaga y desbordaba la FIFO | con clkI/O parado el receptor no muestrea: lo que llega dormido se pierde (cuenta en `Dropped`), sin DOR; lo que estaba entrando al parar sigue al volver. Sustituye al *shortcut* de la cuarta tanda |
| baja | 1-Wire: un pin que era salida y pasa a entrada sin ranura seguía con el nivel viejo | al soltarse sin una bajada antes, lee 1 (sin llamar al mundo) |
| baja | `_skew` se acumula con CS = 0 | **no es un defecto**: el preescalador es libre e independiente del CS (hoja del 328P, «Timer/Counter0 and Timer/Counter1 Prescalers»: «The prescaler is free running, i.e., operates independently of the Clock Select logic of the Timer/Counter») y para con clkI/O; un temporizador arrancado después de dormir debe ver la fase corrida. Queda documentado en `AvrTimer._skew` |

**Cierre de la quinta tanda (23-nov):** `main` (244bcd6, con F10) unida; `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 3109 superadas y 1 omitida a propósito; suite de la App 575 superadas y 1 omitida (la placa real de MicroPython); `build\app.ps1 -Autoprueba` en verde con todas sus líneas, también las de F10 («avr: … A0 = 1.599 V → 327 en 30 líneas; LED de D13 cambió 5 veces cada 0,5 s; ×7.32 del tiempo real con el MNA», «avr-depurador: … parado en loop (autoprueba_avr.ino:5) … un paso a la línea 6»). La primera autoprueba falló porque la copia de `dist\biblioteca` de este worktree no tenía las placas Pico de F10; se copió la de `uc-f10` (la misma más `Placa_Pico` y `Placa_Pico_W`).

### F9, sexta tanda (23-nov): sexta revisión (reposo)

**Sexta revisión de lectura (Devin, `devin-ucrevf9f`, 1 media y 4 bajas, más 2 preexistentes anotadas).** Pruebas en `AvrRevision6Tests`, **vistas fallar** las 5 antes del arreglo. El punto único de la quinta tanda se queda; cambia qué sigue en cada modo y el tiempo en que cuenta lo que se toca parado:

| # | Hallazgo | Qué se hizo |
|---|---|---|
| media | Una escritura de EEPROM en curso se paraba en Power-down | la hoja del 328P: «When entering Power-down sleep mode while an EEPROM write operation is active, the EEPROM write operation will continue, and will complete before the Write Access time has passed». La EEPROM va con su oscilador: sale del punto único (`Runs` la deja correr siempre) y acaba dormida. La ventana de 4 ciclos de EEMPE es de la CPU: cuenta en `AvrCore.AwakeCycles` (los ciclos con clkCPU), que dormida no avanza, en vez de correrla al despertar. La prueba de la quinta tanda de esa ventana pasa ahora por un SLEEP de verdad y un PCINT que despierta; la de la cuarta («En Power-down la EEPROM y el ADC se paran») espera ahora que la EEPROM acabe |
| baja | `Reschedule`/`Configure` sobre un periférico parado mezclaba ciclos absolutos con los suyos | `AvrPeripheral.Now`: parado, el ciclo en que paró. TWI, SPI, ADC, USART y temporizador programan desde `Now`, así lo escrito dormido (gdb) cuenta en el tiempo del periférico y al volver se corre como lo demás |
| baja | EECR leído dormido enseñaba EEMPE caducado | lo arregla la misma `AwakeCycles` |
| baja | `StartOnNoiseReduction` arrancaba aunque el SLEEP no llegara a dormir | solo si no hay ya una fuente de despertar del modo pendiente (`PendingIrqs & WakeMask`) |
| baja | SM = 4 y 5 (reservados) paraban como Power-down y despertaban como Idle | Idle en las dos cosas, con el aviso «el modo de reposo SM = … está reservado en la hoja; se trata como Idle» |
| preexistente | El flanco de INT0/1 levanta EIFR en Power-down (en la hoja solo despierta INT por nivel y PCINT) | cerrado en la séptima tanda (abajo) |
| preexistente | Una entrada «en pasado» con el micro dormido despierta al final de la corrida | cerrado en la séptima tanda (abajo) |

**Cierre de la sexta tanda (23-nov):** `main` (5c97412) unida; `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 3118 superadas y 1 omitida a propósito; suite de la App 576 superadas y 1 omitida (la placa real de MicroPython); `buildpp.ps1 -Autoprueba` en verde con todas sus líneas, `rp2040` incluida («avr: … A0 = 1.599 V → 327 en 30 líneas; LED de D13 cambió 5 veces cada 0,5 s; ×7.45 del tiempo real con el MNA», «avr-depurador: … parado en loop (autoprueba_avr.ino:5) … un paso a la línea 6»).

### F9, séptima tanda (23-nov): los dos casos anotados en la sexta

Lo que se puede hacer no va a pendientes. Pruebas en `AvrRevision7Tests`, **vistas fallar** antes del arreglo (3 de 4; el caso del 2560 con INT0 ya despertaba, y es el que la hoja pide):

| Caso | Hoja | Qué se hizo |
|---|---|---|
| Un flanco en INT0/INT1 levantaba su bandera en Power-down y despertaba | 328P, External Interrupts: «recognition of falling or rising edge interrupts on INT0 or INT1 requires the presence of an I/O clock»; tabla 9-1: «For INT1 and INT0, only level interrupt». 2560: INT3:0 se registran de forma asíncrona (también el flanco) e INT7:4 necesitan clkI/O para el flanco (tabla 11-1: «For INT7:4, only level interrupt») | `AvrPorts.IoClock` (el chip lo da según SM: sin clkI/O dormido en todo menos Idle y los reservados) y `AvrPorts.AsyncEdgeInts` (0 en el 328P, 4 en el 2560): sin reloj, el flanco solo cuenta en los INT asíncronos. El nivel bajo sigue despertando siempre, y PCINT también |
| Una entrada con su ciclo ya pasado (llegada entre corridas) con el micro dormido lo despertaba al final de la corrida siguiente | — | el bucle dormido de `AvrCore.Run` mira primero si hay algo que despierte y, si lo hay, despierta al empezar la corrida |

**Cierre de la séptima tanda (23-nov):** `main` (2651122, con la segunda tanda de F10 y los docs) unida; `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 3139 superadas y 1 omitida a propósito; suite de la App 578 superadas y 1 omitida (la placa real de MicroPython); `buildpp.ps1 -Autoprueba` en verde con todas sus líneas, `rp2040` incluida («avr: … LED de D13 cambió 5 veces cada 0,5 s; ×6.62 del tiempo real con el MNA»). No quedan pendientes del reposo del AVR; los atajos declarados siguen siendo el Timer2 asíncrono y la TWI como esclava.

### F9, octava tanda (23-nov): séptima revisión y los dos atajos que quedaban

**Séptima revisión de lectura (Devin, `devin-ucrevf9g`, 2 medias y 4 bajas)** y los dos atajos del reposo. Pruebas en `AvrRevision8Tests`, todas **vistas fallar** antes del arreglo:

| # | Hallazgo | Qué se hizo |
|---|---|---|
| 1 (media) | Un flanco de INT con clkI/O parado se perdía para siempre | el detector de flanco es por muestreo con clkI/O (la hoja: «recognition of falling or rising edge interrupts on INT0 or INT1 requires the presence of an I/O clock»): `AvrPorts` guarda la última muestra de cada INT; sin reloj no muestrea, y al volver (`IoClockResumed`, en el punto único al despertar) compara con el pin: si quedó en el nivel nuevo, INTF sube. INT3:0 del 2560 siguen asíncronos |
| 2 (media) | Una interrupción llegada entre corridas con el micro despierto entraba al final de la corrida siguiente | `AvrCore.Run` la atiende antes de ejecutar: entra en su vector al empezar, como el caso dormido de la séptima tanda |
| 3 | Lo escrito con un periférico parado (gdb dormido) salía al mundo con una hora del pasado | `AvrPeripheral.WhenRunning`: UDR, SPDR y TWCR escritos parados esperan al reloj y su trama o transacción sale al volver, con la hora de verdad; un reset tira lo que esperaba |
| 4 | `IoClock` no miraba `HeldInReset` | con RESET bajo no se registra ningún flanco |
| 5 | `AwakeCycles` contaba el reset como despierto y hacía underflow si `Cycle` retrocedía | `AvrCore.Hold` (el tiempo en reset no cuenta) y `AwakeCycles` que nunca baja de cero |
| 6 | La EEPROM programaba su fin en ciclos absolutos | usa `Now` como los demás: si alguien la para, acaba en su tiempo |

**Atajos cerrados:**
- **Timer2 asíncrono** (ASSR): con AS2 el Timer2 cuenta con el cristal de 32,768 kHz de TOSC1/TOSC2. El temporizador cuenta ahora con un reloj fraccionario (`_num/_den` ciclos por tic: N con clkI/O, N·15 625/32 con el cristal), sigue en ADC Noise Reduction, Power-save y Extended Standby (clkASY, tabla 9-1) y despierta con su desborde o comparación. Escribir TCNT2, OCR2A/B o TCCR2A/B pone su bit de ocupado en ASSR durante dos flancos de TOSC1. Un aviso dice que el cristal se supone (en el Uno y el Nano TOSC1/TOSC2 llevan el cristal de 16 MHz; en la Mega no salen a la placa); EXCLK se trata como el cristal. Prueba: /1 desborda a los 125 000 ciclos y despierta de Power-save.
- **TWI como esclava** (TWAR, TWAMR, TWGCE): reconoce su dirección de forma asíncrona y despierta de Power-down; los sucesos del maestro (0x60/0x70 SLA+W, 0x80/0x88/0x90/0x98 dato, 0xA0 parada, 0xA8 SLA+R, 0xB8/0xC0) suben TWINT cuando el programa ha atendido el anterior. En el montaje, `I2cBus` encuentra los micros que hacen de esclavo (`IMcuEngine.I2cTarget`) en las redes de su SDA y su SCL: el ejemplo «master_writer» en un Uno y «slave_receiver» en otro, unidos por A4/A5 con sus pull-ups, saca «x is 1 … x is 9» por el monitor del esclavo. *Shortcut*: entre micros no se estira SCL, así que el maestro no espera al programa del esclavo y, al leer, se lleva lo que haya en TWDR en ese momento (el primer byte de un `onRequest` llega a destiempo).

**Cierre de la octava tanda (23-nov):** `main` (91ad54d) unida; `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 3151 superadas y 1 omitida a propósito; suite de la App 582 superadas y 1 omitida (la placa real de MicroPython); `buildpp.ps1 -Autoprueba` en verde con todas sus líneas, `rp2040` incluida («avr: … LED de D13 cambió 5 veces cada 0,5 s; ×6.85 del tiempo real con el MNA»). La primera autoprueba cayó en la línea `micro` del ESP32 con «Windows no dio la imagen de la ventana» (la captura de pantalla, con otra sesión midiendo en el PC); la repetición salió entera en verde. Del AVR no queda ningún atajo del reposo; el que queda es el de no estirar SCL entre micros.

### F9, novena tanda (23-nov): octava revisión y SCL estirado entre micros

**Estirar SCL entre micros** (la limitación declarada en la octava tanda, cerrada). Como en el bus, la esclava estira SCL mientras su TWINT está a 1 (`II2cTarget.Busy`): el bus le contesta al maestro «espera» (`I2cBus.StretchWrite`/`StretchRead`) y la TWI maestra del AVR reintenta el mismo byte cada periodo de SCL hasta que el programa del esclavo ha atendido lo anterior. Los dos micros no necesitan correr a la vez: el maestro espera dentro de su corrida y, si el esclavo no ha avanzado, en la corrida siguiente (la espera es de un cuanto como mucho, que es lo que el bus vería con un esclavo lento). Así el `onRequest` del esclavo carga TWDR antes de que el maestro lea: «master_reader» y «slave_sender» de Arduino en dos Uno dan «hello » entero en cada petición. *Shortcut* que queda: el ESP32 de QEMU como maestro no sabe esperar a mitad de una llamada de I²C (`I2cBus.MasterWaits` = false): con él la esclava AVR toma el byte igual y la lectura se lleva lo que haya en TWDR.

**Octava revisión de lectura (Devin, `devin-ucrevf9h`, 3 medias y 7 bajas).** Pruebas en `AvrRevision9Tests`, **vistas fallar** antes del arreglo (11 de 11):

| # | Hallazgo | Qué se hizo |
|---|---|---|
| 1 (media) | El reinicio (repeated START) entre micros no cerraba la recepción del esclavo | un inicio sin parada antes llama a `StopCondition` de los esclavos direccionados: el receptor ve 0xA0 (hoja: «A STOP condition or repeated START condition has been received while still addressed as Slave») y Wire dispara su onReceive. Prueba: escribir un registro y leerlo con `endTransmission(false)` da «rx 66» en el esclavo y «67» en el maestro |
| 2 (media) | El micro esclavo se saltaba la comprobación eléctrica y la dirección repetida | los micros que contestan a la dirección (`Answers`, sin efectos) entran en `Check`: dirección repetida con dispositivos u otros micros, su alimentación (`MinVdd` de su familia) y las líneas (pull-up, 5 V, subida). Wire enciende los pull-ups internos: dos Uno juntos funcionan a 100 kHz sin resistencias, como en la mesa; la prueba los apaga en los dos programas y entonces el bus no sube y avisa |
| 3 (media) | Con RESET bajo, las entradas encoladas se aplicaban de golpe al soltarlo y los INT asíncronos del 2560 registraban flancos | con RESET bajo `AvrChip.Run` aplica las entradas en su ciclo (`AvrPorts.ApplyInputs`) y `InReset` impide toda bandera, también la de INT3:0 |
| 4 | Las escrituras diferidas dejaban el registro con el valor viejo | `WhenRunning` desaparece: el registro toma el valor al escribirse (TWCR con sus bits, el byte de UDR en el búfer con UDRE a 0, SPDR pendiente con WCOL si ya había otro) y solo lo que sale fuera espera al reloj (`AvrPeripheral.Resumed`) |
| 5 | La esclava transmisora daba 0xB8 también en el último byte | la llamada de lectura lleva el ACK o NACK del maestro (según su TWEA): 0xB8 con ACK, 0xC0 con NACK, 0xC8 si la esclava tenía TWEA a 0 |
| 6 | La llamada general llegaba a un solo micro | llega a todos los que tienen TWGCE; uno que estira SCL detiene el byte para todos |
| 7 | Los bits de ocupado de ASSR corrían a tiempo de CPU | van en el tiempo del Timer2 (`Now`) y `Shift` los corre: con clkASY parada no caducan |
| 8 | TSM se perdía al escribir ASSR | **no es de ASSR**: en el 328P el bit 7 de ASSR está reservado y TSM es el bit 7 de GTCCR (hoja, «GTCCR – General Timer/Counter Control Register»). Lo que faltaba era GTCCR, y ya está: PSRSYNC reinicia el preescalador de los temporizadores síncronos, PSRASY el del Timer2, y con TSM se quedan parados hasta que TSM vuelve a 0 |
| 9 | TWSTO en modo esclavo no recuperaba | como esclava, TWSTO vuelve a «no direccionada» sin generar STOP; TWSTA en mitad de una transacción esclava la acaba antes de ser maestro |
| 10 | TWWC nunca se levantaba como esclava | escribir TWDR con TWINT a 0 estando direccionada da TWWC |

**Cierre de la novena tanda (23-nov):** `main` (610d118) unida; `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suite de Core 3170 superadas y 1 omitida a propósito; suite de la App 586 superadas y 1 omitida (la placa real de MicroPython); `buildpp.ps1 -Autoprueba` en verde con todas sus líneas, `rp2040` incluida («avr: … LED de D13 cambió 5 veces cada 0,5 s; ×6.67 del tiempo real con el MNA»). Lo único que queda declarado del I²C del AVR es el ESP32 de QEMU como maestro de un AVR esclavo, que no sabe esperar a que estire SCL.

### F9, décima tanda (23-nov): revisión `codex-ucrevf9i`

Los 15 hallazgos (1 alto, 11 medios y 3 bajos) se reprodujeron **antes de modificar el emulador**: primera corrida de `AvrRevision10Tests`, 28 casos fallidos, ninguno superado ni omitido; compilación de la solución con cero advertencias y errores. Los registros de ejecución se conservan en `TestResults/F9/` del worktree (fuera de Git). Se mantiene el punto único de parada/reanudación de relojes de `AvrChip`.

| # | Corrección y prueba en `AvrRevision10Tests` | Fallo observado antes |
|---|---|---|
| 1, alto | TWI recibe el sello del bus, descontando el origen del esclavo. Su cola de entrada asíncrona solo presenta TWINT/IRQ al alcanzar ese ciclo, también dormida. `TWI_no_interrumpe_antes_del_sello_del_maestro`, con maestro U1 y U2 | IRQ ya pendiente antes de avanzar el esclavo |
| 2 | Cada temporizador conserva la propiedad de su salida y descriptor; desconectar OC1C no retira OC0A de PB7. `Configurar_Timer1_no_desconecta_OC0A_de_la_Mega` | D13 pasaba de `PeripheralOutput` a `GpioOutput` |
| 3 | Al parar el reloj se retira el descriptor PWM y se publica el nivel estático correspondiente a su fase; al despertar se restaura. `Power_down_retira_PWM_y_conserva_el_nivel_de_su_fase`, fases alta y baja | El descriptor seguía activo en Power-down |
| 4 | Las lecturas de OCR de 16 bits no usan TEMP; sus escrituras sí. `Leer_OCR_no_modifica_TEMP_y_su_alto_es_independiente`, OCR1A/B/C | TCNT terminaba en 0x12CD en vez de 0xABCD |
| 5 | Los registros de 16 bits tienen lectura de inspección sin efectos y GDB la usa. `Gdb_lee_TCNT_sin_corromper_TEMP`, paquete real `m800084,2` | La escritura pendiente terminaba en 0x0034 en vez de 0x1234 |
| 6 | ADC captura MUX, REFS y MUX5 al iniciar cada conversión. `ADC_conserva_la_seleccion_de_la_conversion_en_curso`, tres variantes y conversión siguiente | Resultado 512 o 465 en vez de 102 |
| 7 | USART conserva un tercer byte en el desplazador y solo lo pierde con otro START si sigue lleno. `USART_conserva_el_tercer_byte_hasta_otro_arranque` | Un descarte con solo ABC y reposo |
| 8 | TX y RX limitan los datos a 5, 6, 7 u 8 bits. `USART_limita_el_dato_a_los_bits_de_trama`, seis variantes | 255 en vez de 31, 63 o 127 |
| 9 | RESET conserva la programación EEPROM iniciada con alimentación suficiente; acaba incluso mientras RESET sigue bajo. `EEPROM_acaba_mientras_RESET_sigue_bajo` | Celda a 255 en vez de 90 |
| 10 | MCUSR conserva PORF y acumula causas de reinicio; escribir uno no crea banderas y escribir cero las limpia. `MCUSR_informa_encendido_y_RESET_y_solo_se_borra`, 328P y 2560 | MCUSR arrancaba en cero |
| 11 | ASSR conserva escrituras pendientes por registro hasta el segundo flanco positivo de TOSC; la cuenta efectiva y sus banderas usan el valor anterior hasta entonces. `ASSR_difiere_TCNT2_hasta_el_segundo_flanco` | TCNT2 cambiaba inmediatamente a 255 |
| 12, bajo | RAMPZ conserva solo sus dos bits implementados, también con ELPM Z+. `ELPM_al_final_de_flash_vuelve_a_cero` | RAMPZ quedaba en 4 |
| 13, bajo | WCOL sobrevive al fin de transferencia y se reconoce con SPSR seguido de SPDR, aunque SPIF sea cero. `SPI_conserva_WCOL_hasta_SPSR_y_SPDR`, dos variantes | WCOL no bajaba al reconocerlo, o desaparecía solo |
| 14, bajo | Una escritura válida de TWDR limpia TWWC también como esclava. `TWI_una_escritura_valida_limpia_TWWC` | TWWC seguía en 8 |
| 15 | SPM deja de ser un NOP silencioso: detiene el motor con diagnóstico en español. `SPM_detiene_con_diagnostico_explicito` | No se notificaba ninguna operación no soportada |

La batería queda ampliada a **40 casos**: los 28 iniciales y 12 de comprobación adicional. Estos cubren la ejecución real del coordinador con ambos órdenes de micros (GPIO de petición frente al de la ISR TWI), dirección/dato/STOP con la esclava dormida y un origen temporal distinto de cero, DOR al cuarto START, BORF frente a EXTRF, el plazo original de EEPROM con dos duraciones de RESET y las cinco transferencias pendientes de ASSR al dormir/despertar. Las dos pruebas de PWM comprueban también la tensión estática alta/baja en el MNA. Los 12 casos adicionales se añadieron después del arreglo: la evidencia roja de cada hallazgo corresponde a los 28 iniciales, no a estos 12.

**Alcance de SPM:** no se implementa la autoprogramación en esta tanda. Cargar un HEX que ejecuta SPM produce un fallo explícito del micro, sin fingir que borró/programó una página ni dejar el cargador esperando indefinidamente. La afirmación anterior de CPU «completa» queda corregida: faltan la flash autoprogramable, los fusibles BOOTSZ/BOOTRST y los bloqueos de arranque. Emularla exigiría definir esos estados y las ventanas SPMCSR, el búfer de página, erase/write, RWW/NRWW y la interrupción SPM_READY, además de invalidar la decodificación de las instrucciones cambiadas. Tampoco se añade el modulador OCM simultáneo de OC0A/OC1C: cuando ambos se habilitan se avisa y se conserva OC0A; usar cualquiera de ellos por separado sí conserva su pin.

**Contraste documental:** [ATmega328P, 7810D](https://www.microchip.com/content/dam/mchp/documents/MCU08/ProductDocuments/DataSheets/Atmel-7810-Automotive-Microcontrollers-ATmega328P_Datasheet.pdf), §§7.4.2 (EEPROM y reset), 9.5 (reposo), 10.9.1 (MCUSR), 15.3 (TEMP/OCR), 17.9 y 17.11.8 (transferencias asíncronas), 18.5.2 (WCOL), 19.6.1, 19.7.1 y 19.7.4 (datos USART y sobrecarga), 23.5 (selección ADC). [ATmega640/1280/1281/2560/2561, 2549Q](https://ww1.microchip.com/downloads/en/devicedoc/atmel-2549-8-bit-avr-microcontroller-atmega640-1280-1281-2560-2561_datasheet.pdf), §§7.6.1 y mapa de registros (RAMPZ), 17.3 (TEMP), 19.2 (PB7), 24.6, 24.7.3 y 24.9.2 (TWI/TWWC), 29.6.1 (SPM). Se contrastaron las hojas en línea; no se descargaron archivos ni herramientas. La numeración 19/23 del 328P corresponde a 7810D; en DS40002061A es 20/24.

**ESP32 de QEMU como maestro: pendiente de implementación y validación nativas.** No se cambia `MasterWaits` a true con el módulo 0001–0013: `native/unicomp-mcu-esp32/modulo.c`, `cb_i2c`, reduce toda lectura a ocho bits y convierte toda escritura no cero en NACK. Así perdería `StretchRead=0x100` y `StretchWrite=2`. Bloquear esa llamada esperando al AVR tampoco sirve: el coordinador aún puede estar esperando al maestro antes de ejecutar el `Await` del esclavo. Un bucle de espera dentro de esa retrollamada bloquearía el avance común.

No se recompiló QEMU ni se sustituyó el módulo instalado. El procedimiento actual `build/compilar-qemu-esp32.ps1` ejecuta `pacman` y puede descargar; su parte `.sh` hace checkout/clean de `/q/fuentes/qemu-lcgamboa`, fuera de la única excepción de escritura autorizada (`.entorno/qemu-esp32/`). Dentro de esa excepción se verificaron los módulos, binarios y carpetas de sketches, pero no existe el árbol fuente de QEMU que requiere ese script. No cabe usar el procedimiento existente respetando simultáneamente «sin descargas», «sin checkout» y ese límite de escritura.

Para cerrarlo hace falta preparar una copia local del commit fijado `885a6e7061fb70fac78a074a719423810bc19a17` dentro del directorio autorizado, con las dependencias ya instaladas, y un procedimiento incremental sin red ni checkout. El parche 0014 deberá conservar los códigos de espera a través del módulo y convertir la máquina de comandos I²C de QEMU en reanudable por temporizador virtual: conservar comando, índice y FIFO, reintentar el mismo byte al liberarse SCL, sin consumir datos ni emitir ACK/fin prematuros, y permitir llegar a la barrera para que corra el esclavo. Debe transportar también el ACK/NACK de lectura (hoy `cb_i2c` siempre manda cero). Solo después de comprobar reset/cancelación, límites de espera y `onRequest` del AVR con ambos órdenes de micros y varios cuantos se habilitará `MasterWaits`. La salida debe quedar en `.entorno/qemu-esp32/modulo-f9-revision10`, junto al módulo vigente, para que Claude la revise y la active.

**Validación final:** `build\probar.ps1 -Filtro Avr -MaxCpuCount 2`, con `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, `-nr:false` y TEMP/TMP en `D:\tmp-integracion\codex-f9`. Compilación de la solución con `-warnaserror`: **0 advertencias y 0 errores** (4 min 59,90 s). Core: **156 superadas, 0 fallidas y 1 omitida** (41 s); App: **4 superadas, 0 fallidas y 0 omitidas** (2 s). Los 40 casos de esta tanda pasan. La omisión es `AvrServoBotonTests.El_ejemplo_del_servo_y_el_boton_corre_con_un_Uno`: `JoltFact` requiere el módulo nativo de Jolt, no disponible en este worktree. La restauración usó los paquetes ya presentes, con el origen restringido a `build/`, sin descargar.

Evidencias: `TestResults/F9/01-rojo.log` contiene los 28 fallos iniciales; `02-verificacion.log`, una corrida intermedia con 25 superadas y 3 fallos de inicialización (Vcc consultaba `_chip` antes de asignarlo, corregido dando 5 V cuando aún no hay pista); `03-avr.log`, el primer filtro AVR en verde; `04-avr-final.log`, el resultado final anterior, incluidas las dos comprobaciones del coordinador. `build/probar.ps1` acepta `-MaxCpuCount` (2 por defecto) y deshabilita la reutilización de nodos MSBuild. La suite completa, la autoprueba y la publicación AOT corresponden a Claude al unir. No se hicieron commits, push, merge, rebase ni cambios de rama; no se abrió la app ni se dejaron procesos de estas corridas en segundo plano.

### F9, cierre de SPM, OCM y SCL (23-nov, `codex/ucf9j`)

Este apartado reemplaza los tres pendientes de la décima tanda. Trabajo limitado al worktree, a las fuentes autorizadas de QEMU y a `.entorno/qemu-esp32/modulo-scl`; sin descargas, checkout, commits, push, merge ni rebase. El módulo habitual no se reemplazó.

**1. SPM en 328P y 2560.** `AvrSpm` modela SPMCSR, la ventana de cuatro ciclos, el búfer de página (128/256 bytes), borrado y programación con duración de 72 000 ciclos a 16 MHz, RAMPZ de la Mega, BOOTSZ/BOOTRST, bits de bloqueo y su lectura con LPM, RWWSB/RWWSRE y SPM_READY. SPM fuera de la sección de arranque o fuera de ventana no programa. Durante NRWW se detiene la CPU y siguen los eventos periféricos; RWW conserva el bloqueo hasta habilitar su lectura o cargar el búfer. El motor vuelve a decodificar la página y la instrucción inmediatamente anterior, que puede tener su segunda palabra en ella. EEPROM y SPM excluyen la programación simultánea; escribir EEPROM borra el búfer temporal. Un RESET alimentado conserva la programación ya iniciada, la flash y los bloqueos. IVCE/IVSEL trasladan los vectores con su ventana de escritura.

Contraste: hoja [ATmega328P 7810D, §26 «Boot Loader Support – Read-While-Write Self-Programming»](https://www.microchip.com/content/dam/mchp/documents/MCU08/ProductDocuments/DataSheets/Atmel-7810-Automotive-Microcontrollers-ATmega328P_Datasheet.pdf); `avr/include/avr/boot.h` de Arduino avr-gcc 7.3.0 y del avr-gcc 16.1.0 local; `bootloaders/optiboot/boot.h` y `optiboot.c` del núcleo Arduino AVR 1.8.8. Se contrastaron el orden erase/fill/write/RWW, las escrituras STS/OUT a SPMCSR y RAMPZ, los tamaños de página y el límite NRWW. La hoja 7810D contiene inconsistencias editoriales: llama reservado a bit 5 de SPMCSR pero describe SIGRD, y marca IVSEL/IVCE como no disponibles mientras muestra su tabla y secuencia. Las cabeceras locales definen estos bits; se conservan SIGRD e IVSEL/IVCE.

Límites explícitos: los fusibles son estado configurable del motor (`chip.Spm`), todavía sin editor en la interfaz; la frecuencia de placa sigue fija en 16 MHz. Se usa un tiempo fijo de 4,5 ms por borrado o escritura de página (máximo de la tabla 26-6), sin modelar desgaste, corrupción aleatoria por baja tensión ni calibración individual del oscilador. Una ejecución en RWW bloqueada produce un diagnóstico en vez de elegir un comportamiento de hardware indefinido. El rearmado carga otra vez el HEX: no hay persistencia de autoprogramación entre sesiones.

**2. OCM en PB7 de la Mega.** Al coincidir OC0A y OC1C, `AvrPorts` combina sus niveles instantáneos con AND si PORTB7 = 0, OR si vale 1, y respeta DDRB7. Se retira el descriptor PWM individual mientras hay modulación y se emiten los flancos combinados. Desconectar un canal restaura el otro; escribir PORTB7, cambiar DDR, parar un temporizador y resetear conservan la propiedad de cada salida. El código anterior sí contradecía el comportamiento pedido: avisaba y conservaba OC0A. No se encontró una contradicción en las cabeceras de avr-libc; no hace falta un registro de activación adicional.

**3. QEMU 0014.** `0014-unicomp-i2c-scl.patch` añade una máquina de comandos reanudable al ESP32. Mantiene comando, índice y FIFO durante SCL bajo, reintenta con temporizador virtual, no consume el byte ni publica DONE/ACK/fin antes de tiempo y entrega el ACK/NACK de cada lectura. Respeta el timeout del controlador y cancela el temporizador al resetear o limpiar las FIFO. La espera permite que QEMU alcance su barrera y que el AVR ejecute `onRequest`. El módulo transporta `StretchWrite=2` y `StretchRead=256` completos y anuncia `i2cStretch` en `open`; el simulador consulta esa capacidad después de abrir el proceso. Un módulo anterior conserva la ruta compatible sin espera.

La compilación incremental sin red está en `build/compilar-qemu-scl.ps1` y `.sh`. No invoca `pacman -S`, configure, checkout ni clean: comprueba el plan de ninja, aplica solo 0014 y restaura los tres archivos intervenidos en `finally`. `pacman -Q` confirmó las dependencias instaladas. El resultado está en `.entorno/qemu-esp32/modulo-scl`, con DLL, ejecutable, ROM, dependencias, licencias, fuentes del módulo y huellas de los 14 parches. El diff completo de `qemu-lcgamboa` coincide con `native/qemu-esp32/evidencia-f9/qemu-cambios-previos.patch`; conserva HEAD `885a6e7061fb70fac78a074a719423810bc19a17` y el estado inicial guardado. Su caché de compilación contiene los objetos del ensayo.

**Pruebas reproducibles.** `AvrF9PendingTests` observó primero seis fallos entre ocho casos: cuatro SPM y dos combinaciones OCM. `f9-antes.trx` los conserva. Los casos posteriores cubren programación y ejecución, ventana, NRWW, locks, reset, EEPROM, LPM, invalidación de instrucciones de dos palabras y PWM combinado. `native/qemu-esp32/pruebas/probar-scl.py` compila el archivo real `esp32_i2c.c` con dobles de los servicios de QEMU: antes falla porque el maestro consume el byte con SCL bajo; con 0014 pasa escritura, lectura/NACK, reintento, reset y timeout. `QemuSclTests` compila dos sketches con las cadenas instaladas, sin daemon, y exige `SCL=0,6:hello ` en el monitor del ESP32 tras escritura y repeated START hacia el `onRequest` AVR. Usa un conversor BSS138 entre 3,3 y 5 V, ambos órdenes de los micros y cuantos fijados de 100 µs y 1 ms.

Una segunda regresión observada antes de corregirla dejó cuatro fallos de SPM durante reposo o RESET sostenido (`f9-reposo-antes.trx`): la programación debe avanzar con su oscilador independiente. Los cuatro casos pasan tras corregir la agenda de `AvrChip`.

Verificación final: **76 pruebas Core y 16 App superadas, cero fallos y cero omitidas**. El filtro Core comprende `AvrF9PendingTests`, `AvrRevision10Tests` y `AvrCpuTests`; App comprende `QemuSclTests` (las cuatro combinaciones de orden y cuanto) y `ModuleMcuTests`. El build de `Unicomp.slnx` terminó con **0 advertencias y 0 errores** en 4 min 29 s. La prueba nativa de SCL también pasa.

Las corridas .NET usan `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, `--no-restore`, sin compilador persistente, con TEMP/TMP en `D:/tmp-integracion/codex-f9`. Las iteraciones de pruebas pueden desactivar analizadores; el build final de la solución los mantiene y usa `-warnaserror`. Evidencias finales en `TestResults/F9/build-final.log`, `f9-final.trx` y `qemu-scl-final.trx`; las nativas, en `qemu-scl-antes.log` y `qemu-scl-despues.log`. `native/qemu-esp32/evidencia-f9/resultado-scl.json` registra la restauración de QEMU y las huellas del módulo. No se ejecutó la suite completa ni la autoprueba gráfica. No quedan procesos de estas pruebas. La revisión y activación del módulo quedan para Claude, por instrucción del encargo.

### F9, undécima tanda (23-nov): revisión `codex-ucrevf9k`

Corrección de H1–H6 sobre `codex/ucf9j`. Antes de cambiar la implementación, `AvrRevision11Tests` reprodujo **17 fallos de 17 casos**, cubriendo los seis hallazgos. La prueba adicional del puerto eléctrico reprodujo otro fallo antes de modificar `CircuitMcuPort`: RESET ya bajo impedía emitir el brownout. Evidencias en `TestResults/F9/f9-revision11-antes.trx` y `f9-revision11-puerto-antes.trx`.

| Hallazgo | Corrección | Prueba y resultado |
|---|---|---|
| H1, alto: reconfigurar TWI borraba una dirección futura | Las entradas futuras del bus sobreviven a TWEN=0 y el estado de esclavo se establece al presentar la dirección. `PollAddress` captura el reconocimiento en el sello solicitado; el bus considera también los micros todavía deshabilitados, conserva ese sello entre reintentos y devuelve espera hasta conocer ACK/NACK. El maestro AVR admite espera también en SLA+R/W. | Fallaban la rehabilitación a 500 µs antes de SLA a 800 µs y las cuatro variantes iniciales del bus. Pasan además el esclavo inicialmente apagado, el NACK si sigue apagado al sello, los reintentos y un cambio de TWAR posterior al sello. Se conservan las comprobaciones de ISR y reposo de la décima tanda. |
| H2: COM0A=01 con TOP fijo forzaba la salida a cero | La conexión del canal se decide por COM/WGM, independientemente de que su reloj o descriptor PWM estén detenidos. Una combinación desconectada deja el pin al GPIO. | Antes fallaban Uno D6 y Mega D13; ahora ambos siguen las escrituras altas/bajas de PORT, también tras avanzar el contador. Las pruebas existentes de OCM y PWM congelado siguen pasando. |
| H3: USART truncaba el dato al encolarlo | La cola conserva el byte completo; START captura la máscara y el final de esa trama la aplica a la FIFO o al desplazador. | Cuatro variantes 5→8, 8→5, 5→7 y 8→6 fallaban. Pasan, incluso cambiando de nuevo el ancho después de START. |
| H4: MCUSR perdía causas con RESET activo | El puerto emite los cambios de causa aunque no cambie el nivel combinado. El AVR acumula EXTRF/BORF también durante la retención, sin reiniciar otra vez el chip por esa notificación. | Fallaban las variantes 328P/2560 y la prueba del circuito. Pasan la acumulación EXTRF+BORF, la recuperación de alimentación con RESET bajo y la ausencia de notificaciones repetidas con causa estable. |
| H5: EEPROM terminaba sin alimentación durante RESET | Un brownout cancela la escritura conservada. `Run` también cancela si observa Vcc insuficiente durante RESET. No se incrementa `Writes`, no se reanuda al recuperar energía y se conserva el contenido anterior del modelo. | Fallaban las dos variantes de caída a 0 V, con y sin recuperación antes del vencimiento. Pasan; también siguen pasando las escrituras con RESET sostenido y alimentación suficiente y las pruebas de plazo original. No se afirma qué contenido tendría una EEPROM física tras cortar energía. |
| H6: ASSR y TCNT2 usaban fases distintas | Transferencia y conteo parten de los mismos flancos racionales de TOSC. PSRASY reinicia la división de esos flancos, sin desplazar el cristal; la congelación desplaza conjuntamente ambos dominios. | Fallaban las activaciones en ciclos 100 y 200. Pasan, junto con /1 y /8 después de PSRASY y la congelación con una transferencia pendiente. Con origen 100, la transferencia ocurre en 1077 y el primer incremento /1 en 1565. |

**Validación filtrada:** 110 casos Core superados, cero fallos y cero omitidos, en `TestResults/F9/f9-revision11-final.trx`. Incluye los 23 casos de `AvrRevision11Tests`, `AvrRevision10Tests`, `AvrF9PendingTests`, `AvrPeripheralTests` y los casos cuyos nombres contienen TWI, ASSR o preescalador. La primera comprobación intermedia pasó 85 casos (`f9-revision11-despues.trx`). No se ejecutó la suite completa.

**Build final:** `Unicomp.slnx` compila con analizadores y `-warnaserror`: **0 advertencias, 0 errores**, en 6 min 21,15 s. Registro en `TestResults/F9/build-revision11.log`. `git diff --check` no encuentra errores de formato. El build usa `UseSharedCompilation=false` y `-nr:false`, sin compiladores ni nodos persistentes.

Comandos reproducibles, desde este worktree, con el SDK .NET 10.0.401 ya instalado, sin restaurar ni descargar paquetes:

```powershell
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:TEMP = 'D:\tmp-integracion\codex-f9'
$env:TMP = $env:TEMP
$env:DOTNET_CLI_HOME = "$PWD\.entorno\dotnet-cli"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
$sdk = 'D:\Proyectos\Programas de uso libre\Unicomp\.entorno\dotnet\dotnet.exe'
& $sdk test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-restore -m:2 -p:UseSharedCompilation=false -p:RunAnalyzers=false -nr:false --filter 'FullyQualifiedName~AvrRevision11Tests|FullyQualifiedName~AvrRevision10Tests|FullyQualifiedName~AvrF9PendingTests|FullyQualifiedName~AvrPeripheralTests|FullyQualifiedName~TWI|FullyQualifiedName~ASSR|FullyQualifiedName~preescalador|FullyQualifiedName~I2cBusTests|FullyQualifiedName~I2cElectricalTests' --logger 'trx;LogFileName=f9-revision11-final.trx' --results-directory TestResults/F9
& $sdk build Unicomp.slnx --no-restore -m:2 -warnaserror -p:UseSharedCompilation=false -nr:false
```

**Límites y trabajo anterior:** la espera de dirección exige `MasterWaits` (AVR o módulo QEMU que anuncie la capacidad). Se mantiene la compatibilidad anterior para maestros que no saben esperar; no se añade arbitraje multimáster ni se elimina la latencia de hasta un cuanto ya documentada. SPM, OCM y el parche 0014 no se reimplementaron ni modificaron. Sus pruebas Core existentes pasan; no se repitió la compilación nativa ni la integración con el módulo QEMU. La evidencia anterior `native/qemu-esp32/evidencia-f9/resultado-scl.json` sitúa el módulo en el `.entorno` de la raíz principal, fuera de este worktree: su revisión y activación siguen a cargo de Claude. No se ejecutaron publicación AOT ni aplicaciones gráficas. Sin commits, push, merge, rebase ni cambio de rama.

### F9, corrección N1–N3 (23-nov, `codex/ucf9j`)

**N1, espera de dirección en el puente nativo.** `cb_i2c` conserva el resultado 2 tanto en SLA+R/W (eventos 0/1, incluido el alias 2) como en escritura cuando se negocia `i2cStretch`. Sin esa capacidad conserva la respuesta compatible. La prueba nativa extrae y compila la función real de `modulo.c`, sustituye únicamente su llamada al mundo y atraviesa también el dispositivo QEMU con 0014: SLA+W y SLA+R con comprobación de ACK mantienen la dirección en FIFO y no completan ni producen ACK_ERR mientras el esclavo espera. Antes de corregir, falló con «FALLO N1: el puente convierte la espera de direccion en NACK (evento 0)»; después pasan dirección, escritura, lectura/NACK, reintento, reset y timeout.

**N2, transacción futura con el módulo anterior.** `AvrTwi` conserva por separado el estado de la transacción entrante y el estado presentado al firmware. El recorrido forzado puede encolar datos y STOP antes de alcanzar el sello de la dirección; las interrupciones y los estados de TWSR siguen esperando su instante. Los estados terminales cierran la esclava visible al presentarse. La regresión atraviesa `I2cBus` con `MasterWaits=false`: dirección a 800 µs, bytes 0x42/0x5A y STOP, todos antes de avanzar el AVR; comprueba ausencia de interrupción anticipada, dirección, ambos datos y 0xA0, para dirección 8 y llamada general. Los dos casos fallaron antes con NACK en el primer dato.

La compatibilidad no añade espera al módulo anterior: su lectura forzada sigue tomando el TWDR disponible. La espera de `onRequest` corresponde al módulo que anuncia `i2cStretch`.

**N3, SPM sin energía durante RESET.** `AvrChip` cancela SPM junto con EEPROM tanto al recibir brownout con RESET ya bajo como al observar Vcc inferior a 2,7 V durante la retención. Las ocho regresiones cubren borrado/programación, ATmega328P/2560 y dos recorridos: alimentación ausente al avanzar, o notificación seguida de recuperación antes del vencimiento. Antes fallaban todas: la flash acababa borrada o programada; la cancelación debe conservar su contenido y no reanudar la operación al recuperar alimentación.

**Estación con ambos módulos.** F1.4 y su variante sin pull-ups son ahora teorías con `modulo` y `modulo-scl` explícitos. Verifican además la capacidad negociada (falsa/verdadera), evitando validar dos veces el mismo binario por una variable de entorno. Conservan las comprobaciones del escaneo 0x38/0x77, identificación AHT20/BMP280, valores iniciales y respuesta a 31,5 °C, 72,5 % y 905,4 hPa; sin pull-ups exigen sensores ausentes y aviso de NACK.

**Entorno y evidencia.** Se usa `UNICOMP_ENTORNO=D:\Proyectos\Programas de uso libre\Unicomp\.claude\worktrees\codex-ucf9j\.entorno`, `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, TEMP/TMP en `D:\tmp-integracion\codex-f9`, sin servidores de compilación persistentes. `TestResults/correccion4/correccion4-antes.trx` registra los diez fallos iniciales de N2/N3. La prueba nativa usa una copia de tres fuentes del fork en `TestResults/correccion4/qemu-scl`, con 0014 aplicado allí. Se recompiló solamente `qemu-esp32/modulo-scl/unicomp-mcu-esp32.exe` y se actualizó su copia de `fuentes/unicomp-mcu-esp32/modulo.c`. La comparación de SHA-256 y del diff/estado del fork confirma que el módulo actual, la DLL de `modulo-scl`, sus parches y `qemu-lcgamboa` se conservan (`modulos-antes.json`, `modulos-despues.json`). No hubo descargas para QEMU ni cambios de rama ni commits.

**Incidencia de Arduino en la validación:** el helper existente de `QemuSclTests` eligió por defecto `C:\Users\danie\AppData\Local\Arduino15`, cuyo enlace `packages` estaba roto. Arduino CLI descargó e instaló automáticamente `ctags@5.8-arduino12`, `dfu-discovery@0.1.2`, `mdns-discovery@1.1.0`, `serial-discovery@1.5.2` y `serial-monitor@0.15.0`, y después falló al no encontrar `esp32:esp32`. Es un efecto externo inesperado de la prueba, no una instalación solicitada para la corrección. Se comunicó y no se borraron archivos fuera del ámbito. La instalación válida ya usada por las demás pruebas es `D:\Aplicaciones\datos-C\Local\Arduino15`: allí se verificaron las cinco herramientas, ESP32 3.3.12 y AVR 1.8.8; se fija `UNICOMP_ARDUINO_DATA` para repetir los cuatro casos sin instalar nada.

Las pruebas de compilación existentes también escribieron en la caché de Arduino `C:\Users\danie\AppData\Local\arduino`, fuera del worktree. Se comunicó este efecto externo. La prueba `Diez_corridas_con_tramos_distintos_dan_la_misma_traza` completó su corrida 0, pero falló en el siguiente arranque con `StartFailed`: el módulo no arrancó en 30 s. Repetida aisladamente, **pasa las diez corridas**, sin modificar el límite ni las aserciones (`estacion-determinismo-repeticion.trx`, 7 min 15 s de prueba). No se atribuye el primer timeout a una causa de código demostrada.

**Validación final:** `Unicomp.slnx` compila con `-warnaserror`, analizadores activos y `UseSharedCompilation=false`: **0 advertencias y 0 errores**, en 5 min 33,83 s (`TestResults/correccion4/build.log`). El filtro `Avr|Esp32|Estacion|QemuScl` de Core pasa **411 casos, cero fallos y cero omitidos** (`core-final.trx`), incluidos los diez que fallaban antes de corregir. La corrida de App descubre **31 casos: 26 superados, los cinco fallos descritos y cero omitidos** (`app-final.trx`). F1.4 y la variante sin pull-ups pasan con ambos módulos: cuatro casos confirmados. Tras fijar la ruta de datos de Arduino, los **cuatro `QemuSclTests` pasan**, con ambos órdenes de micros y cuantos de 100 µs/1 ms, exigiendo `SCL=0,6:hello ` (`qemu-scl-repeticion.trx`). La repetición aislada de determinismo también pasa. Resultado por caso único tomando su última ejecución: **411 Core + 31 App = 442 superados, cero fallos pendientes y cero omitidos**; `validacion.json` conserva el cómputo y sus TRX. Se preserva el registro de la primera corrida fallida; no se repitió todo el filtro después de corregir la configuración. No se ejecutó la suite completa, publicación AOT ni una aplicación gráfica.

Órdenes .NET reproducibles, desde este worktree (las pruebas se ejecutan una después de otra):

**Cierre:** se verificaron de nuevo las huellas de ambos módulos y el diff/estado del fork después de las pruebas. No quedaron procesos propios de compilación, pruebas, QEMU ni Arduino en segundo plano. `git diff --check` pasa. La rama sigue en `codex/ucf9j`, HEAD `e74983c`, con nueve archivos versionados modificados y sin commits, push, merge, rebase ni cambio de rama. `.entorno-parcial/` y `native/qemu-esp32/evidencia-f9/` ya estaban sin versionar al comenzar y se conservaron.

```powershell
$env:UNICOMP_ENTORNO = 'D:\Proyectos\Programas de uso libre\Unicomp\.claude\worktrees\codex-ucf9j\.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:TEMP = 'D:\tmp-integracion\codex-f9'; $env:TMP = $env:TEMP
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_ROOT = "$env:UNICOMP_ENTORNO\dotnet"
$env:NUGET_PACKAGES = "$env:UNICOMP_ENTORNO\nuget"
$env:DOTNET_CLI_HOME = $env:UNICOMP_ENTORNO
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:UNICOMP_MODULO_ESP32 = "$env:UNICOMP_ENTORNO\qemu-esp32\modulo-scl"
$env:UNICOMP_ARDUINO_DATA = 'D:\Aplicaciones\datos-C\Local\Arduino15'
& "$env:DOTNET_ROOT\dotnet.exe" build Unicomp.slnx --no-restore -m:2 -warnaserror -p:UseSharedCompilation=false '-flp:logfile=TestResults/correccion4/build.log;verbosity=normal'
$filter = 'FullyQualifiedName~Avr|FullyQualifiedName~Esp32|FullyQualifiedName~Estacion|FullyQualifiedName~QemuScl'
& "$env:DOTNET_ROOT\dotnet.exe" test tests/Unicomp.Core.Tests --no-build --no-restore -m:2 --filter $filter --logger 'trx;LogFileName=core-final.trx' --results-directory TestResults/correccion4
& "$env:DOTNET_ROOT\dotnet.exe" test tests/Unicomp.App.Tests --no-build --no-restore -m:2 --filter $filter --logger 'trx;LogFileName=app-final.trx' --results-directory TestResults/correccion4
# Repeticiones realizadas, una después de otra, conservando los registros iniciales:
& "$env:DOTNET_ROOT\dotnet.exe" test tests/Unicomp.App.Tests --no-build --no-restore -m:2 --filter 'FullyQualifiedName~QemuScl' --logger 'trx;LogFileName=qemu-scl-repeticion.trx' --results-directory TestResults/correccion4
& "$env:DOTNET_ROOT\dotnet.exe" test tests/Unicomp.App.Tests --no-build --no-restore -m:2 --filter 'FullyQualifiedName~Diez_corridas_con_tramos_distintos_dan_la_misma_traza' --logger 'trx;LogFileName=estacion-determinismo-repeticion.trx' --results-directory TestResults/correccion4
```

Prueba nativa, conservando el fork y usando las mismas variables de entorno:

```powershell
$env:UNICOMP_ENTORNO = 'D:\Proyectos\Programas de uso libre\Unicomp\.claude\worktrees\codex-ucf9j\.entorno'
$env:PATH = "$env:UNICOMP_ENTORNO\msys64\ucrt64\bin;$env:PATH"
foreach ($file in @('hw/i2c/esp32_i2c.c', 'include/hw/i2c/esp32_i2c.h', 'hw/xtensa/esp32_picsimlab.c')) {
    $destination = Join-Path 'TestResults/correccion4/qemu-scl' $file
    New-Item -ItemType Directory -Force (Split-Path $destination) | Out-Null
    Copy-Item -LiteralPath (Join-Path "$env:UNICOMP_ENTORNO/fuentes/qemu-lcgamboa" $file) -Destination $destination
}
git apply --directory=TestResults/correccion4/qemu-scl native/qemu-esp32/parches/0014-unicomp-i2c-scl.patch
python native/qemu-esp32/pruebas/probar-scl.py TestResults/correccion4/qemu-scl "$env:UNICOMP_ENTORNO\msys64\ucrt64\bin\gcc.exe" TestResults/correccion4/nativo-despues
```

### Corrección de la activación diferida del esclavo TWI (23-nov, revisión de `2aceb51`)

Los dos hallazgos medios de `codex-ucrevf9m-20261123-173717` compartían la raíz: `_slave` describía lo que ya veía el AVR y `_incomingSlave` adelantaba la transacción recibida del maestro. RESET conservaba la dirección futura, pero podía borrar solo el segundo estado; rechazar esa dirección tampoco invalidaba los datos anticipados.

**Arreglo:** se elimina `_incomingSlave`. Solo `_slave` determina si el AVR está direccionado; cambia cuando `Present` consume una dirección, un dato terminal o un STOP, o cuando el firmware reinicia/recupera el periférico. Los eventos se guardan en una `PriorityQueue` por ciclo y orden de llegada, estable para sellos iguales. RESET y TWEN descartan únicamente eventos ya transcurridos y conservan los futuros. La clasificación de un dato como recepción normal o llamada general se decide al consumirlo. Una dirección rechazada deja el estado sin direccionar; el consumidor descarta sus datos y STOP sin tocar TWDR ni generar TWINT y sigue programando la cola hasta la siguiente dirección. No se añade otro estado anticipado ni se cambia el bus o el módulo nativo.

**Reproducción previa:** `AvrTwiDeferredTests` usa `I2cBus` con `MasterWaits=false` y `MasterCanWait=null`. Los cuatro casos iniciales fallaron contra la implementación original (`TestResults/correccion5/antes.trx`):

- Dirección a 800 µs, RESET bajo de 400 a 500 µs y restauración de TWAR/TWCR: después de atender la dirección, el dato a 810 µs recibía NACK. Falla tanto con dirección 8 como con llamada general.
- Dirección 8 a 800 µs, dato `0x42` a 810 µs y STOP a 830 µs; TWAR cambia a dirección 9 a 400 µs. Al llegar la nueva dirección a 900 µs aparecía el dato viejo; si la nueva dirección ya estaba encolada, no se generaba su interrupción.

Los mismos cuatro casos pasan después del arreglo (`despues.trx`). Las comprobaciones finales exigen dato y STOP correctos tras RESET, ausencia de interrupciones y de datos residuales tras el rechazo, liberación de `Busy` y entrega de la transacción siguiente. Se añaden seis casos de cobertura: orden temporal frente al orden de inserción y estabilidad con sellos iguales en ATmega328P/ATmega2560, más fin de transmisión diferida con C0/C8 sin STOP espurio.

**Validación final:** los builds de la solución con analizadores, `-warnaserror`, `--no-restore`, `-m:2`, `-nr:false` y `UseSharedCompilation=false` terminan con **0 advertencias y 0 errores** (`TestResults/correccion5/build.log`, 6 min 21,82 s; `build-final.log`, 2 min 2,98 s tras corregir la prueba del Mega). El filtro `Avr|Esp32|Estacion|QemuScl` de Core pasa **421/421**, cero fallos y cero omitidos (`core-final.trx`), incluidos los diez casos nuevos. La primera corrida del filtro queda en `core-vector-inicial.trx`: 419 superados y dos fallos de la comprobación nueva del Mega, que consultaba el vector del Uno; corregida para comprobar el vector 39.

App termina en 29 min 22 s con **30/31 superados**, un fallo y cero omitidos (`app-final.trx`). Pasan los cuatro casos QEMU/SCL (ambos órdenes de micros y cuantos de 100 µs/1 ms), y F1.4 y el diagnóstico sin pull-ups con `modulo` y `modulo-scl` (otros cuatro casos). El único fallo es `Diez_corridas_con_tramos_distintos_dan_la_misma_traza`: después de cinco corridas idénticas, el siguiente ESP32 no arranca dentro de 30 s (`StartFailed`, el mismo tipo de timeout registrado en la tanda anterior). Su repetición aislada pasa **1/1** en 6 min 52 s (`app-determinismo.trx`): las diez corridas conservan la misma huella M2W, 454 llamadas, 256 conversiones ADC, 827 bytes de serie y 497142120 instrucciones. No se cambia el timeout ni se modifica esa prueba.

**Resultado por caso único, tomando su última ejecución: 421 Core + 31 App = 452 superados, cero fallos pendientes y cero omitidos.** `validacion.json` conserva el cómputo y las corridas usadas. Se conserva el fallo inicial de App: el total por caso **no representa una única corrida conjunta de App completamente satisfactoria**. No se repiten los otros 30 casos que ya pasaron.

Se mantienen las variables de entorno de la tanda anterior: `UNICOMP_ENTORNO` apunta al `.entorno` de este worktree, `DOTNET_PROCESSOR_COUNT=2`, TEMP/TMP en `D:\tmp-integracion\codex-f9`, `UNICOMP_MODULO_ESP32` en `qemu-esp32/modulo-scl` y `UNICOMP_ARDUINO_DATA=D:\Aplicaciones\datos-C\Local\Arduino15`. Órdenes finales, con las variables .NET definidas arriba y las pruebas en secuencia:

```powershell
& "$env:DOTNET_ROOT\dotnet.exe" build Unicomp.slnx --no-restore -m:2 -nr:false -warnaserror -p:UseSharedCompilation=false '-flp:logfile=TestResults/correccion5/build-final.log;verbosity=normal'
$filter = 'FullyQualifiedName~Avr|FullyQualifiedName~Esp32|FullyQualifiedName~Estacion|FullyQualifiedName~QemuScl'
& "$env:DOTNET_ROOT\dotnet.exe" test tests/Unicomp.Core.Tests --no-build --no-restore -m:2 -nr:false --filter $filter --logger 'trx;LogFileName=core-final.trx' --results-directory TestResults/correccion5
& "$env:DOTNET_ROOT\dotnet.exe" test tests/Unicomp.App.Tests --no-build --no-restore -m:2 -nr:false --filter $filter --logger 'trx;LogFileName=app-final.trx' --results-directory TestResults/correccion5
& "$env:DOTNET_ROOT\dotnet.exe" test tests/Unicomp.App.Tests --no-build --no-restore -m:2 -nr:false --filter 'FullyQualifiedName~Diez_corridas_con_tramos_distintos_dan_la_misma_traza' --logger 'trx;LogFileName=app-determinismo.trx' --results-directory TestResults/correccion5
```

**Alcance:** se conserva la limitación del maestro sin espera: devuelve ACK provisional y, en lectura, el TWDR disponible al hacer la llamada; el firmware recibe los eventos según el estado consumido en orden temporal. No se ejecuta la suite completa, la autoprueba gráfica ni publicación AOT. Sin descargas, cambios de rama ni commits; Claude revisa y confirma.

**Cierre:** `git diff --check` pasa. La rama sigue en `codex/ucf9j`, HEAD `2aceb518d322d3defd71be109f20107eb6d9ce96`. Solo se modifican `AvrTwi.cs`, esta sección y el nuevo `AvrTwiDeferredTests.cs`, además de las evidencias ignoradas en `TestResults/correccion5`. Se conservan los directorios sin versionar que ya existían (`.entorno-parcial/` y `native/qemu-esp32/evidencia-f9/`). No quedan procesos propios de compilación, pruebas, QEMU ni Arduino en segundo plano. Sin push, merge ni rebase.

### F9, unión con F10 y simavr como oráculo (23-nov, `codex/ucf9j`)

**Unión de `main` (quinta tanda de F10) en `codex/ucf9j`.** Conflictos en `RpI2c`, `Rp2040Mcu`, `LiveSimulation` y, sin marcar, `IMcuEngine` (los dos lados habían añadido `I2cTargets`, uno como `IEnumerable` y otro como `IReadOnlyList`). Se queda con los dos: en `RpI2c.Address`, la comprobación por sonda y el `Post` diferido de F9 con el vaciado de TX (`ABRT_SLVFLUSH_TXFIFO`) de F10 dentro del mismo `Post`; en `Rp2040Mcu`, un esclavo I²C y uno SPI por controlador (F10); en `LiveSimulation`, los `SpiTargets` de F10 y el maestro que espera según su familia o según el módulo (`MasterCanWait` con `SupportsI2cStretch`, el `modulo-scl` del ESP32). Un choque de criterio: F10 había quitado al STM32 de los maestros que esperan (su puente leía el «espera» como dato), pero el puente de Renode de F9 deja el byte pendiente y lo reintenta; `McuFamily.I2cMasterWaits` incluye ahora el STM32 (`I2cCrossFamilyTests`, con el STM32 maestro y un AVR o un RP2040 esclavos, en verde) y la prueba de F10 que pedía lo contrario se cambia a `Quien_espera_al_esclavo_que_estira_SCL`.

**simavr como oráculo** (el «Terminado cuando» de F9; autorizado por Daniel). `run_avr` de simavr (commit 13d4ed3, GPLv3, compilado en `.entorno\simavr`; solo pruebas, ni se enlaza ni se redistribuye: `legal.md`, `LICENCIAS.md`) corre el mismo ELF de arduino-cli que nuestro AVR, y `AvrSimavrTests` compara la traza del pin (el VCD de simavr con `-at PIN=portpin@B5`), la UART (lo que simavr imprime, con «.» por cada carácter de control) y los tiempos. Los sketches acaban con `cli(); sleep_cpu();` para que simavr termine solo; la entrada analógica va por un VCD de entrada (`adc0_0`, en mV). Si falta `run_avr` o arduino-cli, se omiten con su motivo.
- **Sin interrupciones, idénticos al ciclo** (Uno y Mega, esperas con `__builtin_avr_delay_cycles` y `cli`): el núcleo cuenta instrucción a instrucción lo mismo que simavr.
- **Blink y el puerto serie** (Uno y Mega): los 10 flancos de D13 y «hola desde el AVR» y `millis()` = 74, iguales. **AnalogReadSerial** con la referencia interna de 1,1 V y A0 a 0,5 V: 465 en los dos. **Servo** (D9 a 0°, 90° y 180°): los 17 flancos, iguales.
- **Una diferencia, y es de simavr:** con interrupciones nuestro reloj va unos ciclos por delante (hasta ~10 µs a los 70 ms de Blink). simavr entra en el vector sin contar ciclos (`avr_service_interrupts` no suma nada), y la hoja pide cuatro («The interrupt execution response for all the enabled AVR interrupts is four clock cycles minimum»; cinco en el 2560, con el PC de 3 bytes), que es lo que hace el nuestro. Las comparaciones con interrupciones llevan ese margen (0,3 µs por ms, por el Timer0 de `millis` cada 1,024 ms).
- **Wire con el AHT20, no:** `run_avr` no trae dispositivos I²C (haría falta una placa de simavr en C con el sensor); el I²C se sigue contrastando con la hoja y con las pruebas entre micros.

## Resultado de F10 (RP2040): hecha el 23-nov en `ronda/f10`

Las decisiones del diseño se tomaron sin preguntar; las desviaciones van abajo con su motivo. **Sin rp2040js** (no estaba autorizado descargarlo): el oráculo es la hoja de datos del RP2040 (citada por sección en cada clase de `Unicomp.Core.Rp2040`) y lo que el programa dice que tiene que salir, como hizo F9 con simavr.

**Hecho:**

- **Núcleo Cortex-M0+ doble propio en C#** (`CortexM0`): todas las instrucciones Thumb de ARMv6-M (DDI 0419, A6) con los ciclos de la tabla 3-1 de DDI 0484, NZCV, MSP/PSP, CONTROL y PRIMASK, las excepciones con su apilado de 8 palabras y su vuelta por EXC_RETURN (NMI, HardFault, SVCall, PendSV, SysTick y las 32 IRQ del NVIC por nivel, con sus cuatro prioridades), WFI, WFE y SEV entre núcleos, el SysTick, el NVIC y el SCB del PPB, y los fallos de la placa (acceso desalineado, instrucción indefinida, salto sin bit Thumb, HardFault dentro de otro → LOCKUP). El chip (`Rp2040Chip`) corre los dos núcleos por tramos de 64 ciclos a clk_sys (que sale de los PLL y los divisores de CLOCKS), el tiempo en ps y los periféricos por eventos; con los dos núcleos dormidos el reloj salta al siguiente evento.
- **Arranque fiel y sencillo:** una **bootrom mínima propia** (`Rp2040Rom`, §2.8) con la cabecera «Mu» de la versión 3 (el B2), las tablas de funciones y datos y `rom_table_lookup`; su código lo atiende el emulador: bits, memset/memcpy, la flash (`connect_internal_flash` … `flash_range_erase`/`program` con los tiempos típicos de la W25Q16JV) y las tablas de coma flotante simple y doble con la semántica de la hoja (§2.8.3.2: desnormales a cero, a entero hacia −∞ y saturando, fsin con el coseno en r1). Al reiniciar copia el **boot2 de la flash** a 0x20041F00 y lo llama con LR = 0 (la pila en lo alto de SRAM4), como la bootrom de verdad; el SSI de la flash entiende lo que piden el boot2 y `flash_do_cmd` (05h, 35h con QE, 9Fh, 4Bh, 03h). El núcleo 1 espera en la «ROM» la secuencia 0, 0, 1, VTOR, SP, entrada (§2.8.2) y PSM lo reinicia. `watchdog_reboot` con su número mágico en SCRATCH4–7, AIRCR y el pin RUN reinician.
- **Periféricos:** SIO (GPIO, buzones, 32 cerrojos, divisor, interpoladores), IO_BANK0 y PADS_BANK0 (funciones, anulaciones, interrupciones por nivel y flanco hacia cada núcleo), temporizador de 1 µs con sus alarmas, ADC con el sensor de temperatura (§4.9), PWM (descriptor al MNA), UART PL011 ×2, SPI PL022 ×2, I²C DW ×2 (§4.3: TX_EMPTY_CTRL, TX_ABRT con su causa, STOP_DET), DMA con sus DREQ, RTC, perro guardián, RESETS, PSM, XOSC, ROSC, PLL ×2, CLOCKS con FC0, VREG, SYSINFO (RP2040 B2) y los dos **PIO** (capítulo 3: las nueve instrucciones, side-set opcional y a PINDIRS, autopush/autopull, FIFO unidas, IRQ, EXEC). Lo que el programa toca y no está emulado avisa una vez.
- **USB CDC para el REPL:** el controlador en modo dispositivo (§4.1, DPRAM y control de búferes con doble búfer, SIE_STATUS, BUFF_STATUS, SOF y EP_ABORT) con un **anfitrión dentro** que hace lo del PC: reinicio del bus al ver el pull-up, enumeración, configuración, SET_LINE_CODING a 115200 y DTR, y después el ida y vuelta del endpoint de datos. El monitor serie ve el USB como UART 0 y las UART0/UART1 como 1 y 2.
- **I²C por software de MicroPython:** `I2C.scan()` hace las escrituras de longitud 0 moviendo SDA y SCL por el SIO (`machine_i2c.c` del puerto rp2); un decodificador (`RpSoftI2c`) las convierte en las mismas llamadas de I²C y contesta el ACK, así que el escaneo encuentra los dispositivos del montaje.
- **PIO sin un evento por ciclo:** un JMP X--/Y-- a sí mismo y los bucles de cuenta puros (los del Servo de Arduino-Pico) se saltan de una vez; si alguien mira la máquina a mitad, se repite desde la foto (son deterministas).
- **Carga:** UF2 (familia 0xE48BFF56), ELF (PT_LOAD por dirección física) y el binario de la flash (`Rp2040Image`); las imágenes de SRAM (`no_flash`) arrancan desde su tabla de vectores.
- **La frontera** (`McuFamily.Rp2040`): GP0–GP29 = 0–29, 3V3 y RUN, el ADC en las filas 0–3 y ADC_VREF en la 4, USB nativo (sin puente en pines), pull-down e IE al arrancar; I2C0/I2C1 con las señales de I2CEXT0/1 y UART0/UART1 con las de U1/U2 del ESP32, así `I2cBus` y la UART del montaje valen sin cambios; 1-Wire y CS de SPI por llamadas como en el AVR.
- **`Rp2040Mcu : IMcuEngine`** en proceso, síncrono en `Await` como el AVR; con `PersistFlash` la flash (el sistema de archivos de MicroPython) se guarda en la copia del micro al cerrarlo y el siguiente rearmado la lee.
- **gdbstub** (`Rp2040GdbStub`) para `arm-none-eabi-gdb` de pqt-gcc (núcleo rp2040:rp2040): descripción del perfil M por qXfer, parar al conectar, puntos de parada en los dos núcleos, pasos, Ctrl+C y por pin; `ArmGdb` lo busca en Arduino15 o `UNICOMP_ARM_GDB` y **Depurar** (F5) lo usa con la Pico. **Panel Periféricos** con `build\perifericos-rp2040.json` (21 periféricos y 967 registros sacados del `RP2040.svd` del pico-sdk por `build\generar-perifericos-rp2040.py`).
- **Placas Pico y Pico W** (`Placa_Pico`, `Placa_Pico_W`): `build\modelar-placas-rp2040.py` las modela con los helpers (plano de la hoja de la placa, §2.1: 51 × 21 mm, dos filas de 20 a 0,1 in y 17,78 mm) en `D:\cosas uni\Modelado 3D\componentes\micros` con sus dos vistas y las añade a `INDICE.json` sin tocar lo demás (202 → 204, copia del índice anterior guardada); la exportación completa da 244 componentes y `revisar-biblioteca` limpio. Su tarjeta (motor `rp2040`, ADC de 12 bits, LED en GP25) y su modelo eléctrico (3,3 V, 12 mA por pin) van en `electrico.json`. De paso se arregló un fallo de F9: los alias por número de los pines de los AVR eran el carácter 1 y no «\1».
- **App:** FQBN `rp2040:rp2040:rpipico`/`rpipicow`, el UF2 en la caché, el anfitrión abre el RP2040 en el proceso (el UF2 desempaquetado en la flash), MicroPython para la Pico en el gestor de placas (SHA-256 fijado) y su plantilla con `Pin(25)`, la placa en la lista de la pestaña Código y los avisos del código con «GP26». Autoprueba: líneas **`rp2040`** y **`rp2040-depurador`**.
- **Ejemplos** en `guias\firmware\f10_*` (Blink, AnalogReadSerial, Wire con el AHT20, Servo y parpadeo por PIO; MicroPython con Pin, ADC, I2C y PIO), dos con su guía de montaje, cada uno con su prueba. Guía `docs\guia\rp2040.md`; licencias en `legal.md` y `LICENCIAS.md`.

**Criterio de terminado** (el oráculo, la hoja y el programa):

| Qué | Cómo se mide | Resultado |
|---|---|---|
| MicroPython da su REPL | el UF2 oficial arranca por su boot2, el anfitrión abre el CDC y se teclea | banner «MicroPython v1.29.0 … Raspberry Pi Pico with RP2040» y `print(1+1)` → `2`; REPL a los 0,12 s simulados (0,3 M instrucciones) |
| `machine.Pin(25)` enciende el LED | PIN_STATE de GP25 y los pads | GP25 en salida a 1 (también con la Pico contra el MNA) |
| Archivos del micro | `ReplFiles` por el REPL en crudo | 200 líneas suben, se listan con su tamaño, bajan iguales y se borran; tras rearmar, el `main.py` sigue en la flash |
| Parpadeo por PIO (MicroPython) | flancos de GP25, y del LED de GP15 en el montaje | 80,000 ms exactos entre flancos (5 instrucciones de 32 ciclos a 2000 Hz; 125 MHz/2000 es exacto) |
| Parpadeo por PIO (Arduino-Pico, `blink.pio`) | flancos de GP25 | 250,000 ms exactos (clk_sys/4 a 200 MHz) |
| Blink de Arduino-Pico | flancos de GP25 y la corriente del LED de GP15 en el MNA | 1000,000–1000,001 ms; LED a 5,5 mA (3,3 V, 220 Ω, pad de 4 mA) cada 2,000 s |
| AnalogReadSerial | divisor 10 k/10 k desde 3V3 en GP26 | 1,65 V → 2048 → 512 a 10 bits, en todas las líneas del USB |
| Wire con el AHT20 | el AHT20 de descriptor en GP4/GP5 y uno de mentira por las llamadas | secuencia `W38 BE 08 00 P W38 AC 33 00 P R38 r×7 P`, 80–81 ms entre orden y lectura, «62.50 31.25» sin avisos |
| Servo (por PIO) | flancos de GP15 | un pulso cada 20,0 ms; 1000 µs a 0° y 2000 µs a 180° (lo que da Servo.h de Arduino-Pico sin calibrar) |
| Dos núcleos | `setup1`/`loop1` y `_thread` | GP16 cada 100 ms y GP17 cada 30 ms a la vez; el hilo de MicroPython corre en el núcleo 1 |
| Depurar con gdb | `arm-none-eabi-gdb` con el sketch a -Og | para en la línea del .ino con su condición, mundo quieto, la variable, el paso (con -Og el guardado puede caer en el segundo) y para por pin al subir GP16 |

**Velocidad** (equipo cargado con otra tanda; pruebas en Release): con el núcleo durmiendo en `delay()`, Blink a **×110 del tiempo real** y el parpadeo por PIO a ×130; un `loop()` que no duerme, unos 25–30 M instrucciones/s (×0,25–0,35 a 200 MHz). En Debug, de 3 a 7 M instrucciones/s. En la app AOT, la Pico con su montaje y el MNA corre a ×9 del tiempo real (línea `rp2040` de la autoprueba).

**Pruebas nuevas:** Core: `Rp2040CpuTests` (6: banderas, SVC, HardFault, SIO, alarma, PIO), `Rp2040MicroPythonTests` (1), `Rp2040MicroPythonPerifericosTests` (6: Pin, ADC, I²C con scan, PIO, archivos; PWM, Timer, `_thread` y UART), `Rp2040SketchTests` (7), `Rp2040CosimTests` (7, con el MNA y el DS18B20 por 1-Wire), `Rp2040GdbStubTests` (1), `Rp2040EjemplosTests` (2); App: `Rp2040MicroTests` (4). Las de arduino-cli o MicroPython se omiten sin ellos (`ArduinoPicoFact`, `MicroPythonPicoFact`).

**Desviaciones y pendientes:**

- **Sin rp2040js** como oráculo (no autorizado): las trazas se contrastan con la hoja y el programa.
- **La bootrom no es la de Raspberry Pi:** sus funciones se atienden en C#. Saltar a la ROM fuera de las tablas bloquea la CPU con su aviso; `reset_usb_boot` deja la placa parada (no hay modo BOOTSEL por USB).
- **El LED de la placa en el 3D** (segunda tanda): se enciende con su pin en todas las familias (GP25 de la Pico, D13 del Uno, el Nano y la Mega, G2 del NodeMCU-32S y del DevKit de 30 pines), aunque GP25 no salga a la placa: se pinta encima la malla del LED del modelo (`…_LED_L`, `…_LED_GP25`, `LED_GPIO2`), emisiva. Los modelos del Nano y la Mega no tenían el LED «L» y se les añadió (`build\modelar-placas-avr.py`; en la biblioteca solo cambian esos dos `.blend` y sus vistas, el `INDICE.json` queda igual). Las tomas grabadas de la animación lo guardan y lo repiten desde la sexta tanda (formato 3 de la toma).
- **Pico W** (cuarta tanda): su CYW43439 se emula por el bus gSPI (ver «Cuarta tanda»): el LED de la placa (WL_GPIO0) se enciende con `LED_BUILTIN`, también en el montaje y en el 3D, y el Wi-Fi arranca en un aire sin redes. El editor avisa al usar `WiFi.begin` (no conecta) y, en MicroPython, `network`/`Pin("LED")`: el MicroPython de la Pico W (RPI_PICO_W) no está en el gestor de placas.
- **Bloques:** desde la cuarta tanda no queda ninguno sin emular de los que estaban en esta lista (DORMANT, el sniffer del DMA, SPI e I²C esclavos, los formatos TI y Microwire, CTS/RTS, la caché de XIP y las alarmas del RTC). Lo que sigue siendo una simplificación: los accesos a los periféricos cuestan lo mismo que la SRAM (el puente APB y la contienda del bus no añaden esperas) y un reinicio del maestro I²C llega al esclavo RP2040 como STOP_DET.
- **Los stubs de Jedi** son los del ESP32 (`micropython-esp32-stubs`) más un `rp2.pyi` escrito a mano en la segunda tanda (`src\Unicomp.App\Assets\stubs-rp2`, sale a `stubs\rp2` junto al programa y va detrás en `PYTHONPATH`): `rp2.PIO` con sus constantes, `StateMachine`, `asm_pio`, `asm_pio_encode`, `Flash`, `DMA`, `bootsel_button` y `country`. Las instrucciones del ensamblador de PIO dentro de `@asm_pio` (`set`, `jmp`, `wrap_target`…) no se completan.

### Revisión de F10 (23-nov, revisión de lectura independiente, 17 hallazgos)

La hizo un agente de Claude aparte (la Cuadrilla no se usó en esta ronda), sin ver estas notas, contra ARMv6-M, la hoja del RP2040 y el pico-sdk. Los 17 son reales; cada uno tiene su prueba en `Rp2040RevisionTests` (escritas con el arreglo ya hecho: no se vieron fallar antes).

| # | Hallazgo | Gravedad | Qué se hizo |
|---|---|---|---|
| 1 | El SysTick de un núcleo dormido, apagado o bloqueado se rearmaba en el mismo instante: el reloj quedaba dando vueltas | alta | se cuenta desde el reloj de ahora |
| 2 | FDEBUG no ponía TXSTALL ni RXSTALL (SdFat por PIO y los Wiznet esperan por ellos) | alta | se ponen al pararse por la FIFO |
| 3 | Dos fallos en la misma instrucción (LDM, POP {pc}) bloqueaban en vez de dar HardFault | media | solo bloquea un fallo dentro del HardFault o del NMI (B1.5.15) |
| 4 | Reiniciar el núcleo 1 por la PSM no lo reiniciaba (bloqueado, IPSR, NVIC) | media | `ClearState` al apagarlo y al soltarlo |
| 5 | Tras un reinicio las líneas de IRQ quedaban altas y la interrupción no volvía a saltar | media | `IrqLevels = 0` en cada núcleo |
| 6 | Un reinicio tiraba los eventos que había puesto el mundo (entradas, 1-Wire, depurador) | media | ya no se vacía la cola: cada periférico cancela los suyos |
| 7 | La UART por DMA se paraba al llenarse su FIFO | media | al sacar un byte se mira otra vez el DREQ |
| 8 | Sin DREQ del PWM y los temporizadores del DMA daban todas las transferencias de golpe | media | DREQ de vuelta del PWM y ritmo X/Y·clk_sys con su evento |
| 9 | Escribir memoria desde gdb tocaba la cola de eventos y las salidas desde otro hilo | media | el cerrojo del chip (`Sync`) en el gdbstub y en lo que entra del mundo |
| 10 | El interpolador: CROSS_RESULT y BLEND fuera de la hoja y `Math.Clamp` que lanzaba con BASE0 > BASE1 | media | por carril en POP, BLEND y CLAMP de §2.3.1.6, sin lanzar |
| 11 | El SysTick con RVR = 0 saltaba en cada ciclo; escribir RVR no lo rearmaba | baja-media | RVR = 0 lo para (B3.3.1) y escribirlo rearma |
| 12 | INTR del PWM solo marcaba la vuelta con la IRQ encendida | baja-media | INTR es el crudo: las vueltas se cuentan al leer |
| 13 | Buscar instrucciones en la E/S, el SIO o el PPB las leía (con efectos) y las ejecutaba | baja-media | zonas XN: UDF y HardFault |
| 14 | Un SVC que no podía tomarse quedaba pendiente | baja | sube a HardFault (B1.5.12) |
| 15 | Un paso del depurador sobre un BKPT daba HardFault | baja | para sin ejecutarlo |
| 16 | Leer el SSI o el CSR del SysTick desde gdb tenía efectos | baja | lectura sin efectos (`Peek`, `PeekCsr`) |
| 17 | Escribir con la FIFO TX llena de la UART ponía OERIS | baja | el dato se pierde sin bandera |

**Cierre de F10 (23-nov):** `dotnet build Unicomp.slnx -warnaserror` sin advertencias. Suite completa antes de la revisión (`build\probar.ps1`): Core 3073 superadas y 1 omitida a propósito; App 575 superadas y 1 omitida (la placa real de MicroPython). Tras los arreglos de la revisión: Core 3088 superadas y 1 omitida; las 4 de `Rp2040MicroTests` de la App en verde. `build\app.ps1 -Autoprueba` en verde con todas sus líneas; las nuevas: «rp2040: Pico compilada y cargada con Ctrl+R en 23.5 s; GP26 = 1.650 V → 512 en 29 líneas por el USB; LED de GP15 cambió 5 veces cada 0,5 s; 1.3 M instrucciones, ×9.03 del tiempo real con el MNA; MicroPython en la Pico: REPL a los 1.1 s del clic, print(1+1) = 2 y machine.Pin(25) enciende el LED de la placa; parpadeo por PIO del LED de GP15 cada 80.0 ms (13 cambios en 1 s)» y «rp2040-depurador: F5 con arm-none-eabi-gdb, parado en loop (autoprueba_rp2040.ino:5) a los 1.0 s con lecturas = 8; mundo quieto en t = 0.806048 s; 1 paso(s) hasta la línea 6 con lecturas = 9».

**Pendiente de F10** (tras la séptima tanda): el tráfico de red, el modo AP y el Bluetooth del CYW43439; las esperas del bus APB.

### Segunda revisión de F10 (23-nov, Devin, 12 hallazgos)

Revisión de lectura con otro modelo (Devin, trabajo `devin-ucrevf10-20261123-031616`). Cada hallazgo aceptado tiene su prueba en `Rp2040Revision2Tests`, escrita antes del arreglo y vista fallar (la del RTC falló primero por la propia prueba, que dejaba el bloque en reinicio; se sacó de él como hace el SDK y siguió fallando hasta el arreglo). Se rechazan cuatro y una mitad del 11, con la cita.

| # | Hallazgo | Qué se hizo |
|---|---|---|
| 1 | Un STRB/STRH al NVIC (IPR) escribía en el carril 0 y borraba las otras tres prioridades | aceptado: las escrituras de 8 y 16 bits al PPB van a su carril; en ISER/ICER/ISPR/ICPR los demás carriles valen 0 (no cambian nada), en el resto se conserva lo que había |
| 2 | `MOV PC, Rm` debía hacer *interworking* y retorno de excepción | **rechazado:** ARMv6-M ARM, A6.7.40 MOV (registro): con d = 15 es `ALUWritePC`, que es `BranchWritePC` (ni bit T ni EXC_RETURN); el retorno de excepción solo lo dan BX, POP, LDM y LDR al PC (B1.5.8). Se queda como está |
| 3 | FORCE_MSB del interpolador debía ir a otros bits | **rechazado:** la hoja (§2.3.1.6, CTRL_LANE0 de SIO) y `sio.h` del pico-sdk: FORCE_MSB va con OR a los bits 29:28 del resultado del carril que ve el procesador, que es lo que hace |
| 4 | TXRIS de la UART debía estar alto con la FIFO vacía en reposo | **rechazado:** la UART es la PL011 (hoja §4.2.6, interrupciones): la de transmisión salta al pasar el nivel, y si la interrupción y la UART se encienden antes de escribir en la FIFO no se pone |
| 5 | Dos máquinas PIO en el mismo pin: «gana la de número más bajo» | aceptado en parte: §3.5.6 dice que en el mismo ciclo gana la de **número más alto**; ahora no depende del orden en que el emulador las corre (instante y máquina de la última escritura de cada pin). Entre ciclos distintos gana la última, como ya hacía |
| 6 | WFE con PRIMASK y una IRQ pendiente dormía hasta un SEV | aceptado: despierta como WFI (por una excepción que tendría prioridad aunque PRIMASK la enmascare) sin tomarla |
| 7 | Volver a encender el SysTick seguía desde el resto | aceptado: al poner ENABLE se carga RVR (B3.3.3) |
| 8 | RESETS no reiniciaba el RTC, SYSCFG, BUSCTRL, PADS_QSPI ni TBMAN | aceptado: los cinco vuelven a sus valores de reinicio |
| 9 | Faltaba FDEBUG.TXUNDER al hacer PULL noblock con la FIFO vacía | **rechazado:** el FDEBUG del RP2040 no tiene ese campo (`pio.h`: TXSTALL 27:24, TXOVER 19:16, RXUNDER 11:8, RXSTALL 3:0); PULL noblock con la FIFO vacía copia X a OSR sin bandera (§3.4.7) |
| 10 | Por encima de 0x4006FFFF el APB repetía los bloques de abajo (el DMA y gdb no pasan por la comprobación de fallo) | aceptado: ahí no hay nada (lee 0; la CPU sigue fallando) |
| 11 | EP_ABORT e INT_EP_CTRL del USB no hacían nada | aceptado EP_ABORT: el controlador no toca los búferes del endpoint abortado y ABORT_DONE lo dice. **Rechazado INT_EP_CTRL:** es del modo anfitrión (hoja §4.1.4, «Host only») y la Pico emulada es dispositivo |
| 12 | Deshabilitar el I²C a mitad de transacción dejaba el bus tomado | aceptado: el maestro manda su STOP y lo siguiente empieza con START |

**El REPL callado tras cargar MicroPython** (lo vio la autoprueba de E1 sobre `main` 244bcd6, dos veces, con el equipo cargado): no era el chip. `Rp2040SoftResetTests` muestra que Ctrl+C para el `main.py` de la plantilla a los 0, 5, 50, 400 y 1500 ms del reinicio en blando, pero un Ctrl+C que llega *durante* el reinicio se pierde (MicroPython vacía la entrada, como en la placa). La autoprueba mandaba uno solo y daba por bueno cualquier `>>> ` del monitor, también los de antes del reinicio; con el equipo cargado el reinicio tarda más en tiempo real y ese Ctrl+C caía dentro. Ahora lo repite cada segundo hasta que sale un prompt nuevo, como mpremote.

**Cierre de la segunda tanda (23-nov):** `main` (5c97412, con la quinta pasada de E1) unida en `ronda/f10`; `dotnet build Unicomp.slnx -warnaserror` sin advertencias; suites completas (`build\probar.ps1`) sobre la unión: Core 3129 superadas, 1 omitida a propósito y 1 fallo ajeno a F10 (CollabReviewTests.M7, de E1: «comentarios.json» bloqueado con el equipo cargado; pasa sola tres veces seguidas, 50 de 50) y App 578 superadas y 1 omitida (la placa real de MicroPython); antes de unir main, Core 3125 y App 577, todas en verde; `build\app.ps1 -Autoprueba` en verde sobre la unión, con «rp2040: … ×11.68 del tiempo real con el MNA; MicroPython en la Pico: REPL a los 1.2 s del clic, print(1+1) = 2 y machine.Pin(25) enciende el LED de la placa, también en el 3D; parpadeo por PIO del LED de GP15 cada 80.0 ms» y «rp2040-depurador: … parado en loop (autoprueba_rp2040.ino:5) … 1 paso(s) hasta la línea 6». Pruebas nuevas: `Rp2040Revision2Tests` (8), `Rp2040SoftResetTests` (1), `Rp2040PicoWTests` (2), `LedDePlacaTests` (6) en Core; en la App, el LED de la placa en `DeviceSceneTests` y `rp2` en `JediLanguageServerTests`.

### Tercera revisión de F10 (23-nov, ChatGPT, 16 hallazgos)

Revisión de lectura con ChatGPT (trabajo `codex-ucrevf10b-20261123-104629`), sobre lo que no vieron la revisión interna ni la de Devin. Los 16 son reales y se aceptan; cada uno tiene su prueba en `Rp2040Revision3Tests`, escrita antes del arreglo y vista fallar (las 16 fallaron por lo que dice el hallazgo). El orden de INTS (11) sale de los registros del pico-sdk: `TIMER_INTS` es «Interrupt status after masking & forcing» y `DMA_INTF0` dice que el forzado sigue «until INTF0 is cleared»; IRQ_QUIET (2) y el DREQ del ADC (3), de las descripciones de `DMA_CH0_CTRL_TRIG_IRQ_QUIET`, `ADC_FCS_DREQ_EN` y `ADC_FCS_THRESH`.

| # | Hallazgo | Qué se hizo |
|---|---|---|
| 1 | Disparar otra vez un canal DMA ocupado lo recargaba y copiaba fuera del bloque | un disparo a un canal ocupado no hace nada (§2.5.2) |
| 2 | Con IRQ_QUIET, el disparo nulo no levantaba la interrupción del fin de la cadena | el disparo nulo pone su bit de INTR (§2.5.2.3) |
| 3 | El DREQ del ADC no miraba DREQ_EN ni el umbral | DREQ = DREQ_EN y la FIFO en su umbral (§4.9.2.5) |
| 4 | El USB con doble búfer no alternaba: con solo el búfer 1 listo se atascaba, y tomaba los dos de una vez | cada endpoint y sentido alterna 0 y 1, un paquete y su BUFF_STATUS por búfer (§4.1.2.6.2); se reinicia con el bus |
| 5 | IN con autopush y la RX llena seguía (y dejaba la muestra en el ISR) | la instrucción espera sitio con el ISR ya desplazado y empuja al haberlo (§3.5.4.1) |
| 6 | Con autopull, PULL tiraba la palabra ya precargada | PULL no hace nada con el OSR lleno (§3.5.4.2) |
| 7 | En la misma instrucción, SET ganaba al side-set del mismo pin (y daba dos flancos) | el side-set va después: gana (§3.5.6); si la instrucción se para, sale al pararse |
| 8 | Una instrucción forzada parada no seguía con la máquina deshabilitada | la despierta lo que espera, como al programa (§3.5.7) |
| 9 | MOV EXEC y OUT EXEC esperaban su retardo | se ignora: la inyectada va en el ciclo siguiente (§3.4.5.2, §3.4.8.2) |
| 10 | Saltarse un bucle de cuenta largo lo recortaba a 2³¹ ciclos | los tics de una instrucción van en 64 bits |
| 11 | INTS era (INTR \| INTF) & INTE en todos los bloques | (INTR & INTE) \| INTF en el temporizador, el DMA, el PIO, el GPIO, el ADC, el PWM y el USB |
| 12 | El retorno de excepción no ponía el evento de WFE | lo pone (ARMv6-M B1.5.18) |
| 13 | Sin privilegio, CPS cambiaba PRIMASK y MRS leía MSP/PSP/PRIMASK | CPS no hace nada y esas lecturas dan 0 (B4.2.1, B4.2.2) |
| 14 | Volver con EPSR.T = 0 en el marco seguía ejecutando | HardFault con la instrucción de vuelta como retorno (B1.4.2) |
| 15 | gdb leía byte a byte los periféricos sin alinear y perdía los tres bytes altos | se lee la palabra alineada y se saca el byte |
| 16 | El PWM en fase correcta llegaba a TOP + 1 | cuenta 0…TOP y TOP…0 (§4.5.2.1) |

**Cierre de la tercera tanda (23-nov):** `main` (1c44b31, con F11, la novena tanda de F9 y E1) unida en `ronda/f10`, con su `dist\biblioteca` (246 piezas) y su `native\bin`; `build\probar.ps1` (compila con `-warnaserror` sin advertencias): Core 3203 superadas y 1 omitida a propósito, App 590 superadas y 1 omitida (la placa real de MicroPython); las 73 de `Rp2040` sin ninguna omitida. `build\app.ps1 -Autoprueba` en verde con todas sus líneas: «rp2040: … ×9.38 del tiempo real con el MNA; MicroPython en la Pico: REPL a los 1.3 s del clic … también en el 3D; parpadeo por PIO … cada 80.0 ms», «rp2040-depurador: … parado en loop (autoprueba_rp2040.ino:5) …», y las de F11: «stm32: Blue Pill compilada y cargada con Ctrl+R en 80.3 s (Renode arrancó en 8.7 s) …» y «stm32-depurador: F5 con arm-none-eabi-gdb contra el gdbstub de Renode, parado en loop (autoprueba_stm32.ino:13) …».

### Cuarta tanda de F10 (23-nov): lo que quedaba sin emular

Con la regla de Daniel (lo que se pueda hacer no va a pendientes), los bloques de la lista y el CYW43439 de la Pico W. Cada uno con su prueba vista fallar antes; el oráculo, la hoja del RP2040 (y los registros del pico-sdk) y, para el CYW43439, el cyw43-driver de Arduino-Pico (no hay hoja del chip y no se descarga nada).

| Bloque | Qué hace ahora | Pruebas |
|---|---|---|
| Alarmas del RTC (§4.8.5) | IRQ_SETUP_0/1 con sus campos encendidos; MATCH_ACTIVE sigue a MATCH_ENA (lo que espera `rtc_enable_alarm`); la IRQ está mientras casa el segundo (como dice el SDK) y se va al quitar MATCH_ENA | `Rp2040BloquesTests` |
| Sniffer del DMA (§2.5.5.4) | CRC-32 (y con los datos al revés), CRC-16-CCITT, paridad y suma de lo que pasa por el canal con SNIFF_EN; BSWAP, OUT_REV y OUT_INV. Comprobado con los CRC conocidos de «123456789» (0xCBF43926, 0x0376E6E7, 0x29B1) | `Rp2040BloquesTests` |
| CTS/RTS de la UART (§4.2.4.5) | con CTSEN no empieza ninguna trama con nCTS alto y cada cambio pone CTSRMIS; con RTSEN, nRTS sube al llegar la FIFO de recepción a su umbral | `Rp2040BloquesTests` |
| DORMANT (§2.11.5) | «coma» en XOSC.DORMANT o ROSC.DORMANT para los núcleos (tras el store) y el temporizador hasta un suceso de DORMANT_WAKE en un pin o la alarma del RTC; al despertar, «wake» | `Rp2040BloquesTests` |
| Caché de XIP (§2.6.3) | 16 KiB en dos vías de líneas de 8 bytes, alias 0x10–0x13, CTR_HIT/CTR_ACC, FLUSH (y `flash_flush_cache` de la ROM), ERR_BADWRITE, el flujo con su DREQ 37 y la caché como SRAM; un fallo cuesta la lectura de la línea por QSPI con el SSI como lo dejó el boot2 (orden, dirección, espera y datos por las líneas que haya, a BAUDR) | `Rp2040BloquesTests` |
| SPI esclavo y formatos (§4.4) | CR1.MS: el maestro (otro micro o el otro SPI del mismo chip) cambia cada byte por el de la FIFO de envío del esclavo, con RTRIS; TXRIS es de nivel desde el reinicio (si no, SPISlave no llenaba la FIFO a tiempo). TI: FSS bajo en reposo y el pulso alto de un bit; Microwire: la orden de 8 bits y la respuesta de DSS bits | `Rp2040EsclavosTests` |
| I²C esclavo (§4.3) | el bus del montaje encuentra al RP2040 esclavo como al AVR de F9: FIFO de recepción con FIRST_DATA_BYTE, RD_REQ que estira SCL hasta que el programa escribe, START_DET, STOP_DET, RX_DONE, llamada general. El RP2040 maestro ahora espera al esclavo que estira SCL y da NACK al último byte leído | `Rp2040EsclavosTests` |
| CYW43439 de la Pico W | ver abajo | `Rp2040PicoWTests`, `LedDePlacaTests` |

**El bus I²C buscaba GPIO21/22 en el RP2040.** Las pruebas de los esclavos sacaron un aviso falso («SDA (GP21) de U1 está a 0,00 V»): la primera transacción llega antes que los PIN_STATE de la corrida y el bus tomaba los pines del ESP32. Ahora el maestro RP2040 (el I²C y el I²C por software de MicroPython) dice sus pines en el inicio y el bus los usa; las pruebas comprueban que no hay avisos del bus.

**SPI entre micros.** No había nada (el AVR tampoco hace de esclavo SPI): `ISpiTarget` en `IMcuEngine`, y el puerto del maestro busca en cada byte un micro con su CS bajo y SCK y RX en sus redes. El CS lo da el pin que el maestro avisa por llamadas (los pines que van al CS posible de un esclavo se añaden a los de CS al armar la simulación) o el CSn del propio SPI del RP2040, que va en la llamada.

**El CYW43439** (`Cyw43439.cs`, con un agente aparte; integrado y revisado aquí). Escucha los pines de la radio (GP23 WL_REG_ON, GP24 DATA, GP25 CS, GP29 CLK, que ya no salen al montaje) y habla gSPI como lo espera el driver del PIO de pico-sdk: el modo de 16 bits del arranque (0xFEEDBEAD) y el de 32, la función 0 (registros del bus), la 1 (SDIO, ALP/HT, el backplane con la reset de los núcleos y la RAM donde se descargan unos 224 KiB de firmware, que se cuentan y se tiran) y la 2 (SDPCM: ioctls e iovars con su respuesta, créditos y eventos). WL_GPIO0 (iovar `gpioout`) es el LED: `LED_BUILTIN` de Arduino-Pico (`rpipicow`) lo enciende, el motor lo da como «WL_GPIO0» (número 30, sin pin en la placa) y el puerto y el 3D lo pintan (el modelo de la Pico W tiene ya su LED `…_LED_WL_GPIO0`). El Wi-Fi es un aire sin redes: `WiFi.begin` vuelve con el estado 4 (no conectado), `scanNetworks` da 0 y el programa sigue. Arduino-Pico distingue la Pico W por GP29 (bajo con WL_CS bajo), y así lo hace el motor. El arranque son unos 4 M pasos del PIO (el firmware va bit a bit): en Release, 3,5 s simulados en 4,7 s de pared; se probó encadenar las instrucciones del PIO que solo tocan los pines de la radio (2,2 s), pero rompía el arranque del driver y se dejó. *Shortcut* declarado: el escaneo y la unión acaban a los 300 ms fijos. Sin tráfico de red, modo AP ni Bluetooth. El MicroPython de la Pico W (RPI_PICO_W) no está en el gestor (no hay descarga autorizada): con el de la Pico no hay `network` y `Pin("LED")` mueve GP25, que en la Pico W es el CS de la radio; el editor lo avisa.

Las tarjetas de la Pico y la Pico W ya no dicen que esos bloques no se emulan (`notEmulated` de la Pico vacío; el de la Pico W, `wifi`, `ble` y `micropython-w`), y el LED de la Pico W es «WL_GPIO0».

**Cierre de la cuarta tanda (23-nov):** `main` (f804d7e) unida al empezar; `build\probar.ps1` (compila con `-warnaserror` sin advertencias): Core 3226 superadas, 1 omitida a propósito y 1 fallo ajeno a F10 (`CollabReviewTests6.A_save_that_finishes_while_reading_is_read_whole`, de E1, con el equipo cargado; las 67 de Collab pasan solas), App 594 superadas y 1 omitida (la placa real de MicroPython). `build\app.ps1 -Autoprueba` en verde con todas sus líneas: «rp2040: … ×5.72 del tiempo real con el MNA; MicroPython en la Pico: REPL a los 1.4 s del clic, … también en el 3D; parpadeo por PIO … cada 80.0 ms», «rp2040-depurador: … parado en loop (autoprueba_rp2040.ino:5) …», «stm32: Blue Pill compilada y cargada …» y «stm32-depurador: … parado en loop (autoprueba_stm32.ino:13) …». La primera autoprueba falló en `rp2040` por 1e-12: con las esperas de la caché de XIP el primer flanco del LED de GP15 llega unos 25 ms después (0,53 s) y la comprobación pedía menos de 0,53; ahora mira el primer flanco entre 0,5 y 0,6 s y el periodo (2,000 s de la primera a la quinta, ±10 ms).

### Quinta tanda de F10 (23-nov): revisión de ChatGPT de la cuarta (16 hallazgos)

Revisión de lectura con ChatGPT (trabajo `codex-ucrevf10e-20261123-170255`), contrastada con la hoja del RP2040 y los registros del pico-sdk (`xip.h`: la FIFO del flujo es de dos palabras y STREAM_CTR «decrements automatically as the stream progresses»; `i2c.h`: ABRT_SLVFLUSH_TXFIFO es el bit 13). Los 16 son reales; cada uno tiene su prueba en `Rp2040Revision4Tests`, vista fallar antes del arreglo (la del flujo al final de la flash, la 8, se vio fallar con el `RpXip` anterior repuesto un momento: la primera versión de la prueba tenía la flash a 0xFF y pasaba igual).

| # | Hallazgo | Qué se hizo |
|---|---|---|
| 1 (alta) | El «coma» de ROSC.DORMANT estaba en `RpScratch` (los bloques de relleno) y no en el ROSC | va en `RpRosc` (§2.17.8); BUSCTRL ya no duerme el chip |
| 2 (alta) | Un reinicio en DORMANT dejaba los núcleos parados | el reinicio sale de DORMANT (§2.13) y cada periférico deshace su parada |
| 3 (alta) | Con el suceso de despertar ya puesto (un nivel) se quedaba dormido | al entrar se mira DORMANT_WAKE_INTS y, si ya hay suceso, despierta en el acto (§2.11.5.2) |
| 4 | En DORMANT seguía el PIO y despertaba la alarma del RTC con reloj interno | el PIO se para con clk_sys; el RTC se para si clk_rtc es de un oscilador del chip y solo con un GPIN (reloj de fuera) sigue y despierta (§2.11.5.2) |
| 5 | LDR, los saltos y demás pisaban los ciclos de espera del fallo de la caché al buscarlos | la espera va al núcleo aparte de lo que cuesta la instrucción (§2.6.3.1) |
| 6 (alta) | XIP_AUX (0x50400000) no estaba: el DMA del ejemplo de §2.6.3.4 copiaba ceros | XIP_AUX lee la FIFO del flujo |
| 7 | STREAM_CTR bajaba al leer la FIFO y no había FIFO | el flujo trae palabras a una FIFO de dos mientras le quedan; STREAM_CTR baja al traer, 0 lo para y lo traído se queda; FIFO_FULL y FIFO_EMPTY (§2.6.3.4) |
| 8 | El flujo daba la vuelta a la flash con el módulo de su tamaño menos 3 | el mismo módulo que las lecturas |
| 9 | La caché guardaba etiquetas y no datos | cada línea guarda sus 8 bytes: lo cacheado se lee de la caché hasta un FLUSH (§2.6.3.2); gdb, al escribir la flash, quita la línea |
| 10 | Lo que sobró en la FIFO de envío del I²C esclavo salía en la lectura siguiente | se tira al empezar la lectura con TX_ABRT y ABRT_SLVFLUSH_TXFIFO (§4.3.10.1.2) |
| 11 | El STM32 de Renode maestro leía el «espera» del bus como dato | como el ESP32 de QEMU, no sabe esperar a mitad de una llamada: su bus no le devuelve «espera» (`McuFamily.I2cMasterWaits`); el esclavo da lo que tenga. *Al unir F9 (23-nov):* el puente de Renode de F9 deja el byte pendiente y lo reintenta, así que el STM32 sí espera y `I2cMasterWaits` lo incluye (`I2cCrossFamilyTests`) |
| 12 | Con los dos I2C (o los dos SPI) de una Pico como esclavos, uno quedaba escondido | el motor da un esclavo por controlador (`IMcuEngine.I2cTargets`, `SpiTargets`), cada uno en sus pines |
| 13 | El SPI entre micros daba por conectados dos pines que no existen (−1 y −1) | SCK y el dato tienen que estar en una red de verdad |
| 14 | Microwire no llevaba su CSn en la llamada | lo lleva (FSS bajo durante la trama, §4.4.3.13); en TI no, que es un pulso |
| 15 | Con CRC-16, OUT_REV y OUT_INV se quedaban en 16 bits | van sobre los 32 bits del registro (§2.5.7) |
| 16 | La alarma semanal miraba el día de la semana del calendario | el RTC lleva el DOTW que cargó el programa y lo cuenta día a día (§4.8.3) |

**Cierre de la quinta tanda (23-nov):** `main` (55735f9) unida al empezar; `build\probar.ps1` (compila con `-warnaserror` sin advertencias): Core 3242 superadas, 1 omitida a propósito y 1 fallo ajeno a F10, el intermitente de E1 (`CollabReviewTests6.A_save_that_finishes_while_reading_is_read_whole`, con el equipo cargado por otras tandas); App 594 superadas y 1 omitida (la placa real de MicroPython); los grupos Rp2040 y Cosim, 206 de 206. `build\app.ps1 -Autoprueba` en verde con todas sus líneas: «rp2040: … ×6.48 del tiempo real con el MNA; MicroPython en la Pico: REPL a los 1.3 s …», «rp2040-depurador: … parado en loop (autoprueba_rp2040.ino:5) …», «stm32: Blue Pill compilada y cargada …» y «stm32-depurador: … parado en loop (autoprueba_stm32.ino:13) …».

### Sexta tanda de F10 (23-nov): el LED de la placa en las tomas grabadas

Las tomas de A2 (`SimulationTake`) guardan en cada estado qué placas tienen su LED encendido (`SimulationSnapshot.BoardLeds`: D13, GP25, G2 o el WL_GPIO0 de la Pico W, de todas las familias) y la reproducción lo devuelve igual, antes y después de escribir el archivo. El archivo pasa a la versión 3: una lista más de nombres (las placas) tras las de antes y, al final de cada estado, los índices de las que lucen; la versión 2 se sigue leyendo (sus estados vuelven sin LED de placa). Pruebas en `SimulationTakeReviewTests`: la de grabar y repetir se vio fallar antes del cambio; la de leer una toma de la versión 2 (escrita a mano, byte a byte) pasaba antes y sigue pasando.

**Cierre de la sexta tanda (23-nov):** `main` (8ff2bcb) unida al empezar; `build\probar.ps1` (compila con `-warnaserror` sin advertencias): Core 3263 superadas y 1 omitida a propósito, App 660 superadas y 1 omitida (la placa real de MicroPython), sin ningún fallo (esta vez tampoco el intermitente de Collab de E1). `build\app.ps1 -Autoprueba` en verde con todas sus líneas, `animacion`, `rp2040`, `rp2040-depurador`, `stm32` y `stm32-depurador` incluidas.

### Séptima tanda de F10 (23-nov): MicroPython en la Pico W y rp2040js como oráculo

Daniel autorizó las dos descargas que faltaban (en `.entorno`: `micropython\RPI_PICO_W-20260824-v1.29.0.uf2` y `rp2040js` 1.4.2, MIT, con Node 24).

**MicroPython en la Pico W.** El gestor de placas ofrece el UF2 de la Pico W (`FirmwareCatalog.RpiPicoW`, con el SHA-256 calculado sobre el archivo) y la Pico W lo usa (`MicroBench.Package`). El primer arranque se paraba con un «Hard assert» del pico-sdk antes del USB: sin símbolos, la pila llevó a un literal con `BUS_PRIORITY`/`BUS_PRIORITY_ACK`; BUSCTRL era un bloque de relleno y el ACK leía 0 (§2.1.5: se pone a 1 cuando la prioridad nueva rige). Ahora `RpBusCtrl` lo confirma (y guarda los contadores de rendimiento, que no cuentan). Con eso, `Pin("LED")` enciende el LED de la placa por el CYW43439 (en el montaje y en el 3D) y `network.WLAN(network.STA_IF)` contesta sin colgarse: `active(True)`, `scan()` da `[]`, `connect()` no conecta (`isconnected()` False, `status()` −2, sin red). El editor ya no avisa de `Pin("LED")`; el Wi-Fi sigue avisando de que el aire no tiene redes. Pruebas en `Rp2040MicroPythonPicoWTests` (vistas fallar: el catálogo sin el paquete y el arranque parado) y la autoprueba `rp2040` añade la Pico W con MicroPython cargada por Ctrl+R.

**rp2040js como oráculo** (`Rp2040OraculoRp2040jsTests`, con el arnés `Datos\rp2040js\oraculo.mjs` que Node corre como proceso; se omiten sin Node o sin rp2040js). El mismo binario en los dos emuladores, comparando la traza de pines y la serie. La bootrom oficial no está (ni se baja): rp2040js recibe la de Unicomp con cada trozo cambiado por `BKPT #n`, y el arnés atiende cada uno como `Rp2040Rom` (búsqueda, memset/memcpy, bits y flash; lo que no esté portado falla con su nombre); las funciones de la ROM son las nuestras a los dos lados y el oráculo no las comprueba, todo lo demás (núcleo, PIO, GPIO, temporizador, USB) es independiente.
- **Blink de Arduino-Pico** (GP15, 100 ms, con su contador por Serial): los 25 flancos con el mismo nivel y la serie idéntica; cada semiperiodo es 100 ms más el cuerpo del bucle (Unicomp 100,025–100,088 ms, rp2040js 100,009–100,037 ms), con 0,1 ms de tolerancia entre los dos. Sin la serie la diferencia baja de 1 µs.
- **Parpadeo por PIO** (GP25, clk_sys a 200 MHz): cada intervalo es exactamente 250,000000 ms en los dos; diferencia 0.
- **MicroPython `print('hola', 6*7)`** por el USB: del banner a `hola 42` y el prompt, igual.
Las diferencias que aparecieron son de rp2040js, no de Unicomp (no hubo que arreglar nada aquí): arranca clk_sys a 125 MHz y no del ROSC (§2.15, el arnés lo pone en el ROSC); no modela XIP, así que su primer flanco llega antes (lo que tardan las copias de crt0 por QSPI); da por acabada una transferencia IN del USB al armarla (§4.1.2.5: la acaba el anfitrión), lo que mueve unos 7,5 µs cada semiperiodo con Serial; y su PIO avanza en lotes por `setTimeout`, corre máquinas apagadas e ignora el retardo `[n]` y el divisor (el arnés lo avanza ciclo a ciclo y solo las encendidas; por eso el oráculo no comprueba retardos ni divisor). rp2040js no tiene el núcleo 1.

**Cierre de la séptima tanda (23-nov):** `main` (b280bde) unida al empezar; `build\probar.ps1` (compila con `-warnaserror` sin advertencias): Core 3269 superadas y 1 omitida a propósito, App 660 superadas y 1 omitida (la placa real de MicroPython), sin fallos; las tres del oráculo rp2040js corren (Node 24 y rp2040js en `.entorno`). `build\app.ps1 -Autoprueba` en verde con todas sus líneas; la de `rp2040` acaba con «MicroPython en la Pico W: Pin("LED") enciende el LED por el CYW43439 (en el montaje y en el 3D) y WLAN.scan() da [] a los 8.1 s de Ctrl+R».

## Resultado de F11 (STM32): hecha el 23-nov en `ronda/f11`

Las decisiones del diseño se tomaron sin preguntar; las desviaciones van abajo con su motivo. No se descargó nada: Renode 1.17.0 (carpeta portable) ya estaba en `.entorno\renode` y el núcleo `STMicroelectronics:stm32` 3.1.0 en Arduino15.

**Hecho:**

- **Renode como módulo de proceso** (`RenodeMcu : IMcuEngine`, `src\Unicomp.Core\Stm32`): un `renode.exe` por micro (sin GUI ni consola, `-P -1`), dentro del Job Object de la App, que arranca con un `.resc` generado en su carpeta de corrida (Renode no admite espacios en las rutas de sus órdenes: todo va relativo a esa carpeta). En vez de hablar por la consola de control (una orden por paso sería lenta) Renode carga **un puente propio en C#** (`native\renode\unicomp_puente.cs`, lo compila al cargarlo) que se conecta por TCP a Unicomp. **Paso cerrado:** Unicomp manda las entradas con su sello y «corre hasta T»; el puente parte la corrida en los sellos de las entradas (`RunFor`) y aplica cada una en su instante, así que el micro nunca se adelanta. El cuanto de Renode (`emulation SetGlobalQuantum`) queda en 100 µs: los sellos de las salidas no dependen de él (los flancos de Blink salen iguales con 10 µs y con 1 ms), solo la velocidad.
- **El puente** manda las fotos de los puertos (CRL/CRH/IDR/ODR y el MAPR del AFIO en el F1; MODER/OTYPER/PUPDR/IDR/ODR/AFRL/AFRH en el F4) en cada cambio de un pin y al final de cada corrida, las de los temporizadores (CR1, CCMR, CCER, PSC, ARR, CCR, BDTR) al final de cada corrida, los bytes de las USART con su baudio y las llamadas síncronas, que Unicomp contesta en el acto: **I²C** y **SPI** (las del layout 1.2, al `I2cBus` y a los dispositivos SPI del montaje) y **ADC** (la cuenta de 12 bits sale de la pista analógica en el instante de la conversión). Lo eléctrico lo decodifica Unicomp (`Stm32Pins`): modo, pull, drenador abierto, la función alternativa de cada pin (tabla 5 de la hoja del F103 con los remapeos del I2C1, la USART1 y el SPI1; tabla 9 del F401 por el número de AF) con la señal que reconoce la frontera, y el PWM de cada canal de temporizador (PWM 1 y 2, polaridad, MOE del TIM1, forzados).
- **Modelos propios en el puente**, porque Renode no los trae para estas placas o no hablan con el montaje: el RCC del F103 (cada ON con su RDY, SWS sigue a SW), el ADC (F1 y F4, conversión por software con su calibración y su resolución), el I²C v1 maestro (START/SB, ADDR leyendo SR1 y SR2, TxE/RxNE/BTF, ACK y POS para recibir 1, 2, 3 y más bytes como el HAL, STOP, AF con su interrupción de error) y el SPI v1 maestro (8 y 16 bits). Lo demás es de Renode: Cortex-M3/M4F, NVIC, SysTick, DWT, GPIO con EXTI por el AFIO (F1) o el SYSCFG (F4), USART, temporizadores y DMA.
- **Placas:** `blue_pill.repl` y `nucleo_f401re.repl` (de `stm32f103.repl` y `stm32f4.repl` de Renode, con los relojes del núcleo de Arduino: 72 y 84 MHz, temporizadores a esa frecuencia, sin el SVD que Renode bajaría de la red). **La frontera** (`McuFamily.Stm32F1`, `Stm32F4`): pines por puerto (PA0–PD15 = 0–63), 3V3 y RESET, el ADC en sus filas y VDDA al final; la UART 0 del monitor es Serial (USART1 en PA9/PA10 de la Blue Pill, USART2 en PA2/PA3 de la Nucleo, el ST-LINK), y las otras dos USART son la 1 y la 2.
- **Catálogo:** `Placa_Blue_Pill` y `Placa_Nucleo_F401RE`, modeladas por `build\modelar-placas-stm32.py` (un subagente) en `D:\cosas uni\Modelado 3D\componentes\micros` con sus vistas (INDICE.json 204 → 206 sin tocar lo demás; copia `INDICE.json.2026-11-23-f11.bak`); exportación completa 246 piezas y `revisar-biblioteca` limpio. Sus tarjetas en `electrico.json` (motor `stm32`, ADC de 12 bits, los pines FT a 5,5 V y los analógicos a 3,6 V, 25 mA por pin, el LED de PC13 que se enciende con 0: campo nuevo `builtinLedActiveLow`). La cabecera SWD de la Blue Pill no cuenta para la huella de la protoboard (`footprintSkip` en `electrico.json`, que lee la exportación); una primera versión que quitaba todos los pines hacia arriba cambiaba la huella de los headers machos y la autoprueba de la estación lo cazó. Para las pruebas, `tests\Unicomp.Core.Tests\Datos\catalogo-f11.json`.
- **App:** FQBN `GenF1:pnum=BLUEPILL_F103C8,dbg=enable_sym` y `Nucleo_64:pnum=NUCLEO_F401RE,dbg=enable_sym` (con los símbolos, para depurar sin recompilar), la imagen es el ELF, el anfitrión abre Renode, las dos placas en la lista de la pestaña Código, los avisos del código con sus pines («PB5 no tiene ADC: analogRead solo lee PA0…»), el LED de la placa en el 3D (PC13 al revés, PA5), el panel Periféricos con `build\perifericos-stm32f103.json` y `perifericos-stm32f401.json` (de las **cabeceras CMSIS** del núcleo, Apache-2.0, con `build\generar-perifericos-stm32.py`: los SVD de la herramienta STM32_SVD no valen, su licencia SLA0048 no lo permite).
- **Depurar** (F5): el gdbstub de Renode (`machine StartGdbServer`, sin arrancar la emulación por su cuenta) y el `arm-none-eabi-gdb` del núcleo STM32 o del de Arduino-Pico (`ArmGdb`). Cuando gdb para la CPU (al conectar, en un punto de parada, en un paso), Renode la deja en paso a paso; el puente lo ve y lo dice, y el mundo se congela con ella. Pausar (F6) y los puntos de parada por pin (de salida, en el hilo de la CPU, y de entrada, en el instante del flanco) paran la CPU igual.
- **Ejemplos** `guias\firmware\f11_*`: `f11_blink`, `f11_analogreadserial` (Nucleo), `f11_wire_aht20`, `f11_servo` y `f11_interrupcion`, cada uno con su prueba.
- **De paso, un fallo de la compilación rápida** (§8.3): el núcleo STM32 enlaza el sketch desde `sketch\objs.a`, que arduino-cli rehace antes del enlace; la rápida recompilaba el .o pero el enlace veía el archivo al día y dejaba el ELF viejo. Esas plataformas van siempre por arduino-cli (prueba `Cambiar_el_sketch_de_una_Blue_Pill_vuelve_a_enlazar_el_ELF`).

**Criterio de terminado:**

| Qué | Cómo se mide | Resultado |
|---|---|---|
| `Blink` en la Blue Pill | flancos del LED de PB12 en el MNA (220 Ω) y el LED de la placa | encendidos cada 2,000 s (±5 ms), 6 mA; el LED de PC13 a la vez, encendido con 0, también en el 3D |
| I²C contra el AHT20 en la Blue Pill | el AHT20 de descriptor en PB7/PB6 | secuencia `W38 BE 08 00 P W38 AC 33 00 P R38 r×7 P` (con un AHT20 de mentira por las llamadas); en el montaje, «62.50 31.25» sin avisos |
| `AnalogReadSerial` en la Nucleo | divisor 10 k/4,7 k desde 3V3 en A0 (PA0) | 1,055 V → 1309 → 327 a 10 bits en todas las líneas del ST-LINK |
| Servo | flancos de PA8 | un pulso cada 20,00 ms, de 583 a 2398 µs (544–2400 de Servo.h: cada grado dura 15 ms y los pulsos van cada 20, así que el de 0° puede no salir) |
| Interrupción externa | el pulsador de PA0 en el MNA | tres pulsaciones contadas por EXTI0 y el LED cambiado |
| Depurar | `arm-none-eabi-gdb` con el sketch a -Og | para en la línea del .ino con su condición, mundo quieto, un paso, para por un pin de salida (PB13), Pausar y para por el pulsador (PA0) |

**Coste** (equipo cargado con otra tanda; Renode 1.17 portable): **arranque** de 5–9 s hasta que el puente saluda (de ellos, ~2 s compilando el puente con Roslyn; con la máquina y el ELF cargados); **memoria** 369 MB de conjunto de trabajo por micro (autoprueba); **disco**, 297 MB la carpeta portable. **Velocidad:** el CPU de Renode corre a unas 40 M instrucciones/s; como el `delay()` de Arduino espera en un bucle (el STM32 nunca duerme), la Blue Pill va a **×0,4–0,55 del tiempo real** en el chip solo (72 MIPS de 72 necesarios), y con el MNA algo menos; con pasos de 10 ms en lugar de 1 ms, ×0,64. El cuanto apenas cuenta (×0,47 a 10 µs, ×0,55 a 1 ms).

**Pruebas nuevas:** Core: `Stm32PinsTests` (8: nombres, F1 con pull y analógica, I²C y USART con su RX y el remapeo, PWM del TIM1, PA9 con el TIM1, F4 por AF, I2C3, canales del ADC) y `Stm32CosimTests` (10: tarjetas, avisos del código, mapas de periféricos, Blink, AHT20, AnalogReadSerial, interrupción, SPI con su dispositivo, Servo); App: `Stm32MicroTests` (4: FQBN, Blink compilado y cargado, reenlazar tras un cambio, depurar). Las de arduino-cli y Renode se omiten sin ellos (`Stm32Fact`).

**Revisión de lectura** (un subagente aparte, sin ver estas notas, contra RM0008, RM0368, las hojas y el HAL): 16 hallazgos, 15 arreglados y uno que ya no estaba (el ELF por su cabecera en `ModuleMcuHost`, que llevaba un carácter de control invisible en la cadena; se cambió por la comprobación explícita):

| # | Hallazgo | Qué se hizo |
|---|---|---|
| 1 | El SPI no recibía los accesos de 8 bits a DR (`LL_SPI_TransmitData8`) | `[AllowedTranslations]` en el SPI, el I²C y el ADC; prueba con un dispositivo SPI |
| 2 | Pausar y la parada por un pin de entrada llamaban a `EnterSingleStepModeSafely` fuera del hilo de la CPU y Renode se cerraba (visto en la prueba a mano) | fuera de ese hilo, paso a paso por `ExecutionMode`; las entradas miran su flanco al llegar (el puerto de Renode no avisa de lo que entra); prueba en la App |
| 4 | El MAPR del AFIO no se mandaba | quinto registro de la foto F1 |
| 5 | `analogWrite` en PA2, PA7 y PA9 no daba PWM (salían como UART o SPI) | con el canal del temporizador encendido (CCxE), gana el temporizador; prueba |
| 6 | Con NACK en un dato se ponían TxE y BTF (RM0008 §26.6.6) | ya no |
| 7 | El sensor de temperatura del F401 va en el canal 18, no en el 16 | `InternalVolts`, con prueba |
| 8 | Quedaban carpetas de corrida en %TEMP% | se espera a que Renode salga y se barren las de Unicomp que ya no corren |
| 9 | El arreglo de CRL/CRH tras RESET se perdía | `RequestResetInSafeState` |
| 10 | La alineación a la izquierda del ADC del F4 solo valía a 12 bits | según RM0368 §11.9 |
| 11 | OVR del SPI no se borraba | leyendo DR y luego SR |
| 12 | BTF seguía a 1 tras STOP al transmitir | se borra |
| 13 | `[..40]` podía lanzar con un PID corto | sin recortar |
| 14 | El I2C3 de la Nucleo llevaba las señales del I2C2 | inicialmente se dejó sin señal; F11b amplía la frontera a tres buses y lo conecta al circuito |
| 15, 16 | Dos comentarios decían «SVD» y la nota de la Nucleo 150 mA | cabeceras CMSIS y 120 mA |

**Desviaciones y pendientes:**

- **Renode en lugar de su consola de control:** el diseño pedía la consola por puerto; se usó un puente en C# que Renode compila, porque una orden por paso (`RunFor` y leer los registros por la consola) costaba más que la emulación. La consola sigue disponible para quien la quiera (`-P`).
- **Renode copia en ODR el nivel que llega a una entrada (F1)** y deja CRL/CRH a 0 al reiniciar: el puente pone 0x44444444 al arrancar y tras RESET, y `Stm32Pins` no cambia el pull de una entrada cuando ODR coincide con IDR (shortcut: pasar de pull-down a pull-up con la entrada ya alta no se ve).
- **No emulado** (lo dice la guía): el USB de la Blue Pill y el OTG del F401 (Serial va por la USART), CAN, RTC, perro guardián, el DMA y la secuencia de varios canales del ADC, SPI e I²C esclavos. El 1-Wire por software queda cubierto por el cierre descrito al final de F11b. F11b conecta I2C3 al montaje y permite `analogRead(ATEMP)` en la Nucleo mediante el alias del HAL descrito abajo. Los relojes de los temporizadores se dan por los del núcleo de Arduino (shortcut en `Stm32Pins.TimerClockHz`).
- **Velocidad por debajo del tiempo real** (×0,4–0,55): es la de Renode con un CPU que nunca duerme; no se puede arreglar desde Unicomp sin tocar Renode.
- **Renode no se empaqueta todavía:** está en `.entorno\renode`; si se empaqueta, su `licenses\` y la fuente de tlib (LGPL-2.1) van en la misma release (`docs\legal.md`).

**Cierre de F11 (23-nov):** `dotnet build Unicomp.slnx -warnaserror -m:2` sin advertencias. Suite completa tras los arreglos de la revisión (251f31b): **Core 3156 superadas y 1 omitida** a propósito; **App 582 superadas y 1 omitida** (la placa real de MicroPython). `build\app.ps1 -Autoprueba` en verde (544 s; el tope sube a 1500 s), con «stm32: Blue Pill compilada y cargada con Ctrl+R en 39.5 s (Renode arrancó en 6.5 s, 369 MB); PA0 = 1.650 V → 511 en 160 líneas por Serial; AHT20 por Wire «62.50 31.25»; LED de PB12 cambió 5 veces cada 0,5 s y el de PC13 se pinta en el 3D; 215.9 M instrucciones, ×0.60 del tiempo real con el MNA; Nucleo F401RE: AnalogReadSerial cargado en 37.2 s, A0 = 1.055 V → 327 en 15 líneas por el ST-LINK, ×0.14 del tiempo real» (los 1,5 s de la Nucleo llevan dentro el arranque de Renode) y «stm32-depurador: F5 con arm-none-eabi-gdb contra el gdbstub de Renode, parado en loop (autoprueba_stm32.ino:13) a los 6.7 s con lecturas = 0; mundo quieto en t = 0.040137 s; 1 paso(s) hasta la línea 14 con lecturas = 1». La primera autoprueba falló en la línea `micro` (la estación): la primera versión de la huella sin pines hacia arriba cambiaba la de los headers machos; arreglado con `footprintSkip` y la biblioteca exportada de nuevo (las huellas de las 244 piezas de antes, iguales a las de `main`).

**Pendiente de F11 tras F11b y el cierre de 1-Wire** (con su razón): la velocidad por debajo del tiempo real (es la de Renode con un CPU que no duerme); USB, CAN, RTC y perro guardián (no los trae ni el modelo de Renode de estas placas ni el puente); empaquetar Renode (decisión de Daniel, pregunta 2 del §10). ATEMP e I2C3 de la Nucleo quedan cubiertos por pruebas ejecutadas en F11b: cuenta 943 a 12 bits y ACK del AHT20 por PC9/PA8, respectivamente.

### Revisión F11b (23-nov, `codex/ucf11b`)

Los diez hallazgos del informe de revisión tienen reproducciones en `Stm32RevisionTests`. La primera ejecución, antes de sus arreglos, terminó con **12 casos fallidos, ninguno superado ni omitido** (el hallazgo 7 tiene tres casos, CMS=1/2/3). Registro local: `artifacts/f11/f11-antes.trx`.

| # | Fallo observado antes | Arreglo |
|---|---|---|
| 1 | Un cliente TCP ajeno, con el saludo público de ocho bytes, quedaba aceptado | Protocolo 2: secreto aleatorio de 32 bytes por sesión, pasado al hijo por argumento del monitor; no se escribe en el `.resc`. Saludo de tamaño exacto, versión, familia y comparación del secreto en tiempo constante. Un único plazo desde el lanzamiento cubre la conexión y cada lectura del saludo; un cliente inválido hace fallar el arranque |
| 2 | Tras vencer el plazo, el PID seguía vivo antes de `Dispose` | La salida por fallo cierra el socket y el listener y termina el árbol del proceso, esperando su salida; también se usa si falla el constructor después de crear el hijo |
| 3 | Los dos caracteres recibidos observaban el GPIO alto; al aislar la entrega en bloque, un byte iniciado con RE apagado reaparecía tras reabrirlo (`offonb`) | Cada byte UART entra como evento separado a intervalos de una trama 8N1. La cola conserva los eventos posteriores al objetivo y ordena los bytes con los demás flancos; el caso de RE termina en `offon` |
| 4 | `Wire.begin()` seguido de una transacción devolvía 2 (NACK) | El puente refresca los puertos antes de las llamadas. I²C lleva una ruta explícita (SDA/SCL) con la configuración vigente, sin esperar a publicar las salidas de la corrida. El respaldo 21/22 solo se aplica al ESP32 |
| 5 | Después del pulso de I2C1RST, CR1/SR1 seguían en 1/1 | RCC_APB1RSTR/APB2RSTR reinician los periféricos modelados correspondientes; se restauran también CRL/CRH de GPIO |
| 6 | PA15/PB3 no tenían descriptor de TIM2 | Decodificación de los remapeos de TIM1–TIM4 y conexiones de la plataforma a sus destinos alternativos, seleccionados por AFIO; MAPR se trata como registro global |
| 7 | CMS=1/2/3 publicaban 1 ms | El período centrado usa `2·ARR` cuentas y el alto `2·CCR`, limitados por ARR; con PSC=71 y ARR=999 son 1,998 ms |
| 8 | El descriptor forzado alto dejaba el estado eléctrico bajo | Un PWM inactivo aplica `IdleLevel` al pin de salida periférica del circuito |
| 9 | SPI enviaba `[0x12, 0x34]` con DFF y LSBFIRST | En 16 bits, LSBFIRST envía primero el byte bajo y coloca cada respuesta en su posición correspondiente |
| 10 | La segunda escritura de ADON dejaba EOC=0 | Se conserva CR2 anterior: ADON ya encendido, reescrito sin cambiar otros bits, inicia la conversión; permanece la vía SWSTART |

La extensión de ruta I²C usa el bit 31 de `b` como presencia, SDA+1 en 8–15 y SCL+1 en 16–23; el dato conserva los bits 0–7. Cero significa pin ausente. Es una extensión entre el motor STM32 y el circuito dentro del proceso, sin cambiar el layout de los módulos externos. El tercer bus usa las señales 253/254, distintas de las de los buses 0 y 1.

**Cobertura específica de UART:** el primer caso con GPIO detecta la aplicación anticipada de entradas futuras. Restaurar solo la entrega en bloque no lo hace fallar, porque el receptor de Renode ya espacia internamente los caracteres. Se añadió `H03_UART_no_anticipa_bytes_con_el_receptor_desactivado`: apaga RE entre los inicios de los dos bytes y lo reabre después. Su primera ejecución, con la entrega antigua únicamente en la copia del puente usada por las pruebas, falló con `offonb` frente a `offon`; restaurado el puente corregido, pasan los dos casos UART. Registros locales: `artifacts/f11/f11-uart-receptor-antes.trx` y `f11-uart-corregido.trx`.

**Validación de cierre F11b:** `build/probar.ps1 -Filtro Stm32 -SinRestaurar -Procesos 2`: **Core 42 y App 4 superadas**, sin fallos ni omisiones. Los filtros `CosimStationTests`, `CosimCoordinatorTests`, `CosimSerialTests`, `LedDePlacaTests`, `BuiltInDeviceTests` y `PullUpOhmmeterTests` pasan **68 casos de Core**, sin fallos ni omisiones; no tienen casos coincidentes en App. Ambos builds de la solución terminaron con **0 advertencias y 0 errores**. Después se añadió la regresión específica de RE: el proyecto Core.Tests volvió a compilar con `-warnaserror`, sin advertencias, y el filtro `H03_UART_` pasó sus **2 casos** (uno ya incluido en los 42 anteriores y el nuevo). Son **115 casos distintos superados**. Las ejecuciones usan `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, `UNICOMP_ENTORNO` compartido y TEMP/TMP en `D:\tmp-integracion\codex-f11`; no se ejecutaron la suite completa, la autoprueba ni una publicación Native AOT. La integración completa queda para Claude.

**ATEMP en la Nucleo:** la nota anterior «el núcleo no llega a convertir» era incorrecta. La traza de `analogRead(ATEMP)` del núcleo 3.1.0 escribe `SQR3=0x10`, `ADC_CCR=0x810000` y `ADC_CR2=0x40000401`: canal 16, TSVREFE y SWSTART. El [HAL oficial de ST, `stm32f4xx_hal_adc_ex.h`](https://github.com/STMicroelectronics/stm32f4xx-hal-driver/blob/master/Inc/stm32f4xx_hal_adc_ex.h) define `ADC_CHANNEL_TEMPSENSOR=ADC_CHANNEL_16` para STM32F401xC/xE, frente al IN18 de la figura 38 de RM0368 §11.9. Se conserva el canal 18 y se admite el 16 como alias de compatibilidad **solo con TSVREFE habilitado**. Esto permite probar el programa sin modificarlo; no pretende resolver mediante simulación esa discrepancia documental ni sustituye una medición en placa física.

**Diagnóstico previo del 1-Wire por software:** reducir `QuantumSeconds` no resolvía el pendiente. `PostBusPinsWide` descartaba la máscara 1-Wire y la frontera dejaba de reenviar sus flancos eléctricos al activar las llamadas. Las salidas de cada corrida se entregaban al mundo al terminarla: faltaba un camino síncrono entre las escrituras del maestro y las lecturas GPIO siguientes.

### Cierre del 1-Wire por software (23-nov, `codex/ucf11b`, base `caeed2a`)

**Prueba primero:** los dos casos iniciales de `Stm32OneWireTests` fallaron con la implementación original: DallasTemperature escribió `presencia: 0`, `sensores: 0` y `-127.0000`; el programa de tiempos observó un único flanco a 0,13 µs y leyó dos ceros. Registro: `artifacts/f11/f11-onewire-antes.trx` (2 fallidos, 0 superados, 0 omitidos).

**Implementación:** protocolo del puente 3, con un mensaje `W` de máscara de 64 GPIO y sello temporal; conserva la autenticación y rechaza versiones anteriores. Renode aplica la máscara en su instante dentro de la cola de entradas. Los hooks de escritura GPIO calculan la bajada/liberación desde CRL/CRH y ODR/BSRR/BRR en F1, y MODER y ODR/BSRR en F4. Cada cambio efectivo produce una llamada síncrona `CallOneWire`: evento 0 al bajar y evento 1 al liberar, con la duración del bajo en nanosegundos. `RenodeMcu.Await` sirve esa llamada durante `RunFor`, antes de que la CPU ejecute su próxima lectura.

Renode guarda por pin el inicio y el fin de la respuesta: el bit 0 la habilita; los campos 8–19 y 20–31 expresan demora y duración en microsegundos. Cada lectura IDR resuelve el bajo del maestro y ese intervalo con el tiempo virtual del acceso. La liberación del maestro no elimina un cero todavía activo. No se usa `OnGPIO` para inyectar la respuesta, porque el F1 de Renode copiaría esa entrada en ODR. Los GPIO ajenos a la máscara conservan su lectura normal; desactivar un pin borra sus intervalos. No se redujo `QuantumSeconds` ni se esperó al fin de la corrida.

**Prueba de aceptación:** Blue Pill, DS18B20 con VDD a 3V3, GND a GND, DQ a PB12 y pull-up de 4,7 kΩ a 3V3. El ejemplo `guias/firmware/f11_onewire_ds18b20/f11_onewire_ds18b20.ino` usa OneWire 2.3.8 y DallasTemperature 4.0.6 instaladas, con el núcleo STM32 3.1.0. La primera ejecución corregida ya produjo `presencia: 1`, `sensores: 1` y dos líneas `25.0000`, sin avisos del montaje. No fue necesario sustituir las bibliotecas por un bit-bang propio. Esa prueba, con el ELF ya compilado y el equipo cargado, tardó 76,6 s de pared para 2 s simulados, incluyendo arranque y MNA: el sondeo de conversión de DallasTemperature genera muchas llamadas síncronas; las cifras de velocidad de Blink no describen esta carga.

**Cobertura temporal:** los programas de PC13 (GPIO 45, mitad alta de la máscara) leen IDR y usan DWT durante una sola corrida de 50 ms. Comprueban los límites de la presencia a 30/150 µs, la lectura de cero y uno, el fin del cero a 30 µs y que la respuesta no modifique ODR. Cubren Blue Pill, Nucleo y salida de drenador abierto. Otro caso desactiva la máscara a los 20 ms, conserva PC14 fuera del bus y comprueba que los flancos posteriores no generen llamadas. La primera instrumentación medía desde el retorno de `pinMode`; se corrigió para tomar como origen la escritura de liberación. La duración del bajo del maestro incluye el retorno de las funciones del HAL y se contrasta también con la diferencia exacta entre los sellos de las llamadas.

**Tiempos observados en la validación final**, en µs respecto a la referencia DWT del sketch tomada después de escribir el GPIO (tolerancia de medida ±1 µs):

| Caso | Baja de presencia | Fin de presencia | Fin del cero leído | Bits |
|---|---:|---:|---:|---|
| Blue Pill, salida/entrada | 30,12 | 150,12 | 29,00 | 0, 1 |
| Blue Pill, drenador abierto | 30,12 | 150,12 | 29,12 | 0, 1 |
| Nucleo F401RE, salida/entrada | 30,00 | 150,00 | 29,25 | 0, 1 |

El intervalo del protocolo para el cero es de 30 µs desde la bajada; la lectura DWT posterior a la escritura aporta el desplazamiento de la medida. Las tres pruebas se ejecutaron con el cuanto predeterminado de 100 µs, dentro de una única corrida de 50 ms. La lectura con DallasTemperature volvió a dar dos líneas `25.0000` en el filtro final (114,7 s de pared para los 2 s simulados, bajo la carga concurrente de esa ejecución).

**Alcance:** soporte de 1-Wire por software mediante lecturas GPIO, con pull-up ideal en la vía de llamadas. Las respuestas no disparan EXTI ni crean pulsos eléctricos del sensor en el MNA; no se modela la subida RC ni se acredita alimentación parásita. La validación usa alimentación externa y resistencia. USB, CAN, RTC, perro guardián, DMA/secuencia multicanal del ADC y SPI/I²C esclavos siguen fuera de este encargo.

**Entorno de pruebas:** `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, TEMP/TMP en `D:\tmp-integracion\codex-f11`, sin restaurar paquetes. `Stm32Bench` fija también `--build-path` y la caché de Arduino dentro de ese TEMP. La primera invocación se interrumpió al detectar que arduino-cli usaba su carpeta habitual para el build; esa interrupción no se contó como fallo funcional. Las pruebas rojas documentadas corresponden a la ejecución posterior con las rutas explícitas. No se modifica `build/probar.ps1`.

**Validación de cierre:** build de `Unicomp.slnx` con SDK 10.0.401, `--no-restore -warnaserror -m:2 -p:UseSharedCompilation=false -nodeReuse:false`: **0 advertencias, 0 errores**, 4 min 26,56 s. Registro: `artifacts/f11/f11-onewire-build.log`.

| Proyecto | Filtro | Superadas | Fallidas | Omitidas | Duración |
|---|---|---:|---:|---:|---|
| Core.Tests | `FullyQualifiedName~Stm32\|FullyQualifiedName~Cosim` | 145 | 0 | 0 | 12 min 40 s |
| App.Tests | el mismo | 4 | 0 | 0 | 2 min 13 s |

Son **149 casos distintos**. En Core, 48 coinciden con `Stm32` y 106 con `Cosim`; 9 pertenecen a ambos filtros y se ejecutaron una sola vez. Las cinco pruebas nuevas de `Stm32OneWireTests` están incluidas en esos 145. Registros: `artifacts/f11/f11-onewire-core-filtradas.trx` y `artifacts/f11/f11-onewire-app-filtradas.trx`.

Comandos de comprobación, con el SDK local y las variables de entorno anteriores:

```powershell
& $dotnet build Unicomp.slnx --no-restore -warnaserror -m:2 -p:UseSharedCompilation=false -nodeReuse:false
& $dotnet test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore -m:2 --filter 'FullyQualifiedName~Stm32|FullyQualifiedName~Cosim'
& $dotnet test tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj --no-build --no-restore -m:2 --filter 'FullyQualifiedName~Stm32|FullyQualifiedName~Cosim'
```

No se ejecutaron la suite completa, la autoprueba ni una publicación Native AOT. `build/probar.ps1` conserva el mismo hash que en `caeed2a`. La rama y HEAD permanecen en `codex/ucf11b` / `caeed2a`, sin commit, push, merge, rebase ni cambio de rama. Comprobación final: **0 procesos de Renode vivos**; se retiraron los auxiliares de inspección y se conservaron los registros de pruebas y build. El cierre del 1-Wire queda listo para revisión de Claude; las limitaciones enumeradas arriba siguen vigentes.

**Referencias:** [ST RM0008](https://www.st.com/resource/en/reference_manual/cd00171190.pdf), registros RCC_APB1RSTR/APB2RSTR, AFIO_MAPR y tablas de remapeo de TIM1–TIM4, TIMx_CR1.CMS y diagramas de PWM centrado, modos forzados OCxM, SPI_CR1.DFF/LSBFIRST y ADC_CR2.ADON; [ST RM0368](https://www.st.com/resource/en/reference_manual/rm0368-stm32f401xbc-and-stm32f401xde-advanced-armbased-32bit-mcus-stmicroelectronics.pdf), ADC y §11.9 (sensor de temperatura del F401 en ADC1_IN18). El F401 de estas placas se contrasta con RM0368, no con los registros de otra variante F4.


### Correcciones N1–N5 de la revisión de F11b (23-nov, `codex/ucf11b`, base `ad04c7c`)

Se atendió la revisión `codex-ucrevf11c-20261123-153328/final.txt`. Cada hallazgo tuvo una prueba ejecutada y fallida antes de modificar su implementación.

| Hallazgo | Reproducción antes del arreglo | Corrección y cobertura |
|---|---|---|
| **N1. Secreto en argumentos** | `N1_El_secreto_no_aparece_en_argumentos_ni_archivos` encontró `unicompSession` en `ArgumentList`. | El padre entrega los 32 bytes aleatorios como hexadecimal en la variable heredada `UNICOMP_SESSION`. El puente la lee y la borra de su entorno. Los argumentos y `arranque.resc` no contienen el secreto. La prueba comprueba también los archivos de la corrida y la autenticación del puente real; las pruebas anteriores conservan el rechazo de secreto, familia y versión incorrectos. |
| **N2. Bloques UART intercalados** | `N2_UART_conserva_el_orden_entre_bloques_sin_TX_previo`: receptor a 9600, sin TX previo, 256 «A» y luego «Z»; la «Z» apareció en la posición 24. | El puente conserva un instante libre por UART. Cada bloque comienza como pronto al terminar los bytes ya reservados, con la velocidad de Renode, manteniendo la entrega por byte y las entradas GPIO intermedias. |
| **N3. PWM → I²C en RP2040** | `N3_Rp2040_retirar_PWM_conserva_el_reposo_I2c` observó GP4 bajo tras cambiar GP4/GP5 de PWM a I²C mediante los registros reales de RP2040. | La retirada de PWM no aplica su nivel de reposo sobre un pin que ya lleva una señal I²C o UART. La prueba recorre `RpGpio`/`RpPwm`, `CircuitMcuPort`, MNA y el ACK del AHT20. La salida forzada alta de STM32 conserva su prueba H08. |
| **N4. Estado I²C compartido** | Cuatro casos: BMP280 devolvía `0xF5` donde se esperaba `0x20` (STM32 y RP2040); el AVR recibía un STOP ajeno pendiente; otros START cerraban prematuramente el registro de transacciones. | `I2cBus` mantiene destinatario, fallo, esclavos direccionados, texto y tiempo de inicio por bus. El cambio está en la frontera común a todas las familias. Las pruebas intercalan tres buses, escrituras y lecturas de sensores distintos, STOP, reinicio, NACK y eventos con bus inválido, sin afectar las otras transacciones. |
| **N5. Último byte con ACK** | `N5_Stm32_envia_NACK_al_Avr_en_el_ultimo_byte`: el byte leído era `0x5A`, pero el AVR veía `0xB8` en vez de `0xC0`. | El STM32 calcula ACK/POS/STOP antes de la llamada y transmite 0 para ACK o 1 para NACK. La prueba cruza Renode, `I2cBus` y `AvrTwi`; se amplió con una lectura de dos bytes con POS para exigir `0xC0`, `0xB8`, `0xC0` entre las dos transacciones. |

**Evidencia roja:** `artifacts/f11/f11-n1-n5-antes.trx` contiene las reproducciones de N1, N2 y N3. Los primeros intentos de N4 y N5 en ese archivo tenían errores de preparación (PB11 no expuesto en la Nucleo y falta de configuración GPIO del I²C); no se usan como evidencia funcional. Corregidos los montajes, `artifacts/f11/f11-n4-n5-antes.trx` contiene los cuatro fallos válidos de N4 y el fallo ACK/NACK de N5. Las ejecuciones iniciales incluyeron también casos anteriores que coincidían con esos prefijos.

**1-Wire:** el cierre anterior está incorporado en `ad04c7c`; no se rehízo ni se encontró una implementación a medias. Permanecen sus límites documentados: pull-up ideal en la vía de llamadas, sin EXTI ni pulsos eléctricos del sensor en MNA, sin subida RC ni acreditación de alimentación parásita. La aceptación anterior usa alimentación externa y resistencia.

**Entorno:** SDK 10.0.401, `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, TEMP/TMP en `D:\tmp-integracion\codex-f11`, sin restaurar paquetes, compilador compartido ni reutilización de nodos MSBuild. `AvrBench` y `Rp2040Bench` fijan ahora `--jobs 2`, `--build-path` y la caché de Arduino dentro de ese TEMP, como ya hacía `Stm32Bench`. No se modifica `build/probar.ps1`.

**Ajuste del test durante la validación:** el caso de reinicio del esclavo AVR esperaba `0xA8` sin atender antes `0xA0`. Se corrigió la prueba para comprobar ambos estados y borrar TWINT entre ellos; no se cambió el producto para saltarse esa secuencia. Se conserva el resultado inicial y se revalida el caso corregido.

**Validación final:** el build de `Unicomp.slnx` con `--no-restore -warnaserror -m:2 -p:UseSharedCompilation=false -nodeReuse:false` terminó con **0 advertencias y 0 errores**. El primer build tardó 6 min 12,61 s (`artifacts/f11/f11-n1-n5-build.log`); el build final, después del ajuste del test, 2 min 4,02 s (`f11-n1-n5-build-final.log`). El producto no cambió entre la ejecución filtrada de Core y la revalidación: solo se ajustó la secuencia esperada del test del AVR.

| Ejecución | Superadas | Fallidas | Omitidas | Registro en `artifacts/f11/` |
|---|---:|---:|---:|---|
| Core: unión de `Stm32`, `Cosim`, `Rp2040` y `Avr` | 328 | 1 | 0 | `f11-n1-n5-core-filtradas.trx` |
| Core: revalidación de `Stm32CosimF11BusTests`, incluido el test corregido | 5 | 0 | 0 | `f11-n3-n4-cierre.trx` |
| App: la misma unión de cuatro filtros | 12 | 0 | 0 | `f11-n1-n5-app-filtradas.trx` |

Son **341 casos distintos superados al cierre: 329 Core y 12 App**. Los cinco casos de revalidación pertenecen a los 329 y no se suman otra vez. La única caída de la ejecución filtrada fue la expectativa incompleta de `0xA0`/`0xA8` del test nuevo, corregida y revalidada; no se presenta esa primera corrida como íntegramente verde. Las ocho regresiones nuevas de N1–N5 pasan. Los cinco casos de `Stm32OneWireTests` y H08 (salida forzada alta) están incluidos. No hubo omisiones. Core tardó 37,83 min y App 4,64 min, incluyendo compilaciones de firmware; no se ejecutó la suite completa, autoprueba ni publicación Native AOT.

Comandos usados, con `UNICOMP_ENTORNO` apuntando al SDK y herramientas ya instalados:

```powershell
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:TEMP = $env:TMP = 'D:\tmp-integracion\codex-f11'
$dotnet = Join-Path $env:UNICOMP_ENTORNO 'dotnet\dotnet.exe'
$filtro = 'FullyQualifiedName~Stm32|FullyQualifiedName~Cosim|FullyQualifiedName~Rp2040|FullyQualifiedName~Avr'
& $dotnet build Unicomp.slnx --no-restore -warnaserror -m:2 -p:UseSharedCompilation=false -nodeReuse:false
& $dotnet test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore -m:2 -nodeReuse:false --filter $filtro
& $dotnet test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore -m:2 -nodeReuse:false --filter 'FullyQualifiedName~Stm32CosimF11BusTests'
& $dotnet test tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj --no-build --no-restore -m:2 -nodeReuse:false --filter $filtro
```

**Archivos fuente y documentación modificados (9):** `native/renode/unicomp_puente.cs`; `src/Unicomp.Core/Stm32/RenodeMcu.cs`; `src/Unicomp.Core/Cosim/CircuitMcuPort.cs`; `src/Unicomp.Core/Cosim/I2cBus.cs`; `tests/Unicomp.Core.Tests/Stm32/Stm32RevisionTests.cs`; `tests/Unicomp.Core.Tests/Stm32/F11BusFixture.cs` (nuevo); `tests/Unicomp.Core.Tests/Avr/AvrBench.cs`; `tests/Unicomp.Core.Tests/Rp2040/Rp2040Bench.cs`; este documento. Los registros nuevos están en `artifacts/f11/`; se conservó el contenido previo de `artifacts/`.

**Entrega:** rama `codex/ucf11b`, HEAD `ad04c7c`; sin commit, push, merge, rebase ni cambio de rama. `build/probar.ps1` no tiene diferencias. La comprobación final no encontró procesos de Renode ni procesos de pruebas, compilación o depuración ligados a este worktree o su TEMP; no se abrieron interfaces gráficas. N1–N5 quedan listos para la revisión y confirmación de Claude.

### Correcciones N6–N7 de la revisión de F11b (23-nov, `codex/ucf11b`, base `fd91cce`)

Revisión de partida: `mesa-agentes/datos/trabajos/codex-ucrevf11d-20261123-173538/final.txt`. Cambios de producción limitados a la frontera PWM y a la restauración GPIO del RCC F1.

| Hallazgo | Reproducción observada antes del arreglo | Corrección y comprobación posterior |
|---|---|---|
| **N6. Reposo LEDC del ESP32** | Los ocho casos de `N6_LEDC_al_parar_aplica_el_nuevo_reposo_sin_PIN_STATE` fallaron: el MNA mantuvo 0 V al pedir reposo alto y 3,3 V al pedir reposo bajo. Cubren las señales 71, 78, 79 y 86, en ambos sentidos, después de un PWM del 25 %. | `CircuitMcuPort.ApplyPwm` admite aplicar el reposo a las señales LEDC 71–86 únicamente en ESP32, además de `SimpleGpio`. Los ocho casos pasan. La retirada de PWM sigue respetando los pines reasignados a I²C/UART; N3 de RP2040 y H08 de STM32 pasan en la tanda específica. |
| **N7. RCC conserva el bajo de 1-Wire** | `N7_RCC_libera_OneWire_del_puerto_reiniciado_y_conserva_el_otro` mantuvo PB12 bajo durante 500 µs y reinició GPIOB por `RCC_APB2RSTR.IOPBRST`. Después de 220 µs sin escribir GPIOB, IDR seguía devolviendo `libre: 0`, con un único flanco. | RCC restaura CRL/CRH a través de `SystemBus.WriteDoubleWord`, de modo que los hooks existentes comunican la liberación al dispositivo y terminan el pulso en ese instante. La misma prueba pasa: `libre: 1`, PC13 de otro puerto sigue en `otro: 0`, y la presencia cambia a los **30,12 y 150,12 µs**. También comprueba el orden de las cuatro llamadas y que sus duraciones coincidan con los sellos temporales. |

**Prueba adicional de la estación:** `N6_Estacion_LEDC_del_ESP32_pasa_de_PWM_a_reposo_alto_y_bajo` compila una copia temporal de `estacion_meteo.ino`, conserva su programa y añade LEDC de alta velocidad en G25. Usa el montaje de la guía, QEMU y el módulo ESP32. Escribe directamente `LEDC_HSCH0_CONF0_REG` para detener el canal sin cambiar su matriz GPIO, y comprueba PWM → reposo alto → PWM → reposo bajo, además de la lectura del sensor y la ausencia de errores de bus o cierre del micro. Esta prueba complementaria también pasó con la DLL anterior: **no se presenta como reproducción roja**. La evidencia roja de N6 son los ocho casos de frontera sin un nuevo `PIN_STATE`.

**Evidencias antes/después:** `artifacts/f11/f11-n6-n7-core-antes.trx` contiene **9 fallos funcionales válidos** (8 N6 y 1 N7); `f11-n6-n7-core-despues.trx`, **11 casos superados**, sin omisiones (los nueve nuevos, N3 y H08). Los intentos iniciales de compilación del test con un `using` incompleto no cuentan como reproducciones. `f11-n6-estacion-antes.trx` corresponde al primer ensayo mediante `ledc_stop()`; `f11-n6-estacion-conf0-antes.trx`, al ensayo definitivo por registro, ambos verdes. Para ese segundo ensayo se recompiló solo App.Tests con `-p:BuildProjectReferences=false`, conservando la DLL original de Core (SHA-256 `EFC360FAE50D5A8A02C5E4734F2D8F89B015A8294B2B2F8504D1E53CB0C1058E`).

**Compilación de cierre:** `Unicomp.slnx` con `--no-restore -warnaserror -m:2 -p:UseSharedCompilation=false -nodeReuse:false`: **0 advertencias, 0 errores**, 3 min 17,54 s. Registro: `artifacts/f11/f11-n6-n7-build-final.log`.

| Validación filtrada de cierre | Superadas | Fallos | Omitidas | Registro en `artifacts/f11/` |
|---|---:|---:|---:|---|
| Core: `Stm32`, `Cosim`, `Esp32`, `Estacion`, `Rp2040`, `Avr` | 532 | 0 | 0 | `f11-n6-n7-core-filtradas.trx` |
| App: el mismo filtro | 34 | 0 | 0 | `f11-n6-n7-app-filtradas.trx` |

Son **566 casos distintos superados**; los once de la tanda específica ya están incluidos en Core y no se vuelven a sumar. Core registró 8 min 41 s y App 34,10 min. Las ocho pruebas de `EstacionFirmwareTests` pasan, incluida la nueva de LEDC, que midió **0,828 V → 3,300 V → 0,828 V → 0,000 V**. El filtro también cubrió DallasTemperature/DS18B20 en ESP32 y STM32, los dos grupos de canales LEDC en la frontera, N3, H08, depuración, radio y las compilaciones de firmware que coinciden con esos nombres.

Entorno usado: `UNICOMP_ENTORNO=D:\Proyectos\Programas de uso libre\Unicomp\.claude\worktrees\codex-ucf11b\.entorno`, `DOTNET_PROCESSOR_COUNT=2`, `TEMP=TMP=D:\tmp-integracion\codex-f11`; SDK 10.0.401, caché NuGet y `DOTNET_CLI_HOME` bajo el entorno indicado. Compilación compartida y reutilización de nodos desactivadas. No se ejecutaron simultáneamente dos comandos `dotnet test`.

Comandos de cierre (el script de evidencia fija esas variables y conserva los logs/TRX):

```powershell
$filtro = 'FullyQualifiedName~Stm32|FullyQualifiedName~Cosim|FullyQualifiedName~Esp32|FullyQualifiedName~Estacion|FullyQualifiedName~Rp2040|FullyQualifiedName~Avr'
& ./artifacts/f11/run-n6-n7.ps1 -Action build -Name f11-n6-n7-build-final
& ./artifacts/f11/run-n6-n7.ps1 -Action test -Project tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj -Filter $filtro -Name f11-n6-n7-core-filtradas
& ./artifacts/f11/run-n6-n7.ps1 -Action test -Project tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj -Filter $filtro -Name f11-n6-n7-app-filtradas
```

**Archivos de código, pruebas y documentación modificados (6):** `src/Unicomp.Core/Cosim/CircuitMcuPort.cs`; `native/renode/unicomp_puente.cs`; `tests/Unicomp.Core.Tests/Cosim/Esp32PwmTests.cs` (nuevo); `tests/Unicomp.Core.Tests/Stm32/Stm32OneWireTests.cs`; `tests/Unicomp.App.Tests/Micros/EstacionFirmwareTests.cs`; este documento. Los registros y el script de ejecución nuevos quedan en `artifacts/f11/`, conservando el contenido anterior.

**Estado de entrega:** rama `codex/ucf11b`, HEAD `fd91cce`, sin commit, push, merge, rebase ni cambio de rama. `git diff --check` no encontró errores de espacios y `build/probar.ps1` no tiene diferencias. La comprobación de procesos ligados al worktree, su TEMP o el host de pruebas terminó con **0 procesos restantes** (`f11-n6-n7-procesos-final.txt`). No se abrieron interfaces gráficas ni se ejecutaron suite completa, autoprueba o publicación Native AOT. Pendiente: revisión y confirmación de Claude.


## Resultado de F12 (10-dic-2026)

**Integración preparada para revisión en `codex/f12main`, sin commit.** Se resolvió la unión por squash ya aplicada: `AnimationExporter.cs` conserva `LibrarySet.Load(AppDataPaths.LibraryLocations(request.Library))` y pierde la propiedad `Libraries`; `AnimationRenderScene.cs` conserva `MechanicsPanel.Load` por paquetes y aplica `definition.Surface` a cada pieza. `CatalogJson.ReadFile` vuelve a leer sin recalcular hashes: los hashes de los modelos siguen siendo los de `LibrarySet`, en mayúsculas.

**Entró:** detalle editable de malla y pila de modificadores, materiales PBR y texturas, GLB con material y UV, intercambio de detalle con Blender y portada con Cycles. El diezmado usa `manifold_simplify` para sólidos estancos con hasta 16 pasos de bisección; para superficies abiertas usa una cola por longitud de arista, versiones por vértice y actualización local de caras. Conserva los vértices del borde abierto. La firma nativa se verificó en la cabecera oficial de Manifold 3.5.5 (`bindings/c/include/manifold/manifoldc.h`).

**Luces:** hasta cuatro luces con tipo, posición, dirección, color, potencia, tamaño y cono, más sombras, ambiente y HDRI, validadas y guardadas con deshacer desde Mecánica. Vista y vídeo comparten `Assembly.Lighting`; la primera luz genera un mapa de sombras. Sin configuración de luces se conserva el camino de sombreado anterior. Cycles recibe `luces.json` generado con contexto JSON de fuente, crea las luces, el ambiente y la cámara opcional, y solo añade el área por defecto si no hay luces. Se liberan los recursos D3D y se cancela Cycles al cerrar la pieza.

**Compilación y pruebas (10-dic-2026): validación incompleta.** Se ejecutó `build/probar-f12.ps1` mediante `turno.ps1 correr -Clase pesado -Quien 'codex-f12main' -Que 'F12 compilar y probar'`, en primer plano y sin cancelar las esperas (unos 51 y 31 minutos). Usa `build/dotnet-local.cmd`, `UNICOMP_ENTORNO=C:\Programas de uso libre\Unicomp\.entorno`, dos procesadores y compilación Debug de la solución con `-warnaserror`. Se corrigieron `D3D11_SAMPLE_DESC` por `DXGI_SAMPLE_DESC` en la textura HDRI y la dependencia de la prueba de atajos de `PartView`: la función compartida pasa a `Logic.PartPanel`. La segunda compilación terminó con 0 advertencias y 0 errores.

El filtro ejecutado fue `FullyQualifiedName~F12|FullyQualifiedName~Mesh|FullyQualifiedName~Glb|FullyQualifiedName~BlenderBridge|FullyQualifiedName~AnimationRender|FullyQualifiedName~SceneRenderer`. Últimas líneas literales:

```text
Con error! - Con error:     2, Superado:    96, Omitido:     1, Total:    99, Duración: 12 s - Unicomp.Core.Tests.dll (net10.0)
Correctas! - Con error:     0, Superado:    95, Omitido:     0, Total:    95, Duración: 1 m 7 s - Unicomp.App.Tests.dll (net10.0)
```

**Diezmado medido:** `Diezmado: 6144 caras -> 614, 491.5 ms`. Es una ejecución de la prueba existente, con dos cubos subdivididos, proporción 0,1 y `DOTNET_PROCESSOR_COUNT=2`; pasó las comprobaciones de reducción, estanqueidad y menos de 2000 ms, sin cambiar umbrales. No se ejecutó la comparación con el algoritmo original y no se declara una aceleración frente a él.

**Bloqueo y fallos pendientes:** el filtro `Mesh` también incluye `Collab.GitRoundsTests.A_real_git_binary_mesh_conflict_can_be_resolved_and_saved`; su preparación de un repositorio temporal falla con Git 128 porque el hook `reference-transaction` impide escribir referencias (`cuadrilla: git bloqueado en el encargo: no se escriben refs`). No se desactivó esa protección. `GlbRoundTripTests.El_regreso_de_Blender_conserva_pines_anclas_y_extras` falla en la línea 20: esperaba X=0,006 y obtuvo -0,006. `PrintedPartsTests.Every_mesh_of_the_coin_project_loads_watertight` se omite por faltar el proyecto externo de monedas. Se detuvo el trabajo de corrección ante el bloqueo, tras esperar a que terminara la ejecución activa. F12 no se declara cerrada.

**Artefactos fuera del índice; retirada física bloqueada:** `artifacts/f12` se quitó del índice y se excluyó en `.gitignore`. Sigue en el worktree: la revisión automática de aprobación rechazó el borrado recursivo, incluso con su ruta absoluta verificada, con el único motivo «blocked by policy». Contiene los dos guiones antiguos (`probar-f12.ps1` y `comparar-diezmado.ps1`), la entrega anterior sin validar, los dos resultados TRX de esta ejecución, la transcripción, la medida de diezmado y catorce archivos temporales `.operacion.lock` vacíos. El guion reproducible queda en `build/probar-f12.ps1`.

**Guía y comprobaciones manuales:** `docs/guia/mallas.md` cubre edición, modificadores, PBR, luces, Blender y Cycles y queda enlazada desde la guía. `docs/pruebas-a-mano.md` incluye atajos, texturas, sombras, vídeo e intercambio y render con Blender. La selección con ratón de elementos de la malla en la vista 3D queda aparte.

**Pendiente de formato del proyecto:** las texturas PBR y el HDRI van en línea en `montaje.json` (base64); decisión provisional, pendiente de llevarlas a archivos del proyecto en carpeta.

**Cruce con A4:** revisar juntos `AnimationExporter.cs`, `AnimationRenderScene.cs` y `SceneRenderer.cs`. En este último, las guardas `_shadowPass` de imágenes y cuadriláteros se deben conservar junto a las guardas `_finalShadowPass` de A4. No se abrió ni modificó `SceneRenderer.Offline.cs`, `SceneRenderer.Final*.cs` ni `FinalRender*`.
