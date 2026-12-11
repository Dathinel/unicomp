# Diseño del CAD paramétrico de Unicomp (15-nov-2026)

Amplía `diseno-mecanica.md`. Allí la mecánica solo modelaba láminas (perfil 2D más espesor) y perfiles, e importaba lo demás (pregunta 1, opción a). Daniel lo cambió el 15-nov: «esa parte idónea de modelado 3D creo que se podría profundizar más, al final es una gran parte de los proyectos. Hágalo con el mismo nivel de exigencia que Rodaje», y después: «todas las opciones tienen que ser a nivel profesional de pulido y capacidades». Este documento diseña un CAD paramétrico propio dentro de Unicomp, al nivel de SolidWorks o Fusion para estudiantes, sincronizado con la electrónica, más la biblioteca de piezas como paquetes descargables al estilo Rodaje. Es diseño, no código. Las rondas del §10 encajan con las M0–M5 de `diseno-mecanica.md`. Las fuentes van numeradas [Cn] al final, y lo marcado **(verificar)** se confirma en la ronda C0.

La vara de medir es Rodaje: formato de paquete con manifiesto validado y nunca código (`formato-paquete.md`), índice firmado con ECDSA P-256 en un repositorio de catálogo (`descarga.md`, `build\firmar-indice.ps1`), instalación atómica que sobrevive a un apagón, atajos reasignables, un solo historial de deshacer, preferencias, temas, autoprueba de fondo y cifras medidas en `experimentos.md`.

## 1. Decisiones (propuesta D-014)

| # | Decisión | Por qué |
|---|---|---|
| 1 | **Kernel B-rep externo: Open CASCADE Technology (OCCT) 8.0.x**, cargado como DLL nativa por un envoltorio C propio (`unicomp_occt.dll`) con `LibraryImport`. Está en el instalador, no es un módulo opcional | Redondeo, chaflán, vaciado, barrido, recubrimiento, ángulo de salida, líneas ocultas exactas para los planos, y STEP de entrada y salida. Escribir eso con calidad profesional son años-persona; Fornjot, el intento serio en código libre, está abandonado [C11]. Licencia LGPL 2.1 con excepción [C1], compatible con la GPLv3 enlazando dinámicamente |
| 2 | **Malla: Manifold** (Apache-2.0, API en C) [C7] para las piezas importadas (STL, 3MF, OBJ y OpenSCAD): booleanas, reparación, imprimibilidad y calor | OCCT hace muy mal las booleanas sobre triángulos; Manifold garantiza una salida estanca y no tiene dependencias obligatorias |
| 3 | **Resolvedor de restricciones propio en C#** (Core, sin nativo), para bocetos 2D y para ensamblajes. Sigue las ideas de SolveSpace [C8] y PlaneGCS [C9], pero el código es propio | Es el corazón de la interacción (arrastrar, colores de grado de libertad, conflictos) y tiene que responder en milisegundos. Ninguno de los dos trae API .NET apta para AOT. Es matemática pura y se prueba bien |
| 4 | **Bocetos, cotas, chapa, generador de cajas, sincronía con la electrónica e imprimibilidad son propios.** OCCT solo construye y consulta sólidos | La diferencia de Unicomp está en esa capa. El kernel es reemplazable detrás de `ISolidKernel` |
| 5 | La pieza modelada es un **cuarto tipo de `MechPart`, `Modeled`**, con su árbol de operaciones. `Sheet` pasa a ser una pieza modelada de un boceto más una «lámina» (se conservan el 2D exacto para el láser y las expresiones en `T` y `Kerf`) | Un solo modelo de pieza; las comprobaciones, la exportación y los planos de `diseno-mecanica.md` se aplican igual |
| 6 | **D-001 se extiende:** el CAD **lee** el `Circuit`, el `Layout3D` y el catálogo, y nunca los escribe. Las operaciones que salen de la electrónica (huecos, torres, pasacables, rejillas) guardan su **origen** (`U1/usb`) y se regeneran solas | La caja sigue a la placa. Si el origen desaparece, la operación queda en rojo y bloquea la fabricación, igual que una cota huérfana |
| 7 | **Biblioteca en paquetes `.paquete` con el formato de Rodaje** (`Rodaje.Packages` enlazado desde `externo/rodaje`), uno por categoría, firmados en `Dathinel/unicomp-catalogo`. El instalador trae la versión vigente de todos los oficiales; la app actualiza por categoría | Hoy la biblioteca entera pesa 5,5 MB comprimida (§7.6): partirla no ahorra descarga, pero sirve para versionar, actualizar, añadir terceros y la mecánica, y para que el alumno publique sus piezas |
| 8 | **Un solo historial de deshacer** para el circuito, la mecánica y el CAD (instantáneas de `montaje.json`, como hoy). Las formas regeneradas viven en una caché por huella de entrada, así que deshacer no recalcula | Lo exige el nivel de Rodaje; con 500 operaciones el JSON sigue siendo pequeño (§8.4) |
| 9 | **Nada sale a fabricación con una comprobación en rojo** (regla 6 de D-015), y eso incluye ahora una operación fallida, una referencia perdida, un boceto en conflicto, una interferencia entre piezas o un problema de imprimibilidad bloqueante | La misma regla, aplicada a más casos |

## 2. El kernel: comparación y elección

### 2.1 Qué necesita cada función

| Función | Exige | B-rep propio | CSG de mallas (Manifold) + bocetos exactos | SDF o vóxeles | OCCT |
|---|---|---|---|---|---|
| Boceto 2D con restricciones | Geometría 2D exacta y resolvedor | Propio (§3) | Propio | Propio | No lo trae: propio igual |
| Extruir, cortar, revolución | Prisma y revolución con caras exactas | Factible (planos, cilindros, conos, toros) | Sí, aproximado al teselar | Sí, aproximado | Sí |
| Agujero con asistente (avellanado, caja, roscado) | Revolución + booleana | Factible | Sí | Sí | Sí |
| Patrones y simetría | Copiar y unir | Factible | Sí | Sí | Sí |
| **Redondeo y chaflán de aristas** | Superficies de transición (rodante, NURBS) | **No en plazo razonable**: es lo más difícil de un kernel | Solo con trucos (Minkowski o `Smooth`), sin radio exacto ni cota | Redondeo global aproximado, sin control por arista | Sí (`BRepFilletAPI`) |
| **Vaciado** (cáscara con caras abiertas) | Desplazamiento de superficies | No | Aproximado (Minkowski negativo), lento | Sí, aproximado | Sí (`BRepOffsetAPI_MakeThickSolid`) |
| **Barrido y recubrimiento** | NURBS por secciones | No | Solo teselado, sin caras de verdad | Aproximado | Sí |
| Nervios, ángulo de salida | Extruir hasta caras y desplazar | Parcial | Parcial | Parcial | Sí |
| Rosca modelada | Barrido helicoidal | No | Sí, teselada | Pobre | Sí |
| Lámina doblada y desarrollo | Cilindros exactos más desarrollo analítico | Factible (propio, §5.2) | Propio | No | Propio sobre OCCT |
| Planos con líneas ocultas exactas | Aristas exactas y HLR | Propio | Z-buffer de mallas (M3.3) | No | Sí (`HLRBRep`): arcos y círculos de verdad |
| Medir (radio, ángulo de caras, distancia mínima) | Caras analíticas | Factible | Solo sobre triángulos | No | Sí (`BRepExtrema`, `BRepGProp`) |
| Masa, centro de gravedad e inercia | Integrales exactas | Factible | Sobre la malla | Sobre los vóxeles | Sí (`BRepGProp`) |
| **STEP de entrada y salida** | B-rep con NURBS y su escritor | Escribir sí; leer el STEP de un fabricante es enorme | Solo STEP teselado | No | Sí, con nombres y colores (XDE) [C5] |
| DXF y SVG | 2D exacto | Propio (M1.3) | Propio | Propio | Propio igual |
| STL y 3MF | Teselado | Propio | Propio | Propio | Teselado de OCCT (`BRepMesh`), escritor propio |
| Booleanas sobre piezas importadas (STL) | Mallas robustas | No | **Sí, lo mejor** | Sí | Mal |
| Imprimibilidad (voladizos, espesor mínimo) | Malla y rayos | Propio sobre la malla | Propio | Propio | Propio sobre la teselación |

### 2.2 Candidatos

| Opción | Licencia | Precisión | STEP | DXF | Tiempo de construcción | AOT | Veredicto |
|---|---|---|---|---|---|---|---|
| **B-rep propio en C#** | Propia (GPLv3) | Exacta en lo que llegue a hacer | Escribir sí; leer no en plazo | Sí | Años para redondeo, vaciado y barrido robustos | Sí | No llega al nivel pedido |
| **Manifold + bocetos exactos** [C7] | Apache-2.0 | Triángulos: radios y agujeros aproximados, sin caras | Solo teselado | Del boceto sí | Semanas | Sí (`manifoldc`) | Se queda para mallas (decisión 2) |
| **SDF o vóxeles** (libfive [C12]) | MPL 2.0 (biblioteca) | Aproximada; aristas vivas pobres | No | Del boceto | Semanas | Con C | Solo para relleno en celosía y para los elementos finitos (M4) |
| **CGAL** | GPL/LGPL según el paquete **(verificar)** | Exacta (Nef), sin redondeo | No | — | Meses de envoltorio C++ | Con envoltorio | Pesada y sin las operaciones que faltan |
| **truck** (Rust) | Apache-2.0 **(verificar)** | B-rep NURBS joven | Escritor STEP propio **(verificar)** | — | Envoltorio C desde Rust | Con C | Inmaduro para redondeo y vaciado |
| **Fornjot** [C11] | 0BSD | B-rep joven | No | — | — | — | Abandonado |
| **OCCT 8.0.x** [C1][C2] | LGPL 2.1 + excepción OCCT | B-rep NURBS exacto, 30 años de uso (FreeCAD, KiCad) | Sí, AP214, con nombres y colores [C5]; AP242 (`AP242DIS`, confirmado en C0) | Propio | Semanas: envoltorio C de unas 120 funciones | Sí por `LibraryImport` | **Elegido** |

Los comerciales usan Parasolid (SolidWorks, Onshape) o ShapeManager, un derivado de ACIS (Fusion), con D-Cubed para las restricciones [C13]; FreeCAD usa OCCT con PlaneGCS, LGPL [C9][C10]. Unicomp queda como FreeCAD en el kernel y propio en el resolvedor y en todo lo de encima.

### 2.3 Cómo entra OCCT

- **Compilación.** `build\compilar-occt.ps1` baja la etiqueta fijada de `Open-Cascade-SAS/OCCT` (comprobando su SHA-256) y la compila con CMake y MSVC en `.entorno\occt`. Se compilan solo los toolkits de modelado y STEP (sin visualización, sin Draw y sin dependencias de terceros: `TKernel`, `TKMath`, `TKG2d`, `TKG3d`, `TKGeomBase`, `TKBRep`, `TKGeomAlgo`, `TKTopAlgo`, `TKPrim`, `TKBO`, `TKBool`, `TKFillet`, `TKOffset`, `TKFeat`, `TKShHealing`, `TKMesh`, `TKHLR`, `TKXSBase`, `TKXCAF`, `TKLCAF`, `TKCAF`, `TKDE`, `TKDESTEP` [C4]), más `unicomp_occt.dll`. Los binarios no se versionan; el script es reproducible. **C0:** OCCT 8.0.1 en 27,4 min con 6 hilos; TKXCAF arrastra además `TKCDF`, `TKService`, `TKV3d` y `TKVCAF` (27 toolkits, sin OpenGL ni FreeType). Manifold 3.5.5 se compila en `.entorno\manifold`, y las DLL de ejecución quedan en `native\bin\occt` y `native\bin\manifold`, con su licencia y el runtime de C++ local.
- **Envoltorio C** (`native\unicomp_occt\`, C++17 compilado con `/EHa`): funciones `extern "C"` con tipos simples (`int64` como asa de forma, `double*` y longitudes) que devuelven un código de estado; el mensaje del último error se lee aparte. Un traductor de SEH propio (`_set_se_translator`, puesto al entrar en cada función y devuelto al salir; `OSD::SetSignal` lo dejaría puesto en los hilos de .NET) hace que un acceso indebido dentro de OCCT llegue como excepción de C++ y vuelva como `UO_CRASH` sin tumbar el proceso. **Verificado en C0:** 1000 entradas dañadas sin caída. Un desbordamiento de pila no se puede contener (lo provocaba una extrusión con dirección NaN), así que todo valor no finito o fuera de ±10 km se rechaza en la frontera. En C# hay un `OcctKernel : ISolidKernel` con `[LibraryImport]` y `SafeHandle` por forma; no hay reflexión.
- **Hilos.** Cada pieza se regenera en una tarea aparte, sin compartir formas entre hilos. C0 lo puso a prueba: 8 hilos y 10 000 operaciones dan las mismas huellas que uno. STEP va con candado (estado global de OCCT).
- **Si OCCT falla.** La operación queda en rojo con el mensaje en español («El redondeo de 3 mm no cabe en la arista: el radio máximo es 1,4 mm»), y las de después se suprimen hasta arreglarla, como en SolidWorks. Si el proceso cae de todos modos, al volver a abrir el autoguardado ofrece «abrir con la última operación suprimida».
- **Peso.** El paquete de conda-forge de OCCT 8.0.1 para win-64, con todos los toolkits, pesa unos 24 MB comprimido [C3]. El subconjunto de arriba, descomprimido, pesa **45,2 MB** con el runtime de C++, y Manifold 3,3 MB (medido en C0, `experimentos.md` §11): `dist\Unicomp` queda en 122,8 MB. El presupuesto de D-006 (`dist\` ≤ 80 MB, hoy 72,9) no alcanza: ver la pregunta 1.
- **Licencia.** LGPL 2.1 enlazada dinámicamente: las DLL de OCCT van tal cual en `dist\Unicomp\occt\`, con su licencia y su aviso en `LICENCIAS.md` y `docs/legal.md`, y la release adjunta la fuente exacta compilada y el script, como hace `rodaje-codificadores-gpl`. La excepción de OCCT [C1] cubre el código de sus cabeceras que queda dentro de `unicomp_occt.dll`.

## 3. Bocetos 2D y resolvedor propio

### 3.1 Entidades y herramientas

- **Entidades:** punto, línea, arco (por tres puntos, por centro, tangente), circunferencia, elipse y arco de elipse, spline por puntos o por polos (B-spline cúbica), ranura, polígono regular, rectángulo (por esquinas, centrado o a tres puntos) y texto con fuente del sistema (contornos por DirectWrite, `IDWriteFontFace::GetGlyphRunOutline`, ya accesible por TerraFX) para grabar.
- **Geometría de construcción** (tecla X) y **geometría proyectada** desde aristas del sólido, que se mantiene viva.
- **Edición:** recortar, alargar, partir, desfase (offset), redondeo y chaflán de esquina, simetría, patrón lineal y circular, mover, copiar, girar y escalar.
- **Imagen de fondo** calibrada con dos puntos y una distancia, para calcar la foto de una pieza.
- **Importar DXF y SVG** a un boceto (el lector de M1.5), con restricciones de coincidencia puestas solas en los extremos que coinciden.
- **Restricciones automáticas al dibujar** (horizontal, vertical, coincidente, tangente, punto sobre curva), con un icono previo y la tecla Ctrl para no ponerlas.

### 3.2 Restricciones

Coincidente, punto sobre curva, punto medio, horizontal, vertical, paralelo, perpendicular, tangente (G1) y curvatura continua (G2, en splines), colineal, concéntrico, igual (longitud o radio), simétrico respecto a una línea, fijo y bloqueo.

Las cotas son distancia, distancia horizontal y vertical, ángulo, radio, diámetro y longitud de arco. Cada una es **conductora** (fija la geometría) o **de referencia** (solo mide, entre paréntesis), y su valor es una **expresión** con variables (§4.4): `ancho/2 + T`.

Colores, como en SolidWorks: azul es subdefinido, negro es totalmente definido, rojo es en conflicto o redundante y gris es construcción. La barra de estado dice «Boceto 3: 4 grados de libertad».

### 3.3 Resolvedor (`Unicomp.Core.Cad.Solver`)

- **Incógnitas:** las coordenadas de los puntos, los radios y los parámetros de las curvas. Cada restricción es una o varias ecuaciones con su gradiente analítico.
- **Descomposición:** el grafo de incógnitas y ecuaciones se parte en componentes conexas, y cada una se resuelve aparte. Es la idea de los grupos de SolveSpace [C8] y hace que arrastrar un punto mueva solo lo suyo.
- **Método:** Newton con Levenberg–Marquardt sobre el jacobiano disperso (CSR propio, el mismo de M4), con DogLeg como respaldo y BFGS si no converge, como PlaneGCS [C9]. Tolerancia de 1e-10 mm y como mucho 50 iteraciones por componente.
- **Arrastrar:** el punto arrastrado entra como restricción blanda de peso alto y el resto se mueve lo mínimo (mínimos cuadrados ponderados en las incógnitas libres). Así se conserva la intención y no salta la figura.
- **Grados de libertad:** rango numérico del jacobiano por QR con pivoteo de columnas (tolerancia relativa 1e-9). Libres = incógnitas − rango. Cada punto se pinta según si sus incógnitas están en el espacio nulo.
- **Conflictos y redundancias:** si hay más ecuaciones que rango, se busca el subconjunto mínimo quitando una restricción y volviendo a medir el rango (lo mismo que la lista de restricciones fallidas de `slvs.h` [C8]). El panel dice «La cota de 40 y la simetría sobran entre sí» y ofrece convertir la cota en de referencia.
- **Rendimiento:** un boceto de 200 entidades y 400 restricciones se resuelve en menos de 5 ms; arrastrar va a 60 fps.
- **Pruebas** (`SketchSolverTests`): un triángulo con tres cotas y uno con cuatro (redundante detectado), un rectángulo totalmente definido con 0 grados de libertad, tangencia línea–arco, simetría, cadena de 100 eslabones y 1000 bocetos aleatorios que nunca dan NaN ni excepción.

## 4. La pieza paramétrica

### 4.1 Operaciones

| Grupo | Operaciones | Opciones profesionales |
|---|---|---|
| Base | Extruir, cortar extruyendo | Ciega, por todo, hasta el siguiente, hasta cara o vértice, plano medio, dos direcciones, ángulo de salida, lámina fina (pared), contornos elegidos del boceto |
| Base | Revolución y corte por revolución | Ángulo, dos direcciones, eje del boceto o arista |
| Base | Barrido y recubrimiento | Trayectoria en 3D, guía, torsión, perfil constante o variable; recubrimiento con curvas guía y tangencia al inicio y al final |
| Detalle | Redondeo y chaflán | Por arista, cara o bucle; radio constante o variable; chaflán por distancia, por dos distancias o por distancia y ángulo; selección por cadena tangente |
| Detalle | Vaciado | Espesor, caras abiertas, espesores distintos por cara, hacia dentro o hacia fuera |
| Detalle | Agujero con asistente | Norma ISO métrica: pasante (ISO 273, fino, medio o basto: M3 de 3,2, 3,4 o 3,6), caja para DIN 912, avellanado a 90° para ISO 10642, roscado (broca d − P, rosca cosmética o modelada), y en FDM, alojamiento de tuerca hexagonal, inserto térmico y tornillo autorroscante. Las medidas salen de `build\agujeros.json` (C2), con su fuente por fila |
| Detalle | Nervio, ángulo de salida, rosca | Nervio desde una línea abierta con espesor y lado; salida por cara neutra; rosca métrica ISO 68-1 modelada por barrido helicoidal o cosmética (solo para el plano) |
| Copias | Patrón lineal, circular, por curva y por puntos de un boceto; simetría | Instancias que se saltan; patrón de operaciones o de cuerpos; patrón conducido por una variable |
| Cuerpos | Varios cuerpos, combinar (unir, restar, intersecar), partir por un plano o una superficie, mover o copiar un cuerpo | Para cajas de dos mitades y moldes |
| Referencia | Planos (desfase, por tres puntos, por un ángulo, tangente, a mitad de dos caras), ejes, puntos y sistemas de coordenadas | Visibles en el árbol y como referencia de bocetos y relaciones |
| Lámina y chapa | §5 | — |
| Impresión 3D | §6.4: chaflán de primera capa, alojamientos y holguras de encaje | — |

### 4.2 Árbol de operaciones

- **Lista ordenada por pieza:** origen (tres planos, tres ejes y el punto), luego las operaciones, cada una con sus bocetos como hijos.
- **Barra de retroceso** arrastrable, como en SolidWorks: se modela «en el pasado» y lo de después queda suprimido hasta devolverla.
- **Editar una operación o un boceto** reabre su panel; al aceptar se regenera desde ahí.
- **Reordenar** arrastrando, si las referencias lo permiten (si no, se dice cuál lo impide).
- **Suprimir**, renombrar, poner nota y agrupar en carpetas.
- **Estados:** correcta, con aviso (ámbar: referencia resuelta por parecido geométrico, §4.3), con error (roja: la operación falló) y suprimida.
- **Ir al primer error** con F4.

### 4.3 Nombres topológicos (el problema que rompe a los CAD libres)

Una referencia a una cara o arista («redondea esta arista», «boceto en esta cara») no guarda un índice, que cambia al regenerar. Guarda una **consulta**:

```json
{ "feature": "F7", "entity": "S2.L4", "role": "side" }
{ "feature": "F9", "role": "cap-end" }
{ "feature": "F12", "history": "modified", "of": { "feature": "F7", "entity": "S2.C1", "role": "side" } }
```

- **Resolución:** se mira el historial que OCCT da en cada operación (`Generated`, `Modified` y `IsDeleted` de `BRepAlgoAPI` y `BRepPrimAPI`), siguiendo la cadena desde la operación que creó la entidad. Así una arista nacida del segmento `L4` del boceto `S2` sigue siendo la misma aunque se añadan agujeros antes o después.
- **Respaldo:** si el historial no la encuentra, se busca la de firma geométrica más parecida (tipo de superficie, normal, centroide y área, con tolerancia). La operación queda en **ámbar** con «se reasignó por parecido: compruébelo».
- **Si no hay candidata,** queda en **rojo** y la operación no se aplica.
- **Pruebas** (`TopologicalNamingTests`): veinte casos de libro, entre ellos añadir un agujero antes de un redondeo, cambiar un rectángulo por un hexágono con el redondeo en una arista que sobrevive, borrar una cara referida y patrones que cambian de 4 a 6 instancias. Es el punto débil histórico de FreeCAD **(verificar el estado de su mitigación en 1.0)**, por eso va en C2 y no al final.

### 4.4 Variables y ecuaciones

- **Tres niveles:** del montaje (`Mechanics.Variables`: `holgura_tapa`, `espesor`…), de la pieza (`ancho`, `alto`) y las cotas mismas, nombradas `D1@Boceto2`. **`T` y `kerf` no son variables del alumno** (D-018): `T` es el espesor nominal del material de cada instancia de pieza («T del MDF» quiere decir eso) y `kerf` el del montaje; una variable del montaje o de la pieza con esos nombres no se deja crear y, si viene de un archivo anterior, se ignora. Renombrar un boceto reescribe en el mismo paso de deshacer las expresiones que nombran sus cotas (`D1@Boceto1` pasa a `D1@Muro`).
- **Expresiones:** `+ − × ÷ ^`, paréntesis, `min`, `max`, `abs`, `sqrt`, `sin` y `cos` (en grados), `round`, `ceil`, `floor`, `if(c, a, b)` y comparaciones. Llevan unidades (`mm`, `deg`, `in` se convierte) y se comprueba la dimensión: sumar un ángulo con una longitud es un error.
- **Un evaluador propio** compila la expresión a un árbol y ordena las variables topológicamente; un ciclo se dice con nombres («`ancho` depende de `alto`, que depende de `ancho`»).
- **Tabla de variables** editable (nombre, expresión, valor, unidad y comentario), con «¿dónde se usa?».
- **Configuraciones:** una tabla de diseño de filas por variante (M3 × 10 y M3 × 20, caja pequeña y grande), y cada instancia de pieza elige la suya. Sustituye a las tablas de Excel de SolidWorks.

### 4.5 Medir, sección, propiedades y explosionado

- **Medir (M):** distancia mínima, distancia entre centros, ángulo, radio, longitud, área y perímetro entre dos selecciones cualesquiera. Lo exacto sale de `BRepExtrema` y `BRepGProp`. Se puede fijar como cota de referencia en el boceto o en el plano.
- **Sección (X):** un plano de corte en el renderizador, con tapa rellena por plantilla (stencil) y rayado, y más de un plano a la vez. La **sección exacta** (`BRepAlgoAPI_Section`) alimenta los planos (corte A–A) y el nivel 1 de esfuerzos: A, I y centroide salen exactos y ya no hace falta cortar la malla en las piezas modeladas.
- **Propiedades físicas:** volumen, masa (material de `materiales.json`), centro de gravedad e inercias. Van al cajetín, a la lista de materiales y al vuelco de la estación.
- **Vista explosionada:** pasos guardados (pieza, dirección, distancia), automáticos por el eje de cada unión (`Joints` de `diseno-mecanica.md` §2.2) o a mano, animada y con líneas de trayectoria; la usa el plano de conjunto (M3.6). **Separación por defecto de los automáticos (16-nov, pulido de M3.6):** los 30 mm fijos dejaban el rotor ensartado aún en la punta del M8 y la caseta casi armada, y a 1:5 eran 6 mm de papel. Ahora cada paso sale `ExplodedView.Spacing`: un sexto del lado mayor de la caja de la pieza que sale o de la que la sujeta (la mayor), en decenas de mm hacia arriba y nunca menos de 30, y en una unión de rodamiento o de tornillo, además, lo que la pieza necesita para salir del eje (`Reach` de las dos cajas por la dirección). En la estación: muros, frontones y escuadras 50 mm (10 mm a 1:5), techos 40, abrigo 70, punta 30 + 9 y rotor 30 + 32. Se guarda en los pasos como siempre, así que el 3D (Ctrl+Mayús+E) y el plano leen la misma distancia (D-001); un montaje con pasos ya guardados no cambia hasta que se pulsa «Explosionado automático», y `Auto` sin cajas sigue dando la separación fija que se le pase.

### 4.6 Ensamblajes

- **Relaciones (`Mates[]`):**
  - coincidente, paralela, perpendicular, tangente, concéntrica, distancia, ángulo y fija;
  - mecánicas: engranaje (θ₂ = −(z₁/z₂)·θ₁), piñón y cremallera, tornillo (avance por vuelta) y leva;
  - límites de distancia y de ángulo.
  Cada `Joint` de fabricación (`Bolted`, `Bearing`…) propone las suyas (un tornillo da concéntrica más coincidente).
- **Resolvedor:** el mismo motor de §3.3, con 6 incógnitas por pieza libre (posición más rotación incremental, sin cuaternión que normalizar). Grados de libertad por pieza: «Rotor: 1 (gira en su eje)».
- **Subensamblajes** (los `Group` de `MechPart`) rígidos o flexibles.
- **Movimiento:**
  - arrastrar una pieza con sus grados de libertad;
  - estudio de movimiento: un motor (giro o avance) sobre una relación, con pasos resueltos partiendo del paso anterior, gráfica de una distancia o un ángulo y animación;
  - las rpm de un motor DC simulado en el circuito pueden conducir el giro (lectura de D-001).
- **Interferencias:**
  - interferencia: volumen común exacto con `BRepAlgoAPI_Common`;
  - holgura mínima: `BRepExtrema_DistShapeShape`;
  - para descartar rápido, un árbol de cajas sobre la teselación (propio, en Core).
  Las interferencias salen en «Comprobaciones», con zoom a la zona, y en movimiento se marca el primer paso que choca.
- **Instancias:** cada `PartDefinition` se tesela una vez y se dibuja instanciada; 50 piezas, con 20 tornillos iguales, cuestan como 31 mallas.

### 4.7 Formato

La v4 de `montaje.json` (M1.1) gana:

```text
Mechanics
 ├ Variables[]        (Name, Expr, Unit, Comment)
 ├ PartDefinitions[]  PartDefinition: Id, Name, Variables[], Configurations[], Features[], MaterialId, Process, Appearance
 ├ Parts[]            MechPart (Kind = Modeled → DefinitionId + Configuration)
 ├ Mates[], Explode[], MotionStudies[]
 └ (lo de diseno-mecanica.md §2.2)
```

- Cada `Feature` es un record inmutable `{Id, Kind, Name, Suppressed, Params (expresiones), Sketch?, Refs (consultas §4.3), Origin? (§6)}`. Se serializa con generador de fuente; un `Kind` desconocido se conserva y queda en rojo («este montaje es de una versión más nueva»).
- **Dentro del zip `.unicomp`:** `cad/<DefinitionId>.json` (el árbol, que es la fuente) y la caché `cad/cache/<huella>.brep` (binario de OCCT) más `<huella>.mesh` (teselación). La caché es descartable: si falta o la versión de OCCT cambió, se regenera. Gracias a ella abrir no espera a regenerar.
- **Huella** de una operación: SHA-256 de sus parámetros ya evaluados, sus referencias resueltas y la huella de la anterior. Igual entrada, igual forma.

## 5. Lámina, cajas y chapa

### 5.1 Generador de cajas para corte (MDF, triplex, acrílico, cartón)

Es un asistente que crea un subensamble de piezas `Sheet`, con sus `Joints` de tipo `Slot`; cada pared es una pieza modelada que se puede seguir editando.

- **Medidas:** interiores o exteriores, y si cuenta el espesor `T` del material y el `kerf` (variables del montaje). Así, si el MDF pasa de 3 a 2,8 mm, todo se recalcula en cadena (`diseno-mecanica.md` §8).
- **Uniones:**
  - pestañas y ranuras (*finger joints*), con ancho objetivo de 2–3 T y número impar ajustado al lado;
  - pestañas con tuerca cautiva en T (M3 por defecto, de los comerciales);
  - lengüetas pasantes;
  - unión con escuadra impresa;
  - tapa abierta, encajada, corredera o con bisagra viva.
- **Bisagra viva** (*kerf bending*): patrón de cortes con largo, paso y separación; el radio mínimo se estima por la flexión de cada lama **(verificar con un ensayo, §5.4 de `diseno-mecanica.md`)**.
- **Grabados:** rótulos de los puertos (§6) y numeración de piezas para armar.
- **Salida:** SVG y DXF por hoja y plantilla PDF 1:1 (M1); el encaje de cada ranura se comprueba con la regla `Slot` de `diseno-mecanica.md` §5.1.

### 5.2 Chapa doblada

- **Operaciones:** brida base (desde un boceto con espesor), brida de arista (largo, ángulo, radio, alivio), dobladillo, pestaña plana, doblez sobre línea (acrílico doblado en caliente o aluminio de 1 mm), cierre de esquina y desplegar o replegar.
- **Desarrollo:** propio y analítico, con la longitud de doblez BA = θ·(R + K·T). El factor K va por material y espesor, en una tabla con fuente: 0,33–0,5 típico **(verificar por material)**, con 0,44 por defecto.
- **Plano desplegado:** exacto en DXF y SVG, con las líneas de doblez en azul (capa `Fold`, que ya existe) y la tabla de dobleces (ángulo, radio y sentido).
- **Comprobaciones:** radio mínimo por material (acrílico ≥ T, aluminio 6061-T6 ≥ 1,5–3 T **(verificar)**), agujeros demasiado cerca del doblez (≥ 2T + R) y alivios que faltan.

## 6. Sincronía con la electrónica

Esto es lo que no hace ningún CAD: la caja nace del montaje real y lo sigue.

### 6.1 Lo que el catálogo tiene que decir

Hoy cada pieza trae `sizeMm`, `minMm`, pines con `kind` (`Usb`, `Jack`, `Jst`…), anclas y pivotes. Se añaden tres listas opcionales al catálogo, en su versión 3. Salen de *empties* nuevos en Blender (`puerto_*`, `fijacion_*` y `zona_*`, con sus props); los pone la Cuadrilla pieza a pieza, empezando por la estación y el monitor de estrés:

```json
"ports": [ { "name": "usb", "kind": "usb-micro", "shape": "rect", "w": 8.0, "h": 3.2, "r": 0.8,
             "position": {...}, "direction": {...}, "plugClearance": [12, 7] } ],
"mountingHoles": [ { "name": "M1", "d": 3.2, "position": {...}, "direction": {...}, "padD": 6 } ],
"keepouts": [ { "name": "antena", "kind": "rf", "box": {...}, "note": "Sin metal a 10 mm" } ]
```

- **`kind` de puerto:** `usb-micro`, `usb-c`, `usb-b`, `dc-jack`, `jst`, `screw-terminal`, `header`, `led`, `button`, `switch`, `pot-shaft`, `display`, `antenna-sma`, `ir`, `ultrasonic` (los dos ojos del HC-SR04), `light` (LDR), `air` (DHT22 o AHT20: rejilla en vez de agujero), `sound` (zumbador) y `sd`.
- **Si un componente no los tiene,** se deducen de los pines `Usb` y `Jack` y de los LED y pulsadores por su modelo eléctrico, con medidas típicas marcadas como inferidas. La caja avisa en ámbar: «medidas del USB de U1 inferidas».

### 6.2 El asistente «Caja para el montaje»

1. **Qué encierra:** por defecto, la protoboard o la perfboard y todo lo montado encima (`Layout3D`), más los cuerpos elegidos de `Mechanics.Bodies` (las placas que van sueltas).
2. **Proceso:** impresión FDM (cáscara con redondeos y tapa), láser (§5.1) o acrílico doblado (§5.2). Por proceso se piden pared, holgura interior (2 mm por defecto) y tipo de tapa: a presión con ganchos, atornillada en las esquinas con torres M3 o corredera.
3. **Genera una pieza modelada** cuyas operaciones son normales y editables, más las **derivadas**, que llevan `Origin`:

| Derivada | De dónde sale | Regla |
|---|---|---|
| Hueco de puerto | `ports[]` de cada componente | Se elige la pared cuya normal forma menos de 45° con la dirección del puerto y que está a menos de 15 mm. El hueco es la forma del puerto, más la holgura del proceso (FDM 0,3, láser 0,2 más el kerf), más el `plugClearance` para que entre la clavija. Un LED da un agujero de su diámetro con chaflán; un pulsador, un agujero para un botón extensor impreso (opcional, pieza nueva); el eje de un potenciómetro, un agujero con una muesca antigiro |
| Torre de fijación | `mountingHoles[]` | Torre de Ø = 2,2·d, con alojamiento según la fijación: autorroscante en PLA (agujero de 2,5 para M3 **(verificar con un ensayo)**), inserto térmico (Ø según la ficha del inserto **(verificar)**) o tuerca cautiva. La altura deja la placa a 3 mm del fondo. Si la placa no tiene agujeros (protoboard), guías perimetrales y pestañas de retención |
| Pasacables | Cada cable del montaje con un extremo dentro y otro fuera (el KY-024 en el mástil) | Agujero en el cruce del recorrido con la pared. Su diámetro es 1,15·√(Σdᵢ²) más 1 mm; si el cable lleva conector Dupont, es una ranura de 2,54·n + 1 por 3,5; con IP pedido, un prensaestopas PG7, PG9 o PG11 de la biblioteca mecánica |
| Rejilla | Calor (§6.3) y puertos `air` | Ranuras con el área que pide el cálculo, abajo y arriba (efecto chimenea), lejos de los `keepouts` |
| Zona de antena | `keepouts` `rf` | No pone tornillos ni metal ahí; si el proceso es metal, aviso: «la caja de aluminio bloquea el WiFi del ESP32» |
| Rótulo | Nombre del puerto | Grabado opcional («USB», «ANT») |

4. **Se regenera sola.** La caja guarda la huella del `Circuit` y del `Layout3D` que leyó. Si cambian (otra pieza, otro sitio, otro cable), las derivadas se recalculan y el panel dice qué cambió: «el USB de U1 se movió 4 mm; hueco actualizado». Si el origen desaparece o deja de dar a una pared, la operación queda en **rojo** («el USB de U1 ya no da a ninguna pared») y bloquea la fabricación. Nunca se escribe en el circuito (D-001).

### 6.3 Calor

- **Potencia de cada pieza:** sale de la simulación. Es la media de V·I en `LiveSimulation` si corrió; si no, la del punto de operación (`Simulator.OperatingPoint`, D-011). Los micros y los módulos sin modelo de consumo usan un `powerW` típico de `electrico.json` (el ESP32 con WiFi activo, **(verificar en la hoja)**).
- **Caja cerrada:** ΔT ≈ P / (h·A_ext), con h de convección natural de 5 a 10 W/(m²·K) (Incropera, libro).
- **Con rejilla:** caudal por efecto chimenea, Q = C_d·A·√(2·g·H·ΔT/T), y balance P = ρ·c_p·Q·ΔT, resuelto en ΔT.
- **Criterio:** T_amb (25 °C por defecto; 14 °C de media en Bogotá, seleccionable) + ΔT debe quedar por debajo de la Tmax de cada componente menos 10 °C, y de la Tg del plástico de la caja menos 10 °C (con la Tg de `diseno-mecanica.md` §5.1, fila Temperatura).
- **Propuesta:** «Pase a rejilla de 6 cm² o a PETG».

### 6.4 Esfuerzos e impresión sobre lo modelado

- **Las comprobaciones de `diseno-mecanica.md` §5** se aplican a las piezas modeladas con secciones exactas (§4.5).
- **Se suman tres modelos de caja:**
  - arranque del tornillo autorroscante en la torre: τ = F / (π·d·L_rosca) contra el admisible entre capas si la torre está en Z;
  - gancho de presión en voladizo: deformación ε = 1,5·t·y / L² contra la admisible del material **(verificar el 1,5–2 % del PLA)**;
  - caída de 1 m como carga corta equivalente, opcional.
- **El nivel 2 (M4)** voxeliza desde la teselación de OCCT.

## 7. Importar, exportar y la biblioteca

### 7.1 Importar

| Formato | Cómo | Resultado |
|---|---|---|
| **STEP** (AP203, AP214, AP242) | OCCT (`STEPCAFControl_Reader`) con nombres, colores y ensamblaje | Pieza `Modeled` sin historial (un cuerpo base sobre el que se siguen añadiendo operaciones) o subensamble. Los STEP de fabricante (motor NEMA 17, conectores) entran como piezas reales |
| **STL, 3MF, OBJ** | Lectores propios (3MF es zip más XML; OBJ, texto) → Manifold | Pieza `Imported` (`diseno-mecanica.md`), reparada con `Merge`; se le pueden restar agujeros y cortes con Manifold |
| **`.scad`** | `openscad.exe`, si está instalado (Preferencias › Herramientas externas; nunca se distribuye), exporta a 3MF en una carpeta temporal | Pieza `Imported` que **recuerda el `.scad` y sus variables de nivel superior** (`ancho = 40;`): el inspector las muestra como el *Customizer* de OpenSCAD y al cambiarlas se vuelve a ejecutar. Sin OpenSCAD, se usa la última malla guardada |
| **DXF y SVG** | Lectores de M1.5 | Boceto o lámina |

### 7.2 Exportar

| Formato | Contenido | Cómo |
|---|---|---|
| **STEP AP214** (o AP242: C0 confirmó `AP242DIS` en OCCT 8.0.1) | Pieza o ensamblaje con nombres, colores y material como atributo | `STEPCAFControl_Writer` [C5] |
| **STL** binario | Por pieza, con tolerancia de teselación elegible (0,01 mm por defecto) | Escritor de M2.2 sobre `BRepMesh` |
| **3MF** | Tanda en la cama, con `basematerials` y colores (extensión *Materials and Properties* 1.2.1 [C14]), nombre por objeto y unidades en mm | Escritor de M2.2, ampliado |
| **DXF y SVG** | Bocetos, láminas, desarrollos de chapa y caras planas proyectadas | Escritores de M1.3 |
| **PDF** | Plantillas 1:1 y planos | Escritor de M1.4 |
| **Planos** | Vistas exactas por `HLRBRep` (arcos y círculos como tales, ocultas a trazos), cortes desde la sección exacta, cotas automáticas leídas del árbol (las cotas del boceto ya son la intención de diseño), lista de piezas | Sustituye a M3.3 para las piezas modeladas; el z-buffer queda para las importadas |
| **GLB** | Para usar la pieza como componente de la biblioteca (§7.5) | Escritor propio |

### 7.3 Paquetes por categoría

- **Formato:** el `.paquete` de Rodaje sin cambios, con `apps: ["unicomp"]` y licencia SPDX. La lógica vive en `Rodaje.Packages`: manifiesto, rutas seguras, instalación atómica que aguanta un apagón, índice firmado y descarga reanudable. Se enlaza como proyecto desde `externo/rodaje`, que está pensado para eso: «sin dependencias ni WinUI, para que otros programas de Dathinel lo compartan».
- **Un cambio pequeño en Rodaje:** hoy `ManifestReader` omite con un aviso los elementos de tipo desconocido (`ParseItemKind`). Se le añade `ItemKind.Other` con el nombre del tipo, aceptado si el programa lo declara (`ReadOptions.ExtraKinds`). Va primero en Rodaje con su prueba, y luego se sube el submódulo.
- **Tipos de elemento de Unicomp:** `component` (GLB más su entrada de catálogo), `material`, `commercial-table`, `part` (pieza CAD, §7.5), `template` (cajas y proyectos de partida) y `guide`.

| Paquete | Trae | Hoy (`dist\biblioteca`, 15-nov) |
|---|---|---|
| `unicomp-basicos` | Resistencias, LED, condensadores, CI DIP, protoboard | 91 GLB, 6,55 MB; **1,98 MB en zip** |
| `unicomp-sensores` | Sensores y la estación | 26 GLB, 4,23 MB; 0,87 MB |
| `unicomp-modulos` | LCD, radio, RTC… | 8 GLB, 2,48 MB; 0,44 MB |
| `unicomp-actuadores` | Motores, servos y relés | 11 GLB, 1,97 MB; 0,53 MB |
| `unicomp-drivers` | L298N, TB6612, ULN2003… | 10 GLB, 1,88 MB; 0,81 MB |
| `unicomp-micros` | ESP32 y NodeMCU | 5 GLB, 1,43 MB; 0,57 MB |
| `unicomp-alimentacion` | Fuentes, bucks y pilas | 13 GLB, 1,11 MB; 0,33 MB |
| `unicomp-mecanica` | Las 60 piezas de `componentes\mecanica` (fabricadas) | Por exportar; los `.blend` pesan 79 MB, el GLB se medirá en M2.5 |
| `unicomp-comerciales` | Tablas de tornillería, rodamientos e imanes (M0.3), más `agujeros.json`; la malla la genera Core | Unos KB |
| `unicomp-materiales` | `materiales.json` (M0.2) | Unos KB |

En total: **164 componentes, 19,6 MB de GLB y 5,5 MB comprimidos**, más `catalogo.json` (0,56 MB), que se parte en un fragmento por paquete.

### 7.4 Integrado, por categorías y sin conexión

- **Instalador:** trae la versión vigente de **todos** los paquetes oficiales, extraídos y de solo lectura en `app\biblioteca\<id>\`, como la distribución completa de Rodaje trae `app\paquetes\`. Así Unicomp sale completo de GitHub y funciona sin red desde el primer minuto. Son 5,5 MB: no compensa un instalador «mínimo» sin piezas.
- **Lo que se baja:** actualizaciones por categoría, paquetes nuevos (mecánica, terceros) y los que el instalador no trae, a `%LOCALAPPDATA%\Unicomp\complementos\paquetes\<id>\`. Como en Rodaje, si un id está en varias carpetas, gana la versión mayor, y a igual versión, la instalada sobre la incluida.
- **Catálogo:** `Dathinel/unicomp-catalogo` (público, CC0) con `indice.json` e `indice.json.sig`, firmado con `firmar-indice.ps1` de Rodaje usando sus parámetros `-Clave` y `-Publica`, con **una clave propia de Unicomp** (`%USERPROFILE%\.unicomp-claves\`). Si una clave se ve comprometida, la otra app no se entera.
- **Fuentes:** `Dathinel/unicomp-biblioteca` con los generadores (`modelar_*.py`), `electrico.json`, `ajustes.json`, `comerciales.json`, `materiales.json`, el exportador y un `empaquetar.ps1` que deja un `.paquete` por categoría, byte a byte reproducible. Releases con etiqueta por paquete (`sensores-v1.3.0`); el origen permitido del índice ya admite `releases/download/<tag>/` de cualquier repositorio de Dathinel.
- **El montaje dice qué necesita:** `montaje.json` guarda `requires: [{ "package": "unicomp-sensores", "min": "1.2.0" }]`, calculado al guardar a partir de lo que usa. Guarda también una **definición de respaldo** por componente usado (pines, eléctrico, huella, caja, puertos; unos 2 KB cada uno).
- **Al abrir con un paquete que falta:** el montaje abre, simula y avisa. Las piezas sin GLB se dibujan como su caja translúcida con los pines, y el InfoBar dice «Faltan 2 paquetes: unicomp-sensores ≥ 1.2.0 · Instalar». Con red, «Instalar» los baja; sin red, todo sigue con lo instalado.
- **Actualizar** nunca cambia un montaje abierto sin avisar. Si una pieza nueva cambia sus pines, el montaje conserva su respaldo y ofrece «Actualizar U3 a la definición nueva» (un paso de deshacer).

### 7.5 Piezas del alumno y paquetes de terceros

- **«Guardar en mi biblioteca»** (sobre una pieza modelada) escribe `propios\<id>\` con:
  - `pieza.json` (el árbol);
  - la caché BREP;
  - un GLB teselado;
  - una miniatura;
  - su entrada de catálogo con `kind: "part"`.
  Aparece en «Mis piezas» sin reiniciar.
- **Convertirla en componente electrónico:** el editor de componentes permite poner pines (tipo, dirección, rol eléctrico) y puertos sobre la pieza, y elegir un modelo eléctrico de la lista.
- **«Exportar como paquete…»** arma un `.paquete` con orden y fecha fijos. El autor queda **vacío por defecto** (no se rellena con el perfil, como el cajetín) y la licencia se elige, con CC BY 4.0 por defecto. Los compañeros lo instalan con «Instalar desde archivo» o soltándolo en el catálogo: sin firma, con el aviso «origen desconocido» de Rodaje.
- **Paquetes de terceros:**
  - nunca traen código, solo GLB, JSON, PNG o `.pieza`, todo validado;
  - llevan una licencia SPDX por paquete y, si difiere, por elemento; la ficha de cada pieza la enseña;
  - sus ids de componente van con prefijo (`acme-sensores.BME680`), para no chocar con los oficiales;
  - límite de 64 MB por paquete;
  - un GLB que el lector rechace deja la pieza como caja.
- **Licencia:** CC BY 4.0 para la biblioteca oficial (D-009), con un `LICENSE` dentro de cada `.paquete` y el campo `license: "CC-BY-4.0"`, lo que cumple la casilla pendiente de `docs/legal.md`.

### 7.6 Qué cambiar antes de publicar: datos personales y marcas

Esto apareció revisando `catalogo.json` y los bytes de los GLB (las descripciones viajan en los `extras`):

| Pieza | Problema | Cambio |
|---|---|---|
| `LCD_1602_Verde`, `LCD_1602_Azul`, `LCD_1602_I2C` | La descripción, también **dentro del GLB**, lleva una ruta `D:\cosas uni\…` | Quitar la ruta en el `.blend` o en el generador |
| `Motor_DC_JGA25-370_encoder`, `Disco_encoder_JGA25`, `Disipador_TO-220_aluminio`, `LCD_1602_Azul` | «Como el del lab 2», «de la foto» | Redactar sin contexto personal |
| `E01-ML01DP5` | Rótulo **«EBYTE» modelado** en el blindaje (malla) y en la descripción, también dentro del GLB | Quitar el rótulo (blindaje liso) y dejar la designación técnica: «Módulo de radio nRF24L01+ con PA y LNA (E01-ML01DP5)» |
| `KY-024` | «Ficha de Joy-it», también dentro del GLB | «Ficha del fabricante» |
| `PCA9685`, `TB6612FNG` | «Adafruit» y «Pololu» en la descripción | Descripción genérica; la designación del chip se queda |
| `mecanica/Laptop_TUF_A15` | Nombre de modelo comercial de una marca | Renombrar `Portatil_15` y revisar que no tenga logotipos (**hecho el 17-nov**: `mecanica/control/Portatil_15`, sin el «TUF GAMING» de la tapa ni de bajo la pantalla) |
| Las 164 más las 60 de mecánica | Logotipos en serigrafías (ESP32, CI con «marca impresa») sin revisar en las 13 piezas del 15-nov | Revisión visual con las vistas PNG del índice (casilla de `legal.md`) |
| `dist\biblioteca\catalogo.anterior.json` | Copia de trabajo | No entra en ningún paquete |

**Regla nueva:** `build\revisar-biblioteca.py` corre dentro del exportador y **hace fallar la exportación** si encuentra:

- una ruta absoluta (`[A-Z]:\`, `\Users\`) en el catálogo o en los `extras` de un GLB;
- un nombre propio de `build\privado.txt`, que no se versiona;
- una marca de `build\marcas.txt` (EBYTE, Espressif, Adafruit, Pololu, Joy-it, Arduino, ASUS…) en descripciones, nombres de nodo o el texto de los objetos de texto de Blender.

Las designaciones técnicas (`E01-ML01DP5`, `TB6612FNG`, `74HC14`) se quedan, porque nombran la pieza, no al fabricante.

**Hecho el 17-nov:** la tabla de arriba entera; `revisar-biblioteca.py` sale limpio sobre las 236 piezas de `dist\biblioteca` y `build\marcas.txt` suma Songle, Mean Well, Ai-Thinker, DOIT y TowerPro. La revisión visual (rótulos, texturas y vistas) está en `legal.md`. Los arreglos de los `.blend` son `componentes\arreglos_17nov.py` de la biblioteca de origen. `exportar-biblioteca.py` deja de tener la ruta `D:\cosas uni\Modelado 3D` fija: la lee de `UNICOMP_MODELADO` o de `--origen`.

## 8. Interfaz, acabado y rendimiento

### 8.1 Cómo convive con Montaje, Esquema y Mecánica

- **Siguen siendo tres pestañas:** Montaje (Ctrl+1), Esquema (Ctrl+2) y Mecánica (Ctrl+4; Ctrl+3 es Dividido, D-015). El CAD no es una cuarta: es un **contexto de edición dentro de Mecánica**, como la edición en contexto de SolidWorks o Fusion.
  - **Ensamblaje:** el nivel de Mecánica, con las subvistas Piezas, Cargas, Esfuerzos, Planos y Fabricar.
  - **Pieza:** se entra con doble clic sobre una pieza o con «Nueva pieza». El resto del montaje se ve fantasma y el árbol pasa a ser el de operaciones.
  - **Boceto:** un subcontexto con la vista normal al plano, la rejilla y la barra de boceto.
- **Para no confundirse:**
  - una ruta arriba del lienzo, siempre visible: «Estación › Caseta › Muro largo › Boceto 3»;
  - un marco de color del acento alrededor del lienzo en Pieza y otro distinto en Boceto;
  - una barra de herramientas que cambia entera por contexto (nunca botones atenuados de otro modo);
  - Esc sube un nivel y Enter acepta.
- **Ver la electrónica dentro del CAD:** las piezas electrónicas se ven en gris y no se editan en Mecánica, pero sus puertos y agujeros se pueden elegir como referencia.
- **En la otra dirección:** «Ver en Montaje» y «Ver en Mecánica» llevan de una pieza a su gemela, y en el modo «Dividido» (Mecánica más Montaje) la selección se sincroniza.

### 8.2 Atajos (reasignables en Preferencias, con el `KeyChord` de Rodaje)

Siguen los de Fusion, que es lo que usan los estudiantes:

| Tecla | Acción | Tecla | Acción |
|---|---|---|---|
| S | Boceto nuevo en la cara o el plano elegido | E | Extruir |
| L | Línea | Mayús+E | Cortar extruyendo |
| R | Rectángulo | F | Redondeo |
| C | Circunferencia | Mayús+F | Chaflán |
| A | Arco | H | Agujero con asistente |
| P | Proyectar geometría | M | Medir |
| D | Cota | X | Construcción (en boceto) o sección (en pieza) |
| T | Recortar | J | Relación de ensamblaje |
| O | Desfase | I | Interferencias |
| Ctrl+Z / Ctrl+Y | Deshacer y rehacer (únicos para todo el montaje) | F4 | Ir al primer error del árbol |
| Espacio | Repetir la última operación | Ctrl+B | Mover la barra de retroceso |
| 1–7 del teclado numérico | Vistas normalizadas; 0 isométrica | Ctrl+Mayús+E | Explosionar o reunir |

La navegación del ratón tiene preajustes: Unicomp, el de hoy en el 3D; SolidWorks; Fusion; Blender. Hay un cubo de vistas en la esquina.

### 8.3 Preferencias (página «CAD»)

- Unidades (mm por defecto, o pulgadas) y decimales.
- Rejilla y ajuste, y si se ponen restricciones automáticas.
- Calidad de teselación: borrador para editar y fina para exportar.
- Colores de estado del boceto, que siguen el tema claro u oscuro.
- Perfiles de impresora (volumen de la cama, boquilla y holguras calibradas, §8.6) y de láser (hoja y kerf).
- Ruta de OpenSCAD.
- Hilos de regeneración.

### 8.4 Deshacer

- **Un paso por acción aceptada:** una operación, una cota editada, una relación o el asistente de la caja entero. Arrastrar en un boceto es un paso al soltar, como `CommitStimulus` hoy.
- **Coste:** la instantánea de `montaje.json` con 50 piezas y 500 operaciones ronda 0,5–1 MB (estimado: unos 1–2 KB por operación). El historial guarda diferencias por sección cuando pasa de 32 MB.
- **Las formas no se guardan en el historial:** deshacer cambia el árbol y la caché por huella (§4.7) devuelve la forma sin regenerar. La caché es un LRU de 512 MB en memoria más la del disco dentro del montaje.

### 8.5 Rendimiento (presupuesto y medida en `experimentos.md`)

| Escena | Objetivo |
|---|---|
| Arrastrar un punto en un boceto de 200 entidades | ≥ 60 fps (resolver en < 5 ms) |
| Cambiar una cota en una pieza de 40 operaciones, con la operación 10 cambiada | Vista previa en < 300 ms; regeneración completa en < 1 s, en segundo plano, sin bloquear la interfaz (la pieza parpadea en su contorno mientras tanto) |
| Abrir el montaje de referencia: 50 piezas, 500 operaciones, 20 relaciones | Primer cuadro igual que hoy (< 1 s), dibujado desde la caché `.mesh`; la regeneración completa de comprobación, en frío, en < 10 s en 4 núcleos, sin bloquear |
| Ensamblaje de 50 piezas (20 instancias iguales), con sombreado y aristas | ≥ 60 fps con instanciado; selección por un búfer de identificadores de cara |
| Resolver 20 relaciones al arrastrar una pieza | < 10 ms |
| Interferencias de 50 piezas | < 2 s (cajas primero y booleana exacta solo en los pares que se tocan) |
| Exportar el ensamblaje a STEP | < 5 s |

Las técnicas: regeneración incremental por huella, teselación en borrador al editar y fina solo al exportar, una pieza por hilo, cajas envolventes por cuerpo y la teselación guardada en el `.unicomp`.

### 8.6 Autoprueba, pruebas y calibración

- **Autoprueba** (`-Autoprueba`, de fondo, como hoy):
  - abrir la estación y crear la caja con el asistente sobre el montaje real;
  - comprobar 4 puertos (USB del NodeMCU, antena del E01, LED, pasacables del mástil) y 4 torres;
  - redondear, vaciar y exportar STL, 3MF, STEP y DXF;
  - volver a importar el STEP y comparar el volumen (± 0,1 %);
  - mover la placa 5 mm y ver que los huecos la siguen;
  - borrar un componente y ver la operación en rojo y la fabricación bloqueada;
  - deshacer todo y dejar el árbol idéntico.
  Los tiempos van a `experimentos.md`.
- **Pruebas:**
  - Core: resolvedor, nombres topológicos, expresiones, desarrollo de chapa, generador de cajas, puertos y calor;
  - `OcctKernelTests`, contra la DLL compilada, con cubo, redondeo y STEP de ida y vuelta;
  - `ManifoldTests`;
  - montaje de rendimiento sintético (50 piezas y 500 operaciones), generado por código.
- **Pruebas a mano:** puntos nuevos en `pruebas-a-mano.md` (boceto, redondeo, caja, ensamblaje, imprimir y cortar). La prueba de verdad es imprimir la caja de la estación y que cierre.
- **Calibración de impresión:** la app genera una **probeta de holguras**, un peine con ejes y agujeros de 0,1 a 0,5 mm y una rosca M6 impresa. El alumno la imprime, anota qué encaja y el perfil de la impresora guarda sus holguras reales (holgada, deslizante, apretada y a presión). Las piezas usan esas variables (`holgura_ajuste`, `holgura_apriete` y `holgura_rosca`; hecho en C7, ver la ficha).

## 9. Impresión 3D en detalle

| Función | Cómo |
|---|---|
| **Orientación** | Candidatas: las caras estables de la envolvente convexa y 26 direcciones. Puntuación: área de soporte, altura, área de contacto con la cama y **penalización por esfuerzos normales a las capas** (lee las comprobaciones: la de `diseno-mecanica.md` §5.3, «imprímala acostada»). Muestra las 3 mejores y por qué |
| **Voladizos** | Mapa de color por cara: el ángulo de la normal con −Z de construcción, a partir de 45° (ajustable). Puentes medidos (largo de lo que cuelga entre dos apoyos) |
| **Soportes** | Volumen y área estimados (columnas proyectadas desde cada triángulo en voladizo hasta la cama o la pieza), más el tiempo y el material que añaden. No se generan soportes para imprimir: eso es del laminador |
| **Imprimibilidad** | Espesor de pared mínimo (≥ 2 boquillas) por rayos interiores; detalles menores que la boquilla; islas en una capa; altura y huella frente al volumen de la impresora; malla estanca. Lo grave bloquea (no cabe, malla abierta); lo demás avisa |
| **Relleno** | Porcentaje, perímetros y patrón; afectan a la masa y a los esfuerzos (§3 de `diseno-mecanica.md`). Vista de una capa cortada con el relleno dibujado (aproximado) |
| **Tolerancias de encaje** | Operación «Holgura»: desplaza las caras elegidas con la variable de holgura del perfil. El asistente de agujeros y los ejes de rodamiento (608 con asiento H7 impreso: +0,1 a +0,2 según la calibración) la usan solos |
| **Roscas impresas** | Rosca ISO modelada con holgura radial (0,2–0,3 mm **(calibrar)**), recomendada a partir de M6. Por debajo, el asistente propone inserto térmico o tuerca cautiva |
| **Tiempo y masa** | Masa por volumen, relleno y perímetros. Tiempo estimado por caudal volumétrico más un factor de desplazamientos (±30 %, se dice así) |

## 10. Plan por rondas

Cada ronda va en su rama `cad/<ronda>`, con un commit por tarea y sus pruebas, y una revisión de bloque al cerrar. Lo mecánico (empties de puertos, revisión de marcas, tablas) se reparte con la Cuadrilla. La M0 de `diseno-mecanica.md` sigue como está.

### Dependencias y paralelismo

```text
M0 (en curso) ──► M1 ──► M2 ──► M3 ──► M4 ──► M5
C0 kernel ─┐                     ▲(M3 usa C8 para las vistas exactas)
C1 bocetos ┴─► C2 pieza ─┬─► C3 avanzadas
P0 paquetes              ├─► C4 ensamblajes
 │                       ├─► C5 lámina y chapa ─► C6 caja electrónica ◄── P1 puertos
 └─► P1 puertos          ├─► C7 impresión 3D (con M2.2)
                         └─► C8 importar y exportar
                                         todo ─► C9 acabado
```

- **En paralelo desde ya:** C0, C1, P0 y M1. No se tocan entre sí: C0 es nativo, C1 es Core puro, P0 es empaquetado y biblioteca, y M1 son datos y escritores 2D.
- **Tras C2:** C3, C4, C5, C7 y C8 van en paralelo; comparten el árbol pero tocan operaciones distintas.
- **C6** necesita C5 y P1. **C9** va al final.

### C0: kernel (1–2 semanas) — hecha el 15-nov en `cad/c0-kernel` (cifras en `experimentos.md` §11)

| # | Tarea | Terminado cuando |
|---|---|---|
| C0.1 | `build\compilar-occt.ps1` con la etiqueta fijada de OCCT 8.0.x y los toolkits de §2.3 | Compila en limpio desde `.entorno`; tamaños de cada DLL en `experimentos.md` |
| C0.2 | `unicomp_occt.dll` (primitivas, booleanas, prisma, revolución, redondeo, vaciado, teselación, STEP de lectura y escritura, propiedades) y `ISolidKernel` | `OcctKernelTests`: cubo de 10 con redondeo de 1 en una arista da 1000 − (1 − π/4)·10 = 997,854 mm³ ± 0,01 %; STEP de ida y vuelta da el mismo volumen; el exe AOT lo hace |
| C0.3 | Contención de fallos: `OSD::SetSignal`, `/EHa`, códigos de error | 1000 entradas dañadas o degeneradas: ninguna tumba el proceso |
| C0.4 | Hilos: 8 regeneraciones a la vez | 10 000 operaciones sin carrera (comparando huellas) |
| C0.5 | Manifold con `manifoldc`: unir, restar y reparar | Booleana de dos STL de las monedas, estanca |
| C0.6 | Licencias: `LICENCIAS.md`, `legal.md` y fuente correspondiente en la release; esquema AP242 confirmado o descartado | Revisado |

### C1: bocetos (2–3 semanas, Core más una interfaz mínima)

| # | Tarea | Terminado cuando |
|---|---|---|
| C1.1 | Modelo `Sketch` (entidades, restricciones, cotas con expresión) y su JSON | Ida y vuelta |
| C1.2 | Resolvedor (§3.3): LM, DogLeg, descomposición, arrastre y grados de libertad | `SketchSolverTests` en verde, con las cifras de §3.3 |
| C1.3 | Conflictos y redundancias con la lista mínima | Casos de libro |
| C1.4 | Evaluador de expresiones y variables con unidades | `ExpressionTests` (ciclos, unidades, funciones) |
| C1.5 | Contexto Boceto en la pestaña Mecánica: herramientas, restricciones automáticas, colores y atajos de §8.2 | Autoprueba: dibujar el perfil de un muro de la estación y dejarlo totalmente definido |
| C1.6 | Recortar, alargar, desfase, patrones, imagen de fondo, texto e importar DXF y SVG a boceto | `laser\hoja_1.svg` entra como boceto cerrado |

### C2: pieza paramétrica (3–4 semanas; necesita C0 y C1) — hecha el 15-nov en `cad/c2-pieza`

Hecho como se pide salvo lo que se dice aquí. El árbol vive en `montaje.json` (`Mechanics.PartDefinitions`), no en un `cad/<id>.json` aparte: así el historial único y D-001 siguen con una sola verdad; el zip solo lleva la caché (`cad/cache/<huella>.brep`, `.mesh`, `.names` y `.notes`) del cuerpo final, con la huella de la última operación de sólido: los planos, ejes, puntos y bocetos de detrás se rehacen al abrir sobre ese cuerpo, y lo restaurado se marca `FromFile` para que, en cuanto haya operaciones detrás (un patrón necesita su herramienta), se recalcule. La huella lleva `PartRegenerator.RegenVersion` (se sube con cada cambio de la lógica de regeneración o de `unicomp_occt.dll`), la API del DLL, la versión de Unicomp.Core y el id de la pieza: una caché de otra versión no casa y la pieza se regenera (D-001). Una entrada de la caché dañada en el zip se salta y el montaje abre igual. Cada instancia `Modeled` se regenera con su contexto (su `T` y su variante, D-018); las que no están abiertas también, en segundo plano, y mientras tanto se ven en gris con su última forma buena; en la escena se tiñen de rojo o ámbar según su árbol, y una operación en rojo o ámbar (o una pieza sin regenerar) **bloquea la exportación** (`FabricationExport.Blockers`). Las referencias se eligen en el inspector de una lista de caras con nombre o **con el ratón en el 3D**: cada campo de referencia tiene «Elegir en el 3D», que lanza un rayo contra el cuerpo de antes de la operación (`PartPick`: la cara que corta, o la arista o el vértice de esa cara más cercanos al clic) y guarda la consulta topológica; así se eligen aristas sueltas para redondeo y chaflán (con la cadena tangente desde ellas, «Seguir la cadena tangente»), vértices para «hasta vértice», puntos, ejes y el plano por tres puntos. Falta, para C4 (que lo necesita para las relaciones): resaltar al pasar el ratón con un búfer de identificadores de cara (§8.5) y la selección por caja. Las piezas modeladas aún no entran en la lista de materiales ni en la masa del montaje: lo lleva C7, con el volumen exacto y el material de cada instancia. La rosca modelada llegó con el barrido helicoidal de C3 (el asistente la corta en los agujeros roscados). Cifras: la caja de la autoprueba (6 operaciones) se regenera en 35 ms en frío y la vista previa de un redondeo en unos 400 ms con la app en marcha.

**Unión con M2 (15-nov, rama `union/c2-m2`).** Un solo formato: `montaje.json` sigue en la versión 4 (ninguna de las dos ramas la subió), con `mechanics.printer` (M2) y `mechanics.partDefinitions` (C2) en el mismo objeto; el `.unicomp` lleva a la vez las mallas importadas (`mecanica/<Id>.stl`) y la caché del CAD (`cad/cache/`), las dos escritas por `UnicompFile.Prepare`, que puede comprimir en otro hilo (el autoguardado de M2) y rechaza una entrada extra que pise `mecanica/`. La pestaña Mecánica calcula su panel en segundo plano (M2) y el estado de cada pieza modelada se lee antes en la interfaz, porque `PartSession` mira el montaje vivo y no la copia; `FabricationExport.Blockers` junta las dos listas (operaciones en rojo o ámbar y cada acomodo por separado). **Siguiente paso, sin hacer:** las piezas de M2 (`Imported`, impresas y comerciales) podrían ser también una `PartDefinition` de C2 (una importada como cuerpo base sobre el que cortar agujeros, una impresa modelada aquí en lugar de en OpenSCAD); no se fuerza en la unión: necesita decidir cómo conviven la malla de Manifold y el BRep de OCCT (C7, D-014 punto 2) y cómo pasan las comprobaciones FDM a leer el volumen exacto.


| # | Tarea | Terminado cuando |
|---|---|---|
| C2.1 | `PartDefinition`, árbol, barra de retroceso, suprimir y reordenar; `MechPart.Kind = Modeled` | Ida y vuelta en `montaje.json` v4 |
| C2.2 | Regeneración incremental por huella, caché en memoria y en el `.unicomp` y regeneración en segundo plano | Cambiar la operación 10 de 40 regenera 30; abrir dibuja desde la caché |
| C2.3 | Extruir y cortar (todas las condiciones de fin), revolución, planos, ejes y puntos de referencia | Pruebas por condición |
| C2.4 | Nombres topológicos (§4.3) | Los 20 casos de `TopologicalNamingTests` |
| C2.5 | Redondeo, chaflán y vaciado; agujero con asistente y `agujeros.json` con su fuente | Caja con tapa redondeada y 4 agujeros M3 avellanados |
| C2.6 | Patrones, simetría y nervios | Pruebas |
| C2.7 | Variables globales y de pieza, tabla y configuraciones | `T` del MDF cambia en cadena hasta las piezas modeladas |
| C2.8 | Medir, sección exacta y propiedades físicas | El tubo 16 × 16 da A e I de `esfuerzos.py` desde la sección exacta |
| C2.9 | Contexto Pieza: inspector de operación, vista previa en vivo, F4 y deshacer único | Autoprueba |

### C3: operaciones avanzadas (necesita C2; en paralelo con C4, C5, C7 y C8) — hecha el 15-nov en `cad/c3-avanzadas`

Barrido, recubrimiento, ángulo de salida, rosca modelada y cosmética, varios cuerpos, combinar, partir y mover cuerpo. **Terminado cuando:** un muelle por barrido helicoidal, una tobera por recubrimiento y una caja partida en dos mitades por un plano regeneran, y cada operación tiene su prueba de volumen.

Hecho así (`PartAdvanced.cs`, `unicomp_occt.dll` API 4, que en la unión con M3 pasó a la 5 al sumar `uo_hlr`; `RegenVersion` 4). **Barrido** (`sweep`): perfil de un boceto (cada región, menos sus agujeros) por una cadena de otro boceto, abierta o cerrada, o por aristas de la pieza (`pathEdges`, elegidas en el 3D); orientación que sigue la trayectoria (Frenet corregido), Frenet o binormal fija; esquinas transformadas, redondas o rectas (las tapas son las caras con las que `MakeSolid` cierra el barrido, no las más cercanas a los extremos: una esquina redonda no pasa por tapa); escala lineal hasta el final; **torsión** (`twist`, grados a lo largo del recorrido: una espina auxiliar que gira respecto a un marco sin giro propio) y **curva guía** (`guide`, un boceto, o `guideEdges`, aristas de la pieza: espina auxiliar de `MakePipeShell` que orienta el perfil, o con `guideMode: border` lo escala con su distancia a la trayectoria para que la guía vaya por su borde). El perfil no se mueve: en una trayectoria abierta `uo_sweep` empieza por el extremo más cercano, que tiene que estar en el plano del perfil («el perfil tiene que estar en el principio de la trayectoria»); en una cerrada, por el punto más cercano al centro del perfil, partiendo ahí la arista (una circunferencia tiene un solo vértice y antes el sólido salía corrido sin error). `ContactOnBorder` de OCCT no se usa: supone un perfil que va de la trayectoria a la guía y deforma uno centrado, y con proporción de largo (`CurvilinearEquivalence`) la superficie pierde un 1 % de volumen, así que la guía se corta con el plano normal. **Helicoidal** (`mode: helix`): eje, paso, vueltas o alto, a izquierdas y cónica; empieza en el centroide del perfil (su distancia al eje es el radio), una arista por vuelta y binormal en el eje, así que el barrido es un movimiento de tornillo y su volumen es exactamente el de Pappus. **Recubrimiento** (`loft`): bocetos de una región en orden (`sections`), reglado o suave, agujeros si todas las secciones tienen los mismos (emparejados de una sección a la siguiente por el centroide más cercano, no por el orden en que se dibujaron), punto al principio o al final. Lados nombrados por el tramo de la primera sección, tapas `cap-start` y `cap-end`. **Rosca** (`thread`) sobre una cara cilíndrica: exterior o interior según de qué lado está el material; métrica de la cara (la de `agujeros.json` que casa con el diámetro o con la broca), de la tabla o a mano; se rechaza la que no cabe en la cara («una M3 exterior va sobre Ø3…»). Modelada: el surco ISO 68-1 (60°, H = √3/2·P; fondo P/4 en d − 5H/4 y abierto 7P/8 en d para la exterior; P/8 y 3P/4 para la interior) por barrido helicoidal, una vuelta más allá de cada extremo libre (sale entera) y dentro en uno que no lo es; holgura radial para FDM (separa el perfil y rebaja la cresta del otro lado, §9). Cosmética: nota para el plano. Las notas de las dos vías (la operación y el asistente) llevan la designación ISO 965 de `HoleTable.ThreadDesignation`, «M10×1,5». El asistente de agujeros corta la modelada en los roscados (pasantes hasta el fondo, ciegos hasta `threadDepth` o la broca − 1,5 P) y la herramienta lleva la rosca, así que un patrón la repite. **Varios cuerpos:** un cuerpo se nombra por una de sus caras (`TopoRef.OfBody`), así que sigue siendo el mismo tras regenerar; combinar (sumar, restar o intersecar el principal con los demás, conservarlos), partir por un plano (o cara plana, con desfase) o por la superficie extendida de una cara, que manda sobre el plano (las caras del corte son `split` con `below` o `above` y, como instancia, el cuerpo de origen: partir dos cuerpos no deja dos «arriba» iguales; conservar uno de los lados) y mover, girar o copiar (la copia, `copy` #1). **Salida a los dos lados** del plano neutro (`sides: both`): la pieza se parte por él, cada mitad sale hacia su lado y se vuelven a unir. Al hacerlo salió que `uo_draft` no daba el historial de las caras inclinadas (perdían su nombre y lo de detrás quedaba en ámbar): se pregunta a `ModifiedShape`. En el inspector cada referencia con lista tiene «—», que la quita (así se vuelve a «vacío: todos» o se deja el plano de serie de «Partir» por una cara), y las de solo 3D, «Quitar lo elegido»; en «cuerpos» el desplegable suma y quita como un clic. Los cuerpos se listan solo en combinar, partir y mover, con su caja y no su volumen (integrar una rosca modelada en el hilo de la interfaz lo bloqueaba). El barrido enseña solo los campos de su modo y «Barrido» toma de perfil el boceto con un contorno cerrado y de trayectoria el de una sola cadena, sin importar en qué orden se dibujaron.

Pruebas: `OcctAdvancedApiTests` (9), `PartAdvancedTests` (18 casos) y `PartAdvancedOptionTests` (19 casos), cada operación y cada opción contra su valor analítico: muelle π r² · 2π R · n (a derechas, a izquierdas y por alto) y cónico A · (2π n R + π n² P tan α), el que llega al eje se rechaza; codo A · (largo) siguiendo la trayectoria, con Frenet y con binormal fija; toro de Pappus 2π² R r² con el perfil a 90° del vértice de la circunferencia y cuadrado cerrado con el perfil a media arista; perfil fuera del principio, rechazado; prisma torcido 90° (A · L, y a 45° llega a 5√2) y guía helicoidal; guía en el borde, tronco de cono; esquina en ángulo recto A · L y redonda A · L − solape + cuarto de cilindro, con una sola tapa de cada; tubo π (R² − r²) L; tronco por escala; media caña de un barrido de corte; cordón por una arista; troncos de cono, tobera hueca reglada y suave (= ∫ A(z) dz de sus secciones exactas, ± 0,1 %), pirámide hasta un punto al final y al principio, dos agujeros dibujados en orden contrario; dos troncos de la salida a los dos lados; M10 exterior entera, con largo 10 y desfase 5 (el surco recorre 10 − P), desde el otro extremo, a izquierdas, con holgura 0,2 y M10 × 1,25 a mano, y M10 interior del asistente (surco por vuelta integrado por Simpson, ± 0,1 %); patrón ×2 de un M10 roscado modelado (dos surcos); combinar de las tres formas; caja cerrada partida en base y tapa, conservando un lado, con desfase y al revés; partir por la superficie de un cilindro aunque haya un plano; partir dos cuerpos y mover solo una mitad; mover, girar y copiar; la caja partida reabierta desde la caché con sus dos cuerpos y sus nombres; y nombres estables al alargar la trayectoria, cambiar una sección y mover el plano de corte. Autoprueba, línea `avanzadas:` con `autoprueba-avanzadas.png` y `-3d.png`: con los botones del contexto Pieza, muelle de 6 vueltas (2046,6 mm³, igual a π r² · 2π R · n con la geometría del boceto), tobera hueca de tres secciones (reglada 7414,2 mm³, la suma de los troncos; suave 6350,5 mm³, igual a la integral de sus secciones) y caja cerrada 80 × 60 × 30 partida a 20 mm (base 19 392 y tapa 13 952 mm³, exactos), con un M3 roscado modelado ciego de 2 mm (la pared de la tapa) que quita 9,817 mm³ de broca más 0,875 de surco, los dos analíticos, y la tapa subida 15 mm con «Mover cuerpo». Regeneración en frío (caché vacía, todas las operaciones): muelle 10–17 ms, tobera 52–79 ms y caja 508–544 ms en dos corridas con otras compilaciones en marcha, casi todo en la rosca modelada (su barrido y la booleana con caras B-spline); la incremental tras «Mover cuerpo», 15–16 ms.

**Partido, para después** (cada punto es de §4.1): curvas guía en el recubrimiento (`BRepOffsetAPI_ThruSections` no admite guías; hacen falta superficies propias, de Coons o `GeomFill_Generator` por tramos, y no cabía en esta ronda: es tiempo, no un límite de OCCT) y tangencia al principio y al final del recubrimiento; salida por línea de partición sobre aristas y salida escalonada; alcance de la operación por cuerpos (hoy una extrusión suma a todos los cuerpos que toca) y la carpeta «Cuerpos» en el árbol; la rosca cosmética dibujada en el 3D (llegará con las vistas de M3, que leerán sus notas). La torsión y la guía del barrido, que aquí estaban partidas con un motivo que no era (sí salen de `MakePipeShell` con la espina auxiliar), se hicieron.

### C4: ensamblajes (necesita C2 y M1.1) — hecha el 15-nov en `cad/c4-ensamblajes`

Hecho como se pide salvo lo que se dice aquí. **Modelo** (`montaje.json` v4, sin subir la versión: las listas faltan en los archivos viejos): `Mechanics.Mates` (`Mate` con dos `MateRef`: pieza, plano, eje o punto en el marco de la pieza, radio y vector de referencia del giro; `Flip`, `Value`, `Min`, `Max`, `Params` y la unión que la propuso), `MotionStudies`, `Explode` y `FlexibleGroups`. Los `Joints` de `diseno-mecanica.md` §2.2 no se duplican: **proponen** relaciones (`MateProposals`: ranura, pegado, remache y tornillo apretado dan un bloqueo; un rodamiento, eje y asiento) y dan el eje del explosionado. **Subensamblajes:** cada `Group` es un cuerpo rígido salvo los de `FlexibleGroups` (lo de SolidWorks). **Resolvedor** (`AssemblySolver`): 6 incógnitas por cuerpo libre (giro incremental alrededor de su centro más traslación), LM con el jacobiano por diferencias centrales (no el motor de §3.3 tal cual: sus ecuaciones son de boceto; el método y las tolerancias, 1e-10 mm, sí), componentes conexas, arrastre blando seguido de una proyección sobre las relaciones, grados por cuerpo con los demás quietos y del conjunto por el rango de todo el jacobiano (QR con pivoteo), descripción del movimiento libre («1 (gira en Y)», «2 (gira en Y y se desliza en Y)») y conflictos nombrados quitando una relación cada vez. Las **mecánicas** son de velocidad, como en SolidWorks: sobre lo girado o avanzado desde el principio de cada resolución; el estudio resuelve paso a paso (subpasos de 30° como mucho); la leva es tangencia exacta de un seguidor de rodillo con una leva circular excéntrica. **Interferencias** (`Interference`): cajas, árbol de cajas propio para la distancia y, en los pares que se tocan, el común con Manifold sobre la teselación o con OCCT entre dos B-rep (`KernelBodies`); lo que se mete menos de 0,05 mm (2V/A del común) es un contacto (ajuste a presión de láser o error de 36 lados). Se comprueban a demanda (I), como en SolidWorks, y **Fabricar las comprueba él mismo** si no hay un informe de la huella de ahora (al abrir el archivo o tras cambiar algo; `FabricationExport.Write` no escribe sin él, D-015); lo que choca va a Comprobaciones en rojo y bloquea Fabricar (D-014 regla 9). Las copias de una misma pieza también se comparan entre sí. **Búfer de identificadores de cara** (§8.5): un pase sin luz a una textura BGRA (pieza en B y A, cara en R y G); resalta la cara bajo el ratón, elige por caja con Mayús (de izquierda a derecha ventana, al revés cruce) y da la cara exacta de una modelada (las caras del kernel) o la ajustada a la malla en las demás (`MeshFaces`: plano o cilindro con su eje y su radio). En el contexto Pieza, la caja elige las caras que se ven para el campo armado. **Arrastre:** arrastrar una pieza cuyo cuerpo no es fijo la mueve con el resolvedor; el vacío sigue orbitando. **Encuadre:** el 3D de Pieza y de Mecánica encuadra con el ancho y el alto del lienzo (`CaptureCamera.Fit`); antes `OrbitCamera.Frame` solo miraba el alto y cortaba la caja en el lienzo estrecho del contexto Pieza.

**Lo que encontró en la estación** (y se corrigió en su constructor, `StationMechanics`): el techo 2 se metía 3 mm en el muro y los frontones (su espesor iba hacia dentro); los pinchos del rotor salían del eje y atravesaban el tornillo, la tuerca de arriba y entre sí (ahora empiezan a r = 9); los platos no tenían los agujeros de los pinchos del abrigo; las láminas con pestañas no eran estancas (uniones en T en sus tapas: `MechanicsMesh`). Se añadió la cúpula del difusor (media pelota de Ø40) para que un tornillo más largo choque con algo real. **La versión de cartón** choca donde deja planas sus pestañas de pegar (12 pares): plegarlas en el 3D va con C5; hasta entonces lo que choca con una lámina con dobleces va en ámbar con el motivo, no en rojo (al plegar en C5 vuelve a rojo). **Sin hacer, para C9:** cubo de vistas, preajustes de ratón de otros programas; la gráfica del estudio solo dibuja una magnitud. **Copias:** una relación elegida sobre una copia (`Copies`) se aplica a la pieza principal.

**Revisión de C4 (16-nov).** Arreglado, cada cosa con su prueba (`AssemblyReviewTests` y la autoprueba «ensamblaje»):

- **Referencias (D-001):** un `MateRef` guarda la cara, no solo sus números: `Topo` (la consulta topológica de C2) en una modelada y `MeshFace` (la cara de su malla segmentada) en láminas, perfiles y comerciales. `MateRefresh` rehace Origin, Direction y Radius desde ahí en cada Refresh de la pestaña (cambiar una cota, la T o la lámina mueve la relación con la cara) y marca `Lost` si la cara ya no está: la relación queda en rojo («la cara 3 de … ya no existe»). Límite: la cara de malla va por su número; si un cambio de la lámina reordena las caras puede caer en otra del mismo tipo (pasar a una firma, como `TopoRef`, si se ve).
- **Resolvedor:** la tangente eje–plano usa el radio del eje en los dos órdenes; un cuerpo sin relaciones se traslada al arrastrarlo (no gira; como SolidWorks) y la longitud que pesa los giros cuenta el punto agarrado; un motor que gire alguna rueda más de 30° (Δ por la razón del tren) se parte en pasos dentro de `Solve`, y el estudio cuenta los subpasos con la razón; las relaciones ven las variables del montaje (§4.4) además de T y Kerf; el jacobiano se rehace por bloques (mover un cuerpo solo recalcula sus relaciones): con 20 relaciones, arrastrar pasó de 30–45 ms a 6,6 ms de mediana en Release con el equipo cargado; un motor o una gráfica sobre una pieza que falta es un aviso, no una excepción; renombrar el sensor en el circuito lo renombra en los motores.
- **Archivo:** `AssemblyJson.Read` rechaza un null en el nombre, las piezas y las caras de las relaciones, en los ids y ejes de los motores, en la gráfica y en los pasos del explosionado.
- **Caras de malla:** primero los trozos planos (con la normal de la semilla) y luego los cilindros que encajan (las normales cortan un mismo eje a la misma distancia y las facetas miden la cuerda): un plano ya no se come su redondeo y una esfera no sale cilindro; un trozo de doble curvatura que no ajusta no da referencia.
- **Interfaz:** un clic sin mover sobre una pieza que se puede arrastrar la elige (el arrastre empieza al pasar el umbral, como en Montaje); al arrastrar con el explosionado o un paso del estudio a la vista se vuelve al montaje y solo se reescriben las Poses de lo que se movió; la caja del contexto Pieza elige en un solo paso de deshacer, y en aristas y vértices los que caen dentro (ventana) o los que tocan (cruce); el búfer de ids reutiliza su textura y lee solo el píxel o la caja, con la clave de vista, proyección y escena, y no se repinta al pasar el ratón mientras se anima; el contexto Pieza vuelve a encuadrar cuando el panel estrecha el lienzo, hasta que se mueve la cámara a mano (la autoprueba mira las 8 esquinas). Añadir una relación resuelve en otro hilo; Calcular un estudio cancela el anterior y dice el paso por el que va.
- **Editores** (la C4.6 que pedía la revisión, hecha aquí): un clic en una relación abre su editor (valor, mínimo y máximo de un límite, radios de la leva, invertir y suprimir); los tipos que necesitan valores los piden antes de elegir en el 3D (un texto que no se lee se dice, no vale 0); «Motor en el 3D» crea un estudio con un motor sobre el eje elegido, y el estudio elegido se edita (rpm o sensor del circuito, pulsos por vuelta, duración y pasos) o se quita; los pasos del explosionado se ven en orden, con su distancia editable, y se suben, bajan o quitan.
- **Lo que va en ámbar y no en rojo** al comprobar interferencias (con el motivo en Comprobaciones): lo que choca con una lámina con dobleces (las pestañas planas del cartón, hasta C5), lo que se corta sin volumen medible (una malla abierta) y lo que se mete dentro de una unión declarada entre las dos piezas (`Joints`: un pegado, un remache, un tornillo apretado). **El organizador de monedas** da tres choques con volumen (`pared_cuna_der`–`lengueta`, `pared_cuna_izq`–`zapata_guia` y `t_C1-C3`–tornillo M4 × 20): su maqueta deja la tanda de impresión y la fila de comprados donde se pisan con la cuna, así que Fabricar no lo exporta hasta rehacerla (pendiente de M2; los escritores de STL y 3MF los prueba `CoinsMechanicsTests` con un informe limpio).
- **La velocidad del estudio con sensor** sale del estímulo del sensor por `hzPerUnit`, la misma entrada con la que la simulación hace pulsar su salida; `StationAssemblyTests` y la autoprueba miden los flancos de DO simulados y los pasos de imán, y coinciden. No se lee la frecuencia de vuelta de la simulación en vivo: no añadiría información y sí ruido y retraso.

**API para M3.6 (plano de conjunto)**, en `Unicomp.Core.Mechanics.ExplodedView`, que solo lee el modelo:

- `Offsets(model, steps?)`: el desplazamiento final (mm, ensamble) de cada pieza que sale, tras todos los pasos o los `steps` primeros;
- `Frames(model, t, start?)`: el marco (`Rigid`, mm) de cada pieza en el instante `t` ∈ [0, 1] de la animación (cada paso en 1/N, con arranque y frenada suaves);
- `Trails(model, centers?)`: las líneas de trayectoria (polilínea del centro de cada pieza por los pasos que la mueven), para dibujarlas a trazos;
- `Centers(model, commercials, modeled?)`: el centro de la caja de cada pieza (lo que piden `Auto` y `Trails`);
- `Auto(model, centers, spacing = 30)`: los pasos automáticos (árbol desde lo fijo por las uniones; una pestaña sale por la normal de la lámina con la ranura; de fuera adentro);
- `Radial(model, boxes, parts, spacing = 30)` (añadida al unir con M3): para lo que no tiene unión, cada grupo en bloque desde el más grande por el eje del ensamble más cercano, hasta despejar lo ya colocado. M3.6 la usa, con `Auto`, cuando el montaje no tiene pasos para el conjunto que dibuja (`ModelExplodedLayout`).

Cifras en `experimentos.md` §14 (Release, con otras compilaciones en el equipo): resolver la estación (8 relaciones, 4 cuerpos libres) con grados de libertad, 4–6 ms; arrastrar con 20 relaciones, 6–8 ms (objetivo < 10 ms; la medida queda en `AssemblyReviewTests.Twenty_mates_drag_median_is_under_10_ms_in_release`, que en Release exige 10 ms de mediana); interferencias de la estación (57 instancias, 114 pares cerca), 0,5–0,9 s (objetivo < 2 s); el estudio de 120 pasos, 0,2 s sin buscar choques y unos 8 s buscándolos en cada paso (las booleanas del rotor contra su eje; se calcula en otro hilo).

| # | Tarea | Terminado cuando |
|---|---|---|
| C4.1 | `Mates[]` y resolvedor de cuerpo rígido; grados de libertad por pieza | Pruebas: concéntrica más coincidente deja 1 grado |
| C4.2 | Relaciones mecánicas (engranaje, cremallera, tornillo, leva) y límites | Razón exacta en 360° |
| C4.3 | Arrastre y estudio de movimiento; giro conducido por las rpm simuladas | El rotor de la estación gira con el KY-024 pulsando a su frecuencia |
| C4.4 | Interferencias y holguras | La estación sin choques; un tornillo largo lo detecta |
| C4.5 | Explosionado con pasos y animación | Lo lee M3.6 |

### C5: lámina y chapa (necesita C2 y M1.2–M1.3) — hecha el 16-nov en `cad/c5-chapa`

Generador de cajas (§5.1), bisagra viva, chapa doblada con desarrollo y tabla de dobleces (§5.2). **Terminado cuando:** la caseta de la estación sale del generador con las mismas láminas que `mecanica.py` (área ± 0,5 %), cambia de MDF a cartón en cadena y su SVG pasa la regla `Slot`; un soporte de aluminio de 1 mm da el desarrollo de libro (BA con K = 0,44).

**Hecho así.** Siete operaciones del árbol de C2 (`FeatureKinds.Box`, `LivingHinge`, `BaseFlange`, `EdgeFlange`, `Hem`, `SketchBend`, `Flatten`; `src\Unicomp.Core\Cad\Sheet\`), no un asistente aparte: la caja es una operación de varios cuerpos (una lámina por cuerpo) que se sigue editando con las de siempre, y lo que se corta después llega al láser. Cada operación de lámina deja un `SheetState` (láminas con su marco 3D y su sitio en el desarrollo, dobleces, bisagras) que las demás heredan; al final `SheetFlats` saca el desarrollo de cada pieza: el contorno, analítico en la chapa o por sección exacta del sólido por el plano medio de la lámina en una caja, y los agujeros, de la sección del sólido final (`PartResult.Flats`). Una pieza de lámina no se restaura de la caché del `.unicomp` (el archivo no guarda las láminas) y su huella lleva el material de la instancia (K y radio mínimo salen de él). `FabricationExport` manda los desarrollos de las piezas modeladas `Laser` a las hojas (y las `HandCut` a las plantillas), y sus avisos a los bloqueos. El plano de una pieza de chapa pone el desarrollo en el sitio de la isométrica (`ProjectedView.Title` = «Desarrollo») y la tabla de dobleces en las notas.

- **Caja:** paredes con dedos en las esquinas (frente y fondo se quedan las filas pares, como `muro_mdf()` de `mecanica.py`), fondo con dedos (en [T, L − T] se alternan: los pares de la pared, los impares del fondo, que llegan a la cara de fuera), base con lengüetas pasantes (`len·k/(n + 1)`, como mecanica.py) o sin fondo; tapa abierta, con dedos o tejado a dos aguas (frontones en los lados cortos con una pestaña por faldón; dos techos con ranuras). Holgura de encaje en las ranuras: la regla Slot se mira en la operación (ámbar fuera de [0, 0,2]) y `SlotRule` la mira en un SVG o DXF ya cortado. Un boceto en una lámina (`TopoRef` con `role: sheet-panel`) usa los ejes de la lámina, así que los agujeros se dibujan con las cotas del desarrollo.
- **Bisagra viva:** filas cada `pitch` con cortes de `cutLength` y puentes de `gap`, escalonadas media celda, dentro del rectángulo; el sólido lleva ranuras del ancho del corte y el desarrollo, los cortes como líneas sueltas. Radio mínimo: torsión de cada lama, R ≥ min(b, T)·p / (ℓ·γ) con b = p − corte, ℓ = (largo − puente)/2 y γ admisible 1,5 % por defecto **(verificar con un ensayo, diseno-mecanica.md §5.4)**.
- **Chapa:** brida base desde un contorno cerrado (con arcos y agujeros); brida de arista sobre aristas elegidas en el 3D (la de la cara de arriba dobla hacia arriba), doblez por fuera de la arista (el borde no se recorta), largo por fuera en arista viva ((R + T)·tan(θ/2) a cualquier ángulo), por dentro o desde el doblez, retranqueos con alivio rectangular; dobladillo cerrado (R de modelado 0,05 T) o abierto; doblez sobre línea (se mueve el lado menor, o el mayor si se pide; la zona de doblez de ancho BA centrada en la línea; las bridas del lado que gira se mueven con él y las caras de la lámina partida se renombran por la lámina en que quedan) y desplegar. K y radio mínimo de `build\chapa.json`, con la fila del material de la instancia.

Pruebas (`SheetBoxTests` 9, `SheetMetalTests` 11; cinco de ellas de la revisión: agujero en el ala, misma T por la caché, brida obtusa, muesca en el borde y caja baja sin dedos): la caseta contra `estacion-referencia.json` (siete láminas, medidas a 0,01 mm, área neta ± 0,5 %, número de cortes); MDF 3 → cartón 3,3 con el SVG exportado releído y la regla Slot (14 ranuras, juego 0); holgura de 0,3 en ámbar y bloqueando; tres cajas con dedos sin volumen común entre láminas; bisagra viva (30 filas, cortes sueltos, ninguna ranura como contorno); soporte de 1 mm (63,262 mm, BA 2,262, BD 1,738, volumen exacto); U con dos alas tangentes y dobladillo; doblez sobre línea (desarrollo intacto, volumen exacto); un agujero tras la brida llega al desarrollo y otro a 2 mm del doblez bloquea; desplegar; el plano con «Desarrollo» y la tabla; K y radio mínimo de la tabla y radio menor que el mínimo en ámbar.

**Pendiente de C5** (partido, no hecho):

- Uniones de caja con tuerca cautiva en T (M3 de los comerciales) y con escuadra impresa; tapa encajada y corredera, y la tapa con bisagra viva integrada en la caja (hoy la bisagra es una operación aparte sobre cualquier lámina, sin doblarla en el 3D).
- Holgura de encaje por material en `materiales.json` (hoy es un parámetro de la caja, en expresión de T si se quiere).
- Cierre de esquina y alivio de esquina automáticos entre dos bridas vecinas; posición de la brida «material dentro» y «material fuera» (hoy, doblez por fuera); bridas sobre aristas de arco y bridas sobre las láminas de una caja.
- Cortes que cruzan una zona de doblez (no llegan al desarrollo: solo los que caen dentro de una lámina plana) y muescas o chaflanes en el borde de la chapa hechos después (bloquean Fabricar con un aviso; habría que sacar el contorno del desarrollo de la sección); el doblez sobre línea parte por un plano y rechaza la línea si ese plano cruza otra brida.
- Plano de cada lámina de una caja (hoy el plano de la caja es el del conjunto de láminas; las láminas salen al láser) y la tabla de dobleces como tabla dibujada (hoy va en las notas).
- Verificar contra la norma las filas de `build\chapa.json` que Gemini marcó «dato» (EN 485-2, DIN 6935) y el radio de la bisagra viva con un ensayo.
- Rendimiento de la caja con dedos: una caja de 120 × 80 × 60 con fondo de dedos se regenera en unos 2,8 s en la autoprueba (casi todo en el corte por plano medio de cada lámina para su desarrollo y en las booleanas de muchos dedos); cachear los desarrollos por huella cuando moleste.
- Repaso con ratón de las siete operaciones (puntos nuevos en `pruebas-a-mano.md`): la autoprueba las usa por sus botones y el inspector, no con clics en el 3D.

Autoprueba, línea `chapa:` (16-nov): caja de 120 × 80 × 60 por dentro con fondo de dedos en MDF de 3 mm (5 láminas y 5 desarrollos) pasada a cartón de 3,3 en cadena (frente de 126 a 126,6 mm, 2,8 s), y soporte de aluminio de 1 mm con brida de 25 por fuera en la arista elegida por sus caras: desarrollo 63,262 mm (33 ms); deshacer lo deja sin piezas.

### C6: caja de la electrónica (necesita C5, P1 y C2)

| # | Tarea | Terminado cuando |
|---|---|---|
| C6.1 | Lectura de puertos, fijaciones y zonas, con su respaldo inferido | Pruebas con la estación |
| C6.2 | Asistente y operaciones derivadas con `Origin` y huella del circuito | Mover la placa 5 mm mueve los huecos; borrar U1 pone en rojo y bloquea |
| C6.3 | Pasacables desde los cables del montaje | El cable del mástil sale por su prensaestopas PG7 |
| C6.4 | Calor (§6.3) con la potencia simulada | Caso de libro y la caja del monitor de estrés |
| C6.5 | Torres, ganchos y arranque de tornillo (§6.4) | Pruebas de libro |
| C6.6 | Prueba de fuego: caja impresa de la estación y del monitor de estrés | Se imprime y cierra (prueba a mano de Daniel) |

**Resultado de C6 (base)** (10-dic-2026, `codex/ucc6`; revisión en `codex/ucc6fix` sin confirmar): hechas C6.1 y C6.2; C6.3 en mínimo (`cable`/`PG7`); C6.4 como base del núcleo con el caso de libro, todavía sin llamadores en la App; torres con taladro de C6.5. El modelo cerrado usa la superficie exterior con las paredes: para un interior de 100 × 40 × 60 mm y pared de 2 mm, A_ext = 2·(0,104·0,044 + 0,104·0,064 + 0,044·0,064) = 0,028096 m²; la holgura de montaje de la tapa no se cuenta como superficie disipadora. La comprobación al unir proyectos (`ProjectMerge`) calcula el plan de la caja y señala las especificaciones inválidas como problemas de mecánica. Pendientes: el asistente en la App y su conexión al cálculo térmico de §6.3, la orden de la API de agentes, C6.4 con el montaje real del monitor de estrés (el fixture actual es sintético), ganchos y arranque de tornillo de C6.5 y C6.6 (impresión, prueba a mano de Daniel).

**Revisión de C6 unida** (10-dic, `c77f5d3`, `bc80bef`, `a2c9d31`): la caja sigue al componente al girarlo y al moverlo (mover U1 5 mm mueve el hueco 5 mm), los puertos de arriba cortan la tapa con su holgura, las torres salen del suelo y el planificador compara todas las zonas reservadas. Con rejillas, el calor resuelve paredes y tiro en paralelo, h·A·ΔT + C·ΔT^1,5 = P, por bisección: antes contaba solo el tiro y la caja del monitor (1,152 W) salía más caliente ventilada (≈5,5 K) que cerrada. Las 54 pruebas de `Enclosure` y `ProjectMerge` pasan con el kernel OCCT.

Revisión `ucc6fix`: cambios preparados para rehacer planos, distancias y bocetos desde el plan, cortar la tapa, mantener las torres en el suelo, comprobar todas las zonas reservadas, aceptar puertos dentro del grueso de la pared y tratar `components` nulo o ausente como lista vacía. `RegenVersion` sube a 7. **Validación bloqueada, no acreditada:** 0 pruebas ejecutadas, 0 compilaciones ejecutadas; advertencias sin medir. Se canceló la espera del turno al comprobar que falta `C:\Programas de uso libre\Unicomp\.entorno\dotnet\dotnet.exe` y no hay `dotnet` en PATH. Las regresiones nuevas todavía no se han observado fallar sobre la base ni pasar con los cambios. Queda ejecutar `FullyQualifiedName~Enclosure|FullyQualifiedName~Collab|FullyQualifiedName~Part|FullyQualifiedName~Cad` con `-warnaserror` y turno, y sustituir estas cifras por el resultado efectivo antes de confirmar.

### C7: impresión 3D (necesita C2 y M2.2)

Orientación, voladizos, soportes estimados, imprimibilidad, holguras, roscas impresas, probeta de calibración y 3MF con materiales (§9). **Terminado cuando:** las piezas de las monedas dan la orientación que eligió Daniel a mano (o explican por qué otra), y la probeta se imprime y calibra.

**Hecha el 16-nov en `cad/c7-impresion`** (falta la impresión real de la probeta, prueba a mano en `pruebas-a-mano.md`). Código en `src/Unicomp.Core/Printing` (`BuildAnalysis`, `ConvexHull`, `AutoOrient`, `Printability`, `OverhangMap`, `CalibrationCoupon`), la operación `clearance` en `PartClearance.cs` y la sección Impresión 3D de Mecánica. Decisiones: el análisis va por columnas verticales (rasterizar la malla girada, 25 000 columnas en la huella, 6000 para puntuar todas las candidatas y fino para las diez mejores); un voladizo no pide soporte si es un puente horizontal apoyado a los dos lados y más corto que `MaxBridge`, o si está a menos de `ShortOverhang` de su apoyo (la convención de las monedas: «zonas de menos de 5 mm»; un agujero horizontal de Ø10 sale sin soporte); un mínimo local de la malla con material encima es una isla; el soporte se estima con un 25 % del volumen de las columnas (±50 %). La puntuación (menos es mejor) pesa 6 el volumen de soporte relativo, 1,5 sus marcas, 0,15 cada isla, 0,25 la altura relativa, −0,5 el área en la cama, 1 el vuelco y 1 cada comprobación cuyo eje (viga, voladizo, columna o corte de malla) va a lo largo de la construcción, por su utilización; los pesos se ajustaron con las monedas. **Cifras:** 216 de 234 piezas de las monedas como las orientó Daniel (las 18 otras lo explican: placas de pie, un remache que sale 5,1 mm, cajas del carro que piden 1,6 cm³), 35 s las 234 (0,15 s por pieza); la probeta se regenera en ~8 s (sus cuatro roscas modeladas); 2356 pruebas (1922 Core + 434 App). Las holguras son variables reservadas (D-018) de `mechanics.printer`, que guarda la calibración como parámetros del constructor (un montaje anterior toma los de partida). **Pendiente:** la vista de una capa cortada con el relleno dibujado (§9, «Relleno»); detalles menores que la boquilla y huecos se miden por rayos desde el centro de cada triángulo (hasta 20 000), no por un mapa de espesores; la calibración se guarda por montaje, no en una libreta de impresoras de la PC; el texto en relieve con los valores en la probeta (no hay texto en el CAD todavía: la guía cuenta las zonas desde la marca de la esquina); abrir el 3MF en PrusaSlicer y Orca para ver los ajustes por objeto (prueba a mano). **Revisión (16-nov):** arreglados la Holgura en caras cilíndricas (largo por sus aristas; un redondeo convexo se rechaza), la teselación fina en los STL y 3MF de las modeladas, la malla vacía, la rosca con holgura 0 y la captura del mapa (desde abajo de la dirección de impresión). Quedan: el asistente de agujeros no tiene asiento de rodamiento ni ajuste a presión que use `holgura_apriete` solo (se hace con Holgura); una rosca suelta en «auto» no avisa por debajo de M6 (su métrica sale de la cara al regenerar); la Holgura en un trozo cóncavo de cilindro (redondeo interior) deja una astilla de δ en las caras vecinas; el número de «voladizos cortos» cuenta zonas sueltas (en una rosca modelada, cientos) y la probeta avisa de 18,7 mm² de pared de 0,01 mm (aristas vivas; sin localizar, probablemente el arranque de los surcos de rosca).

### C8: importar y exportar (necesita C0; C8.3 necesita C2) — hecha el 16-nov en `cad/c8-intercambio` (C8.3 en M3)

| # | Tarea | Terminado cuando |
|---|---|---|
| C8.1 | STEP de entrada con ensamblaje, nombres y colores | Un NEMA 17 de fabricante entra como subensamble |
| C8.2 | STEP de salida AP214 (o AP242) | Reabre en FreeCAD (prueba a mano) con nombres y colores |
| C8.3 | Vistas exactas por `HLRBRep` para M3 | Sustituye a M3.3 en las piezas modeladas. **Hecho en M3** (`uo_hlr`, API 3 en su rama y 5 tras unir con C3): rectas, arcos y circunferencias exactos, ocultas a trazos, sin aristas tangentes |
| C8.4 | OBJ, y `.scad` por OpenSCAD externo con sus variables | Una pieza de las monedas cambia de medida desde el inspector |

Hecho así (`unicomp_occt.dll` **API 6**: `uo_xdoc_*` sobre el XCAF de OCCT —`STEPCAFControl_Reader`/`Writer`, documento en mm, colores en el valor del archivo sin gamma, `XCAFDoc_MaterialTool`— y `uo_make_mesh_shape`, malla a sólido facetado con aristas compartidas o a cara teselada; los toolkits `TKCDF`, `TKLCAF`, `TKCAF` y `TKXCAF` se enlazan ahora en el envoltorio; `StepExchange`, `PartImported`, `ObjFile`, `OpenScad` en Core; `MechanicsView.Exchange` y `MainWindow.Exchange` en la App). **Entrada:** el árbol del STEP se lee en nodos (padre antes que hijos, prototipo compartido por las instancias de la misma pieza, color de instancia o de pieza, colores de cara heredados de su sólido o cáscara) y se aplana en un grupo de `Mechanics` (un subensamblaje rígido, como inserta SolidWorks un STEP); cada pieza distinta es una `PartDefinition` (proceso comprado, `Appearance` con su color) cuya primera operación es `imported` (`file`, `sha` para la huella, `faceColors` agrupados por color y rangos, `material` y `density` del archivo, `source`) y una `MechPart` con `Quantity` y `Copies`; la Pose sale de la ubicación con Pose = C·L·C⁻¹ (C: z arriba → y arriba). Las caras del cuerpo importado se llaman `F1:face:<n>` por su orden en el BREP, que no cambia, y `PartRegenerator.FaceColors` sigue su color a través de lo que se haga detrás. Los cuerpos y las fuentes de OpenSCAD van en `MechanicsModel.Files` (fuera del JSON, como `Meshes`: uno para todo el historial, se guardan solo los usados, `cad/importado/` y `mecanica/scad/`), y `PartContext.Files` los lleva copiados a la regeneración de otro hilo. **Salida:** un nodo por grupo y uno por instancia, la misma forma para la misma pieza; las modeladas con el cuerpo de su resultado copiado bajo el candado de su pieza, las demás con la malla del visor soldada a 0,1 µm. **No hecho, a `pendientes`:** colores y materiales por instancia distinta de una misma pieza (se toma el de la primera), las uniones y relaciones del STEP (no las trae AP214), la electrónica del circuito en el STEP de salida (sus GLB irían como mallas), capas y PMI de AP242, un STEP en pulgadas probado con un archivo real, y barra de progreso para OpenSCAD (tarda lo que tarde; no se puede cancelar desde la interfaz).

Pruebas (2455 en total: 2019 Core + 436 App): `OcctExchangeApiTests` (7), `StepExchangeTests` (12), `OpenScadTests` (6, con `tests\Unicomp.FakeOpenScad`; la del chasis de las monedas usa el OpenSCAD real si está), `ScadCustomizerTests`, `ObjFileTests` y `FaceColorMapTests` (casos de libro, de Codex). Cifras de la autoprueba (Release AOT, con otras compilaciones en el equipo): el NEMA 17 de prueba (5 piezas, 2 subensamblajes) se lee e importa en 88 ms; STEP AP214 y AP242 del conjunto, 149 KB en 31–32 ms cada uno; el OpenSCAD falso cambia el ancho de 20 a 30 mm y Ctrl+Z lo devuelve.

Revisión (16-nov, misma rama): 14 hallazgos entre el revisor y Gemini; arreglados la fuga del documento XCAF si OCCT lanza al leer (nativo recompilado, sigue en API 6), la rigidez por R·Rᵀ = I y no solo por el determinante, la raíz con ubicación (se rechaza), los triángulos aplastados al soldar, el OBJ sin normales o con normales nulas, el prefijo de la carpeta temporal de OpenSCAD, el `.stl` entre las fuentes de un `.scad` que se leía como malla al abrir, y la prueba del chasis que pasaba en verde sin el proyecto. Descartados tras comprobarlo: la unidad del STEP (OCCT la pasa a la del documento, mm: `StepEnMetros_EntraPasadoAMm`) y la transformación de normales del OBJ. Quedan a `pendientes`: validar el sólido facetado de una malla no variedad antes de escribirlo, una sola copia del cuerpo por definición al exportar (hoy una por instancia de `MechPart`), una sola malla por comercial repetido, las etiquetas de las listas numéricas del Customizer (`[10:Pequeño]` enseña solo 10) y borrar la carpeta temporal si OpenSCAD queda bloqueado al matarlo. Pruebas: 2462 (2026 Core + 436 App).

### P0: paquetes (en paralelo desde ya; no toca el CAD)

| # | Tarea | Terminado cuando |
|---|---|---|
| P0.1 | `ItemKind.Other` en `Rodaje.Packages` (commit en Rodaje con su prueba) y subida del submódulo | Rodaje sigue en verde; Unicomp lee `component` |
| P0.2 | `LibrarySet` en Core: raíces (incluida, instalada y propia), fusión de fragmentos de catálogo, prioridad por versión y `Source` por componente | Pruebas con dos versiones del mismo paquete |
| P0.3 | `empaquetar.ps1` por categoría y `revisar-biblioteca.py` (§7.6), con la ruta de origen parametrizada | Ocho `.paquete` reproducibles; la revisión falla con la ruta de las LCD hasta corregirla |
| P0.4 | Corregir las piezas de §7.6 en Blender (Cuadrilla) y la revisión visual de logotipos | La revisión en verde |
| P0.5 | `requires` y definiciones de respaldo en `montaje.json`; abrir con un paquete que falta | La estación abre sin `unicomp-sensores` y simula |
| P0.6 | Página Complementos (de Rodaje, con su patrón), clave propia e índice firmado en `Dathinel/unicomp-catalogo` | Pruebas con el servidor local de Rodaje; la de red con `Categoria=Red` |
| P0.7 | «Guardar en mi biblioteca» y «Exportar como paquete» | Ida y vuelta entre dos carpetas de datos |
| P0.8 | Instalador con todos los paquetes oficiales en `app\biblioteca` | Instalación sin red en una máquina limpia |

### P1: puertos en el catálogo (en paralelo con C1–C5; necesita P0.3)

`ports`, `mountingHoles` y `keepouts` en el catálogo v3 y en el exportador; empties en Blender empezando por las 13 piezas de la estación, la perfboard y las del monitor de estrés. **Terminado cuando:** `CatalogJsonTests` comprueba que cada `usb-*` coincide con su pin `Usb`.

### Resultado de P0 y P1 (23-nov-2026, `codex/ucp0`)

Implementación local para revisión de Claude, sin commits, publicación ni claves reales. Se usó `UNICOMP_MODELADO=D:\cosas uni\Modelado 3D\componentes`, el SDK y NuGet de `UNICOMP_ENTORNO=D:\Proyectos\Programas de uso libre\Unicomp\.entorno` y TEMP/TMP en `D:\tmp-integracion\codex-p0`. No se abrió ninguna ventana de la app ni de Blender.

| Tarea | Entrega y evidencia | Pendiente |
|---|---|---|
| P0.1 | `ItemKind.Other`, `OtherKind` y `ReadOptions.ExtraKinds` en Rodaje; las opciones llegan al lector, escáner e instalador. Los tipos no declarados conservan el comportamiento anterior. La prueba de `component` falló antes de implementarlo; también se comprueba que no elude las rutas seguras. | Claude debe revisar y trasladar los cambios sin commit de `externo/rodaje` al repositorio de Rodaje. |
| P0.2 | `LibrarySet` combina incluida, instalada y propia por versión; empate instalada/incluida a favor de instalada. Conserva paquete, versión, licencia y origen por definición. Valida prefijos, rutas y GLB; un GLB ilegible deja la caja. Las tablas mecánicas se buscan también en el paquete seleccionado. | Ninguno para esta ronda. |
| P0.3 | `empaquetar.ps1`/`.py` genera ocho `.paquete` y sus carpetas extraídas en `dist/paquetes/biblioteca`. Incluye `LICENSE`, excluye `catalogo.anterior.json`, orden y fechas fijos. Origen y versión parametrizados. La prueba siembra una ruta privada dentro del GLB de una LCD: la revisión falla y pasa al quitarla. | Ninguno para esta ronda. |
| P0.4 | Exportación completa en Blender 5.1 por consola; `revisar-biblioteca.py` comprueba catálogo y GLB, y ahora rechaza también un GLB dañado. Se aprovechan las correcciones de origen del 17-nov, ya documentadas en §7.6. | Revisión visual de rótulos, texturas y logotipos en las vistas de las 246 piezas. No se guardó ni modificó ningún `.blend`: el origen es de solo lectura. |
| P0.5 | El montaje guarda `requires` y definiciones usadas sin rutas de GLB. Se restauran antes de descartar ids desconocidos. La estación con KY-024 se abre sin `unicomp-sensores` y conserva las tensiones de alimentación, NTC, LDR, Hall y salida digital. La app ofrece «Instalar» y representa el respaldo como caja translúcida con pines. Actualizar una instancia conserva las vecinas y permite deshacer/rehacer. | Repaso visual de los avisos, cajas y acción de actualización; no se ejecutó la app con ventana. |
| P0.6 | Página Complementos: listar, instalar archivo con aviso de origen, consultar índice firmado, instalar/actualizar, desinstalar y exportar propios. Usa el descargador y la instalación atómica de Rodaje; valida contenido antes de sustituir la versión anterior. Prueba `Categoria=Red` contra `Rodaje.TestServer` en loopback, con clave efímera generada y destruida dentro de la prueba; firma inválida no descarga el paquete. | Daniel decide repositorio, clave y publicación oficiales. Sin `UNICOMP_CATALOGO_CLAVE_PUBLICA` la app informa que el catálogo oficial no está configurado; la instalación local sigue disponible. No se contactó con GitHub. |
| P0.7 | «Guardar en mi biblioteca»: árbol en `pieza.json`, BREP, adjuntos BREP de operaciones importadas, GLB, miniatura aislada y catálogo. Autor vacío; licencia elegible (CC BY 4.0 inicial). Aparece en Mis piezas; Complementos exporta con orden y fecha fijos. Prueba de ida y vuelta entre dos raíces e igualdad de dos exportaciones. | Repaso de la interacción con ventana; la persistencia e instalación se prueban sin interfaz. |
| P0.8 | La publicación local ejecuta el empaquetador y el proyecto copia los paquetes extraídos a `biblioteca/<id>` junto al ejecutable. La prueba carga las 246 definiciones desde los ocho paquetes sin catálogo monolítico. | Instalación y primer arranque sin red en máquina limpia. No se creó ni publicó un instalador ni se ejecutó una publicación AOT. |
| P1 | Catálogo v3 y serialización del montaje conservan `ports`, `mountingHoles` y `keepouts`. El exportador lee empties medidos y crea `puerto_`, `fijacion_` y `zona_` en memoria para el GLB. `CatalogJsonTests` comprueba posición y dirección de cada `usb-*` frente a su pin `Usb`. | Las cotas deducidas de pines, anclas o cajas llevan `inferred: true`; requieren medición antes de fabricar. Las fuentes `.blend` quedan intactas por la restricción de solo lectura. |

`INDICE.json.bak-p0` se creó junto al índice antes de la primera modificación. La comparación recursiva contra ese respaldo conserva todos los campos originales; solo se añadieron interfaces en los detalles de las colecciones. Los puertos USB se apoyan en pines existentes o en el ancla USB (con pin añadido al catálogo exportado), sin cambiar los pines originales del índice.

La exportación final trae **246 piezas, 53 puertos (15 USB), 46 fijaciones y 5 zonas reservadas**. Se verificaron también esos 104 empties dentro de los GLB. Los ocho paquetes suman **7.507.395 bytes**: básicos 91 piezas, sensores 31, módulos 9, actuadores 11, drivers 10, micros 12, alimentación 14 y mecánica 68. Dos ejecuciones consecutivas dieron los mismos SHA-256; cada archivo extraído coincide byte a byte con el archivo correspondiente del ZIP y no hay archivos adicionales. La compilación copió a la carpeta del ejecutable **273 archivos idénticos** de esos ocho paquetes, sin catálogo monolítico. Evidencia local: `dist/p0-reproducibilidad.log`, `dist/p0-sha256.json` y `dist/p0-distribucion.log`.

Validación de Core: **87 pruebas filtradas, todas superadas, ninguna omitida**. Incluye una placa CAD real de 20 × 10 × 3 mm: después de guardar, exportar e instalar en otra raíz, el árbol regenera 600 mm³ y el BREP conserva ese volumen. Rodaje: **132 pruebas filtradas, todas superadas**; la regresión adicional de recuperación tras un apagón se observó fallar antes de propagar las opciones del lector a la recuperación. App: **50 pruebas filtradas superadas**, incluidas categorías, atajos y lectura de tablas mecánicas desde paquetes. Python: **13 pruebas superadas**. La compilación de `Unicomp.App` terminó con **cero advertencias y cero errores**, con `-warnaserror`.

Reproducir la validación sin descargas, desde la raíz del worktree:

```powershell
$env:TEMP = 'D:\tmp-integracion\codex-p0'; $env:TMP = $env:TEMP
python -m unittest discover -s build -p 'pruebas_*.py'
build\empaquetar.ps1
build\probar-p0.ps1 -Filtro 'FullyQualifiedName~LibrarySetTests|FullyQualifiedName~CatalogJsonTests|FullyQualifiedName~ComponentPackageTests|FullyQualifiedName~UnicompFileTests|FullyQualifiedName~CircuitViewsTests'
build\probar-p0.ps1 -Proyecto externo\rodaje\tests\Rodaje.Packages.Tests\Rodaje.Packages.Tests.csproj -Filtro 'FullyQualifiedName~ExtraKindsTests|FullyQualifiedName~ManifestReaderTests|FullyQualifiedName~PackageLibraryTests|FullyQualifiedName~PackageInstallerTests|FullyQualifiedName~SignedIndexTests|FullyQualifiedName~GitHubReleaseDownloaderTests'
build\probar-p0.ps1 -Proyecto tests\Unicomp.App.Tests\Unicomp.App.Tests.csproj -Filtro 'FullyQualifiedName~CatalogSectionsTests|FullyQualifiedName~ShortcutCatalogTests|FullyQualifiedName~MechanicsPanelTests'
build\probar-p0.ps1 -Proyecto src\Unicomp.App\Unicomp.App.csproj -Compilar
```

`probar-p0.ps1` fija `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, `-warnaserror`, desactiva la auditoría NuGet por red y usa únicamente el almacén local. No se ejecutó la suite .NET completa ni la autoprueba. Los registros de esta ronda están en `dist/p0-*.log` (productos locales, no versionados).

#### Corrección de los nueve hallazgos de P0/P1 (23-nov-2026)

Esta revisión sustituye la evidencia de reproducibilidad anterior. Trabajo local en `codex/ucp0`, sin commit, cambio de rama ni publicación. `UNICOMP_ENTORNO` apunta a `.entorno` de este worktree; TEMP/TMP, a `D:\tmp-integracion\codex-p0`; dos procesadores y `-m:2`. No se modificó la biblioteca de Daniel ni se abrió ninguna aplicación con interfaz.

| Hallazgo | Corrección | Regresión observada antes de corregir |
|---|---|---|
| 1. GLB cíclico cierra la app | Validación iterativa de toda la jerarquía, incluso nodos fuera de escena: ciclos, padres/hijos repetidos y límite de 128 niveles. Se validan vectores, materiales, índices, atributos, rangos de buffers y presupuesto de geometría antes de entregarla al renderizador. Instalación inválida rechazada antes del intercambio. | `H1_*`: se aceptaban ciclos directos e indirectos, profundidad 1024, rotación corta, color vacío, hijos repetidos y extras de tipo incorrecto; el paquete cíclico sustituía el anterior. |
| 2. GLB dañado aborta la biblioteca | La carga captura `InvalidDataException` por modelo, conserva la definición con `File = null` y añade un aviso en español que identifica la pieza y la caja. Los errores de catálogo se contienen por paquete. El refresco muestra los avisos. | `H2_Glb_danado_deja_caja_y_aviso_sin_perder_la_biblioteca`: el GLB truncado propagaba `InvalidDataException`. |
| 3. Refrescar rompe rehacer/versiones | La restauración incorpora las definiciones de la instantánea al catálogo activo y sincroniza el editor y el simulador. Si las definiciones no cambian se conserva el catálogo, evitando reinicios de simulación innecesarios. | `H3_Restaurar_despues_de_refrescar_recupera_definiciones`, tanto rehacer como `RestoreAll`: la definición revisionada desaparecía tras el refresco. |
| 4. Catálogos que rompen la interfaz | Campos obligatorios, nulabilidad, enumeraciones, pines, huellas, dimensiones, parámetros eléctricos y datos opcionales se validan antes del uso. La instalación convierte el error de JSON en un error de paquete en español y conserva el paquete anterior. El lector existente de manifiestos se comprueba también con entradas malformadas. | `H4_Catalogo_inseguro_no_sustituye_paquete_anterior`: nombres/categorías/prefijos nulos, huella sin pines, dimensiones incompletas y resistencia sin pines se aceptaban; un pin nulo escapaba como `JsonException`. |
| 5. SPDT cambia de comportamiento | La selección del conmutador resuelve `Source.Component`, conservado al actualizar, antes del ID de la revisión. | `H5_Spdt_actualizado_conserva_modelo_conmutador`: con el catálogo real producía `Switch` en lugar de `ChangeoverSwitch`. |
| 6. Instalación interrumpida | Recuperación antes del escaneo. Rodaje ejecuta también `ValidateContent` al decidir si una instalación está completa; un manifiesto válido con catálogo dañado no permite descartar la versión buena. | `LibraryRecoveryTests.H6_*`: falta de recuperación y pérdida de la versión anterior. Las pruebas definitivas usan `.anterior-0123456789ab-mi-pieza`; ambas se ejecutaron en rojo contra los binarios previos conservados en `dist/revision-baseline`. |
| 7. Geometría sustituida sin pedirlo | Se conserva SHA-256 del GLB validado. Para reutilizarlo deben coincidir huella, definición, identidad del componente y versión; el origen incluida/instalada puede cambiar. Sin evidencia suficiente se conserva la definición y se usa la caja. | `H7_Otra_version_no_presta_su_geometria`, con y sin pines: se reutilizaba `nueva.glb`. Se comprueba además reutilización idéntica y rechazo de cambios de GLB o dimensiones con igual versión. |
| 8. Pieza propia pierde contexto | Se exporta la misma instantánea de pieza/contexto usada al regenerar: variables globales, instancia con espesor/material/configuración, kerf, impresora y adjuntos BREP. | `H8_Pieza_exportada_regenera_con_variables_espesor_y_configuracion`: `pieza.json` no contenía la variable global. La comprobación regenera el árbol instalado con OCCT y compara el volumen. |
| 9. Evidencia desactualizada | Dos empaquetados del contenido definitivo y comprobación de cada entrada ZIP contra ambas carpetas extraídas. La prueba genera además dos juegos nuevos a partir de la biblioteca real. | `test_h9_evidencia_real_coincide_con_entrada_definitiva`: diferencia de alimentación reproducida antes de regenerar. |

Pruebas nuevas en `tests/Unicomp.Core.Tests/LibraryReviewTests.cs`, `LibraryRecoveryTests.cs` y `build/pruebas_paquetes.py`. Registros de fallo previo: `dist/revision-p0-rojo.log`, `revision-p0-rojo-extra.log`, `revision-p0-recuperacion-rojo.log` y `revision-p0-h9-rojo.log`. Las primeras muestras del SPDT y del nombre temporal de recuperación se corrigieron y se repitieron contra el código previo; los fallos de esas muestras iniciales no se cuentan como evidencia del arreglo. No se ejecutó un recorrido recursivo del GLB cíclico para provocar un cierre: se comprobó su rechazo en la frontera de lectura.

Los ocho archivos contienen **246 piezas y 273 entradas**, **7.507.395 bytes** en total. Cada archivo del ZIP coincide con su copia extraída, sin entradas adicionales. Huellas de ambos juegos, calculadas de nuevo sobre el contenido final:

| Paquete | SHA-256 |
|---|---|
| actuadores | `ee7c0317c24ef28d90effa16c61eadc7846272905e15d4924cf63cc7a7bc496b` |
| alimentación | `7714b45da5e638857058493ff0161ce6850af57df2f45a8b8d86e2e6d36896e7` |
| básicos | `7943f57526f6f79b858f496149695a78abba3447a0570ab2323841f47ea025a4` |
| drivers | `bbad26a5b93ad4f48aec4d4475a95d83e7be95f1bdc26160e0c18ff843af7b95` |
| mecánica | `dd450dcb48ce9468b7d991c6d57b6af15fa73400aba4060cf9600af771f884ad` |
| micros | `125f848939a59a8681a3759ce630347aa18ab23144466b04436b852049c2423f` |
| módulos | `8c389c0ef2799739b4eed6ebab0dd8f9dad964040c5055f4a06e748002288dd7` |
| sensores | `4c3e3d1e54c7b4ba0a9afc8c5316396f46126e9032d5b13b42ee2c6d58388b1b` |

Evidencia actual: `dist/revision-p0-sha256.json`, `revision-p0-paquetes.log` y `revision-p0-h9-verde.log`. La entrada `dist/biblioteca/catalogo.json` tiene SHA-256 `1b29c3b34b4e816ded3c0730e0b280209a03dbfb4571a4f1d9e72caa274ba8e0`. Los registros `dist/p0-*` anteriores son históricos y no acreditan por sí solos esta revisión. Los cambios del submódulo están sin commit en `externo/rodaje/src/Rodaje.Packages/PackageInstaller.cs` y requieren la revisión de Claude junto con los cambios de Unicomp.

Compatibilidad: un respaldo antiguo sin huella del GLB conserva su definición y se muestra como caja, porque no permite acreditar que la geometría instalada sea la original. Un modelo rechazado al instalar no sustituye el paquete anterior; si se daña después, la carga lo degrada a caja y avisa. Los catálogos o manifiestos que no permiten construir definiciones válidas se rechazan o se omiten con aviso por paquete; los montajes conservan sus definiciones de respaldo.

Validación de esta revisión: **157 pruebas Core, 51 App, 103 Rodaje y 2 Python, todas superadas; ninguna omitida**. Core incluye 33 casos de las dos clases nuevas. El SPDT actualizado conmuta tres veces con corriente de 15–15,2 mA por la salida elegida y menos de 0,1 µA por la otra, sin rearmar el simulador. La pieza paramétrica instalada regenera **5.106 mm³**, iguales al original. Los 246 componentes oficiales cargan sin avisos. Registros: `dist/revision-p0-verde.log`, `revision-p0-app.log`, `revision-p0-rodaje.log` y `revision-p0-h9-verde.log`. **Compilación final de App correcta: 0 advertencias y 0 errores**, con `-warnaserror`, en `dist/revision-p0-build.log`. `git diff --check` pasa en el worktree y en Rodaje. No se ejecutaron la suite completa, la app con interfaz, Native AOT ni una instalación en máquina limpia.

Archivos de entrega (17 de Unicomp y uno dentro de Rodaje; productos de compilación y evidencia en `dist` aparte):

- `src/Unicomp.Core/Catalog/`: `CatalogJson.cs`, `ComponentDefinition.cs`, `LibraryPackages.cs`, `LibrarySet.cs`, `OwnParts.cs`.
- `src/Unicomp.Core/Geometry/GlbReader.cs`, `Editor/EditorSession.cs`, `Serialization/AssemblyLibrary.cs`, `Sync/CircuitAnalysis.cs`, `Sync/CircuitViews.cs`.
- `src/Unicomp.App/Shell/MainWindow.Library.cs` y `MainWindow.xaml.cs`.
- `tests/Unicomp.Core.Tests/LibraryReviewTests.cs` y `LibraryRecoveryTests.cs`.
- `build/probar-p0.ps1`, `build/pruebas_paquetes.py` y este `docs/diseno-cad.md`.
- Submódulo: `externo/rodaje/src/Rodaje.Packages/PackageInstaller.cs`, sin commit.

Comandos de esta revisión, desde el worktree y uno a la vez:

```powershell
build\probar-p0.ps1 -Filtro 'FullyQualifiedName~LibraryReviewTests|FullyQualifiedName~LibraryRecoveryTests|FullyQualifiedName~LibrarySetTests|FullyQualifiedName~GlbReaderTests|FullyQualifiedName~CatalogJsonTests|FullyQualifiedName~ElectricalModelRegressionTests|FullyQualifiedName~CircuitViewsTests|FullyQualifiedName~RestoreTests|FullyQualifiedName~InteractionTests'
build\probar-p0.ps1 -Proyecto tests\Unicomp.App.Tests\Unicomp.App.Tests.csproj -Filtro 'FullyQualifiedName~CatalogSectionsTests|FullyQualifiedName~MechanicsPanelTests|FullyQualifiedName~ThumbnailCacheTests|FullyQualifiedName~DocumentSessionTests'
build\probar-p0.ps1 -Proyecto externo\rodaje\tests\Rodaje.Packages.Tests\Rodaje.Packages.Tests.csproj -Filtro 'FullyQualifiedName~ExtraKindsTests|FullyQualifiedName~ManifestReaderTests|FullyQualifiedName~PackageLibraryTests|FullyQualifiedName~PackageInstallerTests'
build\probar-p0.ps1 -Proyecto src\Unicomp.App\Unicomp.App.csproj -Compilar
$env:TEMP = 'D:\tmp-integracion\codex-p0'; $env:TMP = $env:TEMP
python build/empaquetar.py --salida dist/paquetes
python build/empaquetar.py --salida dist/paquetes-repeticion
python -m unittest build.pruebas_paquetes
```

#### Corrección de la revisión de `93bd8e0` (23-nov-2026)

Encargo `codex-ucrevp0c-20261123-173520`: cuatro hallazgos corregidos en el mismo worktree `codex/ucp0`, sobre `93bd8e0` y Rodaje `00e72c8`. Cambios sin commit, push, merge, rebase ni cambio de rama. Entorno local `.entorno`, `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, `-warnaserror` y TEMP/TMP en `D:\tmp-integracion\codex-p0`. No se abrió ninguna interfaz.

| Hallazgo | Corrección | Prueba y fallo observado antes |
|---|---|---|
| 1. Alta: restaurar solo el circuito pierde sus definiciones | La sección `circuito` incluye ahora `definitions` y `requires`. Se conservan las demás secciones del montaje. | `R1_Restaurar_solo_circuito_recupera_definiciones_requisitos_y_permite_guardar`: `KeyNotFoundException` al recuperar la definición revisionada. Comprueba también requisitos, conservación del kerf actual, esquema, serialización/reapertura y deshacer/rehacer. |
| 2. Media: Equipo deja editor y simulador desincronizados | El manejador usa `VersionRestore.Apply`, extraído de su bloque original. Sincroniza mediante `ViewsChanged` después de restaurar y después de deshacer una restauración fallida, antes del guardado posterior. | `R2_Equipo_restaura_editor_simulacion_y_guardado_sin_ayuda_externa`, versión completa y circuito: la definición de R1 era `null`. La prueba usa la misma función que Equipo y comprueba 5 mA con la definición recuperada de 1 kΩ, guardado/reapertura y 15,15 mA al deshacer a 330 Ω. Otra prueba provoca un fallo del aviso de código y comprueba la reversión de montaje, definición, corriente y código. |
| 3. Media: puentes H actualizados pierden el modelo eléctrico | `HBridgeFor` resuelve `Source.Component` antes del ID revisionado. El repaso encontró además `NodeMCU_32S`: `Esp32Pins.IsEsp32` aplica la misma resolución. | `R3_Puente_actualizado_conserva_ambos_canales_y_direcciones`: modelo nulo para L293D, L298N y TB6612FNG; después exige corriente de 27–37 mA en ambos canales y sentidos. `R3_Todos_los_modelos_especiales_*` compara tipo y terminales de los 23 componentes con `electrical.behavior` y comprueba las fábricas integradas del registro de dispositivos. `R3_Micros_*` observó familia nula tras revisar el NodeMCU y comprueba familia y modelo de pines de los micros reconocidos. El SPDT conserva su prueba `H5_*`. |
| 4. Media: recuperación elimina un respaldo con GLB dañado | Rodaje valida estrictamente el contenido del destino nuevo. Para recuperar el respaldo anterior exige manifiesto, identidad y archivos declarados, sin someterlo al validador de una instalación nueva; la carga normal degrada el GLB a caja y avisa. | `R4_Recupera_respaldo_con_GLB_danado_si_destino_falta_o_esta_danado`, destino ausente y catálogo nuevo dañado: la biblioteca quedaba vacía. Comprueba conservación byte a byte del catálogo anterior, caja y aviso, limpieza de restos y segunda carga. |

Evidencia previa a los arreglos: `dist/revision-p0c-core-rojo.log` (7 fallos), `dist/revision-p0c-micros-rojo.log` (1 fallo) y `dist/revision-p0c-app-rojo.log` (2 fallos y 1 prueba de reversión superada). La extracción inicial del bloque de Equipo conservaba su comportamiento y no llamaba a `ViewsChanged`; las pruebas observaron el fallo antes de añadir esa sincronización. Un error inicial del analizador de estilo de xUnit se corrigió antes de ejecutar la regresión y no se cuenta como fallo funcional.

El repaso de modelos especiales no encontró otro selector eléctrico pendiente: el SPDT y `DeviceRegistry` ya resolvían la identidad de origen; los demás comportamientos usan pines y parámetros eléctricos. AVR, RP2040 y STM32 eligen familia por los metadatos del motor. La comprobación de micros no ejecuta firmware ni emuladores externos.

Archivos de esta entrega (nueve de Unicomp y uno dentro de Rodaje):

- `src/Unicomp.Core/Sync/CircuitViews.Restore.cs`, `Simulation/Behaviors.cs` y `Cosim/Esp32Pins.cs`.
- `src/Unicomp.App/Views/Team/TeamView.xaml.cs` y `Logic/VersionRestore.cs`.
- `tests/Unicomp.Core.Tests/LibraryReviewTests.cs`, `LibraryRecoveryTests.cs` y `tests/Unicomp.App.Tests/Views/VersionRestoreTests.cs`.
- `externo/rodaje/src/Rodaje.Packages/PackageInstaller.cs` y este `docs/diseno-cad.md`.

Validación de esta tanda: **120 pruebas Core, 37 App y 94 Rodaje: 251 superadas, cero fallidas y cero omitidas**. Incluyen los 11 casos nuevos (8 Core y 3 App). Registros locales: `dist/revision-p0c-core-verde.log`, `dist/revision-p0c-app-verde.log` y `dist/revision-p0c-rodaje.log`. `git diff --check` pasa tanto en Unicomp como en Rodaje.

**Build final de `Unicomp.App` correcto: 0 advertencias y 0 errores**, con `-warnaserror`, en 3 min 6 s (`dist/revision-p0c-build.log`). Los HEAD siguen en `93bd8e0` y `00e72c8`; al terminar no quedan procesos de compilación del worktree.

Reproducción, desde la raíz del worktree, una ejecución a la vez:

```powershell
build\probar-p0.ps1 -Filtro 'FullyQualifiedName~LibraryReviewTests|FullyQualifiedName~LibraryRecoveryTests|FullyQualifiedName~CircuitViewsTests|FullyQualifiedName~CollabTests.Restoring|FullyQualifiedName~BehaviorsTests|FullyQualifiedName~ElectricalModelRegressionTests|FullyQualifiedName~LibrarySetTests|FullyQualifiedName~DeviceBankTests'
build\probar-p0.ps1 -Proyecto tests\Unicomp.App.Tests\Unicomp.App.Tests.csproj -Filtro 'FullyQualifiedName~VersionRestoreTests|FullyQualifiedName~DocumentSessionTests|FullyQualifiedName~MontageReviewTests|FullyQualifiedName~ConnectionsPanelTests|FullyQualifiedName~CatalogSectionsTests'
build\probar-p0.ps1 -Proyecto externo\rodaje\tests\Rodaje.Packages.Tests\Rodaje.Packages.Tests.csproj -Filtro 'FullyQualifiedName~PackageInstallerTests|FullyQualifiedName~ManifestReaderTests|FullyQualifiedName~ExtraKindsTests'
build\probar-p0.ps1 -Proyecto src\Unicomp.App\Unicomp.App.csproj -Compilar
```

Alcance de la comprobación: pruebas filtradas sin suite completa, sin recorrido WinUI, sin Native AOT y sin apagón físico. La interrupción se reproduce creando en disco los estados intermedios del intercambio. Queda a Claude revisar y confirmar los cambios, incluido `externo/rodaje/src/Rodaje.Packages/PackageInstaller.cs` dentro del submódulo, sin commit.

#### Corrección del hallazgo adicional de recuperación (23-nov-2026)

Revisión de partida: `codex-ucrevp0d-20261123-180209/final.txt`. Trabajo sobre Unicomp `81739ff`, rama `codex/ucp0`, y Rodaje `247cf29`, sin commits. Esta corrección sustituye el criterio de recuperación de la fila 4 de la ronda anterior: omitir la validación del catálogo del respaldo permitía destruir el único destino utilizable.

| Caso | Resultado de P0 y P1 | Evidencia |
|---|---|---|
| Destino legible, GLB dañado y respaldo con catálogo ilegible | Se conserva el destino; su pieza carga como caja y emite el aviso normal. Se leen el manifiesto y todos los fragmentos del catálogo antes de elegir la copia. | `R5_Conserva_destino_legible_con_GLB_danado_frente_a_resto_ilegible`: restos `.anterior-*` y `.instalando-*`, catálogo `null`, JSON truncado, segundo fragmento inválido y manifiesto ilegible. |
| Destino ausente o ilegible y una copia legible en los restos | Se recupera la copia legible desde `.anterior-*` o `.instalando-*`. Un respaldo ilegible no impide recuperar la extracción legible. | `R5_Recupera_unica_copia_legible_incluso_desde_instalando`: cinco estados del destino por cada tipo de resto; GLB dañado en la copia rescatada. |
| Lectura completa, persistencia y segunda carga | Se usa `LibrarySet.ReadComponents` con avisos para tolerar únicamente la degradación prevista por la carga normal. Un fallo del catálogo impide aceptar la copia. | Los 18 casos comprueban la pieza, la caja, el aviso y la igualdad byte a byte del manifiesto y catálogo conservados en dos cargas consecutivas. También comprueban la limpieza de los restos. |
| Instalación nueva y consumidores de Rodaje | La instalación sigue usando `ValidateContent`; la recuperación usa `ValidateRecoveryContent`, con respaldo en el validador anterior si la aplicación no proporciona uno específico. | Regresiones filtradas de Core y del instalador de Rodaje; la instalación de un GLB cíclico sigue rechazándose antes del intercambio. |

**Rojo observado antes de corregir producción:** 18 casos nuevos ejecutados, 8 fallidos y 10 superados, ninguno omitido. Los ocho fallaron porque la biblioteca quedaba vacía: tres al sustituir el destino útil por un respaldo ilegible y cinco al borrar la extracción legible. Registro: `dist/revision-p0d-rojo.log`.

**Verde:** 138 pruebas Core, 37 App y 145 Rodaje; **320 superadas, cero fallidas y cero omitidas**. Los 18 casos nuevos están incluidos en Core. Registros locales: `dist/revision-p0d-core-verde.log`, `dist/revision-p0d-app-verde.log` y `dist/revision-p0d-rodaje-verde.log`.

**Compilación final de `Unicomp.App`: correcta, 0 advertencias y 0 errores**, con `-warnaserror`, en 3 min 1 s (`dist/revision-p0d-build.log`). `git diff --check` pasa en Unicomp y Rodaje; no hay cambios preparados en el índice. La rama y los HEAD siguen en `codex/ucp0`, `81739ff` y `247cf29`. Al terminar se comprobaron **cero procesos con ejecutable dentro del worktree**.

Archivos de la corrección: `src/Unicomp.Core/Catalog/LibraryPackages.cs`, `tests/Unicomp.Core.Tests/LibraryRecoveryTests.cs`, `externo/rodaje/src/Rodaje.Packages/PackageInstaller.cs` y este informe. El cambio de Rodaje permanece sin commit dentro del submódulo del worktree para revisión de Claude.

Entorno: `UNICOMP_ENTORNO` apunta a `.entorno` de este worktree; `DOTNET_PROCESSOR_COUNT=2`, TEMP/TMP `D:\tmp-integracion\codex-p0`, `-m:2`, `-warnaserror`, sin reutilización de nodos ni compilador compartido. Se usa `build/probar-p0.ps1`, una ejecución a la vez. Regresiones nuevas:

```powershell
build\probar-p0.ps1 -Filtro 'FullyQualifiedName~LibraryRecoveryTests.R5_'
```

Comprobación completa de esta tanda (siempre filtrada):

```powershell
build\probar-p0.ps1 -Filtro 'FullyQualifiedName~LibraryReviewTests|FullyQualifiedName~LibraryRecoveryTests|FullyQualifiedName~CircuitViewsTests|FullyQualifiedName~CollabTests.Restoring|FullyQualifiedName~BehaviorsTests|FullyQualifiedName~ElectricalModelRegressionTests|FullyQualifiedName~LibrarySetTests|FullyQualifiedName~DeviceBankTests'
build\probar-p0.ps1 -Proyecto tests\Unicomp.App.Tests\Unicomp.App.Tests.csproj -Filtro 'FullyQualifiedName~VersionRestoreTests|FullyQualifiedName~DocumentSessionTests|FullyQualifiedName~MontageReviewTests|FullyQualifiedName~ConnectionsPanelTests|FullyQualifiedName~CatalogSectionsTests'
build\probar-p0.ps1 -Proyecto externo\rodaje\tests\Rodaje.Packages.Tests\Rodaje.Packages.Tests.csproj -Filtro 'FullyQualifiedName~PackageInstallerTests|FullyQualifiedName~InstallContractTests|FullyQualifiedName~ManifestReaderTests|FullyQualifiedName~ExtraKindsTests'
build\probar-p0.ps1 -Proyecto src\Unicomp.App\Unicomp.App.csproj -Compilar
```

Alcance: estados intermedios de instalación reproducidos en disco, sin apagón físico, interfaz WinUI, firmware ni Native AOT. No se abrió ninguna aplicación con interfaz. Claude debe revisar y confirmar los cambios; no se hace commit, push, merge, rebase ni cambio de rama.

#### Corrección de la promoción de extracciones sin validar (23-nov-2026)

Revisión de partida: `codex-ucrevp0e-20261123-182737/final.txt`. Base: Unicomp `0fc621c`, rama `codex/ucp0`, Rodaje `57bda9d`. El reintento encontró ambos árboles limpios; el intento interrumpido no había modificado archivos. Los cambios quedan sin commit para revisión de Claude.

| Caso | Resultado de P0 y P1 | Prueba |
|---|---|---|
| Extracción `.instalando-*` sin ZIP ni verificación de procedencia | Se descarta y se pide volver a instalar. No se deduce que pasó la firma, el hash, los límites del ZIP o la comprobación contra el índice firmado por tener un catálogo legible. La firma sigue verificándose en el descargador y el hash antes de extraer; no se añade otra implementación de esas comprobaciones. | `R6_Extraccion_sin_hash_verificable_no_se_activa_ni_reemplaza_destino`, con destino ausente y previamente instalado; regresiones de índice firmado y descargador. |
| Respaldo `.anterior-*` de una instalación anterior | La restauración usa el mismo `ValidatePackage` que la instalación: árbol completo, límites de entradas y bytes, rutas seguras, ausencia de enlaces, manifiesto, aplicación, id reservado, conflicto de tipo y `ValidateContent`. Se comprueba además que id y tipo coincidan con la ubicación del respaldo. Se elimina `ValidateRecoveryContent`. | `R6_Copia_rechazada_al_instalar_se_descarta_con_aviso`: ejecutable, módulo válido, manifiesto inválido, exceso de 64 MB, ruta prohibida y GLB inválido, tanto extracción como respaldo; pruebas de Rodaje de límite de entradas y del mismo callback de contenido. |
| Copia rechazada | Se borra y el motivo se entrega a `LibrarySet.Errors`, que ya muestra la aplicación. Si el sistema impide borrarla, se informa de que no pudo descartarse; no se promueve. | Los 12 casos R6 comprueban ausencia de activación, eliminación, aviso y segunda carga. |
| Copia válida y destino dañado | Un respaldo válido sigue restaurándose. Un destino existente con catálogo legible y GLB dañado sigue conservándose frente a restos inválidos y se muestra como caja. | Cinco estados del destino para respaldo/extracción; ocho variantes de `R5_Conserva_destino_legible_con_GLB_danado_frente_a_resto_ilegible`. |
| Cambio de criterio respecto a R4/R5 | Ya no se restaura un respaldo cuyo GLB rechazaría la instalación normal, ni se promueve una extracción huérfana aunque sus archivos parezcan válidos. Las pruebas anteriores se actualizan expresamente a la regla de este encargo. La tolerancia al GLB dañado permanece en la lectura de paquetes ya instalados. | `R6_Descarta_respaldo_con_GLB_que_la_instalacion_rechaza`, dos estados del destino. |

**Rojo observado:** la matriz definitiva de 12 casos R6 falló completa contra las DLL de producción anteriores al cambio; cero superados y cero omitidos. Diez variantes activaban contenido rechazado por la instalación normal y las dos de manifiesto inválido no avisaban del descarte. Antes se ejecutó una primera matriz de seis casos, también roja; se corrigió el fixture de módulo para exigir que su manifiesto fuera válido antes de probar la prohibición del tipo.

La restauración de `.anterior-*` es un rollback de contenido previamente instalado; no vuelve a autenticar un ZIP que ya no existe. La extracción incompleta se trata de forma conservadora precisamente porque no conserva esa garantía. No se implementa reanudación automática desde un ZIP persistido ni se modifica la política de firmas de las instalaciones locales o del catálogo.

Comandos de comprobación (una ejecución a la vez, con el entorno, TEMP, dos procesadores y `-m:2` fijados por `build/probar-p0.ps1`):

```powershell
build\probar-p0.ps1 -Filtro 'FullyQualifiedName~LibraryRecoveryTests|FullyQualifiedName~LibrarySetTests|FullyQualifiedName~LibraryReviewTests'
build\probar-p0.ps1 -Proyecto externo\rodaje\tests\Rodaje.Packages.Tests\Rodaje.Packages.Tests.csproj -Filtro 'FullyQualifiedName~PackageInstallerTests|FullyQualifiedName~InstallContractTests|FullyQualifiedName~ManifestReaderTests|FullyQualifiedName~ExtraKindsTests|FullyQualifiedName~SignedIndexTests|FullyQualifiedName~GitHubReleaseDownloaderTests'
build\probar-p0.ps1 -Proyecto src\Unicomp.App\Unicomp.App.csproj -Compilar
build\probar-p0.ps1 -Proyecto tests\Unicomp.App.Tests\Unicomp.App.Tests.csproj -Filtro 'FullyQualifiedName~VersionRestoreTests|FullyQualifiedName~DocumentSessionTests|FullyQualifiedName~MontageReviewTests|FullyQualifiedName~ConnectionsPanelTests|FullyQualifiedName~CatalogSectionsTests'
```

**Verde de esta corrección:** 83 Core + 176 Rodaje + 37 App = **296 pruebas superadas**, cero fallidas y cero omitidas. El filtro exploratorio inicial de App seleccionó solo una prueba y pasó; se sustituyó por el filtro explícito de 37 casos indicado arriba. No se suma esa ejecución exploratoria a la batería definitiva. **Build de `Unicomp.App`: 0 advertencias y 0 errores**, con `-warnaserror`, en 2 min 58 s. Las salidas se comprobaron directamente en la ejecución; no se crearon carpetas de evidencias.

Archivos modificados: `src/Unicomp.Core/Catalog/LibraryPackages.cs`, `src/Unicomp.Core/Catalog/LibrarySet.cs`, `tests/Unicomp.Core.Tests/LibraryRecoveryTests.cs`, `externo/rodaje/src/Rodaje.Packages/PackageInstaller.cs`, `externo/rodaje/tests/Rodaje.Packages.Tests/PackageInstallerTests.cs` y este informe. `git diff --check` pasa en Unicomp y Rodaje. No hay cambios preparados en los índices y los HEAD no cambian. Al terminar se comprobaron cero procesos con ejecutable dentro del worktree. Sin interfaz, suite completa, publicación Native AOT ni apagón físico; la interrupción se reproduce mediante estados de disco. Pendiente únicamente la revisión y confirmación de Claude, con los cambios de Rodaje dentro del submódulo y sin commit.

### C9: acabado

Atajos completos y reasignables, preferencias, recorrido de primera vez del CAD y guía «Diseña la caja de tu montaje», montaje de rendimiento con las cifras de §8.5 en `experimentos.md`, autoprueba de §8.6 y repaso con ratón (puntos nuevos en `pruebas-a-mano.md`).

### Cambios en las rondas M

- **M1.6:** los comerciales paramétricos se generan como sólidos de OCCT (con rosca cosmética) para que salgan en el STEP.
- **M2.1:** lo importado pasa por Manifold.
- **M3.2 y M3.3:** las piezas modeladas usan C8.3.
- **M4.1:** voxeliza desde la teselación de OCCT.
- **M5:** la caja del monitor de estrés la hace C6.

## 11. Precios

Opcionales y sin consultas en línea (Daniel, 15-nov; cierra la pregunta 3 de `diseno-mecanica.md`).

- **Dónde:** cada línea de la lista de materiales (componente, comercial, lámina por hoja, filamento por kg) admite un precio que escribe el alumno: `{ "amount": 3500, "currency": "COP", "per": "unidad", "store": "texto libre", "date": "2026-11-15" }`.
- **Qué se guarda:** en `montaje.json` (`Bom.Prices`) y, si el alumno marca «recordar», en su libreta de precios `%LOCALAPPDATA%\Unicomp\precios.json`, que propone el último precio en otros montajes. La tienda es texto libre, sin enlaces ni consultas.
- **Totales:** por pieza, por proceso y del proyecto. El filamento se calcula por masa (§9) y las láminas por hojas compradas (`diseno-mecanica.md` §8).
- **Vigencia:** un precio de más de 6 meses sale en gris con su fecha. Sin precio, la línea queda en blanco y el total dice «faltan 4 precios».
- **Salida:** columna opcional en la exportación CSV y en el informe.

## 12. Preguntas para Daniel

1. **Peso de la app con OCCT.** El CAD profesional lo necesita (§2), y sube `dist\` de los 72,9 MB actuales a unos 110–125 MB **(cifra exacta en C0)**, por encima del presupuesto de D-006 (≤ 80 MB).
   - **a) (recomendada)** Subir el presupuesto a 140 MB, con OCCT dentro del instalador. El CAD es parte de la app «de único uso».
   - b) OCCT como módulo descargable aparte. El instalador queda en el presupuesto, pero el CAD no funciona hasta bajarlo.
2. **Qué se publica en `Dathinel/unicomp-biblioteca`.**
   - **a) (recomendada)** Los generadores `.py`, las tablas JSON y el exportador, sin los `.blend`: los `.blend` se regeneran con los generadores y pesan cientos de MB. Todo bajo CC BY 4.0.
   - b) También los `.blend`, con Git LFS.
   - c) Solo los `.paquete` en releases, sin fuentes.

El resto se decide con la opción recomendada: kernel, resolvedor, atajos de Fusion, clave de firma propia, todos los paquetes en el instalador, quitar de las descripciones los nombres de fabricante y dejar las designaciones técnicas, y precios opcionales.

## Fuentes

- [C1] Licencia de OCCT, LGPL 2.1 con excepción: https://dev.opencascade.org/doc/overview/html/occt_public_license.html; SPDX `OCCT-exception-1.0`: https://spdx.org/licenses/OCCT-exception-1.0.html
- [C2] OCCT 8.0.0: https://dev.opencascade.org/content/open-cascade-technology-800-release; 8.0.1: https://github.com/Open-Cascade-SAS/OCCT/discussions/1415
- [C3] Paquetes win-64 de OCCT en conda-forge (8.0.1, unos 24 MB): https://anaconda.org/conda-forge/occt/files
- [C4] OCCT 7.8 (reorganización de toolkits; `TKDESTEP`): https://dev.opencascade.org/release/open-cascade-technology-780; lista de toolkits usada por un envoltorio: https://docs.rs/crate/chijin/0.3.3/source/build.rs
- [C5] `STEPCAFControl_Writer` (nombres y colores): https://dev.opencascade.org/doc/occt-7.8.0/refman/html/classSTEPCAFControl__Writer.html; DE Wrapper: https://dev.opencascade.org/doc/occt-7.8.0/overview/html/occt_user_guides__de_wrapper.html
- [C6] Construcción de OCCT: https://dev.opencascade.org/doc/occt-7.8.0/overview/html/build_upgrade__building_occt.html
- [C7] Manifold (Apache-2.0, `manifoldc`, sin dependencias obligatorias): https://github.com/elalish/manifold
- [C8] SolveSpace (GPLv3 o posterior): https://github.com/solvespace/solvespace; `slvs.h`: https://sources.debian.org/src/solvespace/3.1%2Bds1-3/include/slvs.h
- [C9] PlaneGCS de FreeCAD (LGPL-2.1-or-later): https://pypi.org/project/planegcs/0.1.0/ y https://github.com/Salusoft89/planegcs
- [C10] Licencia de FreeCAD: https://wiki.freecad.org/Licence
- [C11] Fornjot (0BSD, «no longer in development»): https://github.com/hannobraun/fornjot
- [C12] libfive (MPL 2.0 en la biblioteca, GPL en Studio): https://libfive.com/
- [C13] Kernels comerciales (Parasolid, ACIS y ShapeManager): https://www.engineering.com/what-is-a-geometric-modeling-kernel/; D-Cubed: https://mobile.engineering.com/amp/17309.html
- [C14] 3MF *Materials and Properties Extension* 1.2.1: https://3mf.io/wp-content/uploads/sites/106/2025/02/3MF_Materials_Extension_v1_2_1.pdf
- Rodaje: `docs/formato-paquete.md`, `docs/descarga.md`, `build/firmar-indice.ps1`, `src/Rodaje.Packages`.
- Libros: Incropera, *Fundamentos de transferencia de calor* (convección natural); Budynas y Nisbett, *Shigley* (uniones y roscas).
