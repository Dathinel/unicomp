# Escribir un dispositivo

Puedes escribir el comportamiento digital de un componente sin recompilar Unicomp. El **nivel 2** usa un descriptor JSON. El **nivel 3** añade un módulo WebAssembly. En ambos casos describes los pines y las magnitudes que lee el dispositivo. Los identificadores van en inglés; los nombres y las explicaciones para quien usa la app, en español.

## Qué nivel elegir

| Nivel | Elígelo cuando… | Qué preparas |
|---|---|---|
| 1, C# integrado | Necesitas intervenir en el circuito eléctrico o en la física del simulador. | Código integrado en Unicomp; queda fuera de esta guía. |
| 2, descriptor | Tu sensor responde por registros I²C/SPI o por comandos I²C y puedes expresar su respuesta con fórmulas. | Un archivo `*.device.json`, formato 1. |
| 3, WebAssembly | Necesitas lógica, protocolos o memoria que no caben en las fórmulas. | El descriptor con `mode: "wasm"`, `abi: 1` y un `.wasm`. |

El contrato `IDeviceModel` v1 separa cuatro caras: eléctrica, digital, física y visual. Son opcionales salvo la identidad del modelo. El descriptor implementa registros, comandos y algunas entradas digitales. Wasm recibe eventos y puede publicar salidas y datos visuales. Estos formatos no permiten escribir una nueva estampación del circuito eléctrico ni exportan una llamada de física.

El banco llama a los dispositivos en un solo hilo y con tiempo de simulación en segundos. I²C llega por transacciones: inicio, byte escrito, byte pedido y fin. Un inicio repetido también cuenta como inicio. No tienes que simular cada flanco de SDA y SCL.

## El descriptor, campo a campo

Usa nombres JSON en `camelCase`. Las direcciones y los bytes escritos como texto aceptan hexadecimal (`"0x77"`) o decimal (`"119"`). En las expresiones usa números decimales, por ejemplo `88` para el identificador `0x58`.

| Campo | Contenido y efecto |
|---|---|
| `formatVersion` | `1`. Se rechazan versiones menores que 1 o mayores que la admitida. |
| `id`, `name`, `source` | Identificador del modelo, nombre visible y referencia opcional a la hoja de datos y sus apartados. |
| `bus` | `"i2c"`, `"spi"` o `"none"`. `stream` exige I²C y `registers` exige un bus. |
| `address` | Dirección I²C de 7 bits, sin desplazar. Para otros buses puedes poner `"0"`. |
| `mode` | `"registers"`, `"stream"` o `"wasm"`. |
| `supply` | Objeto con `min` y `max` de alimentación, en voltios. No define por sí solo un modelo de consumo. |
| `catalog` | Lista de enlaces a piezas existentes: `id` de la pieza, nombres `vdd`, `gnd`, y opcionalmente `sda`, `scl` y `pins`. Puede estar vacía al probar el descriptor aislado. |
| `catalog[].pins` | Diccionario del nombre de pin del modelo al nombre de pin de la pieza. Sin enlace explícito se usa el mismo nombre. |
| `quantities` | Lista de magnitudes: `name`, `label`, `unit`, `min`, `max`, `default`. El descriptor incorpora los valores de fábrica que falten. Las magnitudes pertenecen a la pieza y pueden compartirlas sus chips. |
| `constants` | Diccionario de constantes numéricas. |
| `state` | Diccionario de variables numéricas y sus valores iniciales. Las asignaciones `set` cambian este estado. |
| `definitions` | Diccionario de nombres y expresiones. Se evalúan con el contexto actual, con caché dentro de esa evaluación. |
| `solve` | Lista de cuentas enteras que se despejan: `name`, `min`, `max`, `law`, `target` y `decreasing` opcional, falso por omisión. La ley debe ser monótona en ese intervalo; la búsqueda elige el entero más cercano al objetivo. |
| `registers` | Mapa de registros; se detalla debajo. |
| `commands` | En `stream`, lista de comandos con `bytes` (lista de textos de bytes) y `set` opcional. Se aplica el primer prefijo que coincida al recibir fin o un nuevo inicio. Los bytes adicionales no impiden la coincidencia. |
| `read` | En `stream`, lista de campos de respuesta: `bits` de 1 a 32 y `value`, o `crc: "crc8-31"`. Se empaquetan primero los bits altos; el último byte se rellena con ceros por abajo. |
| `pins` | Lista de pines adicionales, cada uno con `name` y `role`. Alimentación y SDA/SCL se obtienen de `catalog`. |
| `addressPin` | Objeto `pin`, `high`: con el pin alto cambia la dirección I²C a `high`; con el pin bajo vuelve a `address`. Si falta en `pins`, se incorpora como entrada. |
| `spiReadBit` | Máscara de lectura del primer byte SPI en modo `registers`; por omisión `"0x80"`. Se retiran esos bits para obtener el puntero. |
| `wasm`, `abi` | En modo `wasm`, ruta relativa al módulo y versión de ABI, actualmente `1`. No se admiten rutas absolutas ni nombres que contengan `..`. Coloca el módulo junto al descriptor. |

### Los registros

| Campo de `registers[]` | Contenido y efecto |
|---|---|
| `address`, `name` | Dirección inicial, un byte, y nombre opcional para la tabla. Evita solapamientos y registros que crucen el final `0xFF`. |
| `bytes` | De 1 a 8; por omisión 1. Cada byte ocupa una dirección consecutiva. |
| `order` | `"be"` para el byte alto primero, o `"le"` para el bajo primero; por omisión `be`. |
| `access` | `"r"`, `"w"`, `"rw"` o `"w1c"`; por omisión `r`. `w1c` borra en el almacenamiento cada bit que recibe un 1; un 0 lo conserva. |
| `reset` | Texto de **un byte** que inicializa solo la primera dirección del registro al crear el modelo. El resto del almacenamiento empieza en cero. No ejecuta un reinicio completo al escribir un comando. |
| `value` | Expresión que calcula lo leído y sustituye al valor almacenado. Sin ella se lee el almacenamiento; un registro solo de escritura sin `value` lee cero. Los huecos leen `0xFF`. |
| `set` | Diccionario de asignaciones de estado al escribir cada byte permitido. `v` es ese byte, incluso en registros de varios bytes. Todas las asignaciones ven el estado anterior. |
| `fields` | Lista de campos informativos, con `name` y `bits`: `"7:5"` o `"3"`. No aplica máscaras automáticamente. |

En I²C, el primer byte escrito selecciona el puntero. Los siguientes escriben y lo incrementan. Las lecturas también lo incrementan y dan la vuelta tras `0xFF`. Al iniciar una lectura se captura la imagen de registros desde el puntero hasta el final del mapa: una ráfaga usa un mismo instante.

En SPI, declara pines `cs`, `sck`, `mosi` y `miso`. CS es activo bajo. El primer byte selecciona lectura o escritura y el puntero; los siguientes transfieren datos. Sin CS activo el descriptor devuelve `0xFF`.

En `stream`, la respuesta se calcula al empezar a leer. `crc8-31` usa polinomio `0x31`, inicio `0xFF`, y cubre **todos los bytes de respuesta acumulados** hasta ese campo. No reinicia el CRC por cada palabra; tenlo en cuenta antes de modelar un protocolo como SHT31.

### Papeles de pin

| `role` en `pins[]` | Papel |
|---|---|
| `input` | Entrada digital; también sirve para el pin de dirección. |
| `output` | Salida digital. |
| `pwm` | Entrada de una descripción PWM. |
| `cs` | Selección SPI, activa baja para el descriptor. |
| `sck` | Reloj SPI. |
| `mosi` | Entrada SPI desde el maestro. |
| `miso` | Salida SPI hacia el maestro. |
| `rx` | Entrada UART. |
| `tx` | Salida UART. |
| `onewire` | Pin 1-Wire. |

Estos son los únicos textos admitidos en `role`. Los papeles internos de alimentación, masa, SDA y SCL se crean a partir de `catalog`, no con textos `power`, `ground` o `i2cSda`. Declarar un papel no implementa el protocolo: el descriptor solo atiende sus registros/comandos, CS y el cambio de dirección. La ABI Wasm v1 tampoco ofrece una exportación de franjas 1-Wire.

### Las expresiones

Puedes usar `+`, `-`, `*`, `/`, `^`, paréntesis y comparaciones `<`, `>`, `<=`, `>=`, `==`, `!=`. Una comparación da 1 o 0. Las funciones disponibles son `if(condición, sí, no)`, `round`, `floor`, `ceil`, `abs`, `sqrt`, `min`, `max`, `sin`, `cos` y `tan`; también existe la constante `pi`. Las funciones trigonométricas interpretan números puros en grados. `round` redondea las mitades alejándose de cero.

Usa punto decimal y coma para separar argumentos. No hay operadores de bits, módulo `%` ni operadores lógicos: puedes extraer los bits bajos con `v - 4 * floor(v / 4)` y combinar condiciones con `if` anidados. `if` evalúa ambas ramas; evita divisiones inválidas incluso en la rama que no eliges.

El contexto contiene `t` (segundos simulados), `v` durante una escritura de registro, estado, magnitudes declaradas, constantes, cuentas de `solve` y definiciones. Las unidades de las magnitudes son etiquetas: para temperatura usa números como `25`, sin añadir `°C` a la fórmula. El evaluador procede del CAD, pero no convierte automáticamente las magnitudes del descriptor.

La validación comprueba formato, bus, modo, dirección, ABI, papeles, anchos, acceso, orden, bytes de reinicio, campos de bits y sintaxis de expresiones. Rechaza CRC distintos de `crc8-31`. No demuestra la monotonía de `solve`, no detecta todos los solapamientos ni comprueba al cargar que cada variable o función pueda evaluarse. Una expresión con nombre desconocido puede fallar al usarla: prueba las transacciones reales.

## Nivel 2: temperatura de un BMP280

Este ejemplo implementa un **subconjunto** del BMP280: temperatura con sobremuestreo ×1, presión omitida y una conversión forzada al escribir `0x21` en `ctrl_meas`. No implementa presión, filtro, modo normal ni los demás ajustes. Sustituye al BMP280 integrado al ensayarlo aislado; no conectes ambos modelos a `0x77`.

Referencia: Bosch Sensortec, **BMP280 Data sheet**, BST-BMP280-DS001-26, §3.6.2 (modo forzado), §3.8.1 (tiempo de medida), §3.11.3 (compensación) y §4.3 (registros). Los coeficientes son los del ejemplo de calibración que usa también el descriptor integrado de Unicomp.

| Dirección | Registro | Acceso y contenido del ejemplo |
|---|---|---|
| `0x88`–`0x89` | `dig_T1` | Lectura, 27504 sin signo, byte bajo primero. |
| `0x8A`–`0x8B` | `dig_T2` | Lectura, 26435 con signo, byte bajo primero. |
| `0x8C`–`0x8D` | `dig_T3` | Lectura, −1000 con signo, byte bajo primero. |
| `0xD0` | `id` | Lectura, `0x58`. |
| `0xE0` | `reset` | Escritura, `0xB6` reinicia el estado del ejemplo. |
| `0xF3` | `status` | Lectura, bit 3 `measuring`. |
| `0xF4` | `ctrl_meas` | Escritura `0x21`: temperatura ×1, presión omitida, modo forzado. Lee `0x21` mientras mide y `0x20` al terminar. |
| `0xFA`–`0xFC` | `temp` | Lectura, cuenta de 20 bits en los bits 23:4; antes de medir, cuenta `0x80000`. |

Guarda este contenido como `bmp280-temperature.device.json`. Es idéntico al archivo de prueba en `tests/Unicomp.Core.Tests/Datos/dispositivos/`.

```json
{
  "formatVersion": 1,
  "id": "bmp280-temperature-guide",
  "name": "BMP280: temperatura de ejemplo",
  "source": "Bosch BMP280, BST-BMP280-DS001-26: §3.6.2, §3.8.1, §3.11.3 y §4.3",
  "bus": "i2c",
  "address": "0x77",
  "mode": "registers",
  "supply": { "min": 1.71, "max": 3.6 },
  "catalog": [ { "id": "AHT20_BMP280", "vdd": "VDD", "gnd": "GND", "sda": "SDA", "scl": "SCL" } ],
  "quantities": [
    { "name": "T", "label": "Temperatura", "unit": "°C", "min": -40, "max": 85, "default": 25 }
  ],
  "constants": { "dig_T1": 27504, "dig_T2": 26435, "dig_T3": -1000, "duration": 0.00355 },
  "state": { "start": -1, "held": 25, "previous": 524288 },
  "definitions": {
    "busy": "if(start >= 0, if(t - start < duration, 1, 0), 0)",
    "t_fine": "floor((floor(adc_T / 8) - dig_T1 * 2) * dig_T2 / 2048) + floor(floor((floor(adc_T / 16) - dig_T1)^2 / 4096) * dig_T3 / 16384)",
    "t_100": "floor((t_fine * 5 + 128) / 256)",
    "result": "if(start < 0, 524288, if(busy == 1, previous, adc_T))"
  },
  "solve": [ { "name": "adc_T", "min": 0, "max": 1048575, "law": "t_100", "target": "round(held * 100)" } ],
  "registers": [
    { "address": "0x88", "bytes": 2, "order": "le", "name": "dig_T1", "value": "dig_T1" },
    { "address": "0x8A", "bytes": 2, "order": "le", "name": "dig_T2", "value": "dig_T2" },
    { "address": "0x8C", "bytes": 2, "order": "le", "name": "dig_T3", "value": "dig_T3" },
    { "address": "0xD0", "name": "id", "value": "88" },
    { "address": "0xE0", "name": "reset", "access": "w", "set": { "start": "if(v == 182, -1, start)", "held": "if(v == 182, 25, held)", "previous": "if(v == 182, 524288, previous)" } },
    { "address": "0xF3", "name": "status", "value": "busy * 8", "fields": [ { "name": "measuring", "bits": "3" } ] },
    { "address": "0xF4", "name": "ctrl_meas", "access": "rw", "value": "if(start < 0, 0, 32 + busy)",
      "set": { "start": "if(v == 33, t, start)", "held": "if(v == 33, T, held)", "previous": "if(v == 33, result, previous)" } },
    { "address": "0xFA", "name": "temp", "bytes": 3, "value": "result * 16" }
  ]
}
```

`set` guarda la temperatura al iniciar la conversión. Durante 3,55 ms simulados, el modelo mantiene `measuring` alto y conserva el resultado anterior. Es el tiempo fijo elegido para este ajuste, a partir de la fórmula de tiempo máximo del fabricante. Al terminar publica la muestra y vuelve a reposo. No reinicies una medida mientras siga ocupada.

La relación con la magnitud no es una escala inventada: `t_fine` y `t_100` reproducen la compensación entera de temperatura. `solve` busca la cuenta `adc_T` cuya compensación se aproxima a `round(held * 100)`. El firmware lee los seis bytes de calibración, extrae `adc_T = (msb << 12) | (lsb << 4) | (xlsb >> 4)` y aplica esa compensación para obtener grados Celsius. Los desplazamientos aparecen como divisiones y `floor` en el descriptor.

Para comprobarlo, lee `0xD0`: debe dar `0x58`. Escribe `[0xF4, 0x21]`, consulta `0xF3` y espera a que baje el bit 3. Luego selecciona `0xFA` y lee tres bytes. Con `T` de fábrica, la compensación debe dar aproximadamente 25 °C. Al cambiar `T`, la muestra anterior se conserva hasta otra conversión. La prueba comprueba también este comportamiento y el reinicio.

## Nivel 3: la ABI de dispositivo v1

El descriptor sigue describiendo la identidad, el bus, las magnitudes y los pines. El módulo ejecuta el comportamiento. No se enlaza WASI: no tienes acceso a archivos ni a red. Cada dispositivo tiene su propio almacén Wasmtime, hasta **16 MiB** de memoria lineal y, por omisión, **5 000 000 unidades de combustible por llamada**. No son milisegundos de simulación. El anfitrión C# puede ajustar `FuelPerCall`; no hay un campo JSON para ello.

Cuando se agota el combustible, la llamada termina en trampa. El dispositivo queda en rojo con la causa y las siguientes transacciones I²C reciben **NACK**. La simulación y los otros dispositivos siguen. Una firma incorrecta también deja un fallo; una importación ajena a las permitidas impide instanciar el módulo.

### Exportaciones del módulo

Todas son opcionales. La ausencia de `dev_i2c` contesta NACK; la de `dev_spi` devuelve `0xFF`. Exporta `memory` si usas punteros en las llamadas al anfitrión. `i32` es un entero de 32 bits, `i64` de 64 y `f64` un número de doble precisión. `void` indica que no hay resultado.

| Nombre | Firma | Cuándo se usa |
|---|---|---|
| `memory` | Memoria lineal | Bytes que pueden leer las importaciones; no es una función. |
| `dev_init` | `() → void` | Una vez, al unir el modelo al anfitrión. |
| `dev_i2c` | `(kind: i32, data: i32, t: f64) → i32` | Un evento I²C, según la tabla siguiente. |
| `dev_spi` | `(mosi: i32, t: f64) → i32` | Un byte SPI; devuelve el byte MISO. |
| `dev_pin` | `(pin: i32, level: i32, t: f64) → void` | Cambio de entrada digital, nivel 0 o 1. |
| `dev_pwm` | `(pin: i32, period_ps: i64, high_ps: i64, t: f64) → void` | Descripción PWM en picosegundos; inactivo lleva `high_ps = 0`. |
| `dev_uart` | `(byte: i32, t: f64) → void` | Un byte recibido por UART. |
| `dev_timer` | `(tag: i32, t: f64) → void` | Evento que pediste con `host_schedule`. |

Los índices de pin son su posición, desde cero, en `pins` del descriptor. No cuentan VDD, GND ni los pines añadidos a partir de `catalog`. Todos los argumentos `t` están en segundos simulados. La implementación v1 usa `dev_timer`, sin exportación `dev_tick`.

| `kind` I²C | `data` | Resultado de `dev_i2c` |
|---|---|---|
| 0, inicio o inicio repetido | 1 si es lectura, 0 si es escritura | 0 para ACK; cualquier otro valor para NACK. |
| 1, escritura | Byte recibido | 0 para ACK; cualquier otro valor para NACK. |
| 2, lectura | No lo uses | Byte de 0 a 255; −1 para NACK. Cualquier resultado fuera de ese intervalo también da NACK. |
| 3, fin | No lo uses | 0 para ACK; cualquier otro valor para NACK. |

### Importaciones del anfitrión

Importa estas funciones del módulo **`unicomp`**, con las firmas exactas. En cada pareja `ptr, len`, ambos son `i32`: desplazamiento y longitud **en bytes** de un texto UTF-8 en `memory`, sin exigir terminador cero. Los accesos fuera de memoria provocan una trampa.

| Nombre | Firma | Efecto |
|---|---|---|
| `host_time` | `() → f64` | Tiempo actual del mundo en segundos. |
| `host_schedule` | `(t: f64, tag: i32) → void` | Agenda un `dev_timer` en el instante absoluto `t`, que debe ser finito. |
| `host_set_pin` | `(pin: i32, level: i32) → void` | Salida a 1, 0 o −1 para alta impedancia. El índice debe existir. |
| `host_param` | `(ptr: i32, len: i32, fallback: f64) → f64` | Parámetro de la pieza o valor alternativo. |
| `host_quantity` | `(ptr: i32, len: i32) → f64` | Magnitud de la pieza; si no existe devuelve NaN. |
| `host_log` | `(ptr: i32, len: i32) → void` | Texto en el registro, bajo el bus `Wasm`. |
| `host_visual` | `(ptr: i32, len: i32, value: f64) → void` | Valor visual con nombre; admite hasta 64 nombres distintos. |
| `host_text` | `(ptr: i32, len: i32) → void` | Texto de la representación visual. |
| `host_framebuffer` | `(ptr: i32, w: i32, h: i32) → void` | Copia `w * h * 4` bytes RGBA; cada dimensión debe estar entre 1 y 1024. |

El guardado de Wasm copia la memoria lineal exportada y los valores visuales numéricos. No guarda globales de Wasm, texto ni framebuffer. Conserva el estado que quieras restaurar en memoria lineal. `addressPin` lo aplica `DescriptorDevice`; `WasmDevice` mantiene la dirección de su ficha. Tampoco crea una tabla de registros a partir de `registers`.

### Un termómetro mínimo en C

Este es un dispositivo didáctico, con protocolo propio: dirección `0x40`, solo lectura, dos bytes en orden alto primero y centésimas de grado sin signo. Al empezar una lectura toma `T * 100` y trunca hacia cero. El ejemplo admite temperaturas de 0 a 85 °C. Rechaza escrituras y un tercer byte de lectura. No emula el BMP280 anterior.

Guarda este descriptor como `thermometer.device.json`. `Guide_Thermometer` es el identificador ilustrativo de una pieza: para usarlo en un montaje enlázalo al identificador y a los nombres de pin de tu pieza existente.

```json
{
  "formatVersion": 1,
  "id": "guide-thermometer",
  "name": "Termómetro didáctico",
  "bus": "i2c",
  "address": "0x40",
  "mode": "wasm",
  "wasm": "thermometer.wasm",
  "abi": 1,
  "supply": { "min": 1.8, "max": 3.6 },
  "catalog": [ { "id": "Guide_Thermometer", "vdd": "VDD", "gnd": "GND", "sda": "SDA", "scl": "SCL" } ],
  "quantities": [ { "name": "T", "label": "Temperatura", "unit": "°C", "min": 0, "max": 85, "default": 25 } ]
}
```

Guarda el programa como `thermometer.c`:

```c
__attribute__((import_module("unicomp"), import_name("host_quantity")))
extern double host_quantity(const char *name, int length);

static int raw;
static int index;

__attribute__((export_name("dev_i2c")))
int dev_i2c(int kind, int data, double t)
{
    (void)t;
    if (kind == 0) {
        if (data == 0) return 1;
        raw = (int)(host_quantity("T", 1) * 100.0);
        index = 0;
        return 0;
    }
    if (kind == 2) {
        if (index >= 2) return -1;
        return (raw >> (8 * (1 - index++))) & 255;
    }
    if (kind == 3) return 0;
    return 1;
}
```

Con un Clang instalado que incluya el destino WebAssembly y el enlazador `wasm-ld`, compila en la carpeta del ejemplo:

```powershell
clang --target=wasm32 -nostdlib -Wl,--no-entry -Wl,--export-dynamic -Wl,--export-memory -Wl,--max-memory=16777216 -O2 thermometer.c -o thermometer.wasm
```

No necesitas WASI, biblioteca estándar ni `main`. El atributo `export_name` conserva el nombre de la ABI; `import_module` e `import_name` identifican la única importación usada. No añadas funciones de archivos, reloj del sistema o red.

### El mismo termómetro en WAT

Esta es la versión textual de WebAssembly del programa anterior. Guarda `thermometer.wat`. `raw` e `index` viven en los desplazamientos 16 y 20 de memoria; la cadena `T` empieza en 0. Una página son 64 KiB; 256 páginas son 16 MiB.

```wat
(module
  (import "unicomp" "host_quantity" (func $quantity (param i32 i32) (result f64)))
  (memory (export "memory") 1 256)
  (data (i32.const 0) "T")
  (func (export "dev_i2c") (param $kind i32) (param $data i32) (param $t f64) (result i32)
    (local $index i32)
    (if (i32.eqz (local.get $kind))
      (then
        (if (i32.eqz (local.get $data)) (then (return (i32.const 1))))
        (i32.store (i32.const 16)
          (i32.trunc_f64_s (f64.mul (call $quantity (i32.const 0) (i32.const 1)) (f64.const 100))))
        (i32.store (i32.const 20) (i32.const 0))
        (return (i32.const 0))))
    (if (i32.eq (local.get $kind) (i32.const 2))
      (then
        (local.set $index (i32.load (i32.const 20)))
        (if (i32.ge_u (local.get $index) (i32.const 2)) (then (return (i32.const -1))))
        (i32.store (i32.const 20) (i32.add (local.get $index) (i32.const 1)))
        (return
          (i32.and
            (i32.shr_u (i32.load (i32.const 16)) (i32.mul (i32.sub (i32.const 1) (local.get $index)) (i32.const 8)))
            (i32.const 255)))))
    (if (i32.eq (local.get $kind) (i32.const 3)) (then (return (i32.const 0))))
    (i32.const 1)))
```

Para obtener el binario puedes usar `wat2wasm thermometer.wat -o thermometer.wasm` si ya tienes esa herramienta. Las pruebas usan `WasmDevice.FromWat`, que hace la conversión con Wasmtime. Instala el descriptor junto al binario, no junto al WAT como sustituto del binario.

Con `T = 25`, una lectura de dos bytes debe devolver `09 C4`: 2500 centésimas. Si cambias `T` durante la ráfaga, sus dos bytes siguen perteneciendo a la muestra inicial. Otra lectura con `T = 30` devuelve `0B B8`.

## Probar y preparar la instalación

Los archivos de ambos ejemplos están en `tests/Unicomp.Core.Tests/Datos/dispositivos/`. `GuideExampleTests` carga el JSON del BMP280 desde ahí y prueba identificador, calibración, ocupado, conversión de fábrica, retención de muestra y reinicio. La prueba `[WasmFact]` compila el WAT de esa misma carpeta, usa `TestDeviceHost` y comprueba ACK, NACK y muestras por I²C.

Desde la raíz del repositorio ejecuta:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File build\probar.ps1 -Filtro Unicomp.Core.Tests.Devices
```

La compilación exige cero advertencias. Si falta `native\bin\wasmtime\wasmtime.dll`, las pruebas `[WasmFact]` se muestran como omitidas. Eso no comprueba que tu módulo funcione: repite la prueba en un entorno que ya tenga Wasmtime.

## Instalarlo como paquete

Un dispositivo se instala como un **paquete de componentes**: una carpeta con `paquete.json` en la raíz y los archivos que nombran sus elementos. El formato es el de los paquetes de Rodaje (`externo/rodaje/docs/formato-paquete.md`), con `"kind": "component"` y `"unicomp"` en `apps`:

```json
{
  "formatVersion": 1,
  "id": "termometros-del-aula",
  "version": "1.0.0",
  "kind": "component",
  "name": "Termómetros del aula",
  "author": "Tu nombre",
  "license": "CC0-1.0",
  "apps": ["unicomp"],
  "items": [
    { "id": "termometro", "kind": "device", "name": "Termómetro didáctico", "file": "dispositivos/thermometer.device.json" },
    { "id": "sensor", "kind": "part", "name": "Sensor del aula", "file": "piezas/sensor.json" },
    { "id": "modelo", "kind": "model", "name": "Modelo 3D", "file": "modelos/sensor.glb" }
  ]
}
```

| Elemento | Qué es |
|---|---|
| `device` | Un `*.device.json`. Si es de nivel 3, su `.wasm` va junto a él (el nombre de `wasm` es relativo a la carpeta del descriptor). |
| `part` | Una ficha del catálogo (una entrada de `catalogo.json`, formato en `docs/biblioteca.md`); su `file` (el GLB) es relativo a la carpeta del paquete. |
| `model` | Un archivo del paquete que solo se comprueba que exista (el GLB de una ficha). |

Copia la carpeta a `%LOCALAPPDATA%\Unicomp\complementos\paquetes\<id>\` (o a `complementos\paquetes` dentro de la carpeta de `UNICOMP_DATOS`) y abre Unicomp. Al arrancar, sus dispositivos entran en el registro de modelos y sus fichas en el catálogo:

- Un paquete roto no impide los demás: el aviso dice cuál y por qué (falta `license`, una ruta sale del paquete, un descriptor de una Unicomp más nueva…).
- Si el mismo `id` está dos veces, gana la versión mayor.
- Una ficha con el id de una pieza que ya está en el catálogo no se carga; su dispositivo sí puede ir en una pieza oficial, detrás de los que trae Unicomp.
- Un elemento de un tipo que esta Unicomp no conoce se omite con una nota.
- Lo instalado desde una carpeta local **no está firmado** y se avisa. Un descriptor es dato; el `.wasm` es código, y por eso corre aislado y con combustible.

Los archivos van en UTF-8, un JSON hasta 1 MB y un `.wasm` hasta 8 MB. Instalar desde un `.paquete` (el zip, el índice y la firma) lo hará el instalador de Rodaje.

## Dispositivos que trae Unicomp

Estas piezas del catálogo ya llevan su modelo: las colocas, las cableas y al simular hacen lo suyo sin instalar nada. Todos son propios (nivel 1) salvo el MPU6050 y los dos sensores del módulo `AHT20_BMP280`, que son descriptores (nivel 2) como los de esta guía; están en `src\Unicomp.Core\Cosim\Devices\`. Sin simular, la sección Comportamiento del inspector ya dice qué modelos lleva la pieza elegida; simulando enseña sus registros con sus campos, el registro de transacciones y un deslizador por cada magnitud.

Los ajustes como `direccion`, `oscilador`, `pasosPorVuelta` o `pasosMaxPorSegundo` son parámetros de la ficha eléctrica de la pieza (los `params` de `electrico.json`), no del ejemplar montado: para otro valor hace falta una ficha propia, instalada como paquete.

### Servo SG90 y MG996R

Servos de modelismo: el ancho del pulso de control fija el ángulo objetivo y el brazo va hacia él a la velocidad sin carga de su hoja de datos. Modelos `servo-sg90` (pieza `Servo_SG90`) y `servo-mg996r` (`Servo_MG996R`).

- **Cableado y alimentación.** El cable de la pieza termina en su conector hembra JR de tres hilos: `S` (naranja o amarillo: la señal de control PWM), `+` (rojo: positivo de alimentación) y `-` (marrón o negro: masa común). La ficha técnica admite tensiones de 4,8 a 6,0 V en el SG90 y de 4,8 a 7,2 V en el MG996R.
  - *Señal (`S`):* se conecta directamente a un GPIO del microcontrolador (por ejemplo G13) o a una salida `PWMn` del PCA9685. Los pines GPIO del ESP32 operan a 3,3 V y entregan un máximo de 12–20 mA por pin: **nunca intentes alimentar el servo conectando su pin `+` a un pin GPIO del micro**.
  - *Alimentación desde la placa (`+` y `-`):* solo para un servo que nunca se atasca: el pin `+` desde el pin `5V` de la placa ESP32 (que toma los 5 V del USB del PC y da como mucho 500 mA en el modelo) y el `-` al `GND`. Si el brazo se bloquea contra un tope, el SG90 pide 650 mA, el pin 5V se sobrecarga y la simulación se detiene con «Sobrecarga de U1.5V»; para eso usa la fuente externa de abajo.
  - *Alimentación con fuente externa:* en reposo el servo consume apenas unos 10 mA, pero bajo esfuerzo mecánico o si el brazo se bloquea contra un tope, la corriente se dispara bruscamente hasta **650 mA en el SG90** y hasta **2,5 A en el MG996R**. El regulador de la placa ESP32 no soporta esta demanda y sufre caídas de tensión (brownout) que reinician el microcontrolador. Para montajes con varios servos o con simulación física activa, el `+` y el `-` deben provenir de una **fuente de alimentación externa dedicada** (una fuente de 5 V o un convertidor buck conectado a 12 V). En este caso, une siempre el terminal `-` de la fuente externa con el pin `GND` del ESP32 para compartir la referencia de masa común.
  - *Desde un PCA9685:* la lógica se alimenta desde `IN.VCC` (3,3 V o 5 V) y la potencia de los servos se conecta a su bornera de tornillo `T.V+` y masa.
  - *En la física:* con la física y el `+` cableados, el par motor y la velocidad de desplazamiento salen de la tensión calculada por el circuito en tiempo real (por debajo de 3,5 V el servo se reinicia y se suelta); sin cablear, se asume la tensión nominal de 4,8 V.
- **El modelo.** Acepta pulsos de 300 a 3000 µs con un periodo de al menos 2,5 ms (los flancos sueltos se entienden a 20 ms). El ancho manda el ángulo: de 500 a 2400 µs para 180° en el SG90 (el recorrido de las bibliotecas Servo y ESP32Servo) y de 500 a 2500 µs en el MG996R. Dentro de la banda muerta (10 µs el SG90, 5 µs el MG996R) un cambio de pulso no mueve el objetivo. El brazo nace a 90° y corre a 0,1 s/60° (SG90) o 0,17 s/60° (MG996R) a 4,8 V; sin pulsos se queda donde está.
- **Se ve.** En el 3D gira el cuerno del servo desde el centro de su recorrido. En Comportamiento no hay registros ni transacciones: su estado es el propio movimiento.
- **Con física.** El brazo es el de la física, con su par y su carga (ver [fisica.md](fisica.md)).

### Driver de paso a paso A4988 o TMC2208 con un NEMA 17

Cada flanco de subida de STEP avanza un micropaso en el sentido de DIR. Modelos `a4988` (pieza `A4988`) y `tmc2208` (`TMC2208`); el motor es la pieza `NEMA17_17HS4401` (200 pasos por vuelta, el parámetro `pasosPorVuelta` de la ficha del driver).

- **Cableado.** Los pines de la pieza llevan su prefijo: `A4988_STEP`, `A4988_DIR`, `A4988_EN`, `A4988_MS1`–`A4988_MS3`, `A4988_SLP`, `A4988_RST`, `A4988_VDD` (3,0 a 5,5 V de lógica) y `A4988_GND`; el TMC2208 los mismos con `TMC2208_`, sin SLP ni RST. Las salidas `1A`, `1B`, `2A` y `2B` van a los cuatro hilos del motor: `A+` (negro) y `A-` (verde) de la bobina A, `B+` (rojo) y `B-` (azul) de la bobina B. EN es activo bajo: alto suelta el motor y al aire cuenta como bajo (en el modelo no hay pull-up en EN). En el A4988, SLP va a VDD por una resistencia de 10 kΩ de la placa (queda alto solo), pero RST al aire queda bajo y la placa no da pasos, como la real: hay que llevarlo alto.
- **El modelo.** La resolución la fijan los pines MS tal como están en el instante del paso:

| Driver | Índice | Micropasos |
|---|---|---|
| A4988 | MS1 + 2·MS2 + 4·MS3 | 0 → 1, 1 → 2, 2 → 4, 3 → 8, 4 a 7 → 16 |
| TMC2208 | MS1 + 2·MS2 | 0 → 8, 1 → 2, 2 → 4, 3 → 16 |

  Las resistencias internas de la hoja sí están en el circuito: pull-down de 100 kΩ en MS1 y de 50 kΩ en MS2 y MS3 (A4988: con los MS al aire da pasos enteros) o de 100 kΩ en los dos (TMC2208: al aire da ×8). RESET bajo lleva el traductor a su origen: la cuenta de micropasos vuelve a 0 y el eje se queda donde estaba. El TMC2208 interpola a 256 según su hoja; el modelo cuenta el micropaso de la tabla.
- **Se ve.** En el 3D gira el eje del motor enchufado al pin `1A` (`angle@A4988_1A` o `angle@TMC2208_1A`: lo mueve la pieza conectada ahí que tenga parte móvil, como el NEMA 17). En Comportamiento: «Estado» (ACTIVO, DIR, EN, SLEEP, RESET) y «Micropasos» (la cuenta con signo).
- **No simula aún.** Las bobinas no se estampan en el MNA: ni corriente del motor ni límite de par (llegan con F5 y la física). Del TMC2208 solo el modo autónomo: sin su UART ni el pin PDN.

### ULN2003 con el 28BYJ-48

La placa ULN2003 con su motor de cinco hilos. Modelo `uln2003-28byj48` (pieza `ULN2003`) con el `28BYJ-48` en su zócalo de cinco pines: `A`, `B`, `C` y `D` (las salidas 1 a 4, a los hilos azul, rosa, amarillo y naranja del motor) y `COM` (el rojo, el común a `+`).

- **Cableado.** `+` es la alimentación (5 a 12 V) y `−` la masa común; `IN1`–`IN4` son las entradas de las bobinas e `IN5`–`IN7` quedan sin uso.
- **El modelo.** La posición sale de la secuencia de bobinas encendidas, en medios pasos: 8 por ciclo eléctrico (IN1; IN1+IN2; IN2; IN2+IN3; IN3; IN3+IN4; IN4; IN4+IN1, el orden de la biblioteca Stepper y del HALF4WIRE de AccelStepper). Adelantar una fase es un medio paso, dos fases un paso entero y la opuesta no define sentido; los cambios dentro de 50 µs cuentan como uno solo (los cuatro pines cambian uno tras otro en pocos µs). Son 64 medios pasos por vuelta del rotor con la reductora real de 63,68395:1: unos 4076 medios pasos por vuelta del eje (la hoja dice 5,625°/64 por medio paso, que serían 4096). Por encima del máximo de arrastre (parámetro `pasosMaxPorSegundo`, 1000 medios pasos por segundo a 5 V) los pasos se pierden, como en el motor real.
- **Se ve.** En el 3D gira el eje del 28BYJ-48. En Comportamiento: «Bobinas» (IN1–IN4), «Medios pasos» y «Pasos perdidos»; cada paso perdido deja una línea en el registro.
- **No simula aún.** La corriente de las bobinas en el MNA ni la inercia del rotor (F5).

### PCA9685

Dieciséis salidas PWM de 12 bits por I²C, para servos o LED. Modelo `pca9685` (pieza `PCA9685`, hoja NXP rev. 4).

- **Cableado.** `IN.VCC` y `IN.GND` (2,3 a 5,5 V), `IN.SDA` y `IN.SCL`, `IN.OE` (habilitación, activa baja) y `PWM0` a `PWM15` hacia los servos. Dirección 0x40 de fábrica; la cambia el parámetro `direccion` (los puentes A0–A5 de la placa). Los pines `OUT.*` son el encadenado hacia otro PCA9685 y `T.V+` la bornera de potencia: el modelo no los usa.
- **El modelo.** Los registros del §7.3 de la hoja con auto-incremento (MODE1.AI: el puntero recorre 0x00–0x45 y vuelve; desde ALL_LED y PRE_SCALE sube hasta 0xFF). MODE1 nace en 0x11 (dormido y todo apagado); cada canal tiene sus fases ON/OFF de 12 bits con los bits de «todo encendido» y «todo apagado» (OFF gana); ALL_LED escribe los dieciséis a la vez; PRE_SCALE solo se escribe dormido y no baja de 3; RESTART reanuda las salidas con sus valores tras dormir; OE alto las apaga todas. El periodo de cada canal es 4096·(PRE_SCALE+1)/25 MHz (con el 0x1E de fábrica, unos 200 Hz; el oscilador es el parámetro `oscilador`, 25 MHz) y sale como un PWM exacto, con su fase, hacia lo que cuelgue del canal.
- **Se ve.** En el 3D, lo que cuelga de un canal hace lo suyo: un servo va a su ángulo. En Comportamiento: MODE1 (RESTART, EXTCLK, AI, SLEEP, SUB1–3, ALLCALL), MODE2 (INVRT, OCH, OUTDRV, OUTNE), LED0–LED15 (ON, ON_FULL, OFF, OFF_FULL) y PRE_SCALE, más las transacciones I²C.
- **No simula aún.** El retardo del oscilador al despertar (las salidas vuelven en cuanto baja SLEEP), EXTCLK ni las direcciones de llamada (SUB1–3 y ALLCALL se guardan, pero solo contesta a la suya); de MODE2 solo se aplica INVRT, y la bornera V+ no lleva corriente: en el MNA cada canal es su tensión media.

### LCD 1602 en paralelo

El LCD de 16×2 con el controlador HD44780U, en azul o en verde. Modelo `lcd1602` (piezas `LCD_1602_Azul` y `LCD_1602_Verde`).

- **Cableado.** `VDD` y `VSS` (4,5 a 5,5 V), `RS`, `RW`, `E` y `D0`–`D7`; cada bajada de E con RW bajo escribe lo que hay en el bus (en 4 bits solo cuentan D4–D7, dos ciclos por byte). La pieza trae también `V0` (contraste) y `A`/`K` (luz de fondo): el modelo no los usa y la luz se da por encendida.
- **El modelo.** El HD44780 de la tabla 6 de su hoja: DDRAM de 80 bytes (línea 1 en 0x00–0x27, línea 2 en 0x40–0x67), CGRAM de 8 caracteres propios, modo de entrada, desplazamiento del cursor y de la pantalla, encendido, cursor y parpadeo, interfaz de 8 y de 4 bits con la secuencia de arranque por software de la fig. 24, y ocupado el tiempo de cada instrucción: 37 µs, y 1,52 ms para borrar o volver al inicio. La ROM de caracteres es la A00 (0x7E es «→», 0x7F «←», 0xDF «°»).
- **Se ve.** En el 3D, la pantalla se pinta como textura sobre el área del GLB, con el color de la pieza, el cursor y el parpadeo (medio segundo cada fase). En Comportamiento: «Dirección (AC)», «Modo» (I/D, S), «Pantalla» (D, C, B), «Función» (DL, N) y «Desplazamiento»; en el registro, cada escritura queda como `orden` o `dato` en el bus `lcd`.
- **No simula aún.** Con RW alto el LCD no saca el bus hacia el micro: leer el ocupado en paralelo no funciona (LiquidCrystal no lee). Tampoco el contraste de V0 ni la corriente de la luz.

### LCD 1602 con mochila I²C

El mismo HD44780 detrás de un PCF8574T. Modelo `lcd1602-i2c` (pieza `LCD_1602_I2C`).

- **Cableado.** `VCC`, `GND`, `SDA` y `SCL` (el LCD pide sus 4,5 a 5,5 V en VCC; SDA y SCL con sus pull-ups como en cualquier I²C). Dirección 0x27 con A0–A2 al aire; la cambia el parámetro `direccion` (en el PCF8574AT sería 0x3F).
- **El modelo.** Cada byte escrito por I²C es el puerto P0–P7, que va al LCD como RS = P0, RW = P1, E = P2, luz de fondo = P3 y D4–D7 = P4–P7: la conexión que supone LiquidCrystal_I2C. Una bajada de E con RW bajo escribe el nibble. Leer devuelve el puerto, cuasi bidireccional: un 1 escrito lee lo que pone el LCD, así que con RW y E altos sí llegan el ocupado y la dirección (el nibble alto en la primera lectura, el bajo en la segunda).
- **Se ve.** Igual que el paralelo, pero con la luz obedeciendo a P3. En Comportamiento se añade «Puerto PCF8574» (RS, RW, E, LUZ, D7–D4) a los registros del HD44780, y las transacciones I²C.
- **No simula aún.** Los puentes A0–A2 no son pines: la dirección solo cambia con `direccion`.

### OLED SSD1306

Pantalla OLED de 128×64 con el SSD1306 por I²C. Modelo `ssd1306` (pieza `OLED_0.96_SSD1306`, hoja Solomon Systech rev. 1.1).

- **Cableado.** `VCC`, `GND`, `SDA` y `SCL` (3,0 a 5,5 V). Dirección 0x3C; 0x3D con SA0 alto, por el parámetro `direccion`.
- **El modelo.** El byte de control (Co, D/C#) del §8.1.5.2: con Co en 0, lo que sigue hasta el STOP son datos de pantalla u órdenes según D/C#; con Co en 1, un solo byte y de vuelta a esperar control. Las órdenes de la tabla 9 con sus argumentos: direccionamiento horizontal, vertical o por páginas (por páginas de fábrica), ventana de columnas (0x21) y de páginas (0x22), línea de inicio, contraste (0x7F de fábrica), remap de segmentos, sentido del barrido de COM, desplazamiento de la imagen, inversión, «todo encendido», multiplex, bomba de carga y encendido. Para ver algo hacen falta las dos: encendido (0xAF) y bomba de carga (0x8D con 0x14). Leer por I²C da el byte de estado, con el bit 6 alto si está apagada.
- **Se ve.** El framebuffer se pinta como textura de 128×64 sobre la pieza: píxeles blancos con el nivel que da el contraste y fondo negro. En Comportamiento: «Direccionamiento», «Columnas», «Páginas», «Contraste», «Bomba de carga», «Estado» (ON, INV, REMAP, COM, SCROLL), «Puntero» (COLUMNA, PÁGINA), las transacciones I²C y una línea `orden` si un STOP corta una orden a la mitad.
- **No simula aún.** El desplazamiento continuo (0x26, 0x27, 0x29 y 0x2A se aceptan y apuntan SCROLL, pero la imagen queda quieta); las órdenes de reloj, precarga, patas COM y VCOMH (0xD5, 0xD9, 0xDA y 0xDB) y el fundido (0xA3) se tragan sin efecto; la lectura da solo el estado, no la GDDRAM; y el modo SPI no está (la pieza no trae esos pines).

### DS18B20

El termómetro digital por bus 1-Wire. Modelo `ds18b20` para las piezas `DS18B20` (encapsulado plástico TO-92) y `DS18B20_sonda` (sonda sumergible tubular de acero inoxidable de Ø6 × 50 mm con cable de tres hilos).

- **Formatos y cableado:**
  - *Cápsula TO-92 (`DS18B20`):* mirando la cara plana frontal serigrafiada con las tres patas hacia abajo, de izquierda a derecha (pines 1 a 3) son: `GND` (pin 1, masa), `DQ` (pin 2, línea de datos bidireccional) y `VDD` (pin 3, alimentación de 3,0 a 5,5 V).
  - *Sonda estanca (`DS18B20_sonda`):* cable de 3 hilos de colores: `VDD` (hilo rojo), `DQ` (hilo amarillo) y `GND` (hilo negro).
  - *Resistencia de pull-up de 4,7 kΩ en el pin DQ:* el bus 1-Wire funciona mediante un único hilo bidireccional (`DQ`) en configuración de drenador abierto (open-drain). El sensor o el micro pueden tirar de la línea a nivel bajo (0 V), pero dependen de una resistencia externa para devolver la línea a nivel alto. Por ello, es **obligatorio conectar una resistencia de pull-up de 4,7 kΩ entre el pin DQ y VDD** (3,3 V o 5 V). Sin esta resistencia, la línea queda flotante en alta impedancia, impidiendo que el micro reciba el pulso de presencia o las lecturas (daría lecturas erróneas como −127 °C u 85 °C). El pin `DQ` se conecta a un GPIO del microcontrolador (por ejemplo GPIO4).
- **El modelo.** 1-Wire síncrono por llamadas en el emulador (layout 1.2): el micro emulado ve los flancos y conversaciones de DQ con exactitud temporal. Reinicio con la línea baja 480 µs o más (se acepta desde 300 µs) y pulso de presencia (el sensor baja DQ unos 30 µs después y la mantiene baja 120 µs); franjas de escritura (bajo menos de 35 µs es un 1) y de lectura (si toca mandar un 0, baja DQ durante 30 µs desde el flanco del maestro).
- ROM de 64 bits con familia 0x28, número de serie de la semilla del montaje y CRC8 de Maxim; órdenes de ROM READ (0x33), MATCH (0x55), SKIP (0xCC), SEARCH (0xF0) y ALARM SEARCH (0xEC), que solo contesta si la alarma salta (la lectura entera llega a TH o baja a TL). De función: CONVERT T (0x44), READ y WRITE SCRATCHPAD (0xBE y 0x4E), COPY (0x48), RECALL (0xB8) y READ POWER SUPPLY (0xB4).
- CONVERT T tarda lo de la tabla 2 de la hoja: 93,75 ms a 9 bits y el doble por cada bit más, hasta 750 ms a 12. Mientras dura, y durante los 10 ms del COPY a la EEPROM, las lecturas dan 0; al acabar, 1. Al encender marca 85 °C y el bloc arranca con TH = 75, TL = 70 y 12 bits de resolución.
- **Se ve.** En el 3D se representa como un transistor TO-92 o como la sonda con su cable. En Comportamiento: «Temperatura» (SIGNO, ENTERO, FRACCIÓN), «TH», «TL», «Configuración» (la resolución R), «CRC» y «ROM» (FAMILIA, SERIE, CRC); en el registro `1-Wire` quedan los reinicios y las órdenes.
- **Deslizador.** `T`, la temperatura: de −55 a 125 °C, 25 de fábrica; el modelo la redondea a la resolución configurada.
- **No simula aún.** La alimentación parásita: READ POWER SUPPLY siempre contesta 1, alimentado por VDD. De WRITE SCRATCHPAD solo cuentan TH, TL y la resolución (los bits 6 y 5; el resto del byte queda fijo).

### Sensor Hall lineal SS49E

Sensor magnético de efecto Hall lineal en cápsula TO-92S (pieza `SS49E`, comportamiento `hall-linear`). Es el mismo transductor 49E del módulo KY-024 de la estación meteorológica, pero en componente suelto de tres patas, sin comparador LM393 ni potenciómetro.

- **Pines y cableado:** mirando la cara frontal marcada con «49E» y las patas hacia abajo, de izquierda a derecha (de -x a +x):
  - Pin 1 (`VCC`): alimentación positiva de 3,0 a 6,5 V (típicamente 5 V o 3,3 V; consumo ~6 mA).
  - Pin 2 (`GND`): masa común (0 V).
  - Pin 3 (`OUT`): salida analógica de tensión ratiométrica, con una resistencia interna de salida de ~150 Ω.
  Se conecta `OUT` a una entrada analógica del microcontrolador (por ejemplo GPIO34 o GPIO35 en el ESP32) para leer la tensión con `analogRead()`.
- **Funcionamiento:**
  - *Salida ratiométrica:* en ausencia de campo magnético (en reposo), la tensión en el pin `OUT` es exactamente la mitad de la alimentación: $\frac{V_{CC}}{2}$ (2,5 V si se alimenta a 5 V, o 1,65 V si se alimenta a 3,3 V).
  - *Sensibilidad:* varía linealmente a razón de ~1,4 mV/Gauss respecto al eje perpendicular a la cara frontal marcada. Un polo sur magnético que se aproxima a la cara marcada eleva la tensión de salida por encima de $\frac{V_{CC}}{2}$; un polo norte que se aproxima disminuye la tensión por debajo de $\frac{V_{CC}}{2}$.
- **Simulación y física:**
  - En el inspector (sección Comportamiento) incluye el deslizador de estímulo `Imanes` (en Hz o imanes por segundo, de 0 a 200 Hz; de fábrica 0 Hz). Con cada imán que pasa, la tensión de salida produce un valle analógico medible.
  - Con física activa (F5), `PhysicsCoupling` y `MagneticProbe` calculan la posición de los imanes del ensamblaje 3D (como los imanes de neodimio de un disco giratorio) y modulan en tiempo real la tensión analógica que lee el ADC del ESP32.

### HC-SR04

El sensor de distancia por ultrasonidos. Modelo `hc-sr04` (pieza `HC-SR04`, hoja de ElecFreaks).

- **Cableado.** `VCC` y `GND` (4,5 a 5,5 V), `TRIG` (entrada) y `ECHO` (salida).
- **El modelo.** Un pulso de al menos 10 µs en TRIG manda la ráfaga de 8 ciclos a 40 kHz (200 µs) y ECHO queda alto lo que tarda el sonido en ir y volver: 2·d/c con c = 331,3 + 0,606·T m/s. Fuera de 2 a 400 cm no hay eco y ECHO baja a los 38 ms, lo que mide la placa real sin obstáculo. Mientras dura una medida ignora otro disparo. Los flancos de ECHO llevan su instante exacto: el micro mide el ancho al microsegundo aunque el paso del MNA sea de 100 µs.
- **Se ve.** El 3D no cambia. En Comportamiento: «Último eco (µs)» y «Medidas»; cada medida deja una línea `eco` (por ejemplo «100,0 cm → 5824 µs», con el aire a 20 °C).
- **Deslizadores.** `distancia` (2 a 450 cm, 100 de fábrica; por encima de 400 el modelo da el eco vacío de 38 ms) y `Taire` (−10 a 50 °C, 20). Con la física (F5) la distancia saldrá de lo que tenga delante.
- **No simula aún.** El eco no mira la escena ni hay cono del ultrasonido: hoy es solo la magnitud del deslizador.

### Zumbadores

`zumbador-activo` (pieza `Buzzer_12mm`) y `zumbador-pasivo` (`Buzzer_pasivo_9mm`), de dos pines: `+` y `−`.

- El activo lleva oscilador: con continua en `+` suena a sus 2300 Hz (TMB12A05: 2300 ± 300 Hz a 5 V, suena desde 3 V). El pasivo es un piezo (resonancia en 2,7 kHz): suena con la frecuencia del PWM que le llega, la de `tone()`; un nivel continuo no lo mueve.
- Lo que hacen es visual hasta F6, cuando llegue el audio: publican `on` y `frecuencia` para el 3D y cada cambio de tono queda en el registro (`tono`: «440 Hz» o «silencio»). Sin registros ni deslizadores.

### MPU6050

Acelerómetro y giróscopo en la placa GY-521. Modelo `mpu6050` (pieza `GY-521_MPU6050`), el único de la lista escrito como descriptor (nivel 2): sirve de ejemplo real de uno.

- **Cableado.** `VCC`, `GND`, `SDA` y `SCL` (3,0 a 5,5 V), `AD0` e `INT`. Dirección 0x68; con AD0 alto pasa a 0x69: es un `addressPin` del descriptor, no un parámetro.
- **El modelo.** El mapa del RM-MPU-6000A-00 rev. 4.2: SMPLRT_DIV, CONFIG (DLPF_CFG, EXT_SYNC_SET), GYRO_CONFIG y ACCEL_CONFIG (FS_SEL, AFS_SEL y los bits de autotest), INT_PIN_CFG, INT_ENABLE, INT_STATUS, las salidas de aceleración, temperatura y giro, USER_CTRL, PWR_MGMT_1, PWR_MGMT_2 y WHO_AM_I (0x68). Escribir DEVICE_RESET en PWR_MGMT_1 reinicia todo el estado; en USER_CTRL solo queda el nibble alto.
- Las lecturas salen de las magnitudes con la escala elegida: 16384/2^AFS_SEL cuentas por g (16384 a ±2 g, 2048 a ±16 g), 131/65,5/32,8/16,4 cuentas por °/s según FS_SEL (de ±250 a ±2000 °/s) y la temperatura como (T − 36,53)·340. Dormido (SLEEP de PWR_MGMT_1) todo lee cero, INT_STATUS incluido.
- **Se ve.** El 3D no cambia (hasta que la física pegue el módulo a un cuerpo). En Comportamiento: los registros con sus campos y las transacciones I²C.
- **Deslizadores.** `ax`, `ay` y `az` en g (−16 a 16; `az` nace en 1), `gx`, `gy` y `gz` en °/s (−2000 a 2000) y `T` en °C.
- **No simula aún.** El pin INT está declarado pero nunca sube (aunque `DATA_RDY_INT` lea 1); no hay FIFO, DMP, frecuencia de muestreo (SMPLRT_DIV y DLPF solo se guardan), CLKSEL ni espera por ejes; los bits de autotest, el maestro I²C y el bypass no hacen nada; y SIGNAL_PATH_RESET se acepta sin reiniciar medida.

### Ejemplos

Cinco sketches de ejemplo para probar los dispositivos con el microcontrolador emulado o en la placa física:

- **`f4_lcd_hola`** (`guias\firmware\f4_lcd_hola`): LiquidCrystal_I2C escribe «Hola» en un LCD 1602 con la mochila en 0x27. Su montaje es la guía montable: NodeMCU-32S, el LCD y dos resistencias de 4,7 kΩ de pull-up a 3V3 en SDA (G21) y SCL (G22), VCC a 5 V.
- **`f4_servos_pca9685`** (`guias\firmware\f4_servos_pca9685`): seis servos SG90 en los canales 0 a 5 de un PCA9685 (dirección I²C 0x40), cada uno situado a 30·n grados (a 50 Hz, entre las cuentas 102 y 492 de 4096, que corresponden a 500 y 2400 µs del SG90). Usa la biblioteca `Adafruit PWM Servo Driver Library` (con su dependencia `Adafruit BusIO`).
- **`f4_ds18b20`** (`guias\firmware\f4_ds18b20`): lee la temperatura del sensor `DS18B20` (o `DS18B20_sonda`) conectado al pin G4 (con su resistencia obligatoria de 4,7 kΩ de pull-up a 3V3) y envía por el puerto serie `T_C=…` cada segundo mediante las bibliotecas oficiales `OneWire` y `DallasTemperature`.
- **`servo-boton`** (`guias\servo-boton.unicomp`, sketch `servo_boton.ino`): controla un servo SG90 en G13, alimentado por una `Fuente_12V_5A` y un `Buck_LM2596` a 5 V con la masa común con la NodeMCU, utilizando la biblioteca `ESP32Servo` (`attach(13, 500, 2400)`), barriendo de 0° a 90° cada 2 s mediante el generador PWM por hardware (LEDC) del ESP32. Un pulsador en G27 con interrupción enciende el LED de G2 al ser presionado por la paleta del servo en la simulación física.
- **`vl53l0x_pololu`** (`guias\firmware\vl53l0x_pololu`): utiliza la biblioteca `VL53L0X` de Pololu para comunicarse por I²C (dirección 0x29) con el sensor de distancia por tiempo de vuelo láser, inicializarlo y leer la distancia en milímetros mediante `readRangeSingleMillimeters()`.

### Bibliotecas de Arduino para los ejemplos

Para compilar y verificar estos ejemplos en Unicomp, las bibliotecas pueden instalarse directamente desde la aplicación abriendo el menú **Proyecto › Gestor de bibliotecas…** (en la pestaña Código, Ctrl+5), desmarcando la casilla «Solo instaladas», buscando el nombre de la biblioteca y pulsando **Instalar esta versión**.

También puedes instalarlas desde una ventana de terminal o PowerShell mediante la herramienta `arduino-cli`:

| Biblioteca | Usada por | Orden de instalación |
|---|---|---|
| **Adafruit PWM Servo Driver** | `f4_servos_pca9685` (control del chip PCA9685 por I²C) | `arduino-cli lib install "Adafruit PWM Servo Driver Library"` |
| **Adafruit BusIO** | Dependencia I²C/SPI necesaria para Adafruit PWM Servo Driver | `arduino-cli lib install "Adafruit BusIO"` |
| **OneWire** | `f4_ds18b20` (comunicación de bajo nivel del bus 1-Wire) | `arduino-cli lib install "OneWire"` |
| **DallasTemperature** | `f4_ds18b20` (inicialización y conversión de temperatura del DS18B20) | `arduino-cli lib install "DallasTemperature"` |
| **ESP32Servo** | `servo-boton` (control PWM preciso para servos en ESP32 con LEDC) | `arduino-cli lib install "ESP32Servo"` |
| **VL53L0X** | `vl53l0x_pololu` (control del sensor láser ToF VL53L0X de Pololu) | `arduino-cli lib install "VL53L0X"` |

Al instalar o desinstalar cualquiera de estas bibliotecas, Unicomp detecta el cambio de paquetes e invalida automáticamente la caché de compilación previa, asegurando que la siguiente compilación enlace limpiamente las rutas de las nuevas bibliotecas.

### Resumen

| Dispositivo | Pieza | Nivel | Bus o pines | Magnitudes |
|---|---|---|---|---|
| Servo SG90 | `Servo_SG90` | C# | Pulso por `S` (PWM o flancos); consumo de `+` a `-` | — |
| Servo MG996R | `Servo_MG996R` | C# | Pulso por `S` (PWM o flancos); consumo de `+` a `-` | — |
| PCA9685 | `PCA9685` | C# | I²C 0x40 (`direccion`) | — |
| A4988 | `A4988` | C# | STEP, DIR, EN, MS1–MS3, SLP, RST | — |
| TMC2208 | `TMC2208` | C# | STEP, DIR, EN, MS1, MS2 | — |
| ULN2003 + 28BYJ-48 | `ULN2003` | C# | IN1–IN4; zócalo A–D y COM | — |
| LCD 1602 (HD44780) | `LCD_1602_Azul`, `LCD_1602_Verde` | C# | RS, RW, E, D0–D7 | — |
| LCD 1602 I²C (PCF8574) | `LCD_1602_I2C` | C# | I²C 0x27 (`direccion`) | — |
| OLED SSD1306 | `OLED_0.96_SSD1306` | C# | I²C 0x3C (`direccion`) | — |
| DS18B20 | `DS18B20`, `DS18B20_sonda` | C# | 1-Wire por DQ (con pull-up 4,7 kΩ) | T |
| Sensor Hall lineal SS49E | `SS49E` | C# | Salida analógica en `OUT` (ratiométrica $\frac{V_{CC}}{2}$) | Imanes |
| HC-SR04 | `HC-SR04` | C# | TRIG y ECHO | distancia, Taire |
| Zumbador activo | `Buzzer_12mm` | C# | Nivel en `+` | — |
| Zumbador pasivo | `Buzzer_pasivo_9mm` | C# | PWM en `+` | — |
| MPU6050 | `GY-521_MPU6050` | descriptor | I²C 0x68 (0x69 con AD0 alto) | ax, ay, az, gx, gy, gz, T |
| AHT20 | `AHT20_BMP280` | descriptor | I²C 0x38 | T, HR |
| BMP280 | `AHT20_BMP280` | descriptor | I²C 0x77 | T, P |

## Verlo en la app: la sección Comportamiento

Elige en el montaje una pieza con modelos y abre la sección **Comportamiento** del inspector. Sin simular dice qué modelos lleva; simulando enseña, de cada uno (si hay varios, se elige en la lista):

- **La cabecera:** nombre, nivel (propio, descriptor o WebAssembly), dirección I²C y la hoja de datos de donde salen sus registros.
- **El motivo en rojo** si el modelo dejó de funcionar: se quedó sin combustible, tuvo una trampa o una expresión no se pudo evaluar. El bus contesta NACK y el aviso del micro dice lo mismo.
- **Sus magnitudes**, cada una con su deslizador (temperatura, humedad, presión…). El cambio llega a la simulación en el acto; la fórmula decide cuándo lo ve el firmware (el AHT20, al pedirle una medida).
- **El mapa de registros:** dirección, nombre, valor en hexadecimal, en binario partido por sus campos (`001|001|11`) y cada campo con su valor (`osrs_t=1 osrs_p=1 mode=3`). Lo que el firmware escribió en su última escritura va resaltado con ▶.
- **Las transacciones** del bus con el instante simulado: `W 0x77 F4 27`, `R 0x77 → 51 2A 00`, un `NACK` donde no contestó. El filtro pide que estén todas las palabras que escribas (`0x77 W`, `F4`); se enseñan las 200 últimas de las 2000 que se guardan. **Exportar…** las guarda en CSV (pieza, dispositivo, tiempo, bus y transacción) con el filtro aplicado.

Cambiar una magnitud no escribe un registro: la fórmula decide cuándo se captura o se lee. Si añades otro ajuste, una orden o un pin, añade una transacción de prueba que demuestre su respuesta.
