# Prueba de fuego: la estación meteorológica (15-nov-2026)

Daniel pidió poner a prueba Unicomp con un proyecto real y terminarla, al menos para él: la estación meteorológica de `D:\cosas uni\Sensores\estacion_meteorologica` (guía 8 de Sensores y Laboratorio, UMNG). Unicomp tiene que poder sacar el proyecto sola: conexiones, datos, modelos 3D y esquema 2D, sin errores en la lógica del cableado ni del esquema, y lo bastante visual para no confundirse y tomar las medidas. Dio libertad para cambiar lo que haga falta, incluida la forma de la app.

Este documento es la evaluación punto por punto y el plan. Lo cerrado pasa a `CHANGELOG.md`; lo que quede abierto, a `pendientes.md`.

## El proyecto, en una mirada

- **Piezas (~35):** NodeMCU-32S de 38 pines (fuera de la protoboard), LM358 con 12 resistencias (5,6k, 30k, 20k ×3, 8,2k, 910 Ω, 10k ×4, 4,7k, 1 M) y 3 cerámicos de 100 nF, sonda NTC 10k B3950, LDR GL5528, KY-024 (49E + LM393 + trimmer, con RH1 de 1 MΩ soldada), AHT20+BMP280 por I²C, E01-ML01DP5 opcional, conectores J1–J4 y cables largos al mástil.
- **Referencias:** `simulacion\proteus\ESPERADO.md` (netlist de 17 redes y valores de ngspice), `PROTEUS.md` (Proteus 8.17 coincide con ngspice a 0,4 mV o menos), `montaje\MONTAJE.md` (protoboard hueco por hueco, tabla de conexiones, pruebas por etapa), `manual_armado\layout.js`.
- **Cifras que Unicomp debe reproducir (±2 mV):** GPIO32 = 0,2055 / 0,5444 / 1,3032 / 1,9656 V a 10 / 20 / 40 / 60 °C; GPIO33 = 0,0207 / 0,5030 / 1,5785 / 1,7696 / 1,8251 V en oscuridad / 10 lx / 1 klx / 10 klx / 100 klx; GPIO35 = 1,650 V; KY-024 a 20 km/h: 15,16 Hz y pulso de 5,41 ms; a 150 km/h: 113,7 Hz y 0,72 ms; histéresis 75–78 mV; DO alto 3,34–3,37 V y bajo ≈ 0,071 V.

## Evaluación (tres evaluadores independientes, 15-nov)

Veredicto: **tal como estaba, Unicomp no saca este proyecto**. Lo pasivo y el operacional ideal simulan bien; lo demás falla por lo siguiente.

### Catálogo y biblioteca 3D

| Punto | Estado al evaluar |
|---|---|
| LM358, resistencias de valor por instancia (con bandas 3D que siguen al valor), cerámicos, protoboard 830 | Bien |
| KY-024, AHT20+BMP280, E01-ML01DP5, sonda NTC con cable, LDR GL5528, LM393, headers 1x2 y 1x4, imán 5×3, rotor, mástil, motor 130 | **Faltan** |
| `ESP32_DevKit_38P` como NodeMCU-32S | Mismo orden de pines; geometría del DevKitC (hileras a 25,4 mm, la real a 22,86); sin alias `GPIOnn`; **los tres GND sin `bonds`** (cablear la masa a `GND_2` deja el circuito sin referencia) |
| NTC y LDR | Resistencias fijas de 10 kΩ, sin estímulo |
| Bandas de las resistencias | 4 bandas; las del proyecto son 1 % de 5 bandas |
| Categoría `mecanica` | No se exporta ni la conoce la App: lo mecánico va en `sensores` |

### Simulación (prueba `EstacionMeteoTests`, 29 casos: 17 pasan, 12 con `Skip` medido)

| Punto | Esperado | Unicomp | Causa |
|---|---|---|---|
| GPIO32 (4 temperaturas) | 0,2055 … 1,9656 V | −2,1 a −2,5 mV | El `opamp` no tiene Vos (2 mV) |
| OUTA | 0,3082 … 2,9483 V | −3,1 a −3,7 mV | Lo mismo, por la ganancia 1,683 |
| GPIO33 con luz | 0,5030 … 1,8251 V | −1,3 a −1,4 mV | Pasa por 0,6 mV |
| GPIO33 a oscuras | 0,0207 V | 0,0103 V | Suelo de salida fijo de 10 mV; el macromodelo da una curva (21 / 31 / 57 mV) |
| Saturación alta del LM358 | 3,988 V | 3,494 V | `dropHi` 1,5 V |
| KY-024 | 15,16 y 113,7 Hz, histéresis 75–78 mV | Solo con un comparador sustituto hecho de BJT | No hay comparador ni colector abierto, ni fuente por archivo, ni estímulo |

Errores de lógica del motor: el LM358 no converge al salir de la rampa; no sirve de comparador (el nodo de ganancia se va a ±40 V); el paso sin converger se acepta (8,29 V en un circuito de 3,3 V); el óhmetro no pasa de 2 MΩ con una pieza no lineal; la sobretensión solo se avisa en estático; falso `PIEZA_PUENTEADA` en un transistor como diodo; el transitorio arranca de cero. El micro no aporta nada: los GPIO son nodos al aire, sin ADC. No hay exportador SPICE: `NgspiceBench` compara el solucionador, no el modelo.

### Montaje 3D, esquema, guías, instrumentos

| Punto | Estado al evaluar |
|---|---|
| Piezas fuera de la placa | **No se mueven ni se giran**; una con huella solo se coloca clavada (el ESP32 no puede ir al aire) |
| Varias protoboards | Una sola por montaje; el 3D pinta siempre la malla de la 830 |
| Alias de pin | `NetBuilder`, `FreeTerminal` y `AutoLayoutSchematic.PinPosition` comparan por nombre exacto (un cable tendido como `M1.GPIO32` lanza `KeyNotFoundException` al trazar el esquema); `GuideReplay.Connect` tiende el cable con el nombre de la guía sin canonizar y el anillo de la guía en el esquema (`EditorSession.GuidePins`, `SchematicView`) compara con `p.Name`; `CircuitNodes` y `GuideRunner` sí unen alias |
| Tira compartida | Mover una pieza arrastra todo cable de la tira (pregunta 22) |
| Lectura del 3D | Sin rótulo de referencia; arcos del 40 % del largo; color sugerido solo rojo y negro |
| Esquema | 8 símbolos; LM358 como caja de 8 pines; sin masa ni alimentación como símbolo; redes en estrella; sin fuente todo cae en una columna; no enseña la simulación; solo SVG |
| Guías | `Place`, `Connect`, `Check`; sin valor de instancia ni referencia propia; sin pasos de medida, estímulo o información; sin etapas |
| Multímetro | V; A solo abrazando una pieza de dos patas; Ω solo en pausa; sin continuidad |
| Osciloscopio | 2 canales; frecuencia solo del canal 1; sin ancho de pulso, disparo ni segundo cursor |
| Generador de señales | No existe (hay `Sine` y `Pulse` en Core sin pieza) |
| Animación de corriente | La de un cable es la del primer componente de su red y su sentido es el orden en que se tendió |
| Informe | Sin tabla de conexiones pin a pin ni esperado/medido |
| Render fuera de pantalla | Solo la escena fija de la autoprueba |
| Forma de la app | Inspector, Guía y Avisos excluyentes; el multímetro lejos del paso que pide medir |

## Plan

Ramas `estacion/*` en worktrees `D:\Programas de uso libre\uc-*`; cada una con sus pruebas y verificada antes de unirse a `main`.

**Ronda 1 (en paralelo): hecha.** `estacion/capturar` ya está en `main`; las otras cinco, unidas el 15-nov en `estacion/union` con `build\probar.ps1` en verde y sin pruebas omitidas.

| Rama | Qué |
|---|---|
| `estacion/catalogo` | Piezas nuevas en Blender y `electrico.json`, `bonds` de GND, alias `GPIOnn`, `NodeMCU_32S` exacto |
| `estacion/simulacion` | Arreglos del motor, LM358 a ±2 mV, comparador, sensores con estímulo en caliente, KY-024 completo, GPIO con ADC |
| `estacion/spice` | Exportador SPICE y prueba automática contra ngspice; corriente por tramo; multímetro, osciloscopio y generador en Core |
| `estacion/montaje` | Colocación libre, varias protoboards, alias, tira compartida, rótulos, prueba de estudiante con este montaje |
| `estacion/esquema` | Símbolos, masa y alimentación, autotrazado por flujo de señal, simulación en el esquema, PNG |
| `estacion/capturar` | `--capturar <montaje|guía> <carpeta>` fuera de pantalla |

**Ronda 2 (sobre lo unido):** guías v2 (valor, referencia, `Measure`, `Set`, `Info`, etapas), interfaz de estímulos, ADC e instrumentos, panel de conexiones, franja de guía, informe con tabla de conexiones y esperado/medido, bandas de 5 colores.

**Ronda 3:** la guía y el montaje de la estación de serie, la comparación Proteus ↔ ngspice ↔ Unicomp punto por punto, repaso visual con `--capturar`, revisión independiente y cierre de documentos.

## Contrato de piezas nuevas

| id | Pines |
|---|---|
| `KY-024` | `AO`, `G` (alias `GND`), `+` (alias `VCC`), `DO`, `CURSOR` (alias `WIP`; pad del cursor del trimmer, para RH1) |
| `AHT20_BMP280` | `VDD` (alias `VIN`, `VCC`), `GND`, `SDA`, `SCL` |
| `E01-ML01DP5` | `GND`, `VCC`, `CE`, `CSN`, `SCK`, `MOSI`, `MISO`, `IRQ` |
| `Sonda_NTC_10k_B3950`, `LDR_GL5528` | `1`, `2` |
| `LM393` | DIP8: 1 OUT A, 2 IN−A, 3 IN+A, 4 GND, 5 IN+B, 6 IN−B, 7 OUT B, 8 VCC |
| `NodeMCU_32S` | Los del `ESP32_DevKit_38P` |
| `Header_macho_1x2`, `Header_macho_1x4` | `1`..`n` |
| `Iman_N50_5x3`, `Rotor_anemometro`, `Mastil_estacion` | Sin pines |
| `Motor_DC_130_helice` | `M+`, `M-` |

## Datos por confirmar con la pieza en la mano

- **AHT20+BMP280:** en internet las fichas dan 15 × 15 a 16 × 16,5 × 3 mm (el modelo se hizo de 16 × 12: corregir el ancho). Ninguna página consultada el 15-nov enseña el orden físico de los pines; dos listas de cableado los enumeran SCL, GND, SDA, VDD, que leído al revés es VDD-SDA-GND-SCL, pero es un indicio, no una prueba. El modelo sigue en VDD-GND-SDA-SCL hasta ver la serigrafía.
