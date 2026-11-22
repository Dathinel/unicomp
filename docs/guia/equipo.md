# Trabajar en grupo: comentarios e historial

El panel **Equipo** (pestaña «Equipo» del panel derecho, **Ctrl+Mayús+K** o Ver › Panel Equipo) sirve para que un grupo deje notas sobre el montaje y guarde versiones con nombre. Todo vive en la **carpeta del proyecto** (`.unicompdir`, ver [proyecto-en-carpeta.md](proyecto-en-carpeta.md)): sin red, sin cuenta y sin servidor. Si compartís la carpeta por OneDrive, Git o un USB, los demás ven lo mismo al abrirla.

Con un `.unicomp` (el zip de entregar) o un montaje sin guardar, el panel pide guardarlo antes como **Proyecto en carpeta** (Archivo › Guardar como).

## Quién eres

Los comentarios y las versiones se firman con tu **alias** y tu color (Preferencias › Equipo). Unicomp no lee tu correo, tu nombre de Windows ni tu cuenta de GitHub: solo el alias. La primera vez que comentas o guardas una versión sin alias, te lo pide.

## Comentarios

1. Elige lo que quieres comentar: una pieza, un pin, un cable (en Montaje o en Esquema), una pieza en Mecánica o una operación del árbol del CAD. Sin nada elegido, el comentario es del proyecto. El panel dice «Comentar en: …».
2. Escribe y pulsa **Comentar**. Para avisar a alguien, escribe `@Alias` («@Ana María»): el panel le cuenta las menciones abiertas al abrir el proyecto. No hay correos ni avisos fuera de Unicomp.
3. Cada hilo tiene **Responder**, **Ir** (elige y centra lo comentado) y **Resolver** (se oculta y queda en «Resueltos»; **Reabrir** lo devuelve).

El filtro de arriba enseña los hilos **de esta vista** (lo eléctrico en Montaje y Esquema, las piezas en Mecánica), **todos los abiertos** o **los resueltos**.

El comentario se ancla al objeto por su identificador interno, no por su nombre ni por su sitio en pantalla: si R3 pasa a llamarse R7, el hilo la sigue; si la borras, el hilo queda **«Sin ancla: era R7 (10k)»** con todo su texto.

Los comentarios se guardan al momento en `equipo/comentarios.json`, aparte del montaje: no pasan por Deshacer, restaurar una versión no los toca, y exportar a fabricación o al informe no los lleva. Tampoco viajan dentro del `.unicomp` que se entrega.

## Historial

En la sección **Historial**:

- **Guardar versión** con un nombre («Antes de cambiar a ESP32-S3») y una nota opcional. Se guarda lo que tienes delante, aunque no hayas pulsado Guardar, con el código de los micros. Unicomp guarda además una versión automática al exportar a fabricación y al guardar el informe.
- **Comparar con ahora** lista los cambios entre esa versión y lo de ahora, por objeto y en el idioma del montaje: piezas añadidas (verde, «+»), quitadas (rojo, «−») o cambiadas (ámbar, «~»): valor, modelo, nombre, redes que se unen o se separan, piezas movidas en el 3D (con los milímetros), cables con otra ruta, operaciones del CAD («Caja › Redondeo 1: radius 2 → 3»), cotas de boceto, material, claves de animación y líneas de código («+2 −1 líneas», con **Ver** para la diferencia).
- **Restaurar** devuelve la versión entera. Antes guarda lo de ahora como versión («Antes de restaurar la v3») y después deja otra («Restaurada la v3»): nunca se borra nada. En el montaje, Ctrl+Z lo deshace; el código vuelve con la versión «Antes de restaurar».
- En la lista de cambios, **Restaurar** junto a una pieza, una pieza mecánica o una del CAD devuelve solo esa como estaba (su valor, nombre, sitio y cables), en un paso de deshacer. Si otra pieza tiene ya ese nombre, avisa y no hace nada.

Las versiones son archivos `.unicomp` en `.unicomp-historial/` dentro de la carpeta, con su índice `versiones.json`. Guardar el proyecto no las toca.

## Lo que aún no hay

- Las **chinchetas** sobre el lienzo (3D, esquema, código y animación): por ahora los comentarios solo se ven en el panel. Tampoco se puede anclar todavía a un punto 3D libre, una línea de código, un paso de la guía o una clave de animación desde la app (el formato ya lo admite).
- La **vista en color con deslizador** entre dos versiones sobre el 3D y el esquema, y la vista de código lado a lado: la lista de cambios va en el panel.
- **Restaurar solo una sección** («el código de la v7»).
- El **anexo de comentarios** del informe y la cámara guardada con el comentario.
- Ramas, unir versiones de dos personas y Git (E3), tareas y partes (E4) y trabajar a la vez por la sala (E5).
