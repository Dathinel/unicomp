# Diseño de la parte mecánica (15-nov-2026)

Bloques 3, 4 y 5 de `hoja-de-ruta.md`: biblioteca mecánica y de materiales, esfuerzos, exportación a fabricación, planos NTC y alternativas en cadena. Es diseño, no código: cada ronda del §10 se reparte por tareas. Las fuentes van numeradas [Sn] al final; lo marcado **(verificar)** no tiene fuente leída y se confirma en la ronda M0 antes de usarlo para bloquear una exportación.

Material de partida leído:

- **Estación:** `mecanica.py` (cartón y MDF de 3 mm, kerf 0,15, asserts de holguras, plantillas PDF 1:1 con regla de 100 mm, SVG de 600 × 400 con rojo = corte y negro = grabado).
- **Monedas:** `maqueta_impresa/esfuerzos.py`, que ya es un motor de primer nivel en Python: viga continua, Euler, remaches a cortante y arranque, sección cortando la malla, banda, aplastamiento en cajeras y calor contra la Tg. También `exportar.py` (3MF a mano en un zip) y unas 40 piezas de PLA.
- **Biblioteca 3D:** `componentes/mecanica` (≈ 60 `.blend`, hoy fuera de `exportar-biblioteca.py`).

## 1. Decisiones (D-015)

| # | Decisión | Por qué |
|---|---|---|
| 1 | La mecánica es una **sección nueva del montaje**, `Mechanics`, al lado de `Circuit`, `Layout3D` y `Schematic`. No se mete en `Circuit.Components` | Un tornillo o un muro de MDF no tiene pines ni red: en el `Circuit` ensuciaría redes, esquema, avisos y simulación. D-001 se mantiene: el `Circuit` sigue siendo la única verdad **eléctrica**; `Mechanics` es la verdad de los **cuerpos** y solo *lee* el `Circuit` |
| 2 | Las piezas electrónicas entran a la mecánica **por referencia** (`U1`, `M1`): masa y caja del catálogo, posición propia en el ensamble | El ESP32 va dentro de la caseta y el NEMA 17 cuelga de la viga. Al borrar `U1` del circuito, su cuerpo se quita de `Mechanics`, igual que hace `DropUnknown` |
| 3 | Hay cinco tipos de pieza: **Lámina** (perfil 2D más espesor), **Perfil** (barra, tubo o varilla cortados a un largo), **Comercial** (por referencia), **Importada** (malla STL o 3MF, por ejemplo de OpenSCAD) y **Modelada** (pieza del CAD paramétrico propio, `diseno-cad.md`) | Daniel pidió el 15-nov un CAD de nivel profesional dentro de la app (pregunta 1 respondida: opción b). La Lámina pasa a ser una pieza modelada de un boceto más espesor, sin perder el 2D exacto ni las expresiones en `T` y `Kerf` (D-014) |
| 4 | Un solo modelo 2D, `Drawing2D` (entidades con capa y tipo de línea), y cuatro escritores: SVG, DXF, PDF y la pantalla | Plantilla, láser y plano son el mismo dibujo con distinto estilo |
| 5 | Los esfuerzos se calculan en dos niveles: **fórmulas** (siempre al día y deciden si se exporta) y **elementos finitos** bajo demanda, con tetraedros lineales sobre vóxeles | El nivel 1 ya demostró en `esfuerzos.py` que basta para las dos pruebas de fuego. Mallar en vóxeles es robusto sin un mallador de Delaunay (TetGen es AGPL) |
| 6 | **Nada sale a fabricación con una comprobación en rojo**, sin opción de saltarla. Un resultado del nivel 2 desactualizado solo avisa | Lo pidió Daniel: «sin dejar exportar una pieza que falla» |
| 7 | Hay una pestaña **«Mecánica» (Ctrl+4; Ctrl+3 es Dividido, D-015)**, con sus subvistas Piezas, Cargas, Esfuerzos, Planos y Fabricar | La protoboard no se toca y el alumno no se confunde |

## 2. Modelo de datos

### 2.1 Catálogo

`catalogo.json` sube a la versión 3. Lleva un bloque opcional `mechanical` por componente (las versiones 1 y 2 cargan sin él):

```json
"mechanical": { "kind": "Commercial", "family": "bolt", "standard": "DIN 912", "designation": "M3x10",
                "material": "acero-8.8", "massGrams": 1.1, "params": { "d": 3, "L": 10, "k": 3, "s": 2.5 } }
```

- `kind` toma uno de cuatro valores: `Commercial`, `Stock` (perfiles y láminas por espesor), `Fabricated` (pieza de biblioteca con proceso fijo) o `Body` (cuerpo de una pieza electrónica).
- Las **piezas electrónicas** ganan `massGrams` en `electrico.json`. Pesar a mano las 163 lo hace la Cuadrilla, empezando por las de la estación y las monedas. Mientras falte, la masa se estima con el volumen y una densidad de 1,5 g/cm³, y se avisa.
- **Comerciales paramétricos:** salen de `build\comerciales.json` (tablas de medidas por norma y talla) y su malla la genera Core con cilindros, hexágonos y toros (`TubeMesh` ya existe). No hace falta un `.blend` por talla. Los `.blend` de `componentes/mecanica` (`Rodillo_guia_623`, `Separador_M3_30`, `Cojinete_608`…) se exportan a `dist\biblioteca\mecanica\` para el aspecto, con `kind: "Fabricated"` o `"Commercial"`. `exportar-biblioteca.py` deja de excluir `mecanica`. `Rotor_anemometro` y `Mastil_estacion` se quedan en `sensores`, para no romper montajes guardados.
- **Materiales** van en `build\materiales.json`, copiado tal cual a `dist\biblioteca\materiales.json`, con fuente por fila (§3). Un proyecto puede añadir materiales propios en `mechanics.materials`.

### 2.2 `montaje.json` versión 4

```text
Assembly
 ├ Circuit / Layout3D / Schematic / Measurements      (igual que en la v3)
 └ Mechanics                                           (opcional: un v3 carga con Mechanics vacío)
    ├ Units = "mm"; ProjectionMethod = First; GeneralTolerance = "ISO 2768-m"
    ├ Materials[]      materiales propios del proyecto (sobrescriben por id)
    ├ Parts[]          MechPart
    ├ Bodies[]         (CircuitReference, Pose)  ← cuerpos de piezas electrónicas
    ├ Joints[]         MechJoint
    ├ Supports[]       (PartId, Kind: Fixed|Pinned|Roller|Table, punto o cara, normal)
    ├ Loads[]          (Kind: Force|Torque|Pressure|Mass|Wind|SelfWeight, Duration: Short|Sustained, …)
    ├ Checks[]         StressCheck (nivel 1, §5)
    └ Sheets[]         planos (§7): vistas, cotas editadas, campos del cajetín
```

`MechPart` es un record inmutable, como `ComponentInstance`:

| Campo | Qué es |
|---|---|
| `Id`, `Name`, `Quantity`, `Group` | `P1`, «Muro largo», 2, «Caseta» (subensamble para el árbol y el explosionado) |
| `Kind` | `Sheet`, `Stock`, `Commercial`, `Imported` o `Modeled` (con `DefinitionId` y `Configuration` hacia `Mechanics.PartDefinitions`, `diseno-cad.md` §4.7) |
| `MaterialId` | Para una Comercial lo da su catálogo |
| `Process` | `Laser`, `CncRouter`, `HandCut`, `Fdm`, `Bought` o `Saw` (`Saw` es tubo o varilla cortados) |
| `Thickness` | Solo en `Sheet`. Es una **expresión**: `"T"` es el espesor nominal del material, `"T+0.2"` también vale |
| `Profile` | Solo en `Sheet`: contornos cerrados (líneas y arcos) más entidades abiertas con capa (`Cut`, `Engrave`, `Fold`, `Glue`, `Reference`). Las medidas pueden ser expresiones en `T` y `Kerf`: así una ranura `T+0.1` sigue al material si cambia |
| `Section` y `Length` | Solo en `Stock`: `Tube(D, e)`, `Rod(D)`, `Rect(b, h)` o `Rect tube`, y el largo |
| `DefinitionId` | Solo en `Commercial`: id del catálogo (`DIN912-M3x10`, `608-2Z`) |
| `MeshFile` | Solo en `Imported`: `mecanica/<Id>.stl` dentro del zip `.unicomp`, que ya es un `ZipArchive` |
| `Print` | Solo en `Fdm`: dirección de construcción en el marco de la pieza, relleno (%), perímetros, altura de capa |
| `Pose` | Posición (mm) y cuaternión en el ensamble |
| `Finish`, `Tolerance`, `Notes` | Acabado («lijado», «lacado»), tolerancia propia (null es la general) y notas |

`MechJoint` admite seis tipos:

- `Bolted`: tornillo, tuerca, arandelas y las piezas que aprieta (comprueba largo, agujero y cortante).
- `Bearing`: rodamiento, eje y alojamiento (comprueba asiento y carga).
- `Slot`: pestaña en ranura (comprueba encaje según espesor y kerf).
- `Glued`: área y adhesivo.
- `PrintedRivet`: el remache impreso de las monedas, con `A_corte` y `A_uña`.
- `Contact`: apoyo que solo empuja.

Cada unión da su eje para el explosionado.

**Compatibilidad.** `FormatVersion` pasa a 4. En `AssemblyJson.Read`, `mechanics` puede faltar y un `null` dentro de las listas se rechaza, como hoy. Un montaje v4 en una app v3 falla con el mensaje de versión que ya existe. `Mechanics` nunca escribe en `Circuit`. `CircuitViews` gana una sola regla: al quitar un componente se quita su `Body` y los `Loads` de tipo `Mass` que apuntaban a él.

## 3. Biblioteca de materiales (datos de partida)

Unidades: densidad ρ en kg/m³; E, Sy (límite elástico o resistencia de diseño) y Su (rotura) en MPa. Cada fila de `materiales.json` lleva `source` y `confidence` (`dato` si sale de una ficha leída, `aprox` si hay que verificarla).

| id | Material | ρ | E | Sy | Su | Láminas o formatos en Bogotá | Fuente |
|---|---|---|---|---|---|---|---|
| `pla-fdm` | PLA impreso, 4 perímetros, 20–25 °C | 1240 | 3500 | — | 50 en el plano XY; **30 entre capas (Z)** | Bobina de 1 kg | [S21] (valores de `esfuerzos.py`); efecto del relleno en [S8] |
| `petg-fdm` | PETG impreso | 1270 | 1500 (horizontal) / 1600 (vertical) | 47 / 50 | — | Bobina de 1 kg | [S7] Prusament, ISO 527 |
| `abs-fdm` | ABS impreso | 1040 | 1400–2000 | — | 30–40 **(verificar)** | Bobina de 1 kg | [S9], [S10] |
| `mdf` | MDF de 2,5–9 mm (EN 622-5 general) | 720–780 | 2700 | — | 23 (MOR, flexión); 0,65 de tracción perpendicular | 2,5 mm en 1,83 × 2,44 m (Trupan); 2,8 mm en 1,85 × 2,44 m (Durolac); 3, 5,5 y 9 mm **(verificar en tienda)**; en taller láser, 600 × 400 | [S4], [S5], [S6] |
| `triplex` | Triplex (contrachapado) | 500–650 | 7000–9000 a lo largo de la chapa exterior **(verificar)** | — | 30–50 MOR **(verificar)** | 3,2, 6,5, 12, 15 y 18 mm en 1,22 × 2,44 m | [S23] Wood Handbook cap. 12; [S6] |
| `carton-corrugado-c` | Cartón corrugado sencillo de 3 mm | ≈ 150 **(verificar)** | ortótropo, se medirá | — | Resistencia al aplastamiento de canto (ECT) de 4–7 kN/m **(verificar)** | Cajas | [S13], [S14] |
| `carton-paja` | Cartón paja o gris de 1,5–2,5 mm | ≈ 700 **(verificar)** | — | — | — | Pliegos de 70 × 100 cm **(verificar)** | Ensayo casero (§5.4) |
| `pmma` | Acrílico colado | 1190 | 3300 | — | 70–75 (frágil) | 2, 3, 4, 5, 6 y 8 mm en 1,22 × 2,44 m | [S11], [S12] |
| `acero-1020-hr` | Acero AISI 1020 laminado en caliente | 7870 | 207 000 | 210 | 380 | Barra y platina | [S19] Shigley, tabla A-20 |
| `acero-1045-cd` | Acero AISI 1045 estirado en frío | 7870 | 207 000 | 530 | 625 | Eje o barra | [S19] |
| `al-6061-t6` | Aluminio 6061-T6 | 2700 | 69 000 | 276 | 310 | Lámina, ángulo y tubo | [S20] |
| `laton-c360` | Latón C360 (separadores) | 8500 | 97 000 | 310 **(verificar)** | 385 | Separadores y barra | [S20] |
| `pvc-presion` | Tubo PVC de presión (mástil de ½" RDE 13,5: Ø 21,34 mm) | 1400 | 3000 **(verificar)** | 45 **(verificar)** | — | Tubos de 6 m | NTC 382 **(verificar)** |
| `bambu-pincho` | Pincho de bambú de Ø 3 mm | 600–800 | 15 000 **(verificar)** | — | ≈ 150 a tracción **(verificar)** | Paquetes | [S15] (Guadua, ISO 22157) |
| `acero-8.8`, `acero-4.8`, `inox-a2-70` | Tornillería | 7850 / 7850 / 8000 | 200 000 | 640 / 340 / 450 | 800 / 420 / 700 | — | [S16] ISO 898-1 |

**PLA y PETG según relleno y orientación.** El primer nivel no promedia el material. Suma la sección: los perímetros con su E y su resistencia, y el núcleo multiplicado por la fracción de relleno, con ese mismo E y esa misma resistencia. Es una aproximación, coherente con [S8] y [S10]: la resistencia crece con el relleno y los muros pesan más que el patrón. Un esfuerzo **normal a las capas** se compara con Su(Z); los demás, con Su(XY). Admisibles por defecto, los de `esfuerzos.py`: 10 MPa para cargas cortas, 5 MPa para cargas sostenidas (fluencia) y 45 °C de máximo para un plástico cargado. Esos valores son del PLA; el PETG y el ABS los toman en proporción a su Su hasta que haya datos.

## 4. Biblioteca de piezas comerciales

El orden sale de lo que usan los tres proyectos: la estación (E), las monedas (M) y el monitor de estrés (S), que pide caja y separadores de PCB.

| Prioridad | Familia | Tallas o referencias | Proyecto | Datos de cálculo |
|---|---|---|---|---|
| 1 | Tornillo de cabeza hexagonal DIN 933 o ISO 4017 | M8 × 60 | E | Área resistente As y carga de prueba por clase [S16]: M3 5,03 mm² y 2,92 kN; M4 8,78 y 5,10; M5 14,2 y 8,23; M6 20,1 y 11,6; M8 36,6 y 21,2 (clase 8.8). Para las clases 4.8 y A2-70 se escala con Sy |
| 1 | Tuerca DIN 934 y arandela DIN 125 | M3, M8 | E, M | Altura m y espesor (para el apilado y el largo que necesita el tornillo) |
| 1 | Rodamiento rígido de bolas | 608-2Z (8 × 22 × 7), 623 (3 × 10 × 4) | E, M | 608: C = 3,45 kN y C0 = 1,37 kN [S17]. 623, 625 y 688: C y C0 de la ficha SKF **(verificar en M0)** |
| 1 | Imán de neodimio en disco | Ø 5 × 3 N50, más N35 | E, M | Fuerza de adhesión del Ø 5 × 3 sobre acero grueso ≈ 6,9 N; de desplazamiento ≈ 1,4 N [S18]. La N35 se escala con (Br35/Br50)². Campo en el eje: Bz(z) = Br/2·[(z+L)/√(R²+(z+L)²) − z/√(R²+z²)], que da la luz imán–49E de la estación |
| 1 | Perfiles: tubo, varilla y pincho | PVC ½", varilla Ø 3, 4 y 8, pincho Ø 3 | E, M | Sección paramétrica y material |
| 2 | Tornillo Allen DIN 912 o ISO 4762 | M2 a M8 | M, S | Igual que el DIN 933 |
| 2 | Tornillo de cabeza alomada DIN 7985 | M2 a M5 | S | Clase 4.8 o A2 |
| 2 | Tuerca autoblocante DIN 985 y separador hexagonal de latón | M3 × 10 a M3 × 30 | M, S | — |
| 2 | Rodamientos 625 y 688 | — | — | Ficha SKF |
| 3 | Resorte de compresión, banda de caucho, cinta PTFE, rueda loca de bola | Por medida | M | Constante k y largo libre; las bandas solo cuentan para la lista de materiales |
| 3 | Objetos de uso: pelota de ping-pong Ø 40, plato de 23 cm, tapón PVC ½" | — | E | Solo malla y masa |

Cada referencia lleva su designación comercial completa («Tornillo DIN 933 M8 × 60, 8.8, cincado») para la lista de compras. Solo se ofrecen largos de serie: DIN 912 M3 en 6, 8, 10, 12, 16, 20, 25 y 30 mm, y así para cada talla.

## 5. Motor de esfuerzos

### 5.1 Primer nivel: fórmulas (`Unicomp.Core.Mechanics.Strength`)

Cada `StressCheck` es una instancia de un modelo, con parámetros que apuntan a piezas, cargas y otras comprobaciones (la reacción de una viga alimenta el tornillo que la sostiene, como en `esfuerzos.py`). Las uniones proponen las comprobaciones solas: cada `Bolted` crea las de tornillo y aplastamiento, cada `Bearing` la de rodamiento y cada `Slot` la de encaje.

| Modelo | Ecuaciones | Entradas |
|---|---|---|
| Tracción y compresión | σ = F/A; δ = FL/(EA) | Sección y F |
| Viga (voladizo, simplemente apoyada, continua por los tres momentos) | σ = M·c/I; flecha por superposición (PL³/3EI, 5wL⁴/384EI…); reacciones | Apoyos en x, cargas puntuales y repartidas, peso propio |
| Cortante | τ = VQ/(Ib) (τmáx = 1,5 V/A en rectángulo; 2 V/A en tubo delgado) | — |
| Torsión | τ = T·r/J; θ = TL/(GJ) (eje redondo o tubo) | Par |
| Pandeo de Euler | Pcr = π²EI/(KL)², con K = 2 (libre en la punta), 1, 0,7 o 0,5; Johnson si KL/r es menor que la esbeltez de transición | Apoyos de la columna |
| Placa (Roark) | w = α·q·b⁴/(E t³), σ = β·q·b²/t², rectangular apoyada o empotrada, tabla en función de a/b | Presión y bordes |
| Aplastamiento en agujero | σb = F/(d·t) | Unión atornillada |
| Desgarre al borde | τ = F/(2·e·t) | Distancia del agujero al borde |
| Tornillo | Tracción F ≤ Fprueba/FS; cortante τ = F/(n·As) ≤ 0,6·Sy/FS; largo ≥ suma de espesores + arandelas + tuerca + 2 hilos | `Bolted` |
| Rodamiento | Estático: s0 = C0/P0 ≥ 1; vida L10 = (C/P)³ en millones de vueltas | Carga radial y axial; rpm para la vida |
| Remache impreso | Corte F/A_corte y arranque F/A_uña, con 0,6 × admisible entre capas | `PrintedRivet` |
| Sección de una malla | Cortar el STL por un plano: A, centroide, I por Green sobre los segmentos (se porta `seccion()` de `esfuerzos.py`) | Pieza importada y plano |
| Encaje | ranura − (espesor real ± tolerancia) − kerf dentro de [0, 0,2] mm | `Slot` |
| Viento | F = ½ρv²·Cd·A (ρ = 0,95 kg/m³ en Bogotá; Cd = 1,2 en placa, 1,4 en cazoleta abierta) | `Wind` |
| Temperatura | Potencia de la fuente y R térmica contra la Tg del plástico, como en `esfuerzos.py` §7 | `Load.Heat` |

**Criterio.** FS = admisible / esfuerzo (o Pcr/P, o s0):

- metales: ≥ 2 contra Sy;
- madera, cartón y acrílico (frágiles): ≥ 3 contra Su, con la tensión principal máxima (Rankine);
- plásticos FDM: el admisible de §3;
- flecha: L/500 si la carga es sostenida y L/200 si es corta.

El proyecto puede cambiar estos valores, y el informe lo dice.

**Interfaz.** Pide apoyos (empotrado, articulado, rodillo, apoyo en mesa), cargas (fuerza con dirección, par, presión, masa colgada de un cuerpo electrónico, viento, peso propio activado por defecto), si cada carga es corta o sostenida, y la temperatura.

**Validación** (`StrengthBookTests`; cada caso con su valor de libro, tolerancia de 0,5 %):

- voladizo con carga en la punta y viga apoyada con carga central y con carga repartida (Gere);
- viga continua de dos tramos: reacción central 5wL/4;
- Euler con los cuatro K;
- torsión de eje macizo y de tubo;
- placa cuadrada apoyada (Roark, α = 0,0444 con ν = 0,3);
- tornillo M8 8.8: la carga de prueba de la tabla;
- 608 con P0 = 1,37 kN: s0 = 1;
- reproducir cinco filas de `informes/esfuerzos.md` de las monedas al 2 % (viga P1–puntal 1,43 MPa, columna F4–P1 811 N, remache del colgante B 4,04 MPa, bajada del retorno A 2,07 MPa, M3 del tensor 0,57 MPa);
- la sección del tubo 16 × 16: A = 110,2 mm² e I = 3758 mm⁴.

### 5.2 Segundo nivel: elementos finitos (`Strength/Fem`)

**Malla.** Se voxeliza la pieza a paso h, que se ajusta para no pasar de N nodos (por defecto 60 000). Cada vóxel lleno se parte en 6 tetraedros de Kuhn, que son conformes entre vecinos. El paso h es como mucho 1/3 del espesor mínimo: la pieza necesita al menos 3 capas de elementos en el espesor. Las piezas importadas se voxelizan desde su STL (lanzando un rayo por columna y contando la paridad) y las láminas, extruyendo el perfil.

**Elemento.** Tetraedro lineal de deformación constante: K_e = V·Bᵀ·D·B, con D isótropo (E, ν). En FDM, E se rebaja según el relleno, y la falla se mira con σ girado al marco de impresión: σ_zz contra Su(Z) y von Mises contra Su(XY). Para los frágiles se usa la tensión principal máxima.

**Condiciones de borde.**

- Empotrado o apoyo: los nodos de la cara elegida, fijos en todo o solo en la normal.
- Fuerza: repartida sobre los nodos de una cara o de un agujero, en coseno sobre la mitad cargada del agujero (aplastamiento).
- Peso propio: ρ·g·V/4 en cada nodo.
- Presión.

Las caras se eligen con el ratón sobre la malla original, y los nodos frontera más cercanos heredan la condición.

**Solver.** Matriz CSR simétrica, solo el triángulo superior. Gradiente conjugado con precondicionador de Jacobi (más adelante, IC(0)), producto matriz-vector en paralelo con `Parallel.For`, tolerancia ‖r‖/‖f‖ < 1e-8 y como mucho 5000 iteraciones. Es aritmética pura y compatible con AOT; `DenseLu` se queda para el MNA.

**Tamaños y tiempos estimados** (se miden en `experimentos.md` en la ronda M4):

| Nodos | Grados de libertad | Valores no nulos (≈ 45 por fila) | Memoria CSR | Iteraciones de CG | Tiempo (4 núcleos) |
|---|---|---|---|---|---|
| 10 000 | 30 000 | 1,4 M | ≈ 17 MB | ≈ 300 | < 0,5 s |
| 60 000 | 180 000 | 8,1 M | ≈ 100 MB | ≈ 800 | 3–6 s |
| 200 000 | 600 000 | 27 M | ≈ 330 MB | ≈ 1500 | 30–60 s |

**Limitación conocida.** El tetraedro lineal es demasiado rígido en flexión: con 3 elementos en el espesor, la flecha sale entre 10 % y 25 % baja. Por eso el nivel 2 informa lo mismo y además dónde está el máximo, pero **el bloqueo lo decide el nivel 1** mientras no haya tetraedros cuadráticos (10 nodos). Va como `shortcut:` en el código.

**Validación** (`FemTests`):

- prueba de la parcela: deformación constante exacta;
- barra a tracción: δ = FL/EA con 0,1 % de error;
- voladizo: converge a PL³/3EI, con error < 10 % a 6 elementos en el espesor;
- placa con agujero a tracción: Kt → 3 (Kirsch), con error < 15 %;
- el nivel 1 y el nivel 2 se cruzan en las cinco filas de las monedas.

### 5.3 Qué ve el alumno

En la subvista Esfuerzos, cada pieza se colorea según su FS (verde ≥ objetivo, ámbar entre 1 y el objetivo, rojo < 1). En la lista de comprobaciones, cada fila lleva qué es, el esfuerzo, el admisible, la flecha, el FS y «de dónde sale». La fila roja dice dónde y por qué, y propone qué cambiar. Por ejemplo: «σ entre capas de 12 MPa > 10 en z = 34 mm: imprímala acostada, o pase a PETG o a un relleno del 40 %». El nivel 2 pinta von Mises (o la componente que manda) sobre la malla y marca el nodo peor.

### 5.4 Materiales sin ficha

Se ensayan en casa. Para el cartón y el bambú, una viga en voladizo con monedas de masa conocida y una regla: E = PL³/(3·I·δ). La app trae la plantilla del ensayo y guarda el resultado como material propio, con «medido el <fecha>» como fuente.

## 6. Exportadores (`Unicomp.Core.Fabrication`)

Todos escriben a un `Stream`, con `System.IO.Compression` y `XmlWriter` o texto a mano: nada de reflexión, y son compatibles con AOT.

| Formato | Contenido | Cómo se escribe | Pruebas |
|---|---|---|---|
| **STL binario** | Pieza importada, perfil, lámina extruida o comercial, en mm | Cabecera de 80 bytes, uint32 con el número de triángulos y 50 bytes por triángulo (normal, 3 vértices, atributo de 0) | Se relee igual; cada arista la comparten exactamente 2 triángulos (cerrada); normales hacia afuera (volumen con signo > 0); volumen del cubo de 10 mm = 1000 ± 0,01 |
| **3MF** | Una tanda con un objeto por pieza, ya acomodado en la cama (así lo hace `exportar.py` de las monedas), con el brim y la separación de cada pieza (`PrintSettings.Brim` y `Spacing`) | Zip con `[Content_Types].xml`, `_rels/.rels` y `3D/3dmodel.model` (`unit="millimeter"`, vértices indexados, `<build><item transform>`); nombre y material en `basematerials` [S22]. Al leer: componentes en otros archivos del zip (`p:path` de la extensión Production, como guardan Bambu Studio, Orca y Creality Print) y espejos (determinante negativo: se invierten los triángulos) | Se relee; los índices están en rango; un 3MF con estructura de laminador y uno espejado se leen cerrados; las 26 camas de la maqueta coinciden con `exportar.py`; el XML valida contra el XSD del núcleo (prueba de desarrollo); prueba a mano en Creality Print y PrusaSlicer |
| **SVG láser** | Una hoja por lámina y material, a 1:1 en mm | `width/height` en mm y `viewBox` en mm; un grupo por capa (`inkscape:groupmode="layer"`): **corte en rojo #FF0000 de 0,1 mm, grabado en negro, doblez o marcado en azul #0000FF**; contornos compensados por kerf (exteriores +k/2, agujeros −k/2) y texto opcional | Se relee; el área compensada coincide con la del offset analítico; cada pieza cabe en la hoja; prueba a mano en LightBurn e Inkscape |
| **DXF R12** | Lo mismo para router CNC o carpintería | ASCII `$ACADVER AC1009` (sin unidades en la cabecera: se anota en un `TEXT`), `TABLES/LAYER` con colores de AutoCAD (CORTE 1, GRABADO 7, DOBLEZ 5, REFERENCIA 8), `LINE`, `ARC`, `CIRCLE`, `POLYLINE/VERTEX` con abultamiento y `TEXT`; los arcos van como arcos | Lector mínimo propio que relee; prueba de desarrollo con `ezdxf audit` (Python, fuera de `dist\`); a mano en LibreCAD |
| **PDF** | Plantillas 1:1 (A4 o carta, partidas en mosaico con solape de 10 mm y marcas de unión) y planos (A4 a A1) | **Escrito a mano** con un subconjunto de PDF 1.4: catálogo, páginas, un flujo de contenido por página (`m l c re S f w d RG rg`, arcos como 4 Bézier con k = 0,5523), Helvetica base-14 con WinAnsiEncoding (cubre las tildes y la ñ), xref con desplazamientos exactos | Se relee la xref; la regla de control mide 100 mm = 283,46 pt; los desplazamientos son correctos; prueba de desarrollo con `qpdf --check`; a mano, imprimir y medir |

**¿El PDF a mano o convertido desde SVG?** A mano son unas 400 líneas sin dependencias, compatibles con AOT, con el control exacto de la escala (que es lo que importa en la plantilla 1:1) y con el mosaico de páginas. Convertir desde SVG exige un programa externo (Inkscape, rsvg o la impresión de Edge): pesa, no está en todos los equipos y no garantiza la escala. Se elige **escribirlo a mano**, con `Drawing2D` como fuente común. Así el PDF y el SVG salen del mismo dibujo.

**Plantillas 1:1 de corte a mano**, con el estilo de `mecanica.py`:

- línea continua negra para cortar, azul a trazos para doblar, zona naranja para pegar y gris para referencia;
- el nombre y la cantidad de cada pieza;
- una regla de 100 mm en cada hoja;
- el aviso «imprimir al 100 %».

**Acomodo en la hoja.** Las piezas se acomodan en estantes con la más alta primero, como hace `empacar()` en `mecanica.py`. El acomodo óptimo no hace falta.

**Importar SVG o DXF** sirve para traer las láminas de la estación (`laser\hoja_1.svg`). Lee `path` (M, L, A, C y Z), `polyline`, `circle` y `rect`. Agrupa los contornos por inclusión (contorno exterior y agujeros) y saca una pieza por grupo.

## 7. Planos

### 7.1 Normas

Verificado en la ronda M3 (15-nov) con las fuentes de abajo; ninguna NTC se leyó entera (son de pago, pregunta 2), así que cada fila dice qué está confirmado y la app sigue la ISO equivalente, como decidió D-015.

| Tema | NTC | Equivalente ISO que aplica la app | Qué se confirmó | Fuente |
|---|---|---|---|---|
| Formatos y plegado | NTC 1687 | ISO 5457: A4 vertical (210 × 297) y A3–A1 horizontales, recuadro de 0,7 mm a 20 mm del borde de archivo y a 10 de los demás, marcas de centrado, retícula de zonas (números de izquierda a derecha, letras de arriba abajo, sin I ni O) | Número y título («formatos y plegados para los dibujos y documentos técnicos») | [S1], [S24] |
| Rótulo o cajetín | NTC 1914 (2001), «Rotulado de planos» | ISO 7200: 180 mm de ancho, abajo a la derecha; propietario legal, número de identificación, título, tipo de documento, fecha de emisión, revisión, idioma, hoja, creador y aprobación | Número, título y año | [S1], [S24] |
| Escalas | NTC 1580 (1988), «Escalas» | ISO 5455: 10:1, 5:1, 2:1, 1:1, 1:2, 1:5, 1:10, 1:20, 1:50, 1:100 | Número, título y año | [S1], [S24] |
| Principios de presentación: vistas y proyección | NTC 1777 | ISO 128-30 (vistas), ISO 128-20/24 (líneas: continua gruesa 0,5, fina 0,25, trazos 12d/3d para lo oculto, trazo largo y punto para ejes) e ISO 5456-2 (primer diedro, método E, con su símbolo) | Que es la norma de los «principios generales de presentación … siguiendo los métodos de proyección ortográfica», con vistas principales, auxiliares y en corte | [S3] |
| Acotado | NTC 1960 | ISO 129-1: cotas fuera de la pieza, texto encima de la línea (método 1), flechas cerradas de 15°, acotado en paralelo desde una referencia | Que se enseña como la norma de acotado (apunte «Acotado NTC 1960» de la UNAL) | [S25], [S2] |
| Tolerancias generales | No se encontró NTC propia | ISO 2768-1 (f, m, c, v; tablas 1 a 3) | Que en Colombia se usa la ISO directamente en planos de taller | [S26] |
| Ajustes | No se encontró NTC propia | ISO 286-1/-2 (IT5–IT11; H, f, g, h, js, k, m, n, p hasta 500 mm) | — | Tablas de la norma |
| Textura superficial | No se confirmó (NTC 1960 aparece citada también como «textura» en [S2]) | ISO 1302 (ya sustituida por ISO 21920-1:2021): símbolo básico, barra de arrancar material y Ra | — | [S2] |
| Rotulación | NTC 2527 y 2528 | ISO 3098 tipo B; la app usa Helvetica con el alto de mayúsculas de la norma (3,5 y 5 mm) | Números | [S1] |
| Lista de piezas y marcas | Por confirmar | ISO 7573 (lista encima del cajetín, encabezado abajo) e ISO 6433 (marcas de 10 mm con línea de referencia) | — | — |
| Tolerancias geométricas | Por confirmar | ISO 1101: fuera de esta ronda | — | — |

**Nota sobre la numeración del pedido de M3.** El pedido decía «NTC 1580 (formatos)» y «NTC 1687 (cajetín, equivale a ISO 7200)». Las fuentes coinciden en otra cosa: NTC 1580 son las **escalas**, NTC 1687 los **formatos** (ISO 5457) y NTC 1914 el **rotulado** o cajetín (ISO 7200). La app y el cajetín usan la numeración de las fuentes; si la biblioteca de la universidad dice otra cosa, cambia una línea de `DrawingBuilder.Notes`.

### 7.2 Vistas

- **Lámina:** la vista de frente es el perfil exacto (arcos incluidos) y las dos de canto son rectángulos del espesor.
- **Perfil:** alzado y sección.
- **Modelada (y comercial generada por OCCT):** vistas exactas con líneas ocultas de `HLRBRep`, arcos y círculos como tales (`diseno-cad.md` §7.2, ronda C8.3; `uo_hlr`, API 3 de `unicomp_occt.dll`).
- **Importada:** frente, planta, lateral e isométrica, con aristas vivas (diedro > 30°) y siluetas. Las ocultas se quitan con un z-buffer en CPU de 2048² por vista: las aristas visibles salen continuas y las ocultas a trazos.

Las circunferencias se reconocen en los bucles de aristas por ajuste de círculo, para acotarlas como Ø y poner sus ejes. Se puede añadir un corte A–A con un plano, reusando el corte de malla de §5.1 (**pendiente**: en M3 solo lleva corte el perfil, con su traza A–A en el alzado según ISO 128-44; el corte general de cualquier pieza va en una ronda aparte, ver el estado de M3).

### 7.3 Cotas automáticas y su edición

- **Automáticas:** totales (largo, ancho, espesor), diámetros de agujeros y sus centros en paralelo desde el origen del perfil (la esquina inferior izquierda, o el eje en piezas de revolución), radios de las esquinas, ranuras (ancho con su tolerancia de encaje) y repeticiones («4× Ø 3,4»).
- **Colocación:** fuera de la pieza, en filas de 7 mm, sin cruzarse (se reutiliza la lógica anti-solapes del esquema).
- **Edición:** cada cota es un objeto de `Sheet.Dimensions` con `Auto` sí o no. Moverla, borrarla o cambiar su tolerancia la pasa a manual; las automáticas se regeneran si cambia la pieza y las manuales se conservan mientras su referencia exista. Si la arista desaparece, la cota queda marcada en rojo y bloquea la exportación del plano.

### 7.4 Cajetín sin datos personales

El cajetín sigue ISO 7200 y queda vacío por defecto.

- **Campos que llena la app:** título, número de plano, material (de la pieza), espesor, proceso, escala, símbolo de proyección, unidades «mm», tolerancia general («ISO 2768-m» por defecto: ±0,1 hasta 6 mm, ±0,2 hasta 30, ±0,3 hasta 120 y ±0,5 hasta 400), acabado, masa, cantidad, hoja n de m, revisión y fecha.
- **Campos que se dejan en blanco para que los llene el alumno:** «Dibujó», «Revisó», «Aprobó» e «Institución». La app no los rellena con el nombre del perfil, como ya hace el informe.

El plano de conjunto lleva vista isométrica explosionada (cada pieza desplazada por el eje de su unión), marcas de referencia y una lista de piezas con estas columnas: n.º, cantidad, nombre, material o norma y designación.

### 7.5 Preguntas antes de exportar

Un diálogo pide solo lo que falta o no se ha confirmado. Lo que se responde va a la pieza (material, espesor real en `Thickness`, acabado, cantidad, impresión) o al montaje (kerf), que son la única verdad (D-001, D-018): el plano solo guarda en `confirmed` qué se confirmó, así que el cajetín, las cotas, la masa y la lista de materiales dicen lo mismo. Bloquean un campo obligatorio vacío o sin confirmar, una cota huérfana y una tolerancia que ya no vale para su cota (un H7 por encima de 500 mm, un texto raro de `montaje.json`).

- **Siempre se pregunta:** material y acabado (si faltan), espesor real medido (prellenado con el espesor real que ya tiene la pieza) y cantidad.
- **Para el láser:** kerf.
- **Para FDM:** relleno, perímetros y orientación.
- **Para el plano:** tolerancia general y los campos del cajetín.

## 8. Alternativas y cambio en cadena

**Buscar.** En el inspector de una pieza, «Alternativas» lista los candidatos compatibles:

- láminas del mismo proceso con espesores que se venden;
- comerciales de la misma familia y talla con un largo suficiente;
- otro proceso para la misma geometría: imprimir en vez de cortar.

Cada candidato lleva su FS recalculado al vuelo con el nivel 1, la masa y si cabe en la hoja o en la cama. Los que fallan aparecen tachados con el motivo.

**Cambiar en cadena.** El cambio puede ser de la pieza, de todas las del mismo material y espesor, o de todas las de la misma referencia. Es un solo paso de deshacer (instantánea de `montaje.json`, como hoy). Tras el cambio se recalcula lo siguiente:

| Qué | Cómo |
|---|---|
| Geometría | Las expresiones en `T` y `Kerf` se reevalúan: ranuras, pestañas y largos de tornillo |
| Uniones | Encajes, largo del tornillo (si ya no alcanza, se propone el siguiente largo de serie) y asientos de rodamiento |
| Esfuerzos | El nivel 1 entero; el nivel 2 queda marcado como desactualizado |
| Masa y centro de gravedad | Por pieza y del conjunto (el vuelco de la estación lo señala `mecanica.py`) |
| Lista de materiales | Y la compra por láminas (cuántas hojas de 1,83 × 2,44) |
| Planos | Material, espesor y masa en el cajetín, y cotas automáticas |
| Informe | La sección de mecánica |

**Bloquea la exportación a fabricación** de esa pieza (y del conjunto que la contenga):

- una comprobación con FS menor que el objetivo;
- una unión sin resolver (tornillo corto, ranura fuera de [0, 0,2] mm);
- un material sin propiedades;
- una pieza que no cabe en la hoja o en la cama;
- una malla abierta (STL no estanco);
- un campo obligatorio vacío o una cota huérfana (solo para planos).

No hay botón para saltarse un bloqueo: se arregla o se cambia la pieza. Un material marcado `aprox` deja exportar, con un aviso ámbar en el informe.

## 9. Interfaz

- **Barra de herramientas:** tercer `ToolTab`, «Mecánica» (Ctrl+4, acción `view.mechanics`), junto a Montaje (Ctrl+1), Esquema (Ctrl+2) y Dividido (Ctrl+3). «Dividido» admite Mecánica más Montaje.
- **Lienzo:** el renderizador 3D actual, con la escena de `Mechanics`. Los cuerpos electrónicos se ven en gris translúcido y no se editan aquí. La protoboard aparece como cuerpo si está dentro de la caseta.
- **Panel izquierdo:** árbol por grupo (Caseta, Mástil, Rotor) y catálogo filtrado por pestañas: Materiales, Comerciales, Láminas y Piezas de la biblioteca.
- **Inspector:** material, proceso, espesor, impresión, acabado, tolerancia y «Alternativas».
- **Subvistas** (botones de segmento arriba del lienzo):
  - Piezas: mover, girar, alinear con caras, explosionar.
  - Cargas: apoyos y cargas con flechas en 3D.
  - Esfuerzos: color por FS y mapa del nivel 2.
  - Planos: lienzo 2D de hojas, reusando el de Esquema.
  - Fabricar: un asistente por proceso, con la lista de lo que bloquea arriba.
- **Panel inferior:** «Comprobaciones», con la misma forma que el de avisos (icono, una línea de causa y clic para ir a la pieza).
- **Primera vez:** un recorrido corto del onboarding y la guía «Mecánica de la estación».

## 10. Plan por rondas

Cada tarea va en su commit con sus pruebas, en la rama `mecanica/<ronda>`, con revisión de bloque al cerrar la ronda. Lo mecánico (tablas, masas, `.blend`) se reparte con la Cuadrilla.

**Ampliación del 15-nov (`diseno-cad.md` §10).** Junto a estas rondas van las del CAD (C0 kernel, C1 bocetos, C2 pieza, C3 avanzadas, C4 ensamblajes, C5 lámina y chapa, C6 caja de la electrónica, C7 impresión 3D, C8 importar y exportar, C9 acabado) y las de la biblioteca en paquetes (P0, P1). C0, C1, P0 y M1 empiezan a la vez. Cambian cuatro tareas de aquí:

- M1.6 genera los comerciales como sólidos de OCCT;
- M2.1 importa por Manifold;
- M3.2 y M3.3 usan las vistas exactas de C8.3 para lo modelado;
- M4.1 voxeliza desde la teselación de OCCT.

La caja del monitor de estrés (M5) la hace C6.

### Ronda M0: datos y decisión (1–2 días)

| # | Tarea | Terminado cuando |
|---|---|---|
| M0.1 | D-015 en `decisiones.md` (§1) | Escrita y enlazada desde `plan.md` |
| M0.2 | `build\materiales.json` con las filas de §3, `source` y `confidence`; verificar las marcadas | Cada fila tiene una URL o un «medido»; `MaterialsJsonTests` lo carga |
| M0.3 | `build\comerciales.json`: tornillos, tuercas, arandelas, rodamientos, imanes y perfiles de la prioridad 1 de §4, con C y C0 de las fichas SKF | Pruebas de forma (sin huecos de talla); 623, 625 y 688 con su fuente |
| M0.4 | `massGrams` en `electrico.json` para las piezas de la estación y de las monedas | El extracto de pruebas las lleva |

### Ronda M1: la mecánica de la estación (prueba de fuego 1)

| # | Tarea | Terminado cuando |
|---|---|---|
| M1.1 | `Mechanics` en Core (piezas, cuerpos, uniones, apoyos, cargas), `montaje.json` v4 y cascada desde el `Circuit` | Un v3 carga; ida y vuelta de la v4; borrar `U1` quita su cuerpo |
| M1.2 | `Drawing2D` (líneas, arcos, círculos, texto, capas), expresiones en `T` y `Kerf`, y offset de kerf propio | Pruebas del offset con arcos y polígonos cóncavos |
| M1.3 | Escritores SVG y DXF R12 | Pruebas de §6; `ezdxf audit` limpio |
| M1.4 | Escritor PDF (subconjunto 1.4), con mosaico y regla | Pruebas de §6; la regla mide 100 mm impresa (prueba a mano) |
| M1.5 | Importador SVG y DXF a láminas | `laser\hoja_1.svg` y `hoja_2.svg` de la estación dan sus piezas, con área ± 0,5 % frente a `mecanica.py` |
| M1.6 | Comerciales paramétricos (malla) y perfiles (tubo, varilla, pincho) | M8 × 60, 608, imán Ø 5 × 3 y PVC ½" se ven y pesan lo de la tabla |
| M1.7 | Nivel 1: tracción, viga, Euler, tornillo, rodamiento, aplastamiento, encaje y viento | `StrengthBookTests`, en verde |
| M1.8 | Pestaña Mecánica mínima: árbol, inspector, lista de comprobaciones y asistente Fabricar con bloqueo | Autoprueba: abrir la estación y exportar |
| M1.9 | Montaje de ejemplo `estacion-mecanica.unicomp`: caseta de cartón y de MDF (las mismas láminas con otro material), mástil PVC de 400 mm, zócalo, tornillo M8, 608 y rotor con pinchos e imanes | Salen el SVG láser (2 hojas de 600 × 400), el DXF y las plantillas PDF; mástil y M8 tienen comprobación con viento de 40 km/h; luz imán–49E calculada (3,6 mm, Bz en el umbral); MDF ↔ cartón cambia en cadena y el encaje bloquea si el espesor no cuadra |

### Ronda M2: el organizador de monedas (prueba de fuego 2)

| # | Tarea | Terminado cuando |
|---|---|---|
| M2.1 | Importar STL y 3MF (piezas de OpenSCAD) a piezas `Imported` dentro del `.unicomp` | Las ≈ 40 piezas de `maqueta_impresa/_cache` y `chasis_impreso` cargan; malla estanca comprobada |
| M2.2 | Escritores STL binario y 3MF por tandas, con el acomodo en la cama de `exportar.py` | Pruebas de §6; el 3MF abre en Creality Print (prueba a mano, sin laminar ni imprimir) |
| M2.3 | Material FDM con orientación, relleno y perímetros; admisibles corto y sostenido | El tubo 16 × 16 da A e I de `esfuerzos.py` |
| M2.4 | Corte de malla (portar `seccion()`), viga continua de tres apoyos, `PrintedRivet` y temperatura | Las cinco filas de `informes/esfuerzos.md` al 2 % |
| M2.5 | Comerciales de prioridad 2 (DIN 912, 7985 y 985, separadores) y exportar `componentes/mecanica` | `dist\biblioteca\mecanica\` con su bloque `mechanical` |
| M2.6 | Alternativas: buscar y cambiar en cadena, con la tabla de §8 | PLA → PETG en todas las piezas recalcula y lo cuenta; 623 → 625 bloquea el asiento |
| M2.7 | Montaje de ejemplo de las monedas | Se cruza con `docs/inventario-monedas.md`; la lista de materiales coincide con `materiales.py` |

**Estado de M2 (15-nov, rama `mecanica/m2-monedas`).** Hechas M2.1 a M2.7 con sus pruebas (ver `CHANGELOG.md`). Lo que queda: abrir un 3MF de tanda en Creality Print (M2.2, prueba a mano); la caja de control de acrílico del inventario no está en el montaje (la hace C6); los cuerpos de la electrónica de las monedas (§2.1, `Bodies`) entran cuando su circuito esté en Unicomp. Decisiones: el corte de malla y las cargas van en coordenadas del ensamble; una comprobación puede pedir la sección llena (`solid`, como `esfuerzos.py`) en vez de la impresa, aunque el ejemplo usa la impresa; las tandas van por material y grupo, como en `exportar.py`, con el brim y la separación de cada pieza. Tras la revisión: la pestaña calcula en otro hilo, sobre una copia del modelo; lo derivado de cada malla (en la cama, STL y escena) se calcula una vez; las mallas siguen fuera de las instantáneas del historial, pero un import nunca reutiliza un archivo que siga en el diccionario; la temperatura máxima de un plástico lleva su propia confianza (`maxLoadedTemperatureConfidence`).

### Ronda M3: planos NTC

**Estado de M3 (15-nov, rama `mecanica/m3-planos`).** Hechas M3.1 a M3.5 y M3.7 con sus pruebas (`DrawingTests`, `DrawingViewTests`, `DrawingDimensionTests`, `DrawingQuestionTests`, en `tests\Unicomp.Core.Tests`) y la subvista Planos (Mecánica › Planos, acción `view.drawing`): la vista previa es el mismo PDF que se exporta, pintado por `Windows.Data.Pdf`; clic en el texto de una cota la elige y arrastrarla la mueve; tolerancia, borrar y «Restaurar automáticas» en el panel. La autoprueba añade la línea `planos:` (muro de la estación, nodo de las monedas y una placa modelada; `autoprueba-planos-*.png`). **M3.6 queda preparada, no terminada:** `AssemblyDrawing` hace la isométrica del ensamble, las marcas de ISO 6433 y la lista de piezas de ISO 7573 contra la interfaz mínima `IExplodedLayout` (`Offset(pieza, copia)`), y por ahora se usa `Unexploded` (todo en su sitio); al unir C4 se le pasa su explosionado y se prueba el plano del carro. Decisiones: las cotas tocadas se guardan con anclas a la geometría de la vista (`ext:xmin`, `c:x,y,r`, `a:x,y,r`, `p:x,y`) o a la intención de diseño (`sk:F2:K1`, `ex:F3`), así que una que pierde su arista queda huérfana y bloquea; las automáticas sin tocar no se guardan. Las cotas de boceto inclinadas no pasan al plano (no hay cota alineada todavía) y una cadena de malla que mezcla rectas y arcos tangentes sale en rectas (`shortcut:` en el código). Se omiten las aristas tangentes de los redondeos, como pide ISO 128-30. Pendiente a mano: imprimir el A4 y medir el recuadro, y abrir el DXF en LibreCAD.

**Tras la revisión de M3 (15-nov).** El plano sigue al montaje: la subvista se recompone con Ctrl+Z, con la pieza editada en otro contexto y al abrir otro archivo (el plano se busca por su pieza), y exportar recompone si la página no es la del montaje de ahora; mirar un plano no lo crea ni deja un paso de deshacer (se compone uno de paso que entra con la primera edición). El espesor real y la cantidad del diálogo van a la pieza y el kerf al montaje; el plano solo guarda `confirmed`. El diálogo pregunta además el kerf (láser) y el relleno, los perímetros y la orientación (FDM). Una cota guarda su lado (`side`), así que arrastrarla otra vez no la devuelve; las de una vista apagada ni salen ni bloquean, y vuelven al encenderla; una tolerancia que no vale bloquea. Las anclas de las circunferencias y arcos con nombre siguen a su entidad: `n:pc2@…` (el círculo 2 del perfil de una lámina, `pa1.4` un arco de su contorno) y `n:S1.C3@…` (la entidad de boceto de una modelada, en las vistas que miran de frente a su boceto); las claves de las automáticas llevan ese nombre (`front:x:pc2`), así que una cota tocada o borrada sigue al agujero cuando se mueve. La profundidad de una extrusión se evalúa con las variables de la instancia («T*2») y su cota arranca en el perfil. Las vistas proyectadas se guardan en caché por la huella de la pieza (cambiar el cajetín no relanza HLR), las copias del sólido se liberan al terminar y una composición vieja se cancela entre vistas. Las notas se parten igual que se dibujan y, si no caben junto al cajetín, suben encima de él; la retícula de ISO 5457 parte de las marcas de centrado; la fecha de emisión se fija al exportar por primera vez; `montaje.json` rechaza planos con escala, rugosidad, frente, lado o distancia que no valen, ids repetidos, dos planos de una pieza o uno de una pieza que no está. **Quedan para otra ronda** (no caben en esta): el corte A–A con un plano de cualquier pieza (§7.2; hoy solo el perfil, con su traza); anclar a nombres topológicos las aristas de HLR que no salen de una entidad de boceto (redondeos, chaflanes, copias de un patrón) y los vértices (`p:x,y`), que siguen por posición; y en la lista de piezas del conjunto (M3.6), los cuerpos de la electrónica (hechos al unir con C4, abajo).

| # | Tarea | Terminado cuando |
|---|---|---|
| M3.1 | Hojas A4–A1 con margen, cajetín ISO 7200 y símbolo del primer diedro | El PDF mide lo que dice la norma (A4 = 210 × 297) |
| M3.2 | Vistas de láminas y perfiles | Plano de un muro de la estación |
| M3.3 | Vistas de mallas con líneas ocultas | Un nodo de las monedas, con las aristas correctas en 4 vistas |
| M3.4 | Cotas automáticas, edición y cotas huérfanas | Pruebas de regeneración |
| M3.5 | Tolerancias generales y ajustes; símbolo de acabado | Tabla ISO 2768 probada |
| M3.6 | Conjunto: explosionado, marcas de referencia y lista de piezas | Plano de conjunto de la estación y del carro |
| M3.7 | Diálogo «antes de exportar» | Exportar sin material lo pide; con todo lleno no pregunta |

**M3.6 terminada al unir C3, C4 y M3 (16-nov, rama `union/c3-c4-m3`).** `AssemblyDrawing` dibuja todo el montaje o un subconjunto (`DrawingSheet.Group`: las piezas cuyo grupo es «Carro» o empieza por «Carro:»), explosionado con `ModelExplodedLayout`: los pasos de `Mechanics.Explode` que tocan el conjunto (D-001: el plano y el 3D explosionan igual) o, si no hay, unos derivados que no se guardan (`ExplodedView.Auto` por las uniones del conjunto y `ExplodedView.Radial` para lo que no tiene unión, por grupos y por ejes del ensamble). Trayectorias a trazo y punto fino, una por bloque que se mueve junto; marcas de ISO 6433 en columnas a los lados y filas arriba y abajo (si no caben, las columnas se alargan a todo el alto); cuerpos de la electrónica en la lista del montaje entero, sin marca (aquí no tienen malla). El carro de las monedas sale como está en su maqueta: lo impreso en bandeja y lo comprado en fila (pendiente de M2, ver la revisión de C4), así que su explosionado aparta grupos que ya estaban separados.

**Pulido de M3.6 (16-nov, rama `mecanica/planos-pulido`).** *Marcas (ISO 6433):* ya no van en columnas y filas alrededor de la vista (en la estación todas las del rotor salían de la misma zona y se cruzaban en abanico). `BalloonLayout` pinta la isométrica en un z-buffer de 0,3 mm con el dueño de cada punto (`PickBuffer`) y coloca cada marca en el hueco libre más cercano a lo que **se ve** de su pieza: prueba 24 direcciones a 3–60 mm desde varios puntos de ella, sin pisar nada dibujado (ni las trayectorias) ni otra marca, sin que su línea cruce o roce otra ni pase por otro círculo, y con la línea más corta que no pase por encima de otras piezas; primero las de las zonas apretadas; si una se queda sin sitio, se aparta la única marca que le estorba si esa cabe en otro lado, y luego un repaso por si ya cabe una más corta. Los finales de dos líneas quedan a 3 mm o más (`BalloonLayout.TargetGap`: más cerca no se sabe cuál es cuál), cada final cae sobre un punto de su pieza en el z-buffer, una línea que pasa por encima de otras piezas cuesta 8 veces su largo y, al final, las marcas vecinas se alinean en fila o en columna si basta moverlas menos de 3 mm sin romper nada (ISO 6433). Tornillo, arandelas y tuercas de una misma unión (su grupo o una unión con el tornillo, de la misma métrica, y a menos de 15 mm del tornillo en el papel: si están apartadas, cada una con su marca) van en una **pila** de círculos tocándose con una sola línea al tornillo. La línea acaba en un **punto** dentro de la pieza (a más de 1 mm del borde de lo que se ve) o, si la pieza es diminuta (menos de 2,5 mm en el papel o sin sitio para un punto de Ø1, como los pinchos de Ø3 a 1:5) en una **flecha** en su contorno, mejor en el que da al papel en blanco que en el que linda con otra pieza. Una pieza tapada del todo en la isométrica (los imanes bajo el spinner) va **sin marca** y con un aviso en `DrawingPage.Warnings` (sigue en la lista de piezas; en SolidWorks se marcaría en otra vista o en un detalle): una flecha a su sitio caía sobre el buje, junto al final del rodamiento. Si una marca no encuentra hueco libre, el plano prueba el formato siguiente (cada uno con la mayor escala que cabe) y, si ni así, lo avisa en `Warnings` en vez de callarlo; la subvista muestra los avisos bajo el resumen. `DrawingPage.Balloons` las devuelve tal como se dibujaron. *Lista de piezas (ISO 7573):* las columnas se ajustan a lo que llevan y lo que no cabe se parte en líneas por palabras (filas más altas), sin «…»; `AssemblyDrawing.Compose` y `TableHeight`. Si no cabe todo en una línea, Nombre, Material y Designación se reparten el ancho con una búsqueda conjunta en pasos de 0,5 mm: la lista más baja y, a igual alto, la de menos filas partidas (en el carro, 5 de 40). Los nombres de archivo se leen como denominación («remache_10_5» → «Remache 10 5») y una pieza con su plano numerado lleva en Designación ese número («Plano UC-M-01», ISO 7573). Las piezas iguales (solo cambian el id, el número del final del nombre, el sitio y las copias) van en una fila con el nombre sin número («Pincho del rotor», 3; «Plato 2 a 7», 6, porque «Plato 1» es distinto); las comerciales de un id con nombres distintos, con sus palabras comunes («Tuerca M3»). «Material o norma» de un comercial sale de `MechanicsBom.Standard` («DIN 933 / ISO 4017», «ISO 15» en los rodamientos, «NdFeB N42» en los imanes, el material de la rueda loca) y no del principio del id (de ahí la norma «S» del imán y «rueda» o «608» en el carro); lo comprado hecho sin material (platos, fidget spinner, media pelota) dice «Objeto de uso» y su nota, como la lista de materiales. Las cantidades cuadran con `MechanicsBom` por láminas, perfiles y comerciales (los 96 aros separadores incluidos). *Explosionado:* separación por defecto de los pasos automáticos, ver `diseno-cad.md` §4.5; la guía de la estación se regeneró con ella. *Plano de pieza:* la cota de un agujero o radio con línea de referencia ya no cae a 45° sobre la pieza: busca en las cuatro diagonales la menor distancia en que su texto no pisa la vista, las líneas de cota y auxiliares ya puestas, otro texto ni otra vista, y entre ellas la que cruza menos aristas de la pieza con su línea (el «2× Ø4,4» del nodo de las monedas caía sobre el chaflán y luego quedó pegado a la auxiliar de la cota 43,2). *Pendiente:* algunas trayectorias de la estación salen como trozos de trazo y punto sueltos que no tocan ninguna de sus dos piezas en la vista (habría que recortarlas a lo que se ve o quitarlas), y las piezas sin unión explotadas en radial (13, 14, 11, 15–20) se dispersan mientras el rotor sigue apretado a 1:5: falta limitar la separación radial. En el carro, los remaches quedan a casi 1 m de papel del resto porque la maqueta los tiene en bandeja (pendiente de M2, ver arriba). En la caseta, la marca de la escuadra del mástil (9), de la que solo se ve una esquina, sigue cruzando el techo: no hay hueco más cerca.

### Ronda M4: elementos finitos

| # | Tarea | Terminado cuando |
|---|---|---|
| M4.1 | Voxelizado y tetraedros de Kuhn | Volumen ± 2 % del de la malla |
| M4.2 | Ensamblado CSR y CG con Jacobi en paralelo | Prueba de la parcela; tiempos en `experimentos.md` |
| M4.3 | Condiciones de borde desde caras elegidas | Voladizo y placa con agujero de §5.2 |
| M4.4 | Mapa de colores y peor nodo en la subvista Esfuerzos | Autoprueba |
| M4.5 | Prueba cruzada con el nivel 1 en las monedas | Diferencias anotadas |

**M4 hecha el 16-nov en `mecanica/m4-fem`.** Todo en `Unicomp.Core.Mechanics.Fem` (sin dependencias nuevas): `Voxelizer` y `TetMesh` (M4.1), `SymmetricBlockMatrix`, `FemProblem` y `Multigrid` (M4.2), `FemBoundary`, `FemStudy` y `FemStudyRunner` (M4.3), `FemRun` con el mapa y el marcador (M4.4); la vista en `MechanicsView.Fem.cs`. Cifras en `experimentos.md` §18: 60 000 nodos en 1,8 s y 200 000 en 4,7 s (75 y 66 iteraciones); las 234 piezas de las monedas a ± 1,21 % de su volumen con 8000 nodos; barra exacta, voladizo −10,4 % a 6 capas y −6,1 % a 8, placa con agujero Kt 2,61 (−13,8 %), Lamé +1,5 %, tres puntos −4,8 %; cruce con el nivel 1: reacción del puntal −4,6 %, flecha −0,4 %, compresión −0,1 %, τ medio del remache +2,3 %, raíz de la bajada +29 % (concentración), rosca ×3,5 (malla gruesa en un agujero de Ø 2,55). 26 pruebas nuevas en Core, 2359 en total (1925 Core, con la de medición omitida, y 434 App): `FemTests`, `FemBookTests` de Codex, `FemStudyTests`, `FemCrossTests`, `FemTimingTests` con `UNICOMP_MEDIR_FEM=1`; la línea `esfuerzos:` de la autoprueba con `autoprueba-esfuerzos.png` y `-3d.png`, y la guía `docs\guia\esfuerzos.md` (Gemini, revisada).

Cambios frente a §5.2, decididos en la ronda:

- **Fracción llena por vóxel** (celdas finitas). Con el centro del vóxel dentro o fuera, las piezas finas de las monedas salían hasta un 78 % gordas. Cada vóxel lleva lo que tiene lleno (3 × 3 rayos por columna en los tres ejes; manda el eje que corta su superficie) y entra con esa fracción en la rigidez y el peso; los de menos del 1 % se dejan fuera. El paso respeta el tope de nodos aunque queden menos de 3 capas: lo avisa en vez de pasar el tope.
- **Precondicionador multimalla** en vez de Jacobi (y antes que IC(0)): con Jacobi una viga esbelta de 60 000 nodos no convergía en 5000 iteraciones. Jacobi por bloques queda para mallas de menos de 4000 nodos.
- **CSR por bloques de 3 × 3** (un bloque por par de nodos): el triángulo superior tiene como mucho 8 bloques por fila, y el producto en paralelo deja la parte traspuesta de cada tramo en su búfer.
- **Apoyos por proyección**: el gradiente conjugado proyecta los grados de libertad fijos (todo el nodo o solo la normal de la cara), así que la matriz no se toca y el apoyo deslizante de una cara inclinada sale igual que el de una recta. Antes de ensamblar, `Unrestrained` mira si queda un movimiento rígido libre y dice cuál.
- **Condiciones sobre caras con la referencia de las relaciones** (`MateRef`: Topo en una modelada, número de cara de malla en las demás, con su plano o eje), guardadas en `montaje.json` (`mechanics.femStudies`) y rehechas por `MateRefresh` cuando la pieza cambia. La presión reparte p × el área de la cara original (no la de la escalera); el perno, en coseno sobre la mitad cargada, radial.
- **ν** en `materiales.json` (Devin, con fuentes); sin dato, 0,3 (0,35 en lo impreso). En FDM, E × (masa impresa / masa maciza).
- Los resultados no se guardan: se recalculan con **Calcular** (el estudio sí se guarda).

**Revisión de M4 (16-nov, misma rama).** El mapa de colores se muestrea en la malla de la pieza partida a lados de ~2 vóxeles (`FemRun.Refine`, tope 600 000 triángulos): con el color solo en los vértices de la malla del visor, una cara larga de dos triángulos interpolaba sus puntas y escondía la flexión. Además: cancelación envuelta del voxelizado, resultado tardío de un estudio quitado o cambiado, tanteo del paso con 0 nodos, fracción llena sin ejes vacíos, `Unrestrained` adimensional, cortes del CG con NaN o precondicionador indefinido, y bandas de `FemCrossTests` ceñidas a lo medido. Prueba nueva `Restraint_check_does_not_depend_on_the_size_of_the_part`.

**Pendiente de M4** (no cabía en la ronda): pandeo lineal por autovalores (K + λ·K_G), para cruzar E2; tetraedros cuadráticos de 10 nodos (quitan el −10 % de la flexión y dejarían que el nivel 2 bloquee); refinar la malla cerca de agujeros y cargas pequeñas (E6: un Ø 2,55 en 4 vóxeles); el mapa sobre varias piezas a la vez (hoy, una pieza por estudio: el contacto entre piezas no se modela); la carga de un ensamble (reacciones de las uniones) como condición, y el nivel 2 en el informe IEEE (M5).

### Ronda M5: monitor de estrés (prueba de fuego 3) y acabado

Caja impresa o de acrílico con separadores M3 para las placas, sección de mecánica en el informe IEEE y repaso a mano con ratón (puntos nuevos en `pruebas-a-mano.md`).

## 11. Preguntas para Daniel

Las preguntas 1 y 3 quedaron respondidas el 15-nov: la 1 con la **opción b** (CAD propio de nivel profesional, `diseno-cad.md`), y la 3 con la **opción a** (precios opcionales escritos por el alumno, `diseno-cad.md` §11).

1. **¿Unicomp modela las piezas impresas o las importa?** *(Respondida: b.)*
   - **a) (recomendada)** Las importa desde OpenSCAD, Blender o cualquier CAD (STL o 3MF), y Unicomp las comprueba, acota y exporta. Solo se modelan dentro de la app las láminas (perfil 2D) y los perfiles.
   - b) Un modelador 3D paramétrico propio. Son meses de trabajo.
2. **Las NTC de pago.** Hacen falta NTC 1777, 1960 y las de acotado, tolerancias y lista de piezas.
   - **a) (recomendada)** Consultarlas en la biblioteca de la universidad (muchas tienen ICONTEC en línea) y anotar números y títulos exactos. Mientras tanto se sigue la ISO equivalente.
   - b) Comprarlas.
   - c) Quedarse solo con ISO.
3. **Precios en la lista de materiales.** El proyecto de las monedas ya los usa en `precios.yaml`.
   - **a) (recomendada)** Un precio opcional por material o comercial con su fecha, escrito por el alumno, sin consultar tiendas.
   - b) Sin precios.

## Fuentes

- [S1] Normas ICONTEC para dibujo técnico (resumen de curso): https://www.slideshare.net/slideshow/normas-icontec-para-dibujo-tecnico/21109552
- [S2] ICONTEC, *Compendio de dibujo técnico* (contenido): https://books.google.com/books/about/Compendio_de_dibujo_t%C3%A9cnico.html?id=u-51tgAACAAJ
- [S3] Universidad Santo Tomás, guía de aplicación (NTC 1777): https://repository.usta.edu.co/bitstreams/533c0982-2a59-46ea-a3cc-8807137cb135/download
- [S4] Finsa, ficha de Fibrapan (EN 622-5): https://files.finsa.com/datasheets/fichasTecnicas/en/technical-datasheet-fibrapan-400-ez-en.pdf
- [S5] Swiss Krono, datos técnicos de MDF: https://www.swisskrono.com/pl-en/products/interiors/mdf-boards/technical-data/
- [S6] Homecenter Colombia, tableros MDF y triplex: https://www.homecenter.com.co/homecenter-co/category/cat10598/Tableros-Aglomerados,-Melaminico-y-MDF y https://www.homecenter.com.co/homecenter-co/product/903625/triplex-18mm-122x244cm-1mm-timbermac/903624/
- [S7] Prusament PETG, hoja técnica: https://cdn.shopify.com/s/files/1/1745/6181/files/PETG_TechSheet_ENG.pdf
- [S8] PLA, PLA+ y PETG con 14 patrones de relleno (IIETA, 2025): https://iieta.org/download/file/fid/160077
- [S9] PLA y ABS en impresoras RepRap (IIETA): https://iieta.org/download/file/fid/113413
- [S10] Menargues et al., *Processes* 13 (2025) 2733: https://mdpi-res.com/d_attachment/processes/processes-13-02733/article_deploy/processes-13-02733.pdf
- [S11] Evonik, Plexiglas GS y XT: https://www.voskunststoffen.nl/files/166151/datasheet%20plexiglas%20XT%20GS.pdf
- [S12] DVP, catálogo de acrílicos (formatos): https://www.dvp.cl/on/demandware.static/-/Sites-dvp-chile-Library/default/dw95c9770b/section-catalogs/pdf/ACRILICOS.pdf
- [S13] Edge crush test (ISO 3037): https://en.wikipedia.org/wiki/Edge_crush_test
- [S14] Garbowski et al., *Materials* 15 (2022) 720: https://sparrow.up.poznan.pl/tomasz.garbowski/files/materials-15-00720.pdf
- [S15] Guadua angustifolia, conjunto de datos (ISO 22157): https://www.ncbi.nlm.nih.gov/pmc/articles/PMC10751844/
- [S16] ISO 898-1, cargas de prueba: https://optimas.com/technical-resources/iso-metric-thread-proof-loads/ y https://www.trfastenings.com/knowledge-base/metric-screws/screws-and-bolts-mechanical-properties
- [S17] SKF 608-2Z: https://www.coolenbearings.com/skf/ball-bearings/deep-groove/608-2z
- [S18] supermagnete S-05-03-N: https://supermagnete.de/eng/disc-magnets-neodymium/disc-magnet-5mm-3mm_S-05-03-N
- [S19] Budynas y Nisbett, *Shigley's Mechanical Engineering Design*, tabla A-20 (libro)
- [S20] ASM Handbook vía MatWeb (6061-T6, C360): https://www.matweb.com
- [S21] `maqueta_impresa/esfuerzos.py` del proyecto de monedas (valores del PLA y admisibles)
- [S22] 3MF Core Specification: https://github.com/3MFConsortium/spec_core
- [S23] USDA FPL, *Wood Handbook* (FPL-GTR-190), cap. 12: https://www.fpl.fs.usda.gov/documnts/fplgtr/fplgtr190/fplgtr190.pdf
- [S24] Normalización del dibujo (mapa de curso: NTC 1580 escalas, 1594 terminología, 1687 formatos, 1914 rotulado): https://www.goconqr.com/mapamental/39886436/normalizacion-del-dibujo
- [S25] Universidad Nacional de Colombia, apunte «Acotado NTC 1960»: https://losestudiantes.com/universidad-nacional/courses/2016869/files/d79ob11msdxmexb-acotado-ntc-1960-pdf-application-pdf
- [S26] ISO 2768 (estado de la norma y uso como tolerancias genéricas): https://www.iso.org/es/contents/data/standard/08/57/85741.html y https://noesis.uis.edu.co/bitstreams/0cf0d7e7-96ca-46c3-85ef-6f3753785021/download
- [S27] ISO 5456-2:1996 (muestra: el primer diedro y su símbolo, figura 4) y el criterio del símbolo (la base grande del cono hacia las circunferencias): https://cdn.standards.iteh.ai/samples/11502/cef8abb25a204691907a077adf420d24/ISO-5456-2-1996.pdf y https://aimsindustrial.com.au/blogs/product-guides/engineering-drawing-symbols-guide
- Formatos de referencia: Autodesk *DXF Reference* (R12) e ISO 32000-1 / *PDF Reference 1.4*. Libros: Gere, *Mecánica de materiales*; Young y Budynas, *Roark's Formulas for Stress and Strain*.
