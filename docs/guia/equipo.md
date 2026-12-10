# Trabajar en grupo: comentarios, versiones, Git y tareas

El panel **Equipo** (pestaña «Equipo» del panel derecho, **Ctrl+Mayús+K** o Ver › Panel Equipo) permite comentar, guardar y unir versiones, repartir tareas y compartir por Git. Todo vive en la **carpeta del proyecto** (`.unicompdir`, ver [proyecto-en-carpeta.md](proyecto-en-carpeta.md)). Los comentarios, el historial y las tareas funcionan sin cuenta ni red; GitHub necesita una cuenta y un repositorio. Si compartís la carpeta por OneDrive, Git o un USB, los demás ven lo mismo al abrirla.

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

## Unir versiones

En **Tareas y Git**, elige la **versión base común** y la **versión de la otra rama**, ambas del historial local, y pulsa **Unir con lo de ahora**. La tercera entrada es lo que tienes abierto, incluido el código sin guardar. La base debe ser la versión de la que partieron ambos trabajos. Antes de guardar la unión aceptada queda una versión **Antes de unir**.

Los cambios en objetos diferentes o en propiedades diferentes del mismo objeto se unen. Dos valores para la misma propiedad, o borrar un objeto que la otra persona editó, requieren elegir. El diálogo **Unir** ofrece **Quedarme con lo mío**, **Con lo suyo** y **Ver los dos**; muestra los cambios y los colorea en el lienzo. **Aceptar** permanece deshabilitado mientras haya conflictos o falte una comprobación.

Además de comparar el texto, Unicomp comprueba el circuito, los pines usados en el programa, la mecánica y la regeneración del CAD. Un corto nuevo o un GPIO que la placa nueva no tiene bloquean la aceptación. Resolver un error del circuito recupera la sección elegida junto con el montaje y el código para mantenerlos coherentes. Si falta el kernel del CAD o la biblioteca mecánica, hay que recuperarlos antes de aceptar. Las operaciones insertadas en el mismo lugar se ordenan por fecha, con el identificador como desempate, y se avisa; las operaciones antiguas sin fecha usan su identificador.

## Compartir, traer y enviar con Git

Hace falta **Git para Windows** instalado (`git.exe` disponible). En esta ronda Unicomp no instala MinGit. Cada persona trabaja en su copia del proyecto.

1. Guarda el proyecto en una carpeta independiente, fuera de otro repositorio. Pon tu alias en Preferencias › Equipo.
2. Crea un repositorio vacío en GitHub y pega su URL en **Repositorio de GitHub existente**. **Compartir en GitHub** configura el repositorio local y sus controladores, confirma los cambios y los envía. La creación del repositorio y la autenticación corresponden a GitHub y Git; Unicomp no guarda credenciales.
3. Lee el aviso: el historial de Git es permanente y lo ve quien tenga acceso. Configura en Git tu correo privado `noreply` antes de compartir. Unicomp configura únicamente `user.name` con tu alias, en ese repositorio; no cambia el correo ni la configuración global.
4. **Crear rama** abre una rama nueva con el nombre escrito, por persona o parte. **Enviar mis cambios** añade los archivos del proyecto, crea un commit si hace falta y envía la rama actual a `origin`.
5. **Traer cambios** exige el proyecto guardado y el árbol de Git limpio. Trae de `origin`, usa la rama de seguimiento (o `origin/<rama actual>`) y abre **Unir** para comprobar el proyecto completo. Si tienes cambios locales pendientes, confírmalos antes con Git; el historial de Unicomp es independiente de los commits.
6. Puedes cerrar el diálogo con **Revisar después**. Las tres versiones quedan en `.unicomp-union/` (local, excluida de Git); **Revisar unión pendiente** o volver a abrir el proyecto permiten retomarla. Aceptar guarda el resultado, lo añade al índice de Git y recarga el documento desde disco; **Enviar mis cambios** termina el commit y el envío. Mientras quede una unión pendiente, no se permite enviar ni crear otra rama.

Mientras Git trabaja, el documento queda **desfasado respecto al disco**: no se puede guardar el montaje, guardar como, guardar código ni generar una copia de autoguardado con la memoria anterior. Un error o una edición durante la operación conserva ese bloqueo. **Recargar desde disco** sustituye lo abierto por los archivos actuales (si tienes cambios sin guardar, pregunta antes) y permite guardar cuando la carga termina correctamente; con una unión de Git aún pendiente de revisar enseña el árbol provisional, pero guardar sigue bloqueado hasta aceptar la unión. Con el documento desfasado aparece también **Volver a Antes de unir**: pregunta, guarda lo que hay ahora en Historial («Antes de volver a Antes de unir»), deja la unión de Git (sin borrar nada del árbol) y vuelve a la copia del montaje y el código anteriores. Una revisión pendiente se puede resolver con el guardado bloqueado; el resultado solo pasa al documento después de escribirlo y recargarlo. Git, la lectura del historial y la preparación de las uniones se ejecutan fuera del hilo de interfaz.

Renombrar una pieza y reutilizar su nombre para otra no cambia el destino de los enlaces: cada enlace guarda la identidad de su componente. Una referencia antigua ambigua exige recuperar y guardar las versiones originales; no se adivina su destino. Los comentarios y cadenas con `=======` no se consideran conflictos. Solo se reconocen las tres líneas completas y ordenadas de marcadores en archivos que Git haya declarado en conflicto.

Los controladores `merge=unicomp` y `diff=unicomp` se registran solo en ese repositorio. Un conflicto de JSON queda en `equipo/conflictos.json`, con JSON legible, sin marcadores de texto incrustados. El código se une por líneas y sus conflictos se muestran con marcadores en **Ver los dos**. Los conflictos de otros archivos, como un README, deben resolverse con Git antes de aceptar. `git diff --textconv` muestra las propiedades por objeto; la web de GitHub no ejecuta el controlador local de Unicomp. Las rutas del controlador son locales: cada colaborador debe configurarlo en su copia.

## Miembros, tareas y avance

En **Tareas y Git**, escribe alias, color, iniciales y partes separadas por comas; **Guardar miembro** crea o actualiza a esa persona. Las partes reparten el trabajo y no conceden permisos: todos pueden editar.

Para una tarea, escribe título, responsable y parte, elige una fecha opcional y el ancla, y pulsa **Añadir tarea**. Puedes anclarla a los mismos objetos que un comentario. **Ir al ancla** vuelve al objeto. El estado pasa por **Por hacer**, **En curso**, **En revisión** y **Hecha**. **Crear tareas de los avisos rojos** es opcional y evita repetir una tarea abierta con el mismo título.

El panel y las tarjetas de proyectos recientes de Inicio muestran las tareas hechas sobre el total, por parte y por persona. **Actualizar equipo** vuelve a leer los datos de la carpeta. Miembros y tareas se guardan en `equipo/miembros.json` y `equipo/tareas.json`, separados del montaje y los comentarios; van con la carpeta y con Git, pero no dentro del `.unicomp` de entrega.

## Autoría en el informe

En el informe, **Quién hizo qué** está **apagado por defecto** y aparece para proyectos en carpeta. Al marcarlo, tanto HTML como Word incluyen las partes y responsables declarados y un resumen del historial local disponible: objetos creados o cambiados por alias y sección. El historial local no se obtiene de los commits de Git. La tabla lleva la aclaración: **mide cambios, no esfuerzo**; quien pensó la solución puede tener pocas ediciones. Las tareas y los comentarios no se añaden a esa tabla.

## Lo que todavía no hay

- Las piezas mecánicas **quitadas** no se pintan en rojo fantasma (la escena de Mecánica solo tiene las mallas de lo de ahora); salen en la lista.
- Descargar MinGit desde la app, crear repositorios de GitHub desde la app y trabajar a la vez por la sala (E5).
- Sin Git, el selector une instantáneas del historial; no hay un gestor de ramas locales con nombre ni detección automática de las copias en conflicto de OneDrive.
