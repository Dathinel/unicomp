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
| **STM32** | **Renode** [F11][F12] | MIT | Por instrucción | Decenas de familias (F0, F1 Blue Pill, F4, F7, G0, H7, L0, L1, L5, WBA) con GPIO, I²C, SPI, USART, temporizadores | Proceso, consola de control por puerto (`-P`) y `pyrenode3`; exige .NET ≥ 10 [F12] | ~100 MB con su runtime **(medir)** | Activo | **Elegido** |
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

### 2.4 Sincronización de tiempos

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
| La estación con su firmware real | **Tiempo real** con ≥ 30 % de margen en el equipo de Daniel |
| `servo-boton.unicomp` | Tiempo real; LED a 0,25–0,45 s, idéntico en diez corridas |
| Las monedas completas | ≥ 0,5× tiempo real en el equipo de Daniel; ≥ 60 fps de pantalla mientras corre |
| Compilar la estación (incremental) | < 10 s; subir al emulado < 2 s |
| Editor de código, 10 000 líneas | ≥ 60 fps al desplazar; < 16 ms por tecla |
| Arranque del micro emulado | < 1,5 s del clic a la primera línea del serie **(medir)** |
| Sincronización en modo fino | < 3 µs por cuanto y micro |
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

| # | Tarea | Terminado cuando |
|---|---|---|
| F1.1 | `Unicomp.Core.Cosim`: coordinador, reloj virtual, cuanto adaptable, anillos de eventos, barrera en memoria compartida; `IMcuEngine` | Pruebas con un micro falso en proceso: flancos con sello exacto, determinismo en diez corridas |
| F1.2 | Módulo `unicomp-mcu-esp32` (C, GPL-2.0-or-later) con el protocolo de Rodaje para el control y la memoria compartida para el paso; empaquetado como `.paquete` de módulo | Abre, carga la imagen, corre por cuantos, cierra limpio; matar el proceso deja el montaje en rojo («el micro U1 se cerró») sin tumbar la app |
| F1.3 | Frontera de pines (Thevenin, entradas, pull-ups, alta impedancia), ADC interpolado con calibración por eFuse, interrupciones por flanco | `EstacionFirmwareTests`: a 10, 25 y 60 °C la temperatura que imprime el firmware cae a ±0,2 °C de la de `prueba_firmware.py` con las tensiones del MNA; G35 da 3,30 V ± 10 mV |
| F1.4 | I²C por transacción con comprobación eléctrica; AHT20 y BMP280 por descriptor (nivel 2; adelanta el formato de F4) | El escaneo del firmware encuentra 0x38 y 0x77; T, HR y presión siguen al estímulo; quitar los pull-ups da NACK y el aviso con la causa |
| F1.5 | KY-024: el DO entra como flancos con sello | El firmware mide 20 y 150 km/h con un error ≤ 1 % (la ISR con `dt_previo/3`) |
| F1.6 | Monitor serie mínimo y Wi-Fi con reenvío del 3333 | Las tramas se ven en la app y en un `nc 127.0.0.1 <puerto>` |
| F1.7 | Compilar con el `arduino-cli` que haya (el del Arduino IDE de Daniel) desde un botón de la App, sin editor todavía | Del clic a la estación corriendo, < 15 s la primera vez |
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

Cámara virtual (§6.1) con MJPEG local; «mirar por la cámara»; fuentes de audio y salida por WASAPI; zumbador activo y pasivo con audio real; micrófono analógico (pieza nueva en el catálogo). **Terminado cuando:** un guion de Python con OpenCV detecta un marcador ArUco puesto en la escena a ±1 mm de su posición real a 30 cm; `tone(G25, 440)` suena a 440 Hz medidos con FFT; un aplauso en el micrófono del PC enciende un LED por umbral en el firmware.

#### F7: MicroPython y REPL (2 semanas)

Paquete del firmware por placa, REPL, archivos del micro por REPL en crudo (emulado y real), `jedi-language-server` con *stubs*, ejecutar el archivo abierto, depuración por líneas si el puerto lo permite. **Terminado cuando:** el canal de temperatura del monitor de estrés escrito en MicroPython (`onewire`, `ds18x20`) lee el DS18B20 simulado en el ESP32 emulado, y el mismo archivo sube a la placa real de Daniel.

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

**¿Replantear el §2.4? Sí, antes de F1.2**, en tres puntos:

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
