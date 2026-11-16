# Calibración de la impresora

Para que las piezas impresas en 3D encajen con precisión, giren suavemente o sujeten tornillos y rodamientos sin holguras excesivas, Unicomp adapta el diseño a las tolerancias reales de su máquina y filamento.

En lugar de ajustar medidas por ensayo y error en cada pieza, Unicomp genera una **probeta de calibración**: una pieza de 38 cuerpos sueltos, todos apoyados en la cama, que reúne en una sola impresión todos los ensayos necesarios de voladizos, puentes, paredes delgadas y tolerancias de ajuste.

## Qué hace falta

Para realizar la calibración completa usted necesita:

- Una probeta de calibración impresa en su máquina con el filamento habitual (PLA, PETG, etc.).
- Un tornillo métrico **M8 × 30** (o una varilla lisa de acero de Ø8 mm).
- Un **calibrador** (pie de rey).
- Sus propios dedos (para empujar los pasadores deslizantes).

## Cómo generar y laminar la probeta

1. En la pestaña Mecánica (Ctrl+4), abra la sección **Impresión 3D** y pulse el botón **Probeta de calibración**. La pieza aparecerá en la escena y en el árbol de piezas.
2. Exporte la probeta a STL o 3MF desde Mecánica › Fabricar.
3. Abra el archivo en su laminador (PrusaSlicer, Orca / Bambu Studio, Creality Print) con estos ajustes obligatorios:
   - **Sin soportes:** desactive cualquier tipo de soporte; la probeta debe medir el límite natural de su máquina.
   - **Sin borde ni balsa (sin brim ni raft):** no agregue faldón de borde; cualquier material extra soldado a la base sellará los pasadores deslizantes e invalidará el ensayo.
   - **Altura de capa:** 0,2 mm.
   - **Perímetros:** 3 perímetros (paredes).
   - **Relleno:** 20 % (patrón rejilla o giroscópico).
4. Envíe a imprimir y espere a que la pieza se enfríe del todo antes de retirarla de la cama.

## Zonas de la probeta y cómo leerlas

La probeta tiene seis zonas de ensayo en filas, de atrás hacia delante. Se cuentan desde la marca triangular de la esquina, de izquierda a derecha:

### 1. Voladizos
Contiene nueve rampas inclinadas a 30, 35, 40, 45, 50, 55, 60, 65 y 70° medidas desde la vertical.

- **Cómo leer:** examine la cara inferior de cada rampa. A medida que el ángulo crece, el filamento tiende a caerse o a rizarse hacia arriba en los bordes.
- **Qué anotar:** busque la rampa con el ángulo mayor que haya salido limpia, lisa, sin rizos y sin hilos descolgados. Ese valor es su **«Voladizo máximo»** (en grados).

### 2. Puentes
Consta de seis tramos horizontales suspendidos entre columnas, con longitudes de 5, 10, 15, 20, 25 y 30 mm.

- **Cómo leer:** mire por debajo de cada tramo horizontal para comprobar si los hilos cuelgan.
- **Qué anotar:** identifique el puente más largo que se haya cerrado de un extremo a otro sin hilos colgando más de 1 mm respecto al plano horizontal. Ese valor es su **«Puente máximo»** (en milímetros).

### 3. Paredes
Presenta cinco láminas verticales de 8 mm de altura con espesores de 0,4, 0,6, 0,8, 1,2 y 1,6 mm.

- **Cómo leer:** observe cuál es la primera lámina (la más delgada) que la máquina pudo construir entera, continua y con sus capas cohesionadas. Con el calibrador puede verificar el espesor real obtenido.
- **Qué anotar:** el diámetro nominal de su boquilla (por ejemplo 0,4 mm) se apunta a mano en el panel; las láminas le indican la pared mínima que su máquina resuelve sin dejar huecos.

### 4. Ajuste deslizante
Incluye seis pasadores cilíndricos de Ø6 mm impresos directamente dentro de sus agujeros (*print-in-place*), con holguras radiales de 0,1, 0,15, 0,2, 0,25, 0,3 y 0,4 mm.

- **Cómo leer:** con la probeta completamente fría, empuje cada pasador con el dedo desde la base (sin usar alicates, llaves ni martillo). El pasador debe despegarse con un clic suave, girar sobre su propio eje y poder extraerse del agujero.
- **Qué anotar:** elija la menor holgura radial cuyo pasador gire y salga limpiamente sin herramienta. Ese valor se anota en el campo **«Holgura»** (en milímetros).

### 5. Ajuste a presión
Dispone de cinco agujeros cilíndricos preparados para recibir un tornillo M8 o una varilla de Ø8 mm, con el radio nominal agrandado en 0, 0,05, 0,1, 0,15 y 0,2 mm.

- **Cómo leer:** tome el tornillo M8 o la varilla de Ø8 mm y pruebe a insertarlo en los agujeros presionando con la fuerza de la mano (sin martillar).
- **Qué anotar:** busque el agujero con la menor medida en el que el eje entra haciendo fuerza firme con la mano y queda retenido sin caerse por gravedad al sostener la barra boca abajo. Ese valor se anota en el campo **«Apriete»** (en milímetros).

### 6. Rosca
Consta de cuatro tuercas redondas (Ø18) M8 modeladas e impresas con holguras radiales de 0,1, 0,15, 0,2 y 0,3 mm.

- **Cómo leer:** tome el tornillo M8 de prueba e intente enroscarlo a mano en cada tuerca.
- **Qué anotar:** seleccione la tuerca con la menor holgura en la que el tornillo entra a mano y rosca con suavidad hasta el fondo, sin forzar ni atascarse. Ese valor se anota en el campo **«Holgura de rosca»** (en milímetros).

## Cómo registrar los resultados

1. En la pestaña Mecánica (Ctrl+4), dentro de la sección **Impresión 3D**, baje hasta **Calibración de la impresora**.
2. Escriba los valores medidos en los campos correspondientes:
   - **Voladizo máximo:** ángulo en grados (por ejemplo 55°).
   - **Puente máximo:** distancia en milímetros (por ejemplo 20 mm).
   - **Boquilla:** diámetro de la boquilla (por ejemplo 0,4 mm).
   - **Holgura:** holgura radial deslizante (por ejemplo 0,2 mm).
   - **Apriete:** incremento radial para ajuste a presión (por ejemplo 0,1 mm).
   - **Holgura de rosca:** holgura radial para roscas impresas (por ejemplo 0,2 mm).
3. Pulse **Guardar calibración**. Los valores se guardan con la fecha en la impresora de este montaje (se guardan con el archivo .unicomp; en otro montaje hay que volver a escribirlos).

## Qué pasa después

Una vez registrados los datos, Unicomp aplica las tolerancias automáticamente a todo el proyecto:

- **Regeneración automática de piezas:** todas las piezas modeladas que utilicen las variables del sistema `holgura_ajuste`, `holgura_apriete` y `holgura_rosca` se reconstruyen solas en segundo plano con las nuevas medidas. Las roscas modeladas de las piezas impresas usan `holgura_rosca` y las tuercas cautivas `2*holgura_ajuste`; para un ajuste a presión (un rodamiento 608, un eje), aplique la operación **Holgura** a la cara del agujero con `holgura_apriete`.
- **Análisis de fabricación actualizado:** el mapa de voladizos y el cálculo de soporte estimado utilizan ahora el voladizo máximo y el puente máximo medidos en su máquina, eliminando avisos falsos y marcando en rojo solo lo que su impresora realmente no puede sostener.

## Si sale mal

Si la probeta presenta defectos de impresión antes de poder leerla, consulte la siguiente tabla para corregir la causa antes de repetir la prueba:

| Problema | Causa probable | Qué hacer |
|---|---|---|
| **Pata de elefante** (la primera capa queda ensanchada y aplastada, uniendo los pasadores deslizantes o cerrando las bocas de los agujeros en la base). | La boquilla está demasiado cerca de la cama o la temperatura de la cama es muy alta. | Aumente el Z-offset entre 0,05 y 0,1 mm para elevar la boquilla; reduzca la temperatura de la cama en 5 °C; active la compensación de pata de elefante (elephant foot compensation) en el laminador con un valor de 0,15 a 0,2 mm. |
| **Fallo en la primera capa** (las esquinas de la placa se levantan, las láminas delgadas se despegan o las líneas del fondo quedan sueltas). | Superficie de la cama sucia con grasa o polvo, nivelación deficiente o cama fría. | Lave la placa flexible con agua tibia y jabón neutro o limpie con alcohol isopropílico; nivele de nuevo la cama; aumente la temperatura de la cama en 5 °C; imprima la primera capa a menor velocidad (20 mm/s). |
| **Filamento húmedo** (hilos finos entre paredes, crujidos o burbujas al extruir, superficies ásperas, puentes descolgados y voladizos deformados). | El filamento absorbió humedad del ambiente (común en PLA, PETG y nylon). | Seque la bobina en un deshidratador o secador de filamento (45 a 50 °C durante 4 a 6 horas para PLA; 60 a 65 °C para PETG) antes de volver a imprimir la probeta. |
