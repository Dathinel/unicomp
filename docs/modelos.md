# Modelos de los módulos (`electrical.behavior`)

Las 15 piezas del catálogo que eran `Module` caja negra llevan ahora una etiqueta `behavior` en `build\electrico.json` que `CircuitAnalysis` despacha por `ModuleBehaviors.Create` (`src\Unicomp.Core\Simulation\Behaviors.cs`). La fábrica pide los pines **por nombre** (en los DIP son "1"…"16"); un behavior desconocido o un pin que falta deja el módulo inerte, como antes, en vez de romper la simulación.

## Piezas cubiertas

| behavior | Componentes |
|---|---|
| `rgb-led` | `LED_RGB_5mm` |
| `seven-segment` | `Display_7seg_5611` |
| `ldo` | `Regulador_7805` |
| `buck` | `Buck_LM2596`, `Buck_XL4015`, `Buck_XL4016` |
| `schmitt-inverter` | `74HC14` |
| `xor-gate` | `74HC86` |
| `optocoupler` | `PC817_x2` |
| `hbridge` | `L298N`, `L293D`, `TB6612FNG` |
| `timer555` | `NE555` |
| `opamp` | `LM358`, `MCP6002` |
| `comparator` | `LM393` |
| `hall-module` | `KY-024` |
| `hall-switch-module` | `KY-003_A3144` |
| `module-load` | `AHT20_BMP280`, `E01-ML01DP5` |

Además, sin behavior: los sensores resistivos (`Termistor_NTC_MF52`, `Sonda_NTC_10k_B3950`, `LDR_GL5516`, `LDR_GL5528`) siguen siendo `Resistor` con una ley en `electrical.sensor`, y el `Microcontroller` carga sus GPIO (`McuInputs`). Los números de cada pieza van en `electrical.params` (abajo, «Parámetros por pieza»).

## Principios comunes

- **`Driver`: etapa Thevenin.** Todas las salidas (OUT del regulador, pines de lógica, salidas del puente H y del 555, del op-amp) son una fuerza electromotriz `E = c0 + m·(V(p)−V(q))` detrás de una conductancia. La parte afín se sella como transconductancia en la matriz y la constante como Norton en el vector; con `m = 1` sigue a otro nodo (riel, IN) y con `m = 0` es una fuente fija detrás de su resistencia.
- **`StampFeed`: el consumo sale del riel que toca.** Un `Driver` devuelve por naturaleza la corriente que entrega por su nodo bajo (masa). `StampFeed(a,b)` re-inyecta esa misma corriente por el camino real de alimentación (IN del LDO, VCC de la lógica, VS del puente, riel alto del op-amp): sin él los pines de alimentación solo medirían la corriente de reposo. La parte constante viaja por `StampRhs`, como manda la separación matriz/vector.
- **Estado pegado al paso aceptado.** Lo que conmuta (recorte por corriente, nivel de salida, latch del 555, umbral Schmitt) se decide en `Accept`, no dentro de la iteración de Newton: un conmutador que cambia a mitad de iteración oscila y no converge. Cambiarlo llama a `Invalidate()` y obliga a otro paso sellado con el estado nuevo.
- **`IsNonlinear`.** Todo elemento cuyo sello depende de la solución o de estado guardado se declara no lineal: si no, el simulador cachearía la factorización del primer paso (que a menudo es «todo a cero»).
- Las piezas con behavior **no emiten la fuente rígida de `nominalVoltage`** que ponen los módulos inertes: su `PowerOut` solo marca la red como alimentada en el punto fijo D-003 (para que un buck siga alimentando al ESP32), sin pelear con la fuente real que el propio behavior estampa.

## Familias

### `rgb-led` — `RgbLed`
Tres `Diode.Led` reales al cátodo común: rojo Vf 2,0 V, verde 2,1 V, azul 3,0 V, con el quemado por `maxCurrent` (20 mA) que ya traen los LED sueltos. Simplificación: sin acoplamiento térmico entre canales.

### `seven-segment` — `SevenSegment`
Ocho `Diode.Led` de Vf 2,0 V del común (ánodo; los pines 3 y 8 van unidos por `bonds`) a cada cátodo en el pinout real del 5611 (E, D, C, DP, B, A, F, G). Corriente de quemado 20 mA por segmento.

### `ldo` — `Ldo` (7805)
OUT = `clamp(V(IN) − 2 V, 0, nominal)` detrás de la resistencia de regulación (0,2 Ω), corriente de reposo de 5 mA desde IN (por debajo de 0,5 V de entrada se comporta como la resistencia equivalente, para que la curva sea continua). El límite (1 A por `maxCurrent`) se decide al aceptar el paso y mientras dura se sella como fuente de corriente pura IN→OUT. Simplificación: con OUT por encima de la curva el driver **hunde** corriente con la misma resistencia; el 7805 real apenas hunde. El consumo de carga entra por IN vía `StampFeed`, no por GND.

### `buck` — `Buck` (LM2596, XL4015, XL4016)
IN− y OUT− comparten nodo por `bonds` del catálogo: la salida no está aislada y la carga puede retornar por cualquiera de las dos masas.
OUT = `min(Vset, V(IN) − 1,2 V)` detrás de 0,1 Ω, con el mismo recorte por paso que el LDO (3/5/8 A según `maxCurrent`). La entrada absorbe `Pout / (η·Vin)` con η = 0,9 evaluada en el paso aceptado anterior (una dependencia directa dentro de Newton oscilaría). Simplificación: sin rizado, sin frecuencia de conmutación y sin corriente de reposo propia.

### `schmitt-inverter` — `SchmittInverters` (74HC14)
Seis inversores con histéresis real: en alto aguanta hasta VT+ = 0,55·VCC y en bajo no vuelve hasta VT− = 0,35·VCC; salida a riel detrás de ~50 Ω con consumo por VCC. Arranca en alto (entradas a 0 → salida alta), coherente con la primera iteración.

### `xor-gate` — `XorGates` (74HC86)
Cuatro puertas XOR con umbral ~0,45·VCC por entrada y salida a riel detrás de ~50 Ω. La tabla de verdad se evalúa en `Accept` (conmutación de estado, como el resto).

### `optocoupler` — `Optocouplers` (PC817 ×2)
Por canal: resistencia serie de 68 Ω + LED de Vf 1,15 V (unos 3 mA a la entrada para excitar) y salida `OptoSwitch` que drena a GND con ~80 Ω cuando la entrada supera ~1,25 V. Simplificación: umbral de tensión de entrada en vez del par LED→fototransistor con CTR; el lado de salida no realimenta la entrada.

### `hbridge` — `HBridge` (L298N, L293D, TB6612FNG)
Tabla de verdad por canal con dos estilos y mapa de pines por pieza:

- **Bipolar (L298N, L293D):** cada salida sigue a su entrada con saturación real (L298N ~1,35/1,2 V; L293D ~1,3/1,5 V), umbral TTL de 2,0 V y EN por canal. El L298N modela además su regulador auxiliar de 5 V (desde VS, caída de 2 V detrás de 5 Ω).
- **L293D:** los dos canales quedan en alta impedancia con VCC1 (pin 16 respecto a GND) por debajo de 4,5 V o sin conectar, aunque EN y las entradas estén activos.
- **MOSFET (TB6612FNG):** sin caída fija (rdsOn dentro de los 0,5 Ω serie), umbral CMOS 0,5·VCC, STBY global y PWM por canal: PWM bajo = freno (las dos salidas bajas), IN1 = IN2 = alto también frena y ambas bajas deja alta impedancia.

El recorte por corriente es por salida, decidido al aceptar (fuente pura mientras dura, como el LDO). Lo alto sale de VS (`StampFeed`); lo bajo ya drena a masa. Estado inicial: alta impedancia, como un puente real sin habilitar.

### `timer555` — `Timer555` (NE555)
Latch RS: dispara con TRIG < ⅓·VCC (o CTRL/2), rearma con THR > ⅔·VCC (o CTRL si el pin de control está polarizado) y RESET domina. OUT a riel detrás de ~10 Ω con consumo por VCC; DIS es el colector abierto: drena a GND con ~15 Ω cuando el latch está en reposo y se abre disparado. RESET lleva pull-up interno de 100 kΩ a VCC, así que al aire queda inactivo (umbral de reset 0,7 V). Simplificación: sin corrientes de entrada en TRIG/THR/CTRL.

### `opamp` — `OpAmp` (LM358, MCP6002)
Dos canales completos. Por canal (`OpAmpGm` + R‖C + `OpAmpOut`):

- **Etapa de ganancia.** `i = gm·(V+ + Vos − V−)` hacia el nodo de ganancia, saturada a ±`gm·vSat` como el par real. El nodo lleva R = 100 MΩ y C: `gm = Avol/R` (1 mS con Avol = 1e5), `C = 1/(2π·R·polo)` con el polo en GBW/Avol (159 pF para 10 Hz) y `vSat = slew/(2π·GBW)`. Sin `vpair` la etapa es lineal con recorte en ±vSat (op-amp genérico, MCP6002). Con `vpair` es la del macromodelo bipolar: `t = tanh(v/vpair)` del par diferencial (vpair = 2Vt) y la transconductancia con término cúbico del `G1` de National, `i = gm·vSat·(a·t + (1 − a)·t³)` con `a = vpair/vSat`; misma gm en el origen y mismo máximo. En el LM358 `slew` (0,63 V/µs) no es el de la hoja (0,3) sino el que da el máximo de esa `G1` (≈100 µA sobre 159 pF); ya no mueve el suelo, que escala con su propia corriente `iclamp`.
- **Sujeciones a los rieles.** Dos uniones exponenciales atan el nodo de ganancia: abajo en `gnd + dropLo` y arriba en `vcc − dropHi`, que son las tensiones a las que cada unión absorbe `iclamp` (de fábrica, la corriente de la etapa saturada); con menos sobremando ceden antes, con rodilla `knee`. Con `knee` = 1 mV es casi un recorte (el op-amp genérico); con 25,85 mV es la unión del macromodelo de National y da la **curva** del suelo del LM358: en seguidor con 30 kΩ, 21,4 mV con 0 V de entrada, 31,0 con 15,8 mV, 56,9 con 50 mV y 102,8 con 100 mV (ngspice: 21,0 / 31,0 / 56,9 / 102,7). Sin ellas el nodo se iba a ±40 V en lazo abierto y tardaba unos 10 ms en volver: como comparador no conmutaba.
- **Newton.** Si la etapa de entrada pide pasar de una saturación a la contraria en una vuelta (el lazo queda abierto en las dos y Newton rebota para siempre), esa vuelta se sella lineal y sin sujeciones: su solución dice en qué zona está la raíz. Las uniones limitan su subida a dos rodillas por vuelta.
- **Entradas.** Corriente de polarización saliente (par PNP), constante hasta 1 V por debajo de VCC y cayendo a cero al acercarse: una entrada al aire sube hacia el riel en vez de irse a kilovoltios contra Gmin.
- **Salida.** Sigue al nodo de ganancia; lo que entrega baja de VCC y lo que hunde va a GND. Sin `iab` es una resistencia `rout` (50 Ω). Con `iab` es la etapa clase AB del macromodelo (D5/D6 con 0,63 V y 17,5 Ω): cada sentido cae `Vt·ln(I/iab) + rout·I`, así que el nivel depende de la corriente que entrega o hunde (un pull-up de 10 kΩ a 5 V deja la salida saturada abajo en 55 mV, no en el suelo de masa), y el transistor que hunde no baja la pata de su riel (con alimentación simple nunca hay tensión negativa). Cada sentido se queda en su corriente de cortocircuito: `isc` entregando e `isink` hundiendo (LM358 40 y 20 mA; MCP6002 23 mA); en el límite la salida es una fuente de corriente y sale el aviso `SOBRECORRIENTE_SALIDA` del pin. Sin alimentación y ante el óhmetro queda en alta impedancia. Consumo en reposo `iq` por VCC (`QuiescentLoad`).

Simplificaciones: un solo polo; el offset no depende del modo común (el macromodelo lo mueve 0,1 mV por CMRR); el límite de corriente es un recorte (en el macromodelo, las uniones D3/D4 lo redondean: a 12 V con 47 Ω da 39 mA, Unicomp 40); cerca del techo la rodilla es algo más blanda que la del macromodelo (−2,5 mV con 4,0 V de entrada, fuera del modo común admitido). Se sigue al macromodelo, no a la hoja: el techo a 5 V queda en 3,99 V con 30 kΩ (la hoja da VCC − 1,5 V) y el chip real hunde menos cerca de masa (30 µA típicos a 200 mV, el macromodelo no limita).

### `comparator` — `Comparator` (LM393)
Dos comparadores de colector abierto con el patillaje del DIP8 (1 OUT A, 2 IN−A, 3 IN+A, 4 GND, 5 IN+B, 6 IN−B, 7 OUT B, 8 VCC). La salida tira a masa a través de `ron` (40 Ω: 75 mV con los 1,9 mA del KY-024; la hoja da 130 mV a 4 mA) cuando `V(+) + vos < V(−)`, y se suelta si no: hace falta un pull-up. El estado se decide al aceptar el paso (principio común), después de mantenerse `response` segundos (1,3 µs): con el paso de fábrica conmuta un paso (100 µs) después del cruce. Corriente de polarización saliente; la cola (2·`ib`) se reparte entre las dos entradas como en el par PNP, de forma continua con la diferencia de entrada, `ib·(1 ∓ tanh((V+ − V−)/2Vt))`: casi entera por la entrada más baja lejos del umbral y a medias en él. El reparto se resuelve dentro de Newton y no depende del estado de la salida, así que hay un solo umbral aunque la fuente sea de megaohmios (antes la cola cambiaba entera de entrada al conmutar y, con 1 MΩ, de 1,448 a 1,498 V ningún estado era estable: la salida oscilaba a cada paso). La salida en bajo no hunde más de `isink` (16 mA en el LM393): por encima es una fuente de corriente. Consumo `iq` por VCC; con menos de 2 V de alimentación la salida queda suelta. Ante el óhmetro no polariza, no consume y no tira. Simplificaciones: sin límite de modo común, sin tiempo de subida (lo pone el pull-up) y ganancia infinita: con histéresis externa los dos disparos caen en el umbral exacto (78,2 mV con RH1 = 1 MΩ, los 78 de Proteus), no adelantados como en el macromodelo de TI (75 mV en ngspice).

### `hall-module` — `HallModule` (KY-024)
El módulo entero, con los valores medidos en `ESPERADO.md` del proyecto: 49E (`HallSensor`) → 150 Ω → `AO`, 1 kΩ de `+` a `AO`; trimmer de 100 kΩ entre `+` y `G` con el cursor en el pad `CURSOR` y en la entrada + del comparador (`position` medido desde `+`; de fábrica al medio, 0,5; la estación lo ajusta por instancia a 0,5144: umbral 0,3 V bajo el reposo de AO); comparador de colector abierto con `AO` en su entrada −, pull-up de 10 kΩ y LED con 1 kΩ de `+` a `DO` (luce con DO en bajo, y `LiveSimulation` lo enseña como cualquier LED). La histéresis no es del módulo: se pone fuera, 1 MΩ entre `DO` y `CURSOR` (77 mV).

El 49E es ratiométrico: `VCC·(null − dip·campo)` recortado a su excursión (`swing`). El campo lo da un rotor de imanes (`MagnetRotor`): fase en periodos de paso y la componente axial de un dipolo que se desplaza por el arco, `(2 − u²)/(2·(1 + u²)^2,5)` con `u = distancia/width`, sumando el imán anterior y el siguiente; es la misma forma de `senal_49e` de `sim.py`, sin su ruido (a 3,3 V: reposo 1,654 V, mínimo 1,232 V; en AO 1,869 y 1,502 V). El estímulo de la pieza es la frecuencia de paso de imanes (Hz); 0 = sin imán. `dip` y `width` describen el imán de referencia (N50 Ø5×3 a 4 mm, el de la estación). Pasar de viento a Hz es del montaje, no de la pieza: en la estación, K = 2,5 y tres imanes dan 0,75788 Hz por km/h (150 km/h = 113,7 Hz). La fase se integra al aceptar cada paso, así que cambiar la velocidad en caliente no da saltos. Simplificaciones: sin ruido, sin el LED de alimentación (va dentro de `iq`) y sin la resistencia de salida propia del 49E más allá de los 150 Ω.

### `hall-switch-module` — `HallSwitchModule` (KY-003)
A3144 de colector abierto frente al mismo rotor: conduce a masa (`ron` 25 Ω) cuando el campo relativo pasa de `on` (0,3 del pico) y suelta por debajo de `off` (0,2); LED con 1 kΩ de `+` a `S`. Los umbrales son inferidos (Bop/Brp típicos del A3144 frente al imán del proyecto), no medidos.

### `module-load` — `ModuleLoad` (AHT20+BMP280, E01-ML01DP5)
No se simula el bus: el módulo consume `iq` por su alimentación (1 mA el AHT20 midiendo; 20 mA el E01 a la escucha, 130 mA al transmitir, que no se modela) y, si la placa los trae, pone un pull-up `pullup` de cada línea `Bidirectional` a su alimentación (10 kΩ en SDA y SCL del AHT20+BMP280: valor típico, sin verificar en la placa). Sus magnitudes (temperatura, humedad, presión) van en `electrical.sensor` solo para que la interfaz las enseñe.

## Sensores con estímulo

`electrical.sensor` describe la magnitud física de la pieza: `kind` (la ley), y `quantities` con nombre, unidad, rango y valor de fábrica; la primera es la del estímulo (`ComponentInstance.Stimulus`, en `montaje.json`) y las demás solo se enseñan. `SensorQuantity.Label` rotula «Temperatura 25 °C» sin conocer la pieza.

| kind | Ley (`SensorModels`) | Parámetros |
|---|---|---|
| `ntc` | `R = r25·exp(b·(1/T − 1/298,15 K))` | `r25`, `b` (10 kΩ y 3950 K: 20,17 kΩ a 10 °C, 2,486 kΩ a 60 °C) |
| `ldr` | `R = min(dark, r10·(E/10 lx)^−gamma)`; a 0 lx, `dark` | GL5528: 15 kΩ, 0,6, 1 MΩ. GL5516: 7,5 kΩ (5–10 en la hoja), 0,5, 0,5 MΩ |
| `hall` | pasos de imán por segundo = estímulo · `hzPerUnit` | ver `hall-module` |
| `ambient` | ninguna (el bus no se simula) | — |

Un sensor resistivo se simula con la ley en su estímulo, y el valor de la pieza (`Value`, o el del catálogo) es su resistencia de referencia: R25 del NTC y R10 de la LDR. El estímulo de fábrica es justo el de referencia (25 °C, 10 lx), así que sin estímulo se simula lo que rotulan el esquema, el inspector y la lista de materiales; y escribir otro valor sigue contando aunque haya estímulo. El estímulo se cambia en caliente con `LiveSimulation.SetStimulus` (el `Resistor` vivo cambia de valor, el módulo Hall de frecuencia), sin rearmar ni volver a t = 0, igual que el potenciómetro (D-008); `EditorSession.SetStimulus` lo deja además como un paso de deshacer.

## Microcontrolador

`McuInputs`: cada pin `Input` o `Bidirectional` del micro carga su red con `inputOhms` (10 GΩ: la fuga de una entrada CMOS; la hoja del ESP32 solo da el máximo, 50 nA) hacia su masa, así que un GPIO deja de ser un nodo al aire. No se emula el firmware: ningún pin excita. `McuAdc.Read` (y `LiveSimulation.Adc`) convierte la tensión de un pin con `adc: true` en milivoltios y cuentas: conversión ideal y lineal sobre `adcFullScale` (3,3 V) con `adcBits` (12), y `InRange` dice si cae en la zona en que el ADC real es exacto (`adcMin`–`adcMax`: 0,15–2,45 V con 11 dB). Los pines `PowerOut` llevan `maxCurrent` (0,5 A el 3V3 y el 5V del DevKit: cifra de diseño, la hoja solo pide una fuente de 0,5 A); si el circuito pide más sale el aviso `SOBRECORRIENTE_SALIDA`. Simplificaciones: sin la capacidad del pin ni la carga de muestreo del ADC, sin su no linealidad por encima de 2,45 V, sin pull-ups internos y el propio consumo del ESP32 no entra en el reparto.

## Parámetros por pieza (`electrical.params`)

| Pieza | Parámetros |
|---|---|
| `LM358` | `vos` 2 mV, `ib` 45 nA, `dropHi` 0,9755 V, `dropLo` −19,7 mV, `knee` 25,85 mV, `gbw` 1 MHz, `slew` 0,63 V/µs, `vpair` 51,65 mV, `iclamp` 100 µA, `iq` 0,7 mA, `rout` 17,5 Ω, `iab` 38,4 µA, `isc` 40 mA, `isink` 20 mA |
| `MCP6002` | `avol` 4e5, `dropHi` y `dropLo` 25 mV, `gbw` 1 MHz, `slew` 0,6 V/µs, `iq` 0,2 mA, `isc` e `isink` 23 mA (sin offset ni polarización: CMOS) |
| `LM393` | `vos` 2 mV, `ron` 40 Ω, `response` 1,3 µs, `ib` 25 nA, `iq` 0,45 mA, `isink` 16 mA |
| `KY-024` | `rout` 150, `rao` 1k, `trimmer` 100k, `position` 0,5, `pullup` 10k, `rled` 1k, `vled` 1,8; `null` 0,5, `dip` 0,1266, `width` 0,1203, `swing` 0,21, estímulo en Hz de paso de imanes; comparador como el LM393; `iq` 8 mA |
| `KY-003_A3144` | `on` 0,3, `off` 0,2, `width` 0,1203, `ron` 25, `rled` 1k, `vled` 1,8, estímulo en Hz, `iq` 5 mA |
| `AHT20_BMP280` / `E01-ML01DP5` | `iq` 1 mA y `pullup` 10k / `iq` 20 mA |
| `ESP32_DevKit_*` | `inputOhms` 1e10, `adcFullScale` 3,3, `adcBits` 12, `adcMin` 0,15, `adcMax` 2,45 |

`dropLo` del LM358 es negativo a propósito: es donde quedaría el nodo con la etapa de entrada saturada del todo; en un seguidor la rodilla lo levanta antes y el suelo real es la curva de arriba. `dip` y `width` salen del imán del proyecto (N50 Ø5×3 a 4 mm, 464 G de pico por 0,9 mV/G a 3,3 V, y z/arco = 6,3 mm/52,4 mm). Un op-amp o comparador sin `params` usa los valores genéricos del constructor.

## Contactos y zener

- **KCD11:** dos terminales sin `bonds`; `Closed` controla su continuidad (1 mΩ cerrado, 1 GΩ abierto).
- **SPDT SS12D00:** común en pin 2, conectado a 1 con `Closed = false` y a 3 con `Closed = true`; contactos complementarios actualizables en vivo, sin `bonds` permanentes.
- **Rele_1CH:** COM–NC cerrado en reposo y COM–NO cerrado al excitar; ambos contactos siguen la misma bobina con histéresis.
- **Zener:** un único elemento agrupa el diodo directo y la rama inversa; publica la corriente terminal total positiva K→A y el multímetro lo cuenta como una sola pieza. Por encima de su `maxCurrent` en inversa (0,18 A el 1N4733) se pone al rojo como una resistencia sobrecargada.

## Cómo se verifica

- **Teoría a mano:** `tests\Unicomp.Core.Tests\BehaviorsTests.cs` cablea cada behavior y exige los valores que da la cuenta (regulación, dropout, recorte, umbrales con histéresis, tabla del puente, latch del 555, seguidor/inversor/comparador del op-amp), y `CatalogJsonTests` comprueba que las 15 piezas del catálogo exportado llevan su behavior y que la fábrica las despacha con los nombres de pin reales.
- **La estación meteorológica:** `EstacionMeteoTests` monta la estación de Sensores con piezas del catálogo (LM358, NTC, LDR, KY-024 o sus piezas sueltas con el LM393) y la compara a ±2 mV con ngspice y Proteus usando los macromodelos de fábrica; `EstacionModelosTests` prueba cada modelo nuevo con la cuenta a mano (op-amp, comparador, Hall, leyes de los sensores, estímulo deshacible, catálogo) y `EstacionMotorTests` los arreglos del motor (punto de operación, continuación, óhmetro). Tabla en `validacion-ngspice.md`.
- **Contra ngspice:** LDO, buck y op-amp tienen equivalente escribible como fuentes B con la **misma** función limitada del motor, así que el `.op` de los dos cae en el mismo punto fijo. El resto (lógica, optoacoplador, puente H, 555) no tiene primitiva ngspice comparable y queda cubierto por la teoría. Detalle y números en `validacion-ngspice.md`.
