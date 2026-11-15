# Validación del motor contra ngspice

Unicomp no usa SPICE: tiene su propio análisis nodal modificado (D-002, D-007). Esa decisión obliga a demostrar que sus números son correctos, no solo que la aplicación no se cae. Este documento define cómo se compara el motor propio contra **ngspice 38**, que es el núcleo de referencia de media docena de simuladores, y deja la tabla de resultados.

La comparación responde a una sola pregunta: **¿da Unicomp el mismo número que un simulador de referencia en el mismo circuito?** No mide velocidad ni funciones; mide si se puede confiar en el resultado.

## Cómo se hace la comparación válida

Comparar dos simuladores con sus valores por defecto no demuestra nada: las diferencias saldrían de los **modelos**, no del **solucionador**. Para que la comparación mida lo que queremos, los dos motores tienen que resolver exactamente el mismo problema físico. De ahí estas reglas:

1. **Los parámetros de dispositivo del netlist se copian de los del código de Unicomp**, no de los de ngspice por defecto. Las tarjetas de modelo están abajo, derivadas de `src\Unicomp.Core\Simulation\Semiconductors.cs`.
2. **Temperatura fijada.** Unicomp usa `Vt = 25,85 mV` constante, que corresponde a 300,0 K. En ngspice: `.options temp=26.85 tnom=26.85`. Con el 27 °C por defecto, Vt sería 25,864 mV y aparecería una diferencia que no es del solucionador.
3. **Gmin igual.** Unicomp usa `Gmin = 1e-12` (`Simulator.Gmin`). En ngspice: `.options gmin=1e-12`. No son lo mismo del todo: ngspice lo pone en paralelo con cada unión y Unicomp de cada nodo a tierra (por eso admite nodos al aire, que ngspice rechaza). Solo se nota por encima de 10 GΩ: un divisor de dos resistencias de 1e12 Ω da 6 V en ngspice y 4 V en Unicomp, lo mismo que ngspice con `.options rshunt=1e12` (`StudentSimulationTests`).
4. **ngspice más exacto que Unicomp, a propósito.** Unicomp converge con `Tolerance = 1e-4`; ngspice se configura más fino (`reltol=1e-6 abstol=1e-12 vntol=1e-9`) para que haga de referencia y no de contrincante.
5. **Mismo método de integración en transitorio.** Se compara con `IntegrationMethod.Trapezoidal` en Unicomp y el trapezoidal por defecto de ngspice, con el **mismo paso fijo** (`.tran <dt> <fin> 0 <dt>`). Comparar Euler hacia atrás contra trapezoidal mediría la diferencia entre métodos, no un error.
6. **Solo se comparan elementos que los dos modelan igual.** Relé, motor y zumbador son modelos propios de Unicomp sin equivalente directo, como la mayoría de los behaviors de `modelos.md`. LDO, buck y op-amp sí entran: su curva limitada se escribe en ngspice con fuentes B con la **misma expresión** que el motor sella (sección propia abajo), de modo que el `.op` de los dos cae en el mismo punto fijo. Lo que no tiene equivalente se cubre con sus pruebas analíticas.

## Tarjetas de modelo (derivadas del código de Unicomp)

**Diodo** — `Diode(anode, cathode, saturationAmps = 1e-14, emission = 1)`, sin resistencia serie ni capacidades:

```
.model DUNI D(IS=1e-14 N=1 RS=0 CJO=0 TT=0 BV=1e12 IBV=1e-3 EG=1.11 XTI=3)
```

**LED** — `Diode.Led` usa `N = 2` y calcula `IS = 0,02 / (exp(Vf / (2·Vt)) − 1)` con `Vt = 25,85 mV`. Los cinco colores del catálogo, con su `IS` ya calculado:

| color | Vf | IS |
|---|---|---|
| rojo | 1,8 | 1,52e-17 |
| amarillo | 2,0 | 3,17e-19 |
| verde | 2,2 | 6,61e-21 |
| azul | 3,0 | 1,26e-27 |
| blanco | 3,2 | 2,63e-29 |

```
.model LEDAZUL D(IS=1.26e-27 N=2 RS=0 CJO=0 TT=0)
```

El `IS` del netlist se calcula con la **misma fórmula** que el código, no se copia de esta tabla a mano: si algún día cambia `Vf` o `n`, la validación debe seguirlo sola.

**BJT** — `Bjt` es Ebers-Moll de transporte con `IS = 1e-14`, `BF = beta` (100 por defecto), `BR = 1`, sin efecto Early, sin resistencias óhmicas y sin capacidades:

```
.model NPNUNI NPN(IS=1e-14 BF=100 BR=1 VAF=0 RB=0 RC=0 RE=0 CJE=0 CJC=0 TF=0 TR=0)
.model PNPUNI PNP(IS=1e-14 BF=100 BR=1 VAF=0 RB=0 RC=0 RE=0 CJE=0 CJC=0 TF=0 TR=0)
```

`VAF=0` es «sin efecto Early» en SPICE, que es justo lo que hace el modelo de Unicomp.

**MOSFET** — `Mosfet` es Shichman-Hodges nivel 1 con `VTO = 2`, `KP = 0,1`, `LAMBDA = 0,01`, y usa `kp` como factor completo, así que en el netlist va con `W=1 L=1`:

```
.model NMOSUNI NMOS(LEVEL=1 VTO=2 KP=0.1 LAMBDA=0.01 CGSO=0 CGDO=0 CBD=0 CBS=0)
.model PMOSUNI PMOS(LEVEL=1 VTO=-2 KP=0.1 LAMBDA=0.01 CGSO=0 CGDO=0 CBD=0 CBS=0)
```

## La batería de circuitos

Cada circuito se resuelve en los dos motores y se comparan **todas** las tensiones de nodo y las corrientes de rama, no solo la que interesa.

**Continua (`.op`)**

1. Divisor 9 V con 1 kΩ y 2 kΩ.
2. Red serie-paralelo de cinco resistencias que no se reduzca de un vistazo.
3. Puente de Wheatstone equilibrado, y el mismo desequilibrado un 1 %.
4. Dos fuentes de tensión en el mismo circuito (superposición).
5. Fuente con resistencia en serie alimentando una rama de alta impedancia (1 GΩ): comprueba que Gmin no envenena el resultado.
6. Diodo: 5 V − 1 kΩ − `DUNI`.
7. Los cinco LED: 5 V − 330 Ω − LED, uno por color. **Este es el caso que ya destapó un fallo real**, así que entra completo.
8. Zener en inversa, por encima y por debajo de su tensión de ruptura.
9. BJT NPN en emisor común: en zona activa y en saturación.
10. El mismo circuito con PNP y las polaridades invertidas.
11. MOSFET canal N como interruptor: puerta por debajo y por encima del umbral, y en zona lineal y de saturación.
12. MOSFET canal P equivalente.
13. Potenciómetro como dos resistencias, en tres posiciones del cursor.

**Transitorio (`.tran`), trapezoidal con paso fijo**

14. RC: escalón de 5 V sobre 1 kΩ y 100 µF. Se comparan los valores a 0,1·RC, 0,5·RC, 1·RC, 3·RC y 5·RC.
15. RL: el mismo escalón sobre 1 kΩ y 1 H, en los mismos instantes.
16. Rectificador de media onda: senoidal de 10 V y 50 Hz, diodo y carga de 1 kΩ con condensador de 100 µF. Se compara el rizado, que es donde se nota un integrador mal hecho.
17. Astable con dos BJT, que es el circuito donde `pendientes.md` admite que Newton a veces no converge: aquí interesa tanto el valor como **si converge**.

**Behaviors con equivalente de fuentes B (`.op`, punto fijo compartido)**

Estos tres modelos de `modelos.md` se escriben en el deck como fuentes B con la **misma expresión limitada** que el elemento sella en Unicomp (`NgspiceBench.Circuit.AddLdo/AddBuck/AddOpAmp`): no es un modelo «parecido», es la misma curva, así que comparar mide el solucionador y el sellado, no el modelo.

18. **LDO 7805** (`min(max(G·(E−Vout),−Ilim),Ilim)` entregada a OUT y repetida como consumo por IN, más el reposo con rodilla en 0,5 V): regulando (12 V sobre 1 kΩ), dropout (6 V sobre 1 kΩ), apagado (1,5 V) y recorte (12 V sobre 2 Ω → 1 A).
19. **Buck** (misma fuente limitada hacia OUT+ y `Pout/(η·Vin)` en IN): regulando (12 V sobre 10 Ω), dropout (5 V sobre 10 Ω) y recorte (12 V sobre 1 Ω → 3 A).
20. **Op-amp** (por canal: gm saturada con su Vos sobre R‖C, las dos uniones exponenciales que sujetan el nodo de ganancia —`Imax·exp((lo − Vn)/knee)` y `Imax·exp((Vn − (VCC − hi))/knee)`, con el exponente acotado en 40 para que las vueltas de ngspice no desborden—, fuente B que sigue al nodo detrás de 50 Ω y consumo por VCC; **los dos canales se escriben**, porque el canal en reposo, con la salida a masa, también drena corriente): seguidor de tensión, inversor de ganancia −2 y comparador saturando a cada riel con los parámetros genéricos, y el seguidor con 30 kΩ con los parámetros del LM358 del catálogo en el suelo, en zona lineal y saturado. Unicomp da 16 pasos de 1 ms antes de comparar: el nodo de ganancia del canal en reposo se asienta contra su suelo con τ ≈ 0,7 ms.

## Criterio de acierto

- **Continua:** diferencia relativa ≤ 0,1 % en tensiones de nodo, o ≤ 1 µV en valor absoluto cuando la tensión es casi cero (una diferencia relativa sobre 1e-9 V no significa nada). En corrientes, ≤ 0,1 % o ≤ 1 nA.
- **Transitorio:** ≤ 1 % en cada instante comparado, con el mismo paso en los dos motores.
- **Convergencia:** si ngspice converge y Unicomp no, eso **cuenta como fallo** aunque no haya número que comparar, y se anota.

Una diferencia por encima del criterio **no se tapa subiendo la tolerancia**: se investiga, y si es un fallo de Unicomp se arregla y se deja la prueba. Si resulta ser una diferencia legítima de modelo (algo que los dos motores no pueden representar igual), se documenta aquí con su razón, y entonces ese circuito deja de ser comparable.

## Cómo se ejecuta

ngspice no viene con el repositorio y su ruta depende de la máquina, así que la validación **se salta sola** si no está disponible: se busca en la variable de entorno `UNICOMP_NGSPICE` y, si no está, las pruebas figuran como omitidas (`NgspiceFact` / `NgspiceTheory`), no como superadas ni como fallos. En la máquina de desarrollo:

```
UNICOMP_NGSPICE=D:\cosas uni\Micros\instalados\ngspice\Library\bin\ngspice_con.exe
```

Desde el 15-nov esa ruta es además el valor por defecto de `NgspiceBench.ExePath`: en la máquina de desarrollo las comparaciones corren sin poner la variable.

## El montaje exportado frente a ngspice (15-nov)

La batería de arriba describe cada circuito por números de nodo y lo monta en los dos motores con la **misma curva**: mide el solucionador. `SpiceCompareTests` mide además el **modelo**: parte de un `Circuit` con piezas del catálogo, lo exporta con `SpiceExporter` (`src\Unicomp.Core\Serialization\SpiceExporter.cs`), corre ese deck tal cual en `ngspice -b` y compara **todas las redes** con la simulación en vivo (`LiveSimulation`, 60 ms desde cero).

- **Referencia del LM358:** su macromodelo (`LM358_NS.lib`, el de Proteus), no la curva propia. La carpeta de macromodelos va en `UNICOMP_SPICE_MODELOS` (por defecto `D:\cosas uni\Sensores\estacion_meteorologica\simulacion\modelos`); si falta, la prueba contra el macromodelo se omite (y falla si el deck sale sin su `.include`): con el equivalente de fuentes B solo mediría el solucionador, que ya lo mide otra prueba.
- **Opciones del deck:** `temp=26.85 tnom=26.85 gmin=1e-12 rshunt=1e12 reltol=1e-6 abstol=1e-12 vntol=1e-9`. `rshunt` hace de Gmin a masa de Unicomp (nodos al aire); con él y las tolerancias de fábrica las fuentes B recortadas (LDO en dropout, buck, op-amp) no pasan del `.op`, y con las finas sí.
- **Estación meteorológica** (`EstacionMeteoTests.Estacion`, 393 discreto), tres puntos de NTC/LDR: las 14 redes que no fija el LM358 quedan a ≤ 0,23 mV (tolerancia declarada 0,5 mV; lo peor es NIN, la corriente de entrada de 45 nA del macromodelo). Las cinco que fija el LM358 quedaban con `Skip` por la falta de tensión de offset (INAN −2,10 a −2,15 mV, OUTA −3,23 a −3,31 mV, GPIO32 −2,15 a −2,21 mV, OUTB −2,08 a −2,12 mV, GPIO33 −1,39 a −1,41 mV); con el `OpAmp` de la rama de simulación (Vos, polarización y salida clase AB) pasan a ±1 mV en los tres puntos (unión del 15-nov). El equivalente de fuentes B (`OpAmpSubckt`) se genera desde los mismos parámetros que `ModuleBehaviors.OpAmpFor`.
- **Circuitos de la batería que caben en un `Circuit`** (19 casos: divisores, puente, LED, diodo, zener, BJT, MOSFET, potenciómetro, LDO, buck y op-amp con fuentes B, también sin alimentar): los 19 dentro de 0,1 % / 1 µV. RC desde cero y generador senoidal sobre RC, dentro del 1 %; generador triangular, a 20 mV.
- **Transitorio de la estación con la onda del Hall** (`Estacion_con_la_onda_del_Hall_el_pulso_de_DO_mide_lo_mismo_en_los_dos_motores`). El 393 discreto es regenerativo y `Bjt` no tiene capacidades: sin ellas ngspice aborta en el primer flanco («Timestep too small … trouble with node do»). La prueba añade `CJE=5p CJC=3p TF=0.5n TR=50n` solo a las tarjetas del deck de ngspice. DO a 150 km/h: ngspice 113,68 Hz, 0,735 ms en alto, 0,0712 a 3,2844 V; Unicomp 113,64 Hz, 0,701 ms, 0,0712 a 3,2836 V. A 20 km/h: ngspice 15,157 Hz, 5,440 ms, 0,0712 a 3,2841 V; Unicomp 15,159 Hz, 5,426 ms, 0,0712 a 3,2836 V (el ancho, dentro de un paso de 100 µs).

## Resultados

Primera ejecución completa (ngspice 38, `ngspice_con.exe -b`, .op y .tran con `uic`): **17 circuitos, 16 comparables, los 16 dentro del criterio** (0,1 % / 1 µV / 1 nA en continua; 1 % en transitorio). Unicomp converge en todos, incluido el astable. Los casos de behaviors con fuentes B (18-20) entran después: **10 casos, los 10 dentro del criterio** y Unicomp converge en todos.

### Continua (`.op`)

| # | Circuito | Magnitud | ngspice | Unicomp | Δ | ¿Pasa? |
|---|---|---|---|---|---|---|
| 1 | Divisor 9 V, 1k+2k | v(2) | 6,000000 V | 5,999999996 V | 4 nV | sí |
|   |   | i(v1) | −3,000 mA | −3,000 mA | <1 nA | sí |
| 2 | Red de 5 resistencias | v(2) | 9,709797 V | 9,709797 V | <1 µV | sí |
|   |   | v(3) | 8,969645 V | 8,969645 V | <1 µV | sí |
| 3a | Wheatstone equilibrado | v(2)=v(3) | 2,500000 V | 2,500000 V | ~0 | sí |
|    |   | i(puente) | 0 | 0 | ~0 | sí |
| 3b | Wheatstone −1 % | v(2) | 2,506203 V | 2,506203 V | <1 µV | sí |
|    |   | i(puente) | −12,41 µA | −12,41 µA | <1 nA | sí |
| 4 | Dos fuentes (superposición) | v(2) | 3,000000 V | 3,000000 V | ~0 | sí |
| 5 | Carga 1 GΩ frente a Gmin | v(2) | 5,000000 V | 5,000000 V | <1 µV | sí |
| 6 | Diodo 5 V − 1k | v(2) | 0,692543 V | 0,692490 V | 53 µV | sí |
|   |   | @d1[id] | 4,307457 mA | 4,307511 mA | 54 nA | sí |
| 7 | LED rojo | v(2) | 1,763299 V | 1,763165 V | 134 µV | sí |
|   | LED amarillo | v(2) | 1,960071 V | 1,959923 V | 148 µV | sí |
|   | LED verde | v(2) | 2,156631 V | 2,156467 V | 164 µV | sí |
|   | LED azul | v(2) | 2,940028 V | 2,939808 V | 220 µV | sí |
|   | LED blanco | — | **no comparable** (ver abajo) | 3,134671 V / 5,65 mA | — | n/a |
|   | LED azul, 1000 V − 100k (11-nov) | @d1[id] | 9,97035 mA | 9,970360 mA | <0,1 % | sí |
| 8 | Zener en inversa, 10 V | v(2) | 5,095897 V | 5,095844 V | 53 µV | sí |
|   |   | i(vz) | 4,904 mA | 4,904 mA | <1 nA | sí |
|   | Zener 4 V (< Vz) | v(2) | 4,000000 V | 4,000000 V | ~0 | sí |
| 9 | BJT NPN activa | v(c)/v(b) | 2,846272 / 0,692543 V | 2,846245 / 0,692490 V | <55 µV | sí |
|   |   | @q1[ic] / @q1[ib] | 4,307 mA / 43,07 µA | 4,307 mA / 43,07 µA | <0,1 % | sí |
|   | BJT NPN saturación | v(c) | 0,089862 V | 0,089855 V | 7 µV | sí |
| 10 | BJT PNP (polaridad invertida) | v(c)/v(b) | −2,846270 / −0,692543 V | −2,846245 / −0,692490 V | <55 µV | sí |
| 11 | NMOS cortado (Vg=1) | id | ~0 | ~0 | ~0 | sí |
|    | NMOS lineal (Vg=5, Rd=1k) | v(d) | 0,016655 V | 0,016655 V | <1 µV | sí |
|    | NMOS saturación (Rd=10 Ω) | @m1[id] | −473,684 mA | −473,684 mA | ~0 | sí |
| 12 | PMOS cortado / conduciendo | v(d), id | iguales | iguales | <1 µV | sí |
| 13 | Potenciómetro 25 % / 50 % / 75 % | v(cursor) | 3,75 / 2,50 / 1,25 V | igual | <1 µV | sí |

### Transitorio (`.tran`, trapezoidal, mismo paso)

| # | Circuito | Resultado |
|---|---|---|
| 14 | RC 1k·100 µF, escalón 5 V | v(2) e i(v1) en 0,1/0,5/1/3/5 τ dentro del 1 % |
| 15 | RL 1k·1 H, escalón 5 V | v(2) e i(v1) en 0,1/0,5/1/3/5 τ dentro del 1 % |
| 16 | Rectificador media onda | rizado v(2) dentro del 1 % en 7 instantes del régimen |
| 17 | Astable dos BJT | **Unicomp converge** en los 2500 pasos; v(2),v(3) dentro del 1 % en los instantes comparados |

### Behaviors (`.op`, fuentes B con la misma curva)

| # | Caso | Magnitud | ngspice | Unicomp | Δ | ¿Pasa? |
|---|---|---|---|---|---|---|
| 18a | LDO 12 V, 1 kΩ | v(out) / i(v1) | 4,999000 V / −9,999 mA | 4,999000 V / −9,999 mA | ~0 | sí |
| 18b | LDO 6 V, 1 kΩ (dropout) | v(out) / i(v1) | 3,999200 V / −8,9992 mA | 3,999200 V / −8,9992 mA | ~0 | sí |
| 18c | LDO 1,5 V (apagado) | v(out) / i(v1) | 0 / −5,000 mA | 0 / −5,000 mA | ~0 | sí |
| 18d | LDO 12 V, 2 Ω (recorte 1 A) | v(out) / i(v1) | 2,000 V / −1,005 A | 2,000 V / −1,005 A | ~0 | sí |
| 19a | Buck 12 V, 10 Ω | v(out) / i(v1) | 4,950495 V / −0,22919 A | 4,950495 V / −0,229190 A | <1 µV, <1 µA | sí |
| 19b | Buck 5 V, 10 Ω (dropout) | v(out) / i(v1) | 3,762376 V / −0,317712 A | 3,762376 V / −0,317712 A | <1 µA | sí |
| 19c | Buck 12 V, 1 Ω (recorte 3 A) | v(out) / i(v1) | 3,000 V / −1,38889 A | 3,000 V / −1,388889 A | ~0 | sí |
| 20a | Op-amp seguidor | v(out) / i(v1) | 2,499975 V / −0,459667 mA | 2,499975 V / −0,459665 mA | ~0 / 2 nA | sí |
| 20b | Op-amp inversor ×(−2) | v(out), v(−) / i(v1) | 0,499985 / 1,499995 V / −0,459667 mA | igual / −0,459665 mA | ~0 / 2 nA | sí |
| 20c | Op-amp comparador, satura alto | v(out) / i(v1) | 3,482587 V / −0,807925 mA | 3,482587 V / −0,807923 mA | <1 µV / 2 nA | sí |
| 20d | Op-amp comparador, satura bajo | v(out) / i(v1) | 0,009950 V / −0,460662 mA | 0,009950 V / −0,460660 mA | <1 µV / 2 nA | sí |
| 20e | LM358 seguidor, 0 V, 30 kΩ | v(out) | 0,021371 V | 0,021371 V | <1 µV | sí |
| 20f | LM358 seguidor, 15,8 mV | v(out) | 0,031091 V | 0,031091 V | <1 µV | sí |
| 20g | LM358 seguidor, 50 mV | v(out) | 0,056891 V | 0,056891 V | <1 µV | sí |
| 20h | LM358 seguidor, 2,5 V | v(out) | 2,501975 V | 2,501975 V | <1 µV | sí |
| 20i | LM358 seguidor, 5 V (satura) | v(out) | 3,987943 V | 3,987943 V | <1 µV | sí |

Las corrientes de 20a-d cambiaron con el modelo del 15-nov (antes −0,200 / −0,548 / −0,201 mA): el canal en reposo ya no descansa en un recorte de 10 mV sino en su suelo de 23 mV, y con la salida a masa drena 0,46 mA en vez de 0,2. En 20e-i ese mismo canal, con el Vos del LM358 y la salida en corto, satura arriba y drena 78 mA en los dos motores (el modelo no limita la corriente de salida; el LM358 real se quedaría en unos 40 mA): por eso la tabla solo da la tensión.

### Contra los macromodelos reales: la estación meteorológica (15-nov)

Las filas de arriba comparan el motor con **su misma curva** escrita en ngspice. Estas otras comparan el modelo: el circuito de la estación meteorológica de Sensores (NTC + LM358 con ganancia 1,683, LDR + seguidor, monitor de 3V3 y KY-024 con LM393 y RH1 = 1 MΩ) simulado en ngspice con los macromodelos de fábrica (`LM358/NS` de National y `LM393` de TI) y en Proteus 8.17, frente a Unicomp con las piezas de su catálogo (`EstacionMeteoTests`, 55 casos, ninguno omitido). Aquí una diferencia sí es de modelo, y el criterio es el del proyecto: **±2 mV** en continua.

| Punto | ngspice | Proteus | Unicomp | Δ con ngspice |
|---|---|---|---|---|
| NTC 20,17 kΩ (10 °C): NIN / OUTA / GPIO32 | 0,7172 / 0,3082 / 0,2055 V | 0,7173 / 0,3084 / 0,2056 | 0,7173 / 0,3085 / 0,2056 | +0,11 / +0,27 / +0,14 mV |
| NTC 12,54 kΩ (20 °C) | 1,0192 / 0,8166 / 0,5444 | 1,0189 / 0,8162 / 0,5441 | 1,0189 / 0,8162 / 0,5441 | −0,28 / −0,44 / −0,29 |
| NTC 5,301 kΩ (40 °C) | 1,6954 / 1,9548 / 1,3032 | 1,6954 / 1,9549 / 1,3033 | 1,6954 / 1,9549 / 1,3032 | −0,02 / +0,05 / +0,04 |
| NTC 2,486 kΩ (60 °C) | 2,2855 / 2,9483 / 1,9656 | 2,2855 / 2,9483 / 1,9655 | 2,2855 / 2,9482 / 1,9655 | +0,01 / −0,08 / −0,12 |
| LDR 15 kΩ (10 lx): LNOD / OUTB / GPIO33 | 0,7526 / 0,7546 / 0,5030 | — / — / 0,5031 | 0,7527 / 0,7547 / 0,5031 | +0,11 / +0,10 / +0,14 |
| LDR 946,4 Ω (1 klx) | 2,3658 / 2,3678 / 1,5785 | — / — / 1,5785 | 2,3657 / 2,3677 / 1,5784 | −0,11 / −0,14 / −0,06 |
| LDR 237,7 Ω (10 klx) | 2,6524 / 2,6544 / 1,7696 | — / — / 1,7696 | 2,6524 / 2,6543 / 1,7696 | −0,03 / −0,06 / −0,04 |
| LDR 59,72 Ω (100 klx) | 2,7356 / 2,7376 / 1,8251 | — / — / 1,8251 | 2,7356 / 2,7376 / 1,8251 | +0,02 / −0,01 / −0,04 |
| LDR 1 MΩ (oscuridad) | 0,0158 / 0,0310 / 0,0207 | — / — / 0,0207 | 0,0156 / 0,0310 / 0,0207 | −0,17 / −0,02 / −0,05 |
| Seguidor B, 30 kΩ: 0 / 0,05 / 0,1 V | 21,03 / 56,89 / 102,73 mV | — | 21,37 / 56,89 / 102,82 mV | +0,34 / 0,00 / +0,09 |
| Seguidor B: 3,3 / 3,8 / 4,0 / 5,0 V | 3,3020 / 3,8020 / 3,9658 / 3,9883 V | — | 3,3020 / 3,8019 / 3,9633 / 3,9879 | −0,07 / −0,10 / **−2,46** / −0,34 |
| GPIO35 (monitor de 3V3) | 1,650 | — | 1,6500 | 0,00 |
| KY-024 en reposo: AO / cursor / DO | 1,865 / 1,566 / 0,076 | 1,878 / 1,566 / 0,071 | 1,8652 / 1,5668 / 0,0752 | +0,2 / +0,8 / −0,8 |
| Umbrales con RH1 (triángulo en el 49E): disparo / retorno | 1,569 / 1,644 | — | 1,5679 / 1,6459 (LM393) | −1,1 / +1,9 |
| Histéresis en el cursor | 75 mV | 78 mV | 77,0 mV | +2,0 (−1,0 con Proteus) |
| 20 km/h: f / ancho de DO / flancos ↓ | 15,16 Hz / 5,42 ms / 4 | 15,16 / 5,41 / 4 | 15,158 Hz / 5,41 ms / 4 (paso de 10 µs; 5,40 con 100 µs) | — |
| 150 km/h: f / ancho de DO / flancos ↓ | 113,7 Hz / 0,72 ms / 4 | 113,67 / 0,72 / 4 | 113,68 Hz / 0,72 ms / 4 (0,70 con 100 µs) | — |
| DO alto / bajo en los pulsos | 3,284 / 0,077 V | 3,34–3,37 / 0,071 | 3,2836 / 0,0752 | −0,4 / −1,8 mV |
| AO mínima en los pulsos | 1,500 | 1,498 | 1,5025 (módulo, sin ruido); 1,4983 (onda de archivo) | +2,5 |

Lo que queda fuera de ±2 mV y por qué:

- **Seguidor con 4,0 V de entrada (−2,46 mV).** Es el codo de la saturación alta, con la entrada 0,5 V por encima del modo común que la hoja admite (VCC − 1,5 V): la rodilla de la sujeción alta de Unicomp es algo más blanda que la del macromodelo. Saturado (5 V) y por debajo (3,8 V) cae dentro.
- **AO mínima del módulo (+2,5 mV respecto a ngspice, +4,5 respecto a Proteus).** El `KY-024` de Unicomp genera el pulso del 49E sin ruido; las referencias leen el mínimo de una onda con 2 mV rms de ruido (`hall_*.txt`). Con esa misma onda de archivo en el LM393 de catálogo Unicomp da 1,4983 V.
- **DO alto de Proteus (3,34–3,37 V).** Queda por encima de su propia alimentación de 3,3 V; el pull-up de 10 kΩ cargado por RH1 da 3,284 V, que es lo de ngspice y lo de Unicomp.
- **Histéresis.** El divisor resistivo puro da 78,2 mV; Unicomp reparte la corriente de polarización del comparador como el par PNP simple (la cola entera por la entrada más baja) y baja a 77,0 mV, entre los 75 de ngspice y los 78 de Proteus.

**El LM358 de comparador.** El ensayo también monta el comparador del KY-024 con un LM358 en lazo abierto (5 V, + = AO, − = cursor), 10 kΩ y un BC547 de colector abierto. La referencia no es la del LM393: se corrió ngspice 38 con `LM358_NS.lib` en ese mismo montaje (el deck `ky_<v>kmh_RH1_1M_trimmer100k.cir` del proyecto con `XU2` sustituido, BJT `IS=1e-14 BF=200 BR=1` y LED `IS=1,52e-17 N=2`, los de Unicomp):

| Onda | ngspice (LM358_NS) | Unicomp (paso de 10 µs) |
|---|---|---|
| 20 km/h | 4 flancos, 15,156 Hz, ancho 5,19–5,23 ms (media 5,22), DO 3,290 / 0,054 V | 4 flancos, 15,155 Hz, 5,19 ms, DO 3,284 / 0,054 V |
| 150 km/h | 4 flancos, 113,67 Hz, ancho 0,665–0,669 ms, DO 3,290 / 0,054 V | 4 flancos, 113,68 Hz, 0,6725 ms, DO 3,284 / 0,054 V |

El pulso sale 0,2 ms más estrecho que con el LM393 en los dos motores: el Vos del 358 mueve los dos umbrales 5 mV hacia abajo y, como integrador de 1 MHz, tarda más en bajar los 3,4 V que apagan el BC547 que en subir los 0,6 V que lo encienden. Antes del 15-nov Unicomp no daba ni un flanco.

**Convergencia.** En todos los transitorios de la tabla (paso de 100 µs y de 10 µs, 393 discreto con BC557/BC547 incluido) Unicomp converge en todos los pasos. El 393 discreto, regenerativo y sin capacidades, es el caso que antes dejaba 7 y 24 pasos sin converger y un pico de 8,29 V: ahora Newton sigue por continuación en pseudo-tiempo (`Simulator.Continuation`) cuando no llega de un salto.

### Diferencias legítimas de modelo (no comparables)

- **LED blanco (IS ≈ 3e-29):** el modelo `D` de ngspice no resuelve esta saturación tan baja: con `IS` entre 1e-29 y 3,14e-29 devuelve siempre la misma solución (v=3,0677 V, i=5,855 mA) que no es el punto de Shockley (a ese `IS` y ~5,8 mA corresponde `Vd = 0,0517·ln(I/IS) ≈ 3,10 V`), y con `IS=5e-29` converge a ~0 V sin conducir. Es el mismo tipo de punto fijo espurio que ya se corrigió en Unicomp (commit `58c4e43`): aquí es **ngspice** el que no puede representar el dispositivo, así que el caso deja de ser comparable. Unicomp queda cubierto por la prueba analítica `SemiconductorsTests.Cada_color_de_Led…` (blanco: 3,135 V, 5,65 mA, que cuadra con la cuenta a mano).
- **Corriente del diodo del rectificador en un instante:** el pulso de conducción dura ~0,5 ms y ngspice adapta el paso por debajo del tope, así que la fila más cercana de `wrdata` puede caer fuera del pulso. Se compara el rizado en `v(2)`, que es lo que pide la batería.
