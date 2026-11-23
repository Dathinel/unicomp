# Trabajar en grupo: comentarios e historial

El panel **Equipo** (pestaña «Equipo» del panel derecho, **Ctrl+Mayús+K** o Ver › Panel Equipo) sirve para que un grupo deje notas sobre el montaje y guarde versiones con nombre. Todo vive en la **carpeta del proyecto** (`.unicompdir`, ver [proyecto-en-carpeta.md](proyecto-en-carpeta.md)): sin red, sin cuenta y sin servidor. Si compartís la carpeta por OneDrive, Git o un USB, los demás ven lo mismo al abrirla.

Con un `.unicomp` (el zip de entregar) o un montaje sin guardar, el panel pide guardarlo antes como **Proyecto en carpeta** (Archivo › Guardar como).

## Quién eres

Los comentarios y las versiones se firman con tu **alias** y tu color (Preferencias › Equipo). Unicomp no lee tu correo, tu nombre de Windows ni tu cuenta de GitHub: solo el alias. La primera vez que comentas o guardas una versión sin alias, te lo pide.

## Una carpeta, una persona a la vez

Al abrir un proyecto en carpeta, Unicomp deja `equipo/abierto-por.json` con tu alias y lo renueva cada 30 segundos. Si otra persona lo abre mientras tú lo tienes, su Unicomp le dice «Ana lo tiene abierto desde las 10:42» y lo abre **en solo lectura**: puede mirar y comentar, pero **Guardar** no escribe en la carpeta (Guardar como a otra carpeta sí), y tampoco se guardan versiones ni se restaura. Si Unicomp no puede escribir el candado (una carpeta sin permiso), lo avisa una vez y lo sigue intentando cada 30 segundos. Cuando cierras, o si tu equipo deja de responder más de 90 segundos, la otra persona ya puede guardar y Unicomp se lo avisa. Si cierras la ventana mientras se guarda (por ejemplo, esperando a que otra instancia acabe su guardado en la misma carpeta), Unicomp espera a que termine; si tarda más de 20 segundos, lo avisa y no cierra, para no dejar la carpeta a medias. Abrir un proyecto mientras otro lo está guardando espera a que acabe sin trabar la ventana, y un proyecto en una carpeta de solo lectura (la del profesor) se abre sin escribir nada en ella.

## Comentarios

1. Elige lo que quieres comentar: una pieza, un pin, un cable (en Montaje o en Esquema), una pieza en Mecánica o una operación del árbol del CAD. Sin nada elegido, el comentario es del proyecto.
2. En **Comentar en** sale lo elegido y, según la pestaña, también: la **línea del cursor** del programa (en Código, si el programa va dentro del montaje), el **paso de la guía** abierta, **el punto que mira la vista** del 3D y **la animación** de la pieza elegida (con el panel de animación abierto).
3. Escribe y pulsa **Comentar**. Para avisar a alguien, escribe `@Alias` («@Ana María»): el panel le cuenta las menciones abiertas. Cuenta el alias más largo que encaja: «@Ana María» no es una mención a «Ana». No hay correos ni avisos fuera de Unicomp.
4. Cada hilo tiene **Responder**, **Ir** (vuelve a la pestaña y a la cámara del 3D que había al escribirlo, y elige lo comentado: la pieza, el pin, la operación en su árbol, la línea del código, el paso de la guía —si ya está abierto— o la animación; un cable sin tendido en el 3D se elige en el esquema) y **Resolver** (se oculta y queda en «Resueltos»; **Reabrir** lo devuelve).

En el lienzo, cada objeto con hilos abiertos lleva una **chincheta**; en Código, un punto del color del autor en el margen de la línea comentada (sigue a su texto si añades líneas encima); en el panel de animación, un globo con el número de hilos en la fila del objeto. En las demás vistas, la **chincheta** del color de quien escribió: en el 3D sobre la pieza, en medio del cable o en el punto; en Mecánica sobre la pieza (los de una operación del CAD, sobre la pieza que la usa); en el esquema junto al símbolo, con el número de hilos (un clic abre el hilo en el panel). Capas › Comentarios las oculta.

El filtro de arriba enseña los hilos **de esta vista** (lo eléctrico en Montaje y Esquema, las piezas en Mecánica, el código en Código), **todos los abiertos** o **los resueltos**. Los pasos de la guía salen en «Todos los abiertos».

El comentario se ancla al objeto por su identificador interno, no por su nombre ni por su sitio en pantalla: si R3 pasa a llamarse R7, el hilo la sigue; si la borras (o le cambias el modelo por uno sin ese pin, o abres otra guía), el hilo queda **«Sin ancla: era R7 (10k)»** con todo su texto. Lo último que se sabe de cada ancla se guarda al comentar y al guardar el proyecto.

Los comentarios se guardan al momento en `equipo/comentarios.json`, aparte del montaje: no pasan por Deshacer, restaurar una versión no los toca y no viajan dentro del `.unicomp` que se entrega. El informe solo los lleva si marcas **«Anexo de comentarios resueltos»** (apagado de fábrica).

## Historial

En la sección **Historial**:

- **Guardar versión** con un nombre («Antes de cambiar a ESP32-S3») y una nota opcional. Se guarda lo que tienes delante, aunque no hayas pulsado Guardar, con el código de los micros. Unicomp guarda además una versión automática al exportar a fabricación, a STEP u OBJ y al guardar el informe.
- **Comparar con ahora** lista los cambios entre esa versión y lo de ahora, por objeto y en el idioma del montaje, con signo y color: añadido (verde, «+»), quitado (rojo, «−») o cambiado (ámbar, «~»): valor, modelo, nombre, redes que se unen, se separan, se forman o se deshacen, piezas movidas en el 3D (con los milímetros), cables con otra ruta, operaciones y cotas del CAD («Caja › Redondeo 1: radius 2 → 3»), su orden, el material, animaciones (destino, claves añadidas, quitadas, movidas en el tiempo, extrapolación, cámaras y marcadores) y el código («+2 −1 líneas»).
- **En el lienzo**, con «Colorear en el lienzo», el 3D y el esquema pintan lo mismo: las piezas y los cables añadidos en verde, los cambiados en ámbar y las piezas y los cables quitados en rojo fantasma donde estaban. El **deslizador** «Versión ◀ ▶ Ahora» lleva las piezas movidas de su sitio de la versión al de ahora. En Mecánica, las piezas cambiadas también se tiñen. «Cerrar la comparación» lo quita.
- **Ver** en un archivo de código lo enseña **lado a lado**: la versión a la izquierda (lo quitado en rojo) y ahora a la derecha (lo puesto en verde).
- **Restaurar ▾** en una versión: **todo el proyecto** o **solo una sección** (el circuito con su 3D y esquema, la mecánica, la animación o el código). Antes guarda lo de ahora como versión («Antes de restaurar la mecánica de la v3») y después deja otra con lo restaurado: nunca se borra nada. En el montaje, Ctrl+Z lo deshace; el código vuelve con la versión «Antes de restaurar».
- En la lista de cambios, **Restaurar** junto a una línea devuelve solo ese objeto, en un paso de deshacer:
  - una **pieza** vuelve como estaba: su valor, nombre, sitio, símbolo y sus cables (los de ahora se quitan). Si su hueco ya está ocupado o la placa no existe, vuelve **suelta** en el mismo sitio y la barra de estado lo dice. Si otra pieza tiene ya su nombre, avisa y no hace nada;
  - una **operación del CAD** (un redondeo, una cota de su boceto) vuelve sola, sin tocar las demás ni el material; si se había quitado, vuelve tras la que la precedía;
  - un cambio de la pieza del CAD que no es de una operación (el material, sus variables, el orden) dice **«Restaurar la pieza entera…»** y lo pregunta antes.

Las versiones son archivos `.unicomp` en `.unicomp-historial/` dentro de la carpeta, con su índice `versiones.json`. Para que no crezca sin fin, Preferencias › Equipo dice cuántas **automáticas** se guardan (20 de fábrica); las que guardas tú con nombre no se borran nunca. La copia «Antes de restaurar» tampoco se borra nunca, y los números de versión no se repiten aunque se borren las viejas. Guardar el proyecto no las toca y el `.gitignore` que escribe Unicomp (también el de un proyecto de una versión anterior) las deja fuera de Git, igual que el candado; los comentarios sí van a Git, porque son del grupo.

## Lo que todavía no hay

- Las piezas mecánicas **quitadas** no se pintan en rojo fantasma (la escena de Mecánica solo tiene las mallas de lo de ahora); salen en la lista.
- Ramas, unir versiones de dos personas y Git (E3), tareas y partes (E4) y trabajar a la vez por la sala (E5).
