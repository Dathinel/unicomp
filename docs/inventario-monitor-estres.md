# Inventario: monitor de estrés y fatiga frente al catálogo de Unicomp

Prueba de fuego 3 (`hoja-de-ruta.md`). Inventario de solo lectura hecho por Devin (Cuadrilla) el 15-nov-2026 contra el catálogo de 163 piezas; sin verificar a mano.

warning: rejected a tool call that requires confirmation. Running in non-interactive mode. Use --permission-mode dangerous to auto-approve all tools.
Empiezo explorando las dos rutas (el proyecto de Sensores y el catálogo de Unicomp) para ver qué hay.De acuerdo, uso solo las herramientas de lectura dedicadas.Ahora leo los archivos clave: la netlist, el SDF, el manual de armado y las netlists SPICE.La netlist SDF da la lista completa del canal ECG. Ahora leo el resto del manual (BOM), los datos de diseño y los circuitos SPICE de los canales GSR y ECG mínimo.Tengo el canal ECG completo. Ahora miro el resto del BOM del manual, el esquema GSR en imagen, el de temperatura y el sketch del DS18B20.Ya tengo los tres canales. Ahora leo el catálogo de Unicomp para cruzar componentes.El catálogo es grande; saco la lista de `id` y de modelos eléctricos con búsqueda.Ya tengo los 163 ids. Ahora reviso los modelos eléctricos de los que importan: MCP6002, LM358, CI genéricos, batería 9V y ESP32.Reviso qué dice la hoja de ruta de la prueba 3, los modelos documentados y datos de los canales 2 y 3.Confirmo los GPIO y detalles de electrodos en el informe fuente.Última comprobación: el LM358 (su límite de tensión) y cómo documenta Unicomp el behavior `opamp`.Verifico que el `ESP32_DevKit_30P` del catálogo tenga los pines G34, G35, G4 y 3V3 que usa el monitor.# Inventario: monitor de estrés y fatiga vs. catálogo de Unicomp

Fuentes: `Canal1_ECG_Derivacion_I.SDF`, `diseno/spice/*.cir`, `manual_armado/index.html` (BOM final del montaje mínimo), `diseno/construir_informe.py` y figuras. Contra `catalogo.json` (163 piezas, 15 con `electrical.behavior`).

## 1. Componentes por canal

**Canal 1 — ECG derivación I** (salida → G34, VREF desde 3V3 del ESP32)

| Pieza | Valor | Cant. | Catálogo |
|---|---|---|---|
| U1 TL074 (DIP-14) | — | 1 | **Falta** (`CI_DIP14` es solo 3D, model `None`) |
| U2 TL072 (DIP-8) | — | 1 | **Falta** (`CI_DIP8`, model `None`) |
| Batería 9 V con broche | 9 V | 2 | `Bateria_9V_clip` (Supply) |
| Resistencias | 10 kΩ | 11 | `Resistencia_10k` |
| | 1 MΩ | 2 | `Resistencia_1M` |
| | 100 Ω, 1 kΩ | 1+1 | `Resistencia_100`, `Resistencia_1k` |
| | 220 kΩ | 2 | **Falta** (`Trimmer_3296_250k` o series) |
| | 2,7 k / 26,7 k / 470 k / 2,2 M / 13,3 k | 2/2/1/1/1 | **Falta** valor exacto; aproximable en serie/paralelo (2k2+470, 1M‖1M…) |
| Condensadores | 1 nF | 2 | `Ceramico_1nF` |
| | 100 nF | 7 | `Ceramico_100nF` / `Condensador_ceramico_104` (cerámico; el notch pide poliéster, admisible) |
| | 47 µF elec. | 1 | `Electrolitico_100uF` (equivalente aprobado en el manual) |
| | 1 µF film | 1 | **Falta** (no hay film ni cerámico de 1 µF) |
| D1, D2 Schottky | BAT85 | 2 | **Falta** (solo 1N4148/1N4007/RL205/zener) |
| ESP32 DevKit 30p + protoboard | — | 1+1 | `ESP32_DevKit_30P`, `Protoboard_830` |
| Electrodos Ag/AgCl + cables caimán | — | 3+3 | **Falta** |

**Canal 2 — GSR piel** (salida → G35, todo a 3,3 V): MCP6002 **existe** (`MCP6002`, behavior `opamp` rail-to-rail); R2/R4/R6 1 k y R7 10 k (`Resistencia_1k`, `_10k`); **faltan** R1 21 k (serie 10k+10k+1k), R3 953 k (≈`Resistencia_1M`), C1 1 µF, C2 47 nF, C3 4,7 µF (sustituibles por `Electrolitico_10uF`, `Ceramico_10nF`/`100nF`); RPIEL 50 k–5 M se modela con resistencias fijas o `Trimmer_3296_250k`.

**Canal 3 — DS18B20**: el sensor **falta** (no hay 1-Wire; DHT11/22 y AHT20 son otro bus, NTC es resistivo). Pull-up `Resistencia_4k7` ✓; DQ → `G4`, VCC → 3V3, GND ✓.

## 2. Circuitos integrados y modelos eléctricos

- **TL074/TL072**: no existen. El único `behavior` de operacional es `opamp` para `LM358` y `MCP6002`: **dos canales y fuente simple** (pin 4 = GND, pin 8 = VCC, salida 0,01 V–riel). No modela riel negativo, ni corrientes de bias ni offset, y no hay op-amp cuádruple → **la cadena ECG a ±9 V no es simulable** tal como está diseñada.
- **MCP6002**: modelo completo, suficiente para el canal GSR a 3,3 V.
- **AD620**: el grupo lo descartó; no hace falta.
- **DS18B20**: sin pieza ni bus; el `ESP32` (model `Microcontroller`) no ejecuta firmware.
- Estructural: no hay fuente de señal AC/PWL ni modelo de electrodo (media celda + offset + R de contacto) ni de interferencia de 60 Hz — aun con op-amps, el ECG no tendría entrada.

## 3. Electrodos, guantes y cables especiales

- **ECG**: 3 electrodos desechables Ag/AgCl con gel, derivación I (antebrazo derecho RA, izquierdo LA, tobillo derecho RL). Cable de 50 cm con **caimán** al broche del electrodo y punta rígida a protoboard; RA/LA entran solo por RP1/RP2 de 220 kΩ y RL por R11 (segunda barrera de seguridad). Nada de esto existe en el catálogo.
- **GSR**: bandas de dedo o **guante con tela conductora en dos yemas**; la piel entre los dos contactos es RPIEL, cada electrodo ~1 kΩ de contacto.
- **Temperatura**: el TO-92 se fija con cinta a la yema de un dedo.

**Veredicto**: el canal GSR es casi armable hoy (faltan valores exactos y los electrodos textiles); el ECG necesita op-amp de alimentación dual (o cuádruple), Schottky, electrodos y fuente de señal; el de temperatura necesita DS18B20 + 1-Wire.

---

**Hecho**: inventario cruzado de los tres canales contra los 163 `id` del catálogo.
**Archivos tocados**: ninguno (solo lectura).
**Cómo lo probaste**: leídos el SDF/netlist de Proteus, `manual_armado/index.html` (BOM y pasos), `diseno/spice/*.cir`, `construir_informe.py`, figuras `gsr_esquema.png`/`temp_esquema.png`, `catalogo.json` completo y `docs/modelos.md`; verificados ids, pines (G34/G35/G4/3V3 en `ESP32_DevKit_30P`) y behaviors.
**Pendiente**: leer el PDF del informe directamente (binario; usé su fuente `construir_informe.py`) y decidir si la prueba 3 adapta el ECG a fuente simple o espera piezas nuevas.
