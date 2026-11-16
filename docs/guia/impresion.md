# Impresión 3D en la pestaña Mecánica

La sección **Impresión 3D** de la pestaña Mecánica (Ctrl+4 o Ver › **Mecánica**) prepara, analiza y optimiza las piezas que se fabrican por modelado por deposición fundida (FDM). Ayuda a elegir la mejor orientación sobre la cama, muestra las zonas críticas con un mapa de color en el 3D, estima el soporte necesario, verifica la imprimibilidad antes de laminar y gestiona las tolerancias de encaje a partir de la calibración de su impresora.

Para ver esta sección, abra la pestaña Mecánica con Ctrl+4 y seleccione una pieza cuyo proceso de fabricación sea impresión 3D (sea modelada o importada). En el panel derecho aparecerá el bloque **Impresión 3D**.

## Orientación automática

El proceso FDM construye las piezas capa por capa. Las uniones entre capas son más débiles que el filamento continuo en el plano XY, por lo que la orientación influye directamente en la resistencia, el tiempo y el soporte necesario.

Unicomp busca y compara orientaciones de forma automática evaluando:

- Las caras estables de la envolvente convexa de la pieza (las posiciones en las que puede apoyarse sobre la cama sin caerse).
- Las 26 direcciones del espacio formadas por los ejes principales, aristas y diagonales.
- La orientación actual que tiene la pieza en el modelo.

Para puntuar cada orientación, el algoritmo analiza:

1. **Soporte necesario:** penaliza el volumen total de soporte, las marcas visibles sobre caras exteriores y las islas que comiencen en el aire.
2. **Altura en Z:** a menor altura, menos tiempo de impresión y menor riesgo de que la pieza vibre o se despegue por el movimiento de la cama.
3. **Área de apoyo en la cama:** una mayor superficie de contacto garantiza mejor adherencia y evita desprendimientos.
4. **Estabilidad:** comprueba que el centro de masas caiga sobre lo que apoya sobre la base de apoyo para que la pieza no se vuelque durante el vaivén del cabezal.
5. **Esfuerzos mecánicos:** lee las comprobaciones de esfuerzo del proyecto (`diseno-mecanica.md`). Si una carga somete a tracción o flexión las uniones entre capas, penaliza esa orientación con el aviso «imprímala acostada» para alinear las fibras del plástico con la dirección de mayor esfuerzo.

El panel muestra las 3 mejores orientaciones encontradas, con su puntuación y el motivo de cada una. El botón **Usar esta** aplica la rotación elegida y actualiza la dirección de construcción de la pieza.

Si la orientación actual de la pieza no es la más adecuada, el panel indica la diferencia frente a la mejor alternativa. Por ejemplo: «Mejor «−z de la pieza hacia arriba»: ahorra 2,3 cm³ de soporte (≈ 0,7 g), apoya 83 cm² en la cama en vez de 10».

## Mapa de voladizos

Al activar la casilla **Mapa de voladizos** en el panel, el visor 3D colorea las caras de la pieza según su ángulo respecto a la vertical de construcción (−Z) y sus condiciones de apoyo:

| Color | Qué indica |
|---|---|
| **Verde** | Apoya directamente en la cama de impresión (primera capa). |
| **Azul** | Puente: tramo horizontal suspendido entre dos apoyos firmes. |
| **Ámbar** | Cerca del límite admisible o voladizo corto: se imprime bien si la ventilación de capa y el enfriamiento son adecuados. |
| **Rojo** | Pide soporte: la inclinación supera el voladizo admisible de su máquina y el filamento colapsará si no tiene material debajo. |

El umbral que separa el ámbar del rojo toma como base el «Voladizo máximo» medido en la probeta de calibración (45° por defecto si aún no ha calibrado).

## Soporte estimado

Unicomp calcula el volumen de las columnas verticales necesarias debajo de las zonas rojas en voladizo, proyectadas hacia abajo hasta la cama o hasta otra superficie de la propia pieza.

- **Volumen y masa:** las columnas de soporte no son macizas; se calculan con una densidad de extrusión de ≈ 25 %, correspondiente a la estructura habitual de soporte en FDM.
- **Tiempo y filamento:** el panel informa los gramos de filamento y los minutos adicionales estimados, con un margen de tolerancia de ±50 %.
- **Papel del laminador:** Unicomp no genera las mallas ni las trayectorias del soporte. Esa tarea corresponde al laminador (PrusaSlicer, Orca, Creality Print). Unicomp le muestra la estimación para que usted decida si le conviene reorientar la pieza o modificar el diseño para ahorrar material.

## Imprimibilidad

Antes de enviar el trabajo a fabricación, el bloque comprueba que la geometría sea viable en una impresora FDM. Si detecta defectos, los clasifica en avisos o bloqueos:

- **Paredes finas:** compara el espesor local con el diámetro de boquilla calibrado. Si una pared mide menos de 2 boquillas, muestra un aviso en ámbar; si mide menos de 1 boquilla, el laminador no podrá trazarla y se marca como «no se imprime».
- **Huecos que se cierran:** detecta ranuras o agujeros más estrechos que la variable `holgura_ajuste` calibrada. Advierte que la dilatación del plástico cerrará el orificio durante la impresión.
- **Islas:** detecta zonas o detalles de la pieza que comenzarían a depositarse flotando en el vacío en capas intermedias, sin apoyo debajo.
- **Puentes:** un tramo horizontal apoyado en sus dos extremos sale sin soporte (azul) si no pasa del «Puente máximo» calibrado; si pasa, se pinta en rojo y cuenta como soporte. El panel dice el puente más largo de la pieza.
- **Se puede volcar:** el centro de masas no cae sobre lo que apoya en la cama; póngale borde (brim) o gírela.
- **Pieza mayor que la cama:** si las dimensiones de la pieza exceden el volumen de impresión calibrado, la comprobación se marca en rojo y **bloquea Fabricar**.
- **Malla abierta:** si una malla importada no es estanca (manifold) o tiene aristas no cerradas, se marca en rojo y **bloquea Fabricar**.
- **Roscas menores a M6:** las roscas métricas impresas de diámetros pequeños (M3, M4 o M5) carecen de resistencia y pierden definición en FDM. El asistente propone sustituirlas por un inserto térmico de latón o un alojamiento para tuerca cautiva.

## Holguras y tolerancias

El plástico se contrae y expande al enfriarse. Para que las piezas ensamblen a la primera, Unicomp incluye variables del sistema vinculadas a la calibración de su máquina:

- `holgura_ajuste`: ajuste que desliza o gira libremente (holgura radial entre eje y agujero).
- `holgura_apriete`: cuánto se agranda el radio de un agujero para insertar a presión un rodamiento metálico o un eje rígido (por ejemplo, un rodamiento 608 o una varilla de Ø8 mm) usando la mano y sin que se caiga.
- `holgura_rosca`: holgura radial para roscas métricas modeladas e impresas.

Estas tres variables provienen del panel «Calibración de la impresora» y son **nombres reservados**: usted no puede crear variables manuales que se llamen así.

### Uso en el CAD

- **Operación Holgura:** en el contexto Pieza, la operación «Holgura» desplaza las caras seleccionadas (planas o cilíndricas) la distancia indicada por la variable de calibración.
- **Asistente de agujeros:** al taladrar en una pieza impresa, el asistente aplica de forma automática:
  - `holgura_rosca` en el perfil de cualquier rosca modelada.
  - `2*holgura_ajuste` en los alojamientos de tuerca cautiva, garantizando que la tuerca entre sin atascarse.

Al recalibrar la impresora, todas las operaciones que utilicen estas variables se regeneran automáticamente en segundo plano.

## 3MF con materiales

Al exportar desde Mecánica › **Fabricar** (botón **Exportar SVG, DXF, plantillas PDF, STL y 3MF…**), las camas de impresión se guardan en formato 3MF dentro de la carpeta `impresion\`.

Cada archivo 3MF exportado incluye:

- **Objetos y materiales:** cada cuerpo lleva el nombre y el color del plástico configurado en su material (PLA, PETG, ABS).
- **Ajustes de laminación por objeto:** viajan definidos la altura de capa (por ejemplo 0,2 mm), el número de perímetros y el porcentaje de relleno de cada pieza.
- **Compatibilidad con laminadores:** el archivo se abre directamente en PrusaSlicer, Orca / Bambu Studio y Creality Print. Cada objeto entra ya colocado en la cama y conserva sus parámetros asignados, sin necesidad de configurarlos a mano en el laminador.

## Preguntas frecuentes

**¿Unicomp genera los soportes de impresión?** No. Unicomp calcula el volumen, tiempo y costo estimado del soporte para evaluar la orientación de la pieza. La generación de las estructuras de soporte corresponde al laminador.

**¿Qué pasa si mi pieza no cabe en la cama?** La comprobación saldrá en rojo y el botón de exportación en Fabricar quedará bloqueado. Deberá orientar la pieza en diagonal, reducir su tamaño o partirla en varias piezas con uniones de ensamble.

**¿Por qué no se recomiendan roscas impresas por debajo de M6?** En boquillas habituales de 0,4 mm, el paso de rosca inferior a 1 mm (como en M3, M4 o M5) queda redondeado por el plástico fundido y los filetes se barren con facilidad. Unicomp sugiere usar insertos térmicos o tuercas cautivas.

**¿Puedo definir una variable llamada `holgura_ajuste`?** No. Los nombres `holgura_ajuste`, `holgura_apriete` y `holgura_rosca` están reservados por Unicomp para los valores procedentes de la probeta de calibración.
