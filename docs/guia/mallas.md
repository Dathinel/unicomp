# Mallas, materiales y luces

En **Mecánica › Pieza**, abre **Malla y material PBR**. El detalle de malla se suma al cuerpo CAD y se guarda en el mismo `.unicomp`. El historial permite deshacer sus cambios con Ctrl+Z.

## Editar un detalle

Pulsa **Nuevo detalle cúbico (2 mm)** y elige vértice, arista o cara por su número. La selección con ratón en la vista 3D queda para otra tarea.

Escribe X, Y, Z separados por comas y con punto decimal. **G** mueve en milímetros, **R** gira en grados y **S** escala por factores. **E** extruye la cara y **I** inserta una cara interior. Los botones **Bisel (Ctrl+B)** y **Cortar en bucle (Ctrl+R)** completan la edición. Puedes activar simetría X, seleccionar vértices enlazados, separar o unir detalles y elegir normales suaves.

## Modificadores

Añade espejo, matriz lineal o circular, subdivisión Catmull–Clark, solidificación, bisel, diezmado o booleanas. Cada modificador tiene sus parámetros y se puede quitar. El diezmado usa una proporción entre 0 y 1; las booleanas requieren mallas estancas. Las herramientas booleanas del panel parten de un cubo.

## Material PBR

Ajusta color hexadecimal, metálico, rugosidad, opacidad y emisión. Las rutas PNG opcionales cargan texturas de color y normales. **Aplicar material** guarda un paso del historial y actualiza la vista. El GLB exportado incorpora material, UV y texturas.

## Luces de la escena

Configura hasta cuatro luces puntuales, focos, áreas o soles. Sus posiciones y tamaños están en metros; las direcciones son vectores y el cono se expresa en grados. Ajusta color `#RRGGBB`, potencia, **Sombras** y **Ambiente**. Una ruta `.hdr` carga un ambiente HDRI; una ruta vacía conserva el actual y **Quitar HDRI** lo retira. **Aplicar luces** valida y guarda con deshacer. La primera luz proyecta sombras en la vista 3D y el vídeo; las demás aportan iluminación.

Los proyectos que no tienen configuración de luces conservan la iluminación anterior.

## Blender y Cycles

Instala Blender aparte y configura su ejecutable en **Preferencias** o en el campo del panel. **Abrir detalle en Blender** permite editar el GLB; usa **Devolver a Unicomp** en el panel de Blender para recuperar el detalle y conservar sus metadatos.

Escribe una ruta PNG y pulsa **Render de calidad con Cycles** para crear una portada con material, luces y ambiente de la escena. Cycles se ejecuta sin ventana, muestra avance y admite cancelación. Si Blender no está instalado, se muestra el motivo. El proceso termina antes de completar o cancelar la operación.
