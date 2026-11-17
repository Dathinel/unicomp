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

## Verlo en la app: la sección Comportamiento

Elige en el montaje una pieza con modelos y abre la sección **Comportamiento** del inspector. Sin simular dice qué modelos lleva; simulando enseña, de cada uno (si hay varios, se elige en la lista):

- **La cabecera:** nombre, nivel (propio, descriptor o WebAssembly), dirección I²C y la hoja de datos de donde salen sus registros.
- **El motivo en rojo** si el modelo dejó de funcionar: se quedó sin combustible, tuvo una trampa o una expresión no se pudo evaluar. El bus contesta NACK y el aviso del micro dice lo mismo.
- **Sus magnitudes**, cada una con su deslizador (temperatura, humedad, presión…). El cambio llega a la simulación en el acto; la fórmula decide cuándo lo ve el firmware (el AHT20, al pedirle una medida).
- **El mapa de registros:** dirección, nombre, valor en hexadecimal, en binario partido por sus campos (`001|001|11`) y cada campo con su valor (`osrs_t=1 osrs_p=1 mode=3`). Lo que el firmware escribió en su última escritura va resaltado con ▶.
- **Las transacciones** del bus con el instante simulado: `W 0x77 F4 27`, `R 0x77 → 51 2A 00`, un `NACK` donde no contestó. El filtro pide que estén todas las palabras que escribas (`0x77 W`, `F4`); se enseñan las 200 últimas de las 2000 que se guardan. **Exportar…** las guarda en CSV (pieza, dispositivo, tiempo, bus y transacción) con el filtro aplicado.

Cambiar una magnitud no escribe un registro: la fórmula decide cuándo se captura o se lee. Si añades otro ajuste, una orden o un pin, añade una transacción de prueba que demuestre su respuesta.
