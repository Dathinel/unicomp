# Esfuerzos por elementos finitos

El nivel 2 de esfuerzos analiza el comportamiento elástico detallado de una pieza en 3D mediante el método de los elementos finitos (FEM).

Mientras que las comprobaciones de nivel 1 evalúan fórmulas analíticas cerradas (vigas a flexión, pandeo de columnas, tracción simple, aplastamiento de canto, tornillos y rodamientos), el nivel 2 resuelve la geometría tridimensional completa de la pieza. Sirve para examinar piezas con formas complejas, concentradores de tensión en taladros o vaciados, y deformaciones locales que las fórmulas analíticas no pueden calcular.

La herramienta se encuentra en la pestaña **Mecánica** (Ctrl+4 o Ver › **Mecánica**), en el panel de la derecha, dentro de la sección **Esfuerzos (elementos finitos)** justo debajo del bloque de Comprobaciones. Cada estudio se define para una pieza del montaje, se guarda dentro del archivo `.unicomp` y cualquier paso se deshace con Ctrl+Z.

## Recorrido con el organizador de monedas

El ejemplo del organizador de monedas contiene piezas impresas en 3D sometidas a carga mecánica. En este recorrido calculamos la viga del pórtico que soporta la estructura:

1. Entra a la pestaña Mecánica con **Ctrl+4**. Si el montaje no tiene piezas mecánicas, pulsa el botón **Organizador de monedas (impreso en 3D)**. Si ya tienes el archivo, ábrelo con Archivo › **Abrir…** (Ctrl+O) seleccionando `guias\monedas-mecanica.unicomp`.
2. En el árbol de piezas del panel derecho o haciendo clic sobre ella en la vista 3D, selecciona la pieza **t_P1-P2_2** (la viga del pórtico, un tubo impreso de 16 × 16 mm).
3. En la sección **Esfuerzos (elementos finitos)** del panel derecho, pulsa el botón **Nuevo estudio**. Se crea «Estudio 1 de t_P1-P2_2» y queda seleccionado en la lista desplegable de estudios.
4. En el desplegable de condiciones, elige **Empotrado**. Pulsa el botón **Cara en el 3D (K)** y haz clic en la cara del extremo izquierdo del tubo. La condición se añade a la lista con el nombre de la cara elegida.
5. Cambia el desplegable de condiciones a **Apoyo deslizante**. Pulsa de nuevo **Cara en el 3D (K)** y haz clic en la cara del extremo derecho del tubo.
6. Cambia la condición a **Fuerza**. En la casilla de valor escribe `20`, en el selector de dirección elige **−Y (abajo)**, pulsa **Cara en el 3D (K)** y haz clic en la cara superior del tubo.
7. Revisa los parámetros del estudio: deja la casilla **Peso propio** encendida, el selector **Duración** en sostenida y el campo **Nodos máx.** en su valor de fábrica de 60 000.
8. Pulsa **Calcular**. El cálculo corre en segundo plano durante unos segundos: el botón se apaga y debajo se lee «Calculando…».
9. Al terminar, la pieza se colorea en el 3D con el mapa de tensiones y las demás piezas del montaje quedan en gris apagado. Un punto magenta marca el **peor nodo**. La leyenda dice el mínimo y el máximo calculados.
10. En el selector **Ver**, cambia entre **von Mises** (MPa) y **Desplazamiento** (mm). Activa la casilla **Deformada** para ver la forma flexionada de manera exagerada y examina las líneas de resumen al pie del panel.
11. Pulsa **Ocultar mapa** para volver a la visualización normal del ensamblaje.

## Gestión de estudios

Cada estudio almacena sus propias condiciones de contorno, opciones de malla y resultados para una pieza:

- **Nuevo estudio**: crea un estudio para la pieza que tengas seleccionada con el nombre «Estudio 1 de <pieza>». Si creas más estudios para la misma pieza, se van numerando sucesivamente («Estudio 2 de <pieza>»). Esto permite comparar distintas hipótesis de carga o apoyos sobre la misma pieza.
- **Lista desplegable de estudios**: enumera todos los estudios creados en el montaje actual para alternar entre ellos sin perder configuraciones previas.
- **Quitar estudio**: elimina el estudio activo de la lista desplegable. Si lo borras por accidente, Ctrl+Z deshace la eliminación al instante.

Todos los estudios forman parte del montaje y se guardan directamente dentro del `.unicomp` al guardar el archivo (Ctrl+S).

## Las cinco condiciones de contorno

Cada condición se añade eligiendo su tipo en la lista desplegable, fijando su valor y dirección si corresponde, y pulsando **Cara en el 3D (K)** para tocar la cara deseada en el modelo 3D. Si cambias de idea antes de hacer clic, pulsa Esc para cancelar la selección de cara. Cada condición añadida aparece en la lista del estudio con el nombre de la cara y un botón ✕ a la derecha para quitarla.

| Condición | Qué hace | Unidad | Cuándo usarla |
|---|---|---|---|
| **Empotrado** | Fija la cara por completo: sus nodos no se desplazan ni giran en ninguna dirección. | Sin unidad | Extremos soldados, uniones rígidamente pegadas, encajes a presión o uniones atornilladas firmes. |
| **Apoyo deslizante** | Impide el movimiento normal a la cara, pero permite deslizar libremente en su plano. | Sin unidad | Caras que descansan sobre una mesa lisa o caras que coinciden con un plano de simetría de la pieza. |
| **Fuerza** | Aplica una fuerza total repartida de manera uniforme por área sobre toda la cara elegida. | N | Cargas exteriores puntuales o repartidas que empujan o tiran en un eje global determinado. |
| **Presión** | Empuja hacia el interior de la pieza en dirección perpendicular a la cara en cada punto. | MPa | Presión ejercida por fluidos o gases, empuje hidrostático o apriete uniforme distribuido sobre la cara. |
| **Perno en agujero** | Reparte la fuerza en coseno sobre la mitad cargada de una cara cilíndrica. | N | Pasadores, ejes y pernos en agujeros pasantes que transmiten carga mecánica por aplastamiento. |

### Detalle de cada condición

- **Empotrado**: inmoviliza todos los grados de libertad en los nodos frontera de la cara. Se utiliza para empotramientos rígidos o extremos anclados a piezas infinitamente rígidas.
- **Apoyo deslizante**: restringe únicamente el desplazamiento en la dirección normal a la superficie, dejando libres las direcciones tangenciales. Es la condición idónea para caras en contacto con superficies planas lisas o para simular condiciones de simetría.
- **Fuerza**: reparte el valor total especificado (en newtons) proporcionalmente al área de los elementos que forman la cara. La dirección se define respecto al ensamble global.
- **Presión**: define una carga de compresión distribuida perpendicular a la cara en cada punto, actuando siempre hacia adentro de la pieza.
- **Perno en agujero**: reproduce el comportamiento del contacto entre un eje cilíndrico y su alojamiento. En lugar de repartir la fuerza de forma uniforme, concentra la presión según una función coseno en la mitad del semicilindro que recibe el empuje.

Las direcciones (**+Y**, **−Y (abajo)**, **+X**, **−X**, **+Z**, **−Z**) corresponden a los ejes del ensamble general, donde Y apunta hacia arriba y −Y hacia el suelo en sentido de la gravedad.

## Parámetros del cálculo

Antes de pulsar **Calcular** puedes configurar los siguientes parámetros:

- **Peso propio** (casilla, encendida por defecto): suma la aceleración de la gravedad sobre la masa de cada elemento, obtenida a partir de la densidad del material en la biblioteca y el volumen de la malla.
- **Duración** (**sostenida** o **corta**): modifica la resistencia admisible en plásticos impresos (FDM). Las cargas sostenidas en el tiempo reducen la tensión admisible para evitar la rotura por fluencia lenta (*creep*).
- **Nodos máx.** (60 000 por defecto): límite de nodos para la discretización de la pieza. Un límite mayor produce tetraedros más pequeños y mallas más finas, aumentando la fidelidad geométrica a cambio de mayor tiempo de cálculo y memoria.

### Comprobación de movimientos libres

Si a la pieza le faltan apoyos para asegurar el equilibrio estático, el motor no calcula: detecta que existe un mecanismo libre, detiene la operación antes de ensamblar la matriz de rigidez e informa de cómo se puede mover (por ejemplo, «puede girar alrededor de y sin que nada la frene»). Para corregirlo, añade apoyos que restrinjan los grados de libertad sueltos.

## Lectura del mapa y el peor nodo

Al terminar la resolución, la visualización en el 3D cambia para facilitar la inspección del estado de esfuerzos:

- **Mapa de colores**: pinta la superficie de la pieza con un gradiente cromático donde el azul indica valores bajos o nulos y el rojo señala los valores máximos calculados.
- **Piezas en gris**: las demás piezas del ensamblaje pasan a gris apagado (y no se eligen con el ratón mientras el mapa está puesto), para ubicar la pieza en su entorno sin confundirlas con la escala de colores.
- **Peor nodo**: marcado con un punto magenta visible sobre la superficie de la malla. Es el nodo con la mayor tensión de von Mises (la media de los tetraedros que lo tocan); el FS del resumen, en cambio, sale del peor tetraedro.
- **Ver**: selector para conmutar entre la tensión equivalente de **von Mises** (en MPa) y el **Desplazamiento** elástico total (en mm).
- **Deformada**: casilla que exagera la forma de la pieza amplificando los desplazamientos de los nodos. Permite apreciar a simple vista el modo de flexión o torsión. El factor de escala aplicado se indica en la leyenda.
- **Leyenda**: muestra el degradado de color junto a los valores numéricos del mínimo y del máximo alcanzados.
- **Ocultar mapa**: apaga el mapa de tensiones y restaura el sombreado normal de todas las piezas en el 3D.

Debajo de la leyenda, el panel presenta las líneas de resumen con las cifras clave del estudio:

- **σ de von Mises máxima**: el valor de tensión más alto registrado y sus coordenadas espaciales exactas en milímetros dentro del sistema del ensamble.
- **Desplazamiento máximo**: la flecha o deformación elástica máxima alcanzada en la pieza (en mm).
- **Factor de seguridad (FS)**: valor calculado frente al admisible del material y su comparación con el objetivo de diseño.
- **Malla**: número total de nodos, tamaño del vóxel en milímetros y número de capas de elementos contenidas en el espesor mínimo de la pieza. Si la malla tiene menos de 3 capas en el espesor, muestra una advertencia.
- **Iteraciones y tiempo**: cantidad de iteraciones ejecutadas por el solver de gradiente conjugado y tiempo total empleado en el cálculo.

## Criterio por material

El cálculo del factor de seguridad (FS) aplica el criterio de fallo adecuado según el material asignado a la pieza:

- **Metales**: se evalúa la tensión equivalente de von Mises frente al límite elástico del material (Sy). El objetivo de diseño es **FS ≥ 2**.
- **Madera, cartón y acrílico**: son materiales de rotura frágil, por lo que se evalúa la tensión principal máxima (σ1) frente a la resistencia última a tracción (Su). El objetivo de diseño es **FS ≥ 3**.
- **Plásticos de impresión 3D (FDM)**: se realiza una doble comprobación anisotrópica. Se evalúa la tensión normal entre capas (σ en la dirección de construcción) frente al admisible de unión entre capas, y la tensión de von Mises frente al admisible en el plano de impresión. El módulo elástico E se reduce internamente según el porcentaje de relleno configurado en la pieza.

## Límites del nivel 2

Para interpretar los resultados con rigor técnico, es necesario conocer las hipótesis y limitaciones del resolvedor:

- **No bloquea Fabricar**: el nivel 2 nunca impide exportar a fabricación. Lo que bloquea la exportación en Fabricar son las Comprobaciones de nivel 1. El nivel 2 sirve para ver **dónde** se concentran las tensiones, cómo se deforma la pieza y cuál es el orden de magnitud de los esfuerzos.
- **Rigidez del tetraedro lineal**: el motor genera tetraedros lineales de deformación constante (Kuhn). Este tipo de elemento es demasiado rígido frente a solicitaciones de flexión (*shear locking*). Con 3 capas de elementos en el espesor de la pieza, la flecha resultante sale entre un 10 % y un 30 % más corta que la real; con 6 capas de elementos, la subestimación se reduce aproximadamente al 10 %.
- **Singularidades**: las esquinas vivas entrantes, las aristas sin redondeo y los nodos puntuales donde se aplican empotramientos rígidos producen picos de tensión ficticios (infinitos teóricos). Para juzgar la resistencia de la pieza, observa las tensiones del mapa a una pequeña distancia de esas esquinas o apoyos.

## Cuando algo sale raro

Si el cálculo no arroja lo esperado o muestra avisos, revisa estas situaciones habituales:

- **La pieza no está sujeta**: el motor no calcula y muestra cómo se puede mover la pieza libremente (por ejemplo, «puede girar alrededor de y sin que nada la frene»). Revisa las condiciones y añade apoyos deslizantes o empotramientos hasta fijar todos los grados de libertad de sólido rígido.
- **Aviso de menos de 3 capas en el espesor**: la pared de la pieza es delgada comparada con el tamaño del vóxel. Para capturar la flexión con precisión aceptable, incrementa el valor de **Nodos máx.** para que el mallador divida la pieza con elementos más pequeños.
- **La cara elegida no toca la malla**: sucede si la cara seleccionada es excesivamente pequeña o no llega a intersectar los vóxeles de la superficie discretizada. Selecciona una cara más amplia o aumenta el número de **Nodos máx.** para que la malla atrape ese detalle.
- **El cálculo tarda mucho**: con geometrías muy densas o un límite de nodos muy alto, el gradiente conjugado (con precondicionador multimalla) tarda más: unos 2 s con 60 000 nodos en una pieza maciza y más en piezas largas de pared fina. Reduce el valor de **Nodos máx.** (por ejemplo, a 20 000 o 30 000) para acelerar la convergencia y obtener una respuesta rápida.

## Preguntas frecuentes

**¿Por qué el nivel 2 no bloquea Fabricar si el factor de seguridad es menor que 1?**
Porque el nivel 2 es una herramienta de inspección tridimensional orientada a localizar puntos críticos y deformadas. Los elementos lineales introducen rigidez artificial en flexión y las esquinas pueden arrojar singularidades numéricas. Lo que gobierna la validez para fabricar son las comprobaciones analíticas de nivel 1.

**¿Los estudios se pierden al cerrar el programa?**
No. Todos los estudios, sus condiciones de contorno y los parámetros de cálculo se almacenan dentro del archivo `.unicomp`. Al abrir el proyecto de nuevo, los estudios siguen disponibles en la lista desplegable.

**¿Puedo definir más de una fuerza o apoyo sobre la misma pieza?**
Sí. Puedes añadir tantas condiciones como requiera el caso: varios empotramientos, apoyos deslizantes y fuerzas en diferentes caras. Cada una aparecerá con su nombre en la lista del estudio y puede retirarse individualmente con su botón ✕.

**¿Cómo afecta el relleno de impresión 3D a los resultados?**
El motor reduce automáticamente el módulo elástico E del material en función del porcentaje de relleno definido en el inspector de la pieza, modelando una rigidez equivalente menor frente a una pieza maciza.

## Resumen de atajos y acciones

| Acción | Control o atajo |
|---|---|
| Abrir pestaña Mecánica | Ctrl+4 |
| Seleccionar cara en el modelo | **Cara en el 3D (K)** |
| Cancelar selección de cara | Esc |
| Crear nuevo estudio | **Nuevo estudio** |
| Eliminar estudio actual | **Quitar estudio** |
| Ejecutar análisis | **Calcular** |
| Restaurar escena 3D normal | **Ocultar mapa** |
| Deshacer cambio o eliminación | Ctrl+Z |
