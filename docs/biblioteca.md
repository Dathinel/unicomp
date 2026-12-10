# Biblioteca de modelos: `dist\biblioteca`

La genera `build\exportar-biblioteca.py` (Blender 5.1 en lote, ver la cabecera del script) desde `D:\cosas uni\Modelado 3D\componentes`: **un GLB por colección** en `<categoria>\<Id>.glb` (variantes incluidas: `Resistencia_220.glb`, `LED_5mm_Rojo.glb`…), sin cámara ni luces, con `extras` en los nodos (pines, pivotes, props del JS) y mallas compartidas entre instancias (duplicados enlazados de Blender). Las piezas de `mecanica/<grupo>` salen a `mecanica\<grupo>\<Id>.glb` con prefijo `P` y un bloque `"mechanical": {"kind": "Fabricated", "family": "<grupo>"}`; las electrónicas con masa en `electrico.json` (`massGrams` y `massSource`) llevan `{"kind": "Body", "massGrams", "massSource"}` (catálogo v3, D-015). `build\materiales.json` y `build\comerciales.json` se copian tal cual. Los rótulos de texto salen con resolución de curva 3 (eran 12). Solo se exportan UV cuando la colección usa texturas (serigrafías). Cifras en `experimentos.md`.

## `catalogo.json`: un solo formato

Un interruptor conmutador declara `electrical.changeover`: `{"common":"2","first":"1","second":"3"}` une el común con `first` al estar abierto y con `second` al estar cerrado. Los tres pines deben existir y ser distintos; el exportador copia este bloque de `build/electrico.json`.

Es el `ComponentCatalog` de `Unicomp.Core.Catalog` serializado tal cual (`CatalogJson`, camelCase, enums como texto): lo que lee la App, `CircuitViews`, `AutoPlace3D`, `WarningRules` y `CircuitAnalysis`. La geometría sale de Blender y el modelo eléctrico de **`build\electrico.json`**, escrito a mano; el exportador los funde. Un componente que no esté en `electrico.json` queda con `model: "None"` (sin modelo eléctrico): se dibuja igual, pero no simula ni avisa. Hoy (20-nov): 238 componentes (68 de mecánica), 117 con modelo eléctrico; F6 añadió `Microfono_MAX4466` (behavior `microphone`) y `Marcador_ArUco_4x4_id7` (ambos de `componentes\modelar_f6.py` de la biblioteca 3D) y el bloque `camera` de las dos webcams (`electrico.json` → `electrical.camera`: pivote de la lente, vista y arriba de la imagen en el marco de la pieza, focal y sensor de la hoja).

```json
{
 "version": 2, "generated": "2026-10-31 21:47", "origin": "Blender 5.1.2",
 "components": [
  {
   "id": "LED_5mm_Rojo", "name": "LED 5mm Rojo", "category": "basicos", "referencePrefix": "D",
   "pins": [
    {"name": "A", "kind": "Leg", "position": {"x": -0.00127, "y": -0.027, "z": 0.0}, "direction": {"x": 0, "y": -1, "z": 0}, "role": "Anode"},
    {"name": "K", "kind": "Leg", "position": {"x": 0.00127, "y": -0.025, "z": 0.0}, "direction": {"x": 0, "y": -1, "z": 0}, "role": "Cathode"}
   ],
   "electrical": {"model": "Led", "value": 1.8, "maxVoltage": 0, "maxCurrent": 0.02, "polarized": false},
   "symbol": {"kind": "Led"},
   "footprint": {"pitchMeters": 0.00254, "pins": [{"pin": "A", "columnOffset": 0, "rowOffset": 0}, {"pin": "K", "columnOffset": 1, "rowOffset": 0}]},
   "file": "basicos/LED_5mm_Rojo.glb", "description": "…", "inferred": false,
   "sizeMm": [5.4, 5.8, 35.6], "minMm": [-2.9, -2.9, -27.0],
   "anchors": [], "pivots": [], "properties": {}, "bonds": null, "package": "Other", "bytes": 95460
  }
 ]
}
```

| Campo | Qué es |
|---|---|
| `id` | Nombre de la colección de Blender, único; es el nombre del GLB |
| `name` | `id` con los guiones bajos como espacios (para mostrar) |
| `category` | Carpeta de origen: `actuadores`, `alimentacion`, `basicos`, `drivers`, `micros`, `modulos`, `sensores` |
| `referencePrefix` | Prefijo de referencia en el circuito (R, C, D, Q, U…); sale del modelo o de `electrico.json` |
| `pins[]` | `name` (prop `pin`), `kind` (`Male`, `Female`, `Leg`, `Terminal`, `Jst`, `Pad`, `Wire`, `Usb`, `Jack`), `position` en metros y `direction` (salida del cable), los dos **ya en glTF y-arriba**; opcionales: `aliases` (otros nombres con los que se cablea), `internal: true` (pin de un submódulo enchufado), y del modelo eléctrico `role` (`Passive`, `Anode`, `Cathode`, `Positive`, `Negative`, `PowerOut`, `PowerIn`, `Ground`, `Input`, `Output`, `Bidirectional`), `maxVoltage` (lo que admite: 3,3 V en el ESP32) y `nominalVoltage` (lo que saca un `PowerOut`: 5 V). `kind`, `direction`, `aliases` e `internal` se fusionan con `componentes\<categoria>\ajustes.json` (claves `*`, `re:<regex>`, nombre exacto y `renombrar`) por si el `.blend` no se regeneró |
| `electrical` | `model` (`ElectricalModel`: `None`, `Wire`, `Resistor`, `Capacitor`, `Inductor`, `Supply`, `Diode`, `Led`, `Bjt`, `Mosfet`, `Switch`, `Potentiometer`, `Relay`, `Motor`, `Fuse`, `Microcontroller`, `Module`), `value` (Ω, F, H, V de fuente, Vf del LED, umbral del MOSFET o beta del BJT; las resistencias y condensadores lo sacan del `id`: `4k7`, `100nF`), `maxVoltage`, `maxCurrent`, `polarized`, `pnp` (BJT PNP o MOSFET de canal P; el hermano N va con `false`), `zener` (diodo con rodilla en inversa a su tensión: `value` o `maxVoltage`), `behavior` (solo con `model: "Module"`: qué elemento real estampa `ModuleBehaviors` — `rgb-led`, `seven-segment`, `ldo`, `buck`, `schmitt-inverter`, `xor-gate`, `optocoupler`, `hbridge`, `timer555`, `opamp`; los modelos y sus simplificaciones están en `modelos.md`) |
| `symbol` | `kind` para el esquema: `Resistor`, `Capacitor`, `Led`, `Diode`, `Switch` (con todas sus patas; las unidas por dentro, del mismo lado), `Source`, `Ic` y `Module` (caja; con muchos pines enseña solo los cableados), `OpAmp` (un triángulo por canal en un doble de 8 patas: operacional o comparador), `Thermistor`, `Ldr`, `Potentiometer` (el cursor es el segundo pin) y `Connector` (tira de pines numerados). Sin `symbol` en `electrico.json` sale del modelo: `Potentiometer` para los potenciómetros, `Module` para lo demás con modelo e `Ic` sin él |
| `footprint` | Hueco de cada pin respecto al primero (columnas y filas de protoboard). El exportador lo calcula para patas y machos: columnas a paso 2,54 mm (1,27 si así se separan sin chocar: patas que se abren, como el TO-92) y filas buscando un ancla en la que todos los pines caigan sobre filas reales (`Breadboard.RowDepth`, con el canal de 3 pasos), a 0,5 mm los machos y a medio paso las patas; `null` si no cabe. En Core, `AutoPlace3D.PinHoles` clava cada pin en el hueco más cercano (a medio paso) a su columna de huella y su z del modelo, girados desde el ancla; así un giro que cruce el canal se rechaza (`CatalogJsonTests` comprueba que la huella y la geometría coinciden) |
| `file` | Ruta del GLB relativa a `dist\biblioteca` |
| `description`, `inferred` | La prop `descripcion` de la colección; `inferred` es true si trae un `[... inferid...]` (medidas sin hoja de datos) |
| `sizeMm`, `minMm` | Caja envolvente y su esquina mínima, en mm y **marco de Blender** (x, y, z arriba), tal como las guarda la biblioteca |
| `anchors[]`, `pivots[]` | Empties `ancla_*` (sin el prefijo) y pivotes que giran (`eje`, `cuerno`, `aspas`…), `name` y `position` en glTF |
| `properties` | Props de la colección que no son las estándar: la `Protoboard_830` trae `paso_mm`, `x0_mm`, `y_filas_mm`, `rieles`, `x_rieles_mm`, `columnas`… para calcular los huecos (en marco de Blender, mm); `asiento_mm` (lo que entra la punta más baja para dejar el asiento en la superficie) lo lee `ComponentDefinition.SeatY` para clavar con el asiento a 2 mm |
| `bonds` | Grupos de pines unidos por dentro (`[["1","3"],["2","4"]]` en el pulsador): comparten nodo en el simulador y en los avisos |
| `package` | `Dip` para el aviso de DIP fuera del canal, si no `Other` |
| `bytes` | Peso del GLB |
| `aliases` | Otros nombres con los que el catálogo de la App lo encuentra («infrarrojo» para el FC-51, «botón» para el pulsador); salen de `electrico.json` (137 componentes los traen). La búsqueda (`Core/Catalog/CatalogSearch`) mira nombre, id, categoría, alias y prefijo de referencia sin tildes ni mayúsculas, con sinónimos fijos (resistencia/resistor/R, condensador/capacitor/C, led, pulsador/botón/switch) y un valor con sufijo (`10k`, `100n`) filtra por `electrical.value` |

En el GLB los pines también van como nodos `pin_<PIN>` con `extras` `{pin, tipo, dir}`, pero ahí `dir` sigue en el marco de Blender: la app usa el catálogo.

## `build\electrico.json`

Clave: `id` exacto o `re:<regex>` sobre el `id`; se aplican en el orden del archivo y la última gana (así `re:^LED_` pone pines y límites y `re:^LED_.*_Rojo$` solo el Vf). Campos: `model`, `behavior`, `aliases`, `value`, `maxVoltage`, `maxCurrent`, `polarized`, `pnp`, `zener`, `prefix`, `symbol`, `package`, `bonds`, `description` (pisa la de Blender; la del pulsador 6x6 ya describe los pares 1-3 y 2-4 de D-004), `note` (frase que se añade al final de la descripción: el `SW` abierto del jack, los 20 mA por pin del ESP32), `footprint` (`null` quita la huella calculada) y `pins` (nombre exacto o `re:` → `role`, `maxVoltage`, `nominalVoltage`, `aliases`; en una regla `re:` los `aliases` admiten los grupos de la regex, así `"re:^G(\\d+)$"` con `["GPIO\\1", "\\1"]` da a `G32` los alias `GPIO32` y `32`, que resuelven `ComponentDefinition.Pin`, los nodos de `CircuitAnalysis` y `GuideRunner`, no todavía un cable tendido con ese nombre; un valor `null` borra el campo heredado de una regla anterior: el `maxVoltage` 5,5 que `*` pone a todo `VCC` no vale para la salida de la pila de 9 V). La clave `*` da `Ground` a todo `GND*` y `PowerIn` a todo `VCC`/`5V` de cualquier componente. Cubre resistencias, LED, cerámicos y electrolíticos, diodos, pulsador, potenciómetros y trimmers, BC547/2N2222/TIP122/IRLZ44N, bucks y fuente de 12 V, ESP32 DevKit 30P/38P y placas GVS, FC-51, HC-SR04, HC-SR501, DHT22, TCRT5000, KY-003, joystick, I2C (LCD, OLED, DS3231, MPU6050), servos, motor TT, 28BYJ-48 + ULN2003, L298N, TB6612FNG, relé, buzzer, CI DIP. Desde el 15-nov cubre también las piezas de la estación meteorológica (`D:\cosas uni\Sensores\estacion_meteorologica`, generador `componentes\modelar_estacion.py` de la biblioteca): `KY-024`, `AHT20_BMP280`, `E01-ML01DP5`, `NodeMCU_32S`, `Sonda_NTC_10k_B3950`, `LDR_GL5528`, `LM393`, `Motor_DC_130_helice`, `Header_macho_1x2`/`1x4`, `Iman_N50_5x3` y, en `sensores` porque `mecanica` no se exporta, `Rotor_anemometro` (pivote `rotor`, ancla `eje`) y `Mastil_estacion` (anclas `ky024`, `rotor`, `ldr`, `abrigo`). El `KY-024` y el `E01-ML01DP5` llevan `"footprint": null` a propósito: el primero va cableado en el mástil y `huella()` no sabe qué hacer con su pad `CURSOR` (sería la primera huella con menos pines que la pieza); el segundo pondría en corto sus dos filas. Los GND repetidos de los ESP32, del DS3231 y los dos bornes −V de las fuentes de 12 V van unidos con `bonds` (los +V siguen como dos salidas). Esos `bonds` de −V piden el `CircuitAnalysis` del 15-nov en el exe que lea el catálogo: con uno anterior, puentear `+V1` con `+V2` deja dos fuentes ideales en paralelo y la simulación no converge (antes del `bonds` ese puente funcionaba). Por eso `dist\biblioteca` se regenera después de unir el código que el catálogo necesita y de republicar el exe, no antes.

### Piezas del 17-nov (F4 y F5)

- **`DS18B20`** (TO-92: con la cara plana delante y las patas abajo, `GND`, `DQ`, `VDD`) y **`DS18B20_sonda`** (tubo de acero Ø6 × 50 [aprox] y cable de 3 hilos: `VDD` rojo, `DQ` amarillo, `GND` negro), en `sensores`. Las dos con la entrada `re:^DS18B20(_sonda)?$` de `electrico.json` (`Module`, 5,5 V, DQ `Bidirectional`) y el modelo `ds18b20` de `Devices.BuiltIn` (`DeviceRegistry` liga las dos piezas).
- **`SS49E`**: el 49E suelto en TO-92S (`VCC`, `GND`, `OUT`), con el `behavior` nuevo `hall-linear` (el `HallSensor` del KY-024 sin comparador; estímulo en imanes por segundo y campo de la física con `MagneticProbe`). Su GLB es también la malla del 49E de `guias\estacion-mecanica*.unicomp` (copia en `tests\Unicomp.Core.Tests\Datos\SS49E.glb`).
- **Servos con tres hilos:** `Servo_SG90`, `Servo_MG996R` y los servos de `Empujador`, `Prensa_leva` y `Tubo_tapas` dejan el pin `CABLE` por `S`, `+` y `-` (tipo `Female`, conector JR a paso 2,54; alias `SIG`/`CABLE`, `V+` y `GND`).
- **Motores por hilos:** `NEMA17_17HS4401` y `Accionamiento_cinta` dejan el pin `JST` por `A+`, `A-`, `B+` y `B-` (tipo `Wire`); el zócalo del `ULN2003` deja el pin `MOTOR` por `A`, `B`, `C`, `D` y `COM` (el `28BYJ-48` ya iba por hilos).
- **Carcasas de sensores** (`mecanica\sensores`, `Fabricated` en PLA por `mecanica-biblioteca.json`): `Carcasa_HC-SR04`, `Carcasa_VL53L0X`, `Carcasa_FC-51`, `Carcasa_TCRT5000`, `Carcasa_H206` y `Carcasa_GY-521`, con el origen en el ojo del sensor y +z (en Mecánica, +Y) hacia donde mide, la convención de `PhysicsCoupling`; `ancla_modulo` es donde va el módulo. En Mecánica se importan como `.glb`.
- **`Portatil_15`** (`mecanica\control`, antes `Laptop_TUF_A15`).

## Extracto de pruebas: `tests\Unicomp.Core.Tests\Datos\catalogo.json`

Son 55 entradas copiadas tal cual de un `catalogo.json` exportado entero (mismo formato, `indent=1`): tras regenerar la biblioteca se rehace tomando del catálogo nuevo los `id` que ya trae el extracto más los que se quieran añadir, en ese orden. Para no tocar `dist\` se exporta a una carpeta temporal con `--salida`; las variantes (`Resistencia_10k`, `LED_3mm_Rojo`, `Ceramico_100nF`…) salen de su plantilla, así que `--solo` con sus `id` no las trae y hace falta la exportación entera. Es el único extracto: lo leen `CatalogJsonTests`, `CatalogSearchTests`, las pruebas de estudiante, las de la estación (`Estacion*Tests`, `StationCircuit`) y las de ngspice, no `dist\`.

### Campos de simulación por pieza (15-nov)

Tres campos más de `electrico.json` pasan tal cual a `electrical` (el exportador solo los escribe si la pieza los trae) y dos a los pines:

- `params`: diccionario de números del modelo de **esa** pieza (`vos`, `dropHi`, `r25`, `b`, `ron`…); `ElectricalSpec.Param(nombre, valor por defecto)` los lee. Los nombres y sus valores están en `modelos.md` («Parámetros por pieza»).
- `sensor`: `{"kind": "ntc", "quantities": [{"name": "Temperatura", "unit": "°C", "min": -40, "max": 125, "default": 25}]}`. La primera magnitud es la del estímulo que se cambia simulando; las demás solo se enseñan.
- `behavior` nuevos: `comparator`, `hall-module`, `hall-switch-module`, `module-load`.
- En `pins`: `maxCurrent` (lo que da un `PowerOut`, en amperios) y `adc: true` (entrada analógica de un micro).

Estas entradas van al final del archivo con clave `re:^<id>$` para no pisar la entrada exacta de la pieza (en JSON una clave repetida sustituye a la anterior entera; con otra clave se funden campo a campo y la última gana). `EstacionModelosTests` comprueba que el extracto `tests\Unicomp.Core.Tests\Datos\catalogo.json` lleva exactamente el `behavior`, los `params` y el `sensor` que salen de `electrico.json`.

## Del `Circuit` al simulador y a los avisos: `Sync/CircuitAnalysis`

`CircuitAnalysis.Nodes` numera las redes del `Circuit` (0 la del primer pin `Ground`, pines sin cable con nodo propio; alias, `bonds` y modelos `Wire` comparten nodo). `Warnings` monta los `ComponentPlacement` y llama a `WarningRules.Check`; `Simulation` crea un `Simulator` con un elemento por componente según `electrical.model` (R, C, L, diodo, LED con su Vf, pulsador, potenciómetro, BJT por `C`/`B`/`E` con `pnp`, MOSFET por `D`/`G`/`S`, relé, motor, fusible). Cada `Supply` con pin `Ground` pone una fuente por cada `PowerOut` (a `nominalVoltage` o a su `value`); cualquier otro componente con pin `Ground` y `PowerOut` con `nominalVoltage` (el 3V3 del ESP32) también emite, pero solo si alguno de sus `PowerIn` ya está alimentado, resuelto en punto fijo para que las cadenas (buck → ESP32) funcionen en cualquier orden (D-003). Dos de esas fuentes rígidas sobre el mismo par de nodos y a la misma tensión (±0,1 V) son una sola, vengan de un `Supply`, de un emisor o de uno de cada (dos salidas puenteadas o unidas con `bonds`, los `5V.1`/`5V.2` de una placa GVS, una fuente de 5 V en el pin `5V` de un ESP32): dos ideales en paralelo dejan la matriz singular. A distinta tensión se ponen las dos, la simulación no converge y `FUENTES_ENFRENTADAS` lo explica. El zener lleva además su rama inversa (diodo + fuente Vz−Vf entre cátodo y ánodo, `Composite Zener`). Un `Module` con `electrical.behavior` deja de ser una caja negra: `ModuleBehaviors.Create` (`Simulation/Behaviors.cs`) instancia su modelo real con los pines pedidos **por nombre** (behavior desconocido o pin ausente → módulo inerte, como antes) y su `PowerOut` con `nominalVoltage` ya no emite una fuente rígida duplicada — solo marca la red alimentada para la cadena D-003. Los `Module` sin behavior, `Microcontroller` y `None` no aportan más que eso.
