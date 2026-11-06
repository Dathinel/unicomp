# Validación del motor contra ngspice

Unicomp no usa SPICE: tiene su propio análisis nodal modificado (D-002, D-007). Esa decisión obliga a demostrar que sus números son correctos, no solo que la aplicación no se cae. Este documento define cómo se compara el motor propio contra **ngspice 38**, que es el núcleo de referencia de media docena de simuladores, y deja la tabla de resultados.

La comparación responde a una sola pregunta: **¿da Unicomp el mismo número que un simulador de referencia en el mismo circuito?** No mide velocidad ni funciones; mide si se puede confiar en el resultado.

## Cómo se hace la comparación válida

Comparar dos simuladores con sus valores por defecto no demuestra nada: las diferencias saldrían de los **modelos**, no del **solucionador**. Para que la comparación mida lo que queremos, los dos motores tienen que resolver exactamente el mismo problema físico. De ahí estas reglas:

1. **Los parámetros de dispositivo del netlist se copian de los del código de Unicomp**, no de los de ngspice por defecto. Las tarjetas de modelo están abajo, derivadas de `src\Unicomp.Core\Simulation\Semiconductors.cs`.
2. **Temperatura fijada.** Unicomp usa `Vt = 25,85 mV` constante, que corresponde a 300,0 K. En ngspice: `.options temp=26.85 tnom=26.85`. Con el 27 °C por defecto, Vt sería 25,864 mV y aparecería una diferencia que no es del solucionador.
3. **Gmin igual.** Unicomp usa `Gmin = 1e-12` (`Simulator.cs:26`). En ngspice: `.options gmin=1e-12`.
4. **ngspice más exacto que Unicomp, a propósito.** Unicomp converge con `Tolerance = 1e-4`; ngspice se configura más fino (`reltol=1e-6 abstol=1e-12 vntol=1e-9`) para que haga de referencia y no de contrincante.
5. **Mismo método de integración en transitorio.** Se compara con `IntegrationMethod.Trapezoidal` en Unicomp y el trapezoidal por defecto de ngspice, con el **mismo paso fijo** (`.tran <dt> <fin> 0 <dt>`). Comparar Euler hacia atrás contra trapezoidal mediría la diferencia entre métodos, no un error.
6. **Solo se comparan elementos que los dos modelan igual.** Relé, motor, zumbador y módulos son modelos propios de Unicomp sin equivalente directo: quedan fuera de esta validación y se cubren con sus pruebas analíticas.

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

## Criterio de acierto

- **Continua:** diferencia relativa ≤ 0,1 % en tensiones de nodo, o ≤ 1 µV en valor absoluto cuando la tensión es casi cero (una diferencia relativa sobre 1e-9 V no significa nada). En corrientes, ≤ 0,1 % o ≤ 1 nA.
- **Transitorio:** ≤ 1 % en cada instante comparado, con el mismo paso en los dos motores.
- **Convergencia:** si ngspice converge y Unicomp no, eso **cuenta como fallo** aunque no haya número que comparar, y se anota.

Una diferencia por encima del criterio **no se tapa subiendo la tolerancia**: se investiga, y si es un fallo de Unicomp se arregla y se deja la prueba. Si resulta ser una diferencia legítima de modelo (algo que los dos motores no pueden representar igual), se documenta aquí con su razón, y entonces ese circuito deja de ser comparable.

## Cómo se ejecuta

ngspice no viene con el repositorio y su ruta depende de la máquina, así que la validación **se salta sola** si no está disponible: se busca en la variable de entorno `UNICOMP_NGSPICE` y, si no está, las pruebas se omiten en vez de fallar. En la máquina de desarrollo:

```
UNICOMP_NGSPICE=D:\cosas uni\Micros\instalados\ngspice\Library\bin\ngspice_con.exe
```

## Resultados

Pendiente de la primera ejecución completa.
