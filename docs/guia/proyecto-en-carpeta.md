# Proyecto en carpeta y equipo

Unicomp guarda los montajes en dos formatos: el archivo comprimido `.unicomp` y el proyecto en carpeta `.unicompdir`. La carpeta de proyecto está pensada para trabajar en equipo, usar sistemas de control de versiones como Git y sincronizar a través de servicios en la nube como OneDrive o Google Drive, separando el circuito, la mecánica, el código y el esquema en archivos de texto independientes.

## Cuándo usar cada formato

| Formato | Cuándo usarlo | Ventajas |
|---|---|---|
| Archivo comprimido (`.unicomp`) | Entregar prácticas al profesor, compartir por correo o trabajar individualmente | Todo queda en un solo archivo zip autocontenido, fácil de mover y enviar |
| Proyecto en carpeta (`.unicompdir`) | Trabajar en grupo, usar Git o sincronizar con OneDrive o Google Drive | Archivos de texto por sección, diferencias limpias línea por línea y sin conflictos binarios |

## Cómo guardar y abrir una carpeta

### Guardar como carpeta

1. Elige **Archivo › Guardar como…** (o pulsa Ctrl+S si el montaje todavía no se ha guardado).
2. En el desplegable de tipo de archivo, selecciona **Proyecto en carpeta, para Git u OneDrive (.unicompdir)**.
3. Elige el nombre de la carpeta (o selecciona una carpeta vacía) y pulsa **Guardar**.

Al guardar en carpeta:
- Unicomp solo reescribe los archivos cuyo contenido haya cambiado de verdad; los archivos que no cambian conservan su fecha y contenido intactos.
- Se borran automáticamente los archivos de piezas o secciones que ya no forman parte del montaje.
- No se tocan archivos ocultos ni la carpeta `.git`, ni lo que pongas tú junto al proyecto fuera de `cad/`, `codigo/` y `mecanica/` (un `README.md`, una licencia, una carpeta de informes): Unicomp solo borra lo suyo.
- Si la carpeta elegida ya tiene archivos y no es un proyecto de Unicomp (no tiene `unicomp.json`), la app se niega a guardar para no sobrescribir ni borrar documentos ajenos.

### Abrir un proyecto en carpeta

1. Elige **Archivo › Abrir…** (Ctrl+O).
2. Entra en la carpeta `.unicompdir` y selecciona su archivo `unicomp.json`.
3. Pulsa **Abrir**.

La lista de **Archivo › Recientes** y la pantalla de inicio recuerdan la carpeta del proyecto y la abren con un solo clic. El autoguardado funciona exactamente igual que con un archivo `.unicomp`: guarda copias periódicas de seguridad y, si la app se cerró de forma inesperada, al volver a abrir el proyecto ofrece recuperar la copia si detecta que es más reciente que los archivos de la carpeta.

## Qué hay dentro de la carpeta

Al guardar como `.unicompdir`, el montaje se reparte en varios archivos en formato JSON canónico (dos espacios de sangría, orden fijo de claves y saltos de línea LF), archivos de código y modelos 3D:

| Archivo o carpeta | Qué guarda |
|---|---|
| `unicomp.json` | Versión del formato, alumno, asignatura, notas, la guía abierta y qué archivo lleva cada sección |
| `circuito.json` | Circuito lógico: los componentes en el orden en que se colocaron, cada uno con su `uid`, y los cables con su identificador |
| `montaje3d.json` | Disposición física en 3D: protoboards, posición y rotación de componentes y cables |
| `esquema.json` | Esquema: dónde está cada símbolo y por dónde van sus cables |
| `medidas.json` | Las medidas anotadas con el multímetro |
| `mecanica.json` | Mecánica: materiales, piezas, relaciones, estudios y variables (el árbol de cada pieza modelada va en `cad/`) |
| `cad/<pieza>.json` | Definición paramétrica de cada pieza modelada en el CAD (un archivo por pieza) |
| `animacion.json` | Pistas, acciones, marcadores y claves de la animación |
| `codigo/…` | Programas de los microcontroladores (`.ino`, `.cpp`, `.h`, `.py`) tal cual en texto |
| `mecanica/*.stl` | Mallas de piezas mecánicas importadas (STL binario) |
| `cad/importado/…` | Cuerpos importados de formatos externos como STEP (`.brep`) |
| `.unicomp-cache/` | Miniatura (`miniatura.png`) y caché de formas del CAD (`cad/cache/`), descartable |
| `.gitignore` | Creado por Unicomp si falta, para que Git ignore `.unicomp-cache/` |
| `.gitattributes` | Creado por Unicomp si falta, para fijar finales de línea LF en JSON y código, y marcar binarios |

## Qué ve Git al cambiar algo

Con un archivo `.unicomp`, cualquier edición cambia el zip binario entero y Git solo registra un bloque opaco que no se puede comparar ni mezclar. Con `.unicompdir`, cada sección tiene su archivo de texto con orden canónico, por lo que Git solo ve las líneas modificadas.

Por ejemplo, si mueves la resistencia R2 en la protoboard 3D sin cambiar su valor ni sus conexiones:
- `montaje3d.json` cambia tres líneas: la posición de R2, su hueco y el extremo del cable que la enchufa.
- `circuito.json` no cambia ninguna línea, ya que el circuito lógico y los componentes son idénticos.
- `esquema.json` no cambia ninguna línea.

Al ejecutar `git diff` o revisar los cambios en GitHub, verás con claridad qué se movió en el espacio 3D sin ruido en el resto de los archivos.

## Pasar de un formato a otro

Puedes cambiar de formato en cualquier momento mediante **Archivo › Guardar como…**:
- De zip a carpeta: abre el `.unicomp` y guárdalo como **Proyecto en carpeta, para Git u OneDrive (.unicompdir)**.
- De carpeta a zip: abre el `unicomp.json` de la carpeta y guárdalo como **Montaje de Unicomp (.unicomp)**.

La conversión es determinista: si tomas un `.unicomp`, lo guardas como carpeta `.unicompdir` y vuelves a guardarlo como `.unicomp` sin modificar nada, obtienes exactamente el mismo archivo zip byte a byte.

## Renombrar no rompe nada

Cada componente del circuito lleva un `uid` (identificador inmutable) que se asigna automáticamente al crearlo.

Si renombras una pieza en el circuito (por ejemplo, cambias R1 por R7):
- Su `uid` no cambia.
- El nombre visible pasa a ser R7, pero Unicomp sabe que sigue siendo el mismo componente.
- Esto evita que los comentarios, el comparador de versiones o la unión (cuando llegue) confundan renombrar una pieza con borrar una y crear otra distinta.

Los montajes antiguos de la versión 4 (creados antes de la ronda E0) no incluían `uid`. Al abrirlos en Unicomp, reciben automáticamente identificadores deterministas calculados a partir de su referencia original, de modo que siempre abren con los mismos identificadores.

## Identidad en el equipo (Preferencias › Equipo)

En **Preferencias › Equipo** configuras cómo te identificarán tus compañeros en el proyecto:
- **Alias**: tu nombre o apodo (hasta 40 caracteres). No se permite escribir una dirección de correo; si contiene `@`, la app lo avisa y te pide que uses solo un alias para proteger tu privacidad.
- **Iniciales**: hasta 3 caracteres (se calculan a partir del alias, pero puedes cambiarlas).
- **Color**: uno de los 8 colores con nombre de la paleta (Azul, Verde, Naranja, Morado, Rojo, Turquesa, Rosa, Marrón).

Unicomp nunca lee tu correo de Git, el nombre de tu cuenta de Windows ni tus datos personales. En el proyecto solo se comparte tu alias, tu color y tus iniciales, y solo cuando se comente o se guarde una versión (panel Equipo: ver [equipo.md](equipo.md)).

## Qué no hacer

- **Si al abrir dice que el proyecto no cuadra con su índice**, algún archivo no es el que escribió el último guardado: o otro equipo lo está guardando o sincronizando (espera y vuelve a abrirlo), o se unieron ramas de Git o se tocó a mano. Unicomp no abre esa mezcla sin preguntarte: **Abrir lo que hay en disco** lo lee tal cual y al guardar rehace el índice. Un archivo de código que añadas a la carpeta (un `.h`) se abre con el proyecto y guardar no lo borra.
- **No edites los JSON a mano mientras la app tiene el proyecto abierto**: Unicomp conserva el estado del montaje en memoria. Si editas un archivo con un editor externo mientras Unicomp está abierto, la aplicación sobrescribirá el archivo al guardar o al autoguardar. Para editar un JSON a mano, cierra antes Unicomp.
- **No metas una carpeta de proyecto dentro de otra**: no guardes un proyecto `.unicompdir` dentro de otra carpeta `.unicompdir`. Anidar proyectos confunde la detección de archivos y cachés: el de fuera vería los archivos del de dentro como suyos al exportarse a `.unicomp`.
- **No guardes en carpetas con archivos de otros programas**: Unicomp rechaza guardar en carpetas con archivos que no pertenezcan a un proyecto previo, protegiendo tus documentos de borrados accidentales.
