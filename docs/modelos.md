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
Dos canales completos. Por canal: transconductancia `gm·(V+−V−)` con la diferencial saturada a ±Vsat (= 40 V/Avol, como el par real) sobre R‖C (R = 1 kΩ, Avol = 1e5, polo dominante a 10 Hz) y etapa de salida que sigue al nodo amplificado saturando a los rieles detrás de 50 Ω: VCC−1,5 V arriba y 0,01 V abajo en el LM358; el MCP6002 es rail-to-rail (`dropHi` = 0,1). La saturación de la diferencial es lo que mantiene finito el nodo de ganancia en lazo abierto. Al excitar, la corriente de salida baja del riel alto por `StampFeed`; el canal en reposo también drena sus ~0,2 mA. Simplificación: entrada sin corrientes de bias ni offset, un solo polo.

## Contactos y zener

- **KCD11:** dos terminales sin `bonds`; `Closed` controla su continuidad (1 mΩ cerrado, 1 GΩ abierto).
- **SPDT SS12D00:** común en pin 2, conectado a 1 con `Closed = false` y a 3 con `Closed = true`; contactos complementarios actualizables en vivo, sin `bonds` permanentes.
- **Rele_1CH:** COM–NC cerrado en reposo y COM–NO cerrado al excitar; ambos contactos siguen la misma bobina con histéresis.
- **Zener:** un único elemento agrupa el diodo directo y la rama inversa; publica la corriente terminal total positiva K→A y el multímetro lo cuenta como una sola pieza. Por encima de su `maxCurrent` en inversa (0,18 A el 1N4733) se pone al rojo como una resistencia sobrecargada.

## Cómo se verifica

- **Teoría a mano:** `tests\Unicomp.Core.Tests\BehaviorsTests.cs` cablea cada behavior y exige los valores que da la cuenta (regulación, dropout, recorte, umbrales con histéresis, tabla del puente, latch del 555, seguidor/inversor/comparador del op-amp), y `CatalogJsonTests` comprueba que las 15 piezas del catálogo exportado llevan su behavior y que la fábrica las despacha con los nombres de pin reales.
- **Contra ngspice:** LDO, buck y op-amp tienen equivalente escribible como fuentes B con la **misma** función limitada del motor, así que el `.op` de los dos cae en el mismo punto fijo. El resto (lógica, optoacoplador, puente H, 555) no tiene primitiva ngspice comparable y queda cubierto por la teoría. Detalle y números en `validacion-ngspice.md`.
