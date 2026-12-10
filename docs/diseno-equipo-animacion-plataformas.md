# Diseño de animación y vídeo, trabajo en grupo y Mac/Linux (15-nov-2026)

Daniel, el 15-nov: «Una animación sería bueno también para exportar, a la misma lógica que Blender. ¿Y cómo se podría implementar el trabajo grupal? Es normal hacer trabajos grupales y no siempre una sola persona hace todo […]. ¿Cómo funcionaría el tema para múltiples personas en un solo proyecto, más allá de guardarlo y que otra persona lo abra donde lo dejó, aparte de dejar comentarios? ¿En una pestaña diferente o en una parte del CAD? […] Además, con este lenguaje e interfaz, ¿cómo funcionaría la compatibilidad para Mac o Linux?»

Después respondió dos cosas que este documento incorpora: el servidor del trabajo en grupo lo hospeda **una instancia de Unicomp en el PC más potente del grupo** y los demás se conectan «a lo Tailscale» pero dentro de la app, con el alcance limitado por seguridad (§8.6); y para Mac y Linux prefiere **«apps diferentes para cada sistema operativo, diseñadas pensando en el mejor lenguaje tanto para el sistema como para la app»**, no reescribir (§9.5).

Es diseño, no código. Sigue el patrón de `diseno-cad.md` y `diseno-micros-fisica.md`: lo que distingue a Unicomp es propio y lo pesado entra por DLL o por proceso. La vara de medir es Rodaje. Rondas: **A0–A4** (animación), **E0–E5** (equipo) y **X0–X4** (plataformas), que encajan con C*, M*, F* y P*. Fuentes numeradas [Vn], [Gn] y [Pn] al final; lo marcado **(verificar)** se confirma en la primera ronda de su parte.

Material leído: `CLAUDE.md`, `plan.md`, `decisiones.md` (D-001 a D-016), `hoja-de-ruta.md`, `diseno-cad.md`, `diseno-mecanica.md`, `diseno-micros-fisica.md`, `Circuit/Circuit.cs`, la carpeta `src/Unicomp.App`; en Rodaje, `docs/arquitectura/exportacion.md`, `docs/legal.md`, `docs/formato-proyecto.md`, `docs/protocolo-modulos.md`, `src/Rodaje.Core/Model/Effects.cs` (keyframes) y `src/Rodaje.Media/Export/FfmpegPipeSink.cs`.

## 0. Resumen (propuesta D-017)

| # | Decisión | Por qué, en una línea |
|---|---|---|
| 1 | **Animación con el modelo de Blender:** acciones con F-curves por canal (constante, lineal, Bézier con manejadores auto-limitados, más las facilidades de Rodaje), hoja de claves, editor de curvas, marcadores y cámaras ligadas a marcadores. Tiempo en *ticks* de Rodaje (705 600 000 por segundo) | Es lo que el alumno conoce de Blender y cada cuadro cae exacto en el cuadro de Rodaje |
| 2 | **Animaciones generadas** que se convierten en claves editables: montaje paso a paso desde la guía, explosionado y ensamblado desde el CAD, giro alrededor y **simulación grabada** (corrientes, LED, servos, física) como pista horneada | El 90 % de los vídeos de un estudiante son esos cuatro; a mano serían horas |
| 3 | **Render propio fuera de línea** con el D3D de hoy a **secuencia PNG** (por defecto, como recomienda Blender) y a **MP4 H.264/HEVC por Media Foundation** (en Windows, 0 MB más); **«Editar en Rodaje»** escribe un `.rodaje` válido con `Rodaje.Core` desde el submódulo | No se rehace un editor de vídeo; FFmpeg costaría 147 MB y sus obligaciones LGPL, y Windows ya trae el codificador |
| 4 | **Modo «Render final»** además del tiempo real: acumulación de muestras con desplazamiento (antialias, sombras suaves, profundidad de campo, desenfoque de movimiento), mapas de sombra, oclusión ambiental, HDRI con luz de imagen y tono AgX; Cycles por Blender sigue como opción externa (D-016) | Con 32–64 muestras acumuladas el render de un montaje se ve de catálogo, con código pequeño y sin trazado de rayos |
| 5 | **Trabajo en grupo sin pestaña aparte:** un **panel «Equipo»** común (comentarios, historial, tareas) que se abre en cualquier pestaña, y **chinchetas** ancladas en cada vista a objetos por identificador estable | Una pestaña separaría el comentario de lo comentado; Figma y Onshape los pintan sobre el lienzo |
| 6 | **Proyecto en carpeta** (`.unicompdir`) además del `.unicomp` comprimido: JSON por sección, orden canónico, una pieza del CAD por archivo, cachés fuera; e **identificador inmutable** (`Uid`) en cada componente | Sin eso no hay diferencias, unión, Git ni OneDrive que funcionen; hoy un componente se identifica por `R1`, que cambia al renombrar |
| 7 | **Historial con autor, diferencias visuales y restaurar; ramas y unión semántica a tres bandas** por identificador y por dominio (circuito, 3D, esquema, mecánica, bocetos, código), con un **controlador de unión de Git** (`merge=unicomp`) | Es lo que Onshape hace en la nube; Unicomp lo hace con archivos y Git, gratis |
| 8 | **Medio por fases:** primero Git con GitHub (gratis, privado, colaboradores ilimitados) desde la propia app, y carpeta compartida solo como lectura segura; después, **tiempo real sin servidor propio: una instancia de Unicomp hace de anfitrión** (la del PC más potente) y los demás se conectan entre pares con atravesamiento de NAT, «a lo Tailscale» pero dentro de la app (idea de Daniel, 15-nov). Transporte: **iroh** (Rust, MIT/Apache, QUIC cifrado de extremo a extremo, perforación de NAT y relés de respaldo) en un proceso aparte `dathinel-red` (de `Dathinel/sala`), como en Rodaje; el anfitrión ordena las ediciones y hay reserva por sección, no CRDT | La unión semántica cubre el trabajo por turnos; el anfitrión en la app da el tiempo real sin que nadie mantenga un servidor; un CRDT sobre `montaje.json` rompería las invariantes de D-001 |
| 9 | **Privacidad:** el autor es un alias y un color, nunca el correo; el informe de autoría es opcional | Regla de la hoja de ruta: nada de datos personales sin que el alumno los ponga |
| 10 | **Mac y Linux con apps nativas por sistema** (preferencia de Daniel, 15-nov): un **motor compartido** (el Core y la lógica de vistas en C#, compilado con Native AOT como **biblioteca nativa con API en C**, más OCCT, Manifold y Jolt; QEMU va siempre en su propio proceso, nunca enlazado: ver `legal.md`) y una interfaz nativa por sistema: **Windows, la WinUI 3 de hoy; Mac, Swift con AppKit y SwiftUI; Linux, Qt 6 en C++**. El **renderizador vive en el motor** (**Vulkan directo** por la capa `IGpu` común con Rodaje: D3D11 en Windows, Vulkan en Linux, MoltenVK en Mac; ver D-017, 15-nov) y cada app solo le da una superficie. **Ya:** frontera App/motor por una fachada con tipos aptos para C, lógica de vistas al motor, renderizador separado. Las apps de Mac y Linux, después de las pruebas de fuego | Cada sistema con su mejor interfaz sin reescribir el núcleo (el 58 % del código ya es portable); el coste es mantener tres interfaces, que solo es asumible si son delgadas, y eso se decide ahora |

Tamaño honesto: **animación 10 semanas de agente, equipo 12,5 más 9 de la sala entre pares, plataformas 4 ahora (motor con API en C) y 37,5–46,5 después (apps de Linux y Mac)** (§10).

---

# Parte 1. Animación y vídeo con la lógica de Blender

## 1. Qué hace Blender y qué toma Unicomp

| Blender | Unicomp | Nota |
|---|---|---|
| **Acción** con **F-curves**, una por canal (`location[0]`, `rotation_quaternion[2]`…) [V1] | `Animation.Actions[]`, una por objeto animado, con canales tipados | Mismo modelo; los canales se nombran por objeto y propiedad |
| Interpolación por clave: **Constante**, **Lineal**, **Bézier** y las de facilidad (Back, Bounce, Elastic…) con su tipo de entrada o salida [V1] | Las tres de Blender más las de `Rodaje.Core.Model.Interpolation` (`Hold`, `EaseIn/Out/InOut`, `Bounce`, `Elastic`) | Las fórmulas de facilidad se enlazan de `KeyframeMath` de Rodaje: la misma curva da el mismo movimiento en las dos apps |
| Manejadores **Auto Clamped** (por defecto, sin sobrepasarse), Automático, Vector, Alineado, Libre [V1] | Los cinco, con Auto Clamped por defecto | El sobrepaso de un manejador libre se ve en el editor de curvas |
| Extrapolación constante o lineal [V1] | Igual, más **Ciclo** (para el giro alrededor) | — |
| Rotación en cuaternión o Euler | **Cuaternión con slerp** por defecto; Euler solo si el alumno quiere editar ejes en el editor de curvas | Evita el bloqueo de cardán al girar piezas |
| *Timeline*, *Dope Sheet*, *Graph Editor* | Barra de tiempo, **Hoja de claves** y **Curvas**, en un panel inferior plegable | §3 |
| **Marcadores** y cámara ligada a marcador | Marcadores con nombre (salen como capítulos y como marcadores en el `.rodaje`) y **cambio de cámara por marcador** | Así se corta entre planos sin editor de vídeo |
| Render de animación a **secuencia de imágenes** recomendado frente a vídeo directo, porque un fallo no pierde lo hecho [V2] | **PNG por defecto**; MP4 directo como opción rápida | Reanudar desde el último cuadro escrito |
| Vista AgX por defecto desde 4.0 [V3] | Tono AgX en el modo Render final | Los colores intensos van a blanco como en una cámara |

## 2. Modelo de datos (`montaje.json` v5, sección `animation`)

```text
Animation
 ├ FrameRate {num, den}           (30/1 por defecto; fracción como Rodaje)
 ├ Range {start, end}             (en ticks de Rodaje: 705 600 000 por segundo)
 ├ Cameras[]   Id, Name, Lens (mm, sensor, f/, enfoque), Target?   (la cámara de D-016 §6.1 sin el sensor)
 ├ Markers[]   Time, Name, CameraId?
 ├ Actions[]   Target (Uid de componente, pieza de Mechanics, cámara, luz, cable, o "escena")
 │             Channels[] { Property, Keys[] {Time, Value, Interp, Easing?, HandleL, HandleR, HandleType} }
 └ Generated[] Kind (Assembly | Explode | Turntable | SimulationTake), Params, Baked: bool
```

- **Propiedades animables:** posición y rotación de componentes, piezas y cámaras; **explosionado** (factor 0–1 de cada paso de `Mechanics.Explode[]`, `diseno-cad.md` §4.5); **visibilidad** (constante por fuerza) y **opacidad**; **material** (color base, emisión, transparencia, con los materiales PBR de F12); propiedades de componentes que no cambian el circuito (ángulo del servo dibujado, brillo forzado de un LED, posición del cursor del potenciómetro en la vista); luces; corte de sección (plano de `diseno-cad.md` §4.5).
- **D-001 se respeta:** la animación **lee** el `Circuit`, `Layout3D`, `Mechanics` y el catálogo y nunca los escribe. Un componente borrado deja su acción en rojo («falta U3»), como una cota huérfana del CAD. Animar no es editar: mover R1 en la línea de tiempo no lo mueve en el montaje (en Blender tampoco: la clave manda solo dentro de la animación). En el cuadro sin claves se ve el montaje tal cual.
- **Deshacer:** un solo historial (D-014, decisión 8); una clave, un arrastre de curva o «Generar animación» son un paso.
- **Coste:** una animación de 60 s con 40 objetos y 10 claves por canal ronda 100–200 KB de JSON. Las tomas de simulación (§4.4) van aparte en `anim/<id>.bin` dentro del zip, comprimidas, porque una toma de 30 s a 60 Hz con 200 redes son unos 2,9 MB sin comprimir.

## 3. Interfaz

- **No es una pestaña nueva:** la línea de tiempo es un **panel inferior** que se abre con `Ctrl+Mayús+T` o con «Animación» en el menú Ver, en Montaje (Ctrl+1) y en Mecánica (Ctrl+3). Animar un esquema no tiene sentido y el panel no aparece en Esquema ni en Código.
- **Tres vistas del panel**, como Blender: barra de tiempo (reproducir, rango, fps, cuadro actual, marcadores), **Hoja de claves** (rombos por objeto y canal, arrastrar, escalar en el tiempo, copiar y pegar con el portapapeles de claves de Rodaje, `KeyframeClipboard`) y **Curvas** (manejadores, tipo de interpolación con T y de manejador con V, como Blender).
- **Atajos de Blender** (reasignables, `KeyChord`): I inserta clave en lo elegido, Alt+I la quita, Espacio reproduce, ←/→ cuadro a cuadro, ↑/↓ clave a clave, M marcador, Ctrl+B vincula la cámara al marcador, Ctrl+0 (teclado numérico) mira por la cámara activa. La tecla I ya es «Interferencias» en el CAD (`diseno-cad.md` §8.2): con el panel de animación enfocado, I inserta clave; en el lienzo del CAD sigue siendo Interferencias. El enrutador de atajos por foco de Rodaje ya resuelve ese caso.
- **Autoclave** (botón rojo, como Blender): con ella activa, mover algo en el 3D inserta clave en vez de mover el montaje. El marco del lienzo se pone rojo para que se note.
- **Vista previa:** reproduce en tiempo real con el render de pantalla; si no llega a la tasa, salta cuadros y lo dice («24 de 30 fps»), igual que el reproductor de Rodaje.

## 4. Animaciones generadas

Todas producen **claves normales** (Blender las llamaría «horneadas») que el alumno retoca después. «Regenerar» las rehace desde la fuente y avisa si pisa retoques.

### 4.1 Montaje paso a paso desde la guía

- Fuente: los pasos de la guía (`guias/*.json`: colocar X en el hueco, cablear A→B) o, sin guía, el orden en que se colocaron las piezas (el historial de E2 lo sabe).
- Cada paso: la pieza entra desde arriba por el `dir` de sus patas (el mismo dato que el cable y la vista explosionada) con facilidad de entrada, se asienta, y el cable se **dibuja creciendo** a lo largo de su Bézier (parámetro `t` de 0 a 1). Un rótulo por paso («Paso 4: R2 de 10 kΩ entre las filas 12 y 16») como título que el `.rodaje` lleva como título editable (§5.4).
- Duración por paso ajustable (1,5 s por defecto) y cámara que encuadra la pieza del paso (encuadre automático por la caja envolvente).

### 4.2 Explosionado y ensamblado desde el CAD

- Fuente: `Mechanics.Explode[]` (pasos guardados o automáticos por el eje de cada unión, `diseno-cad.md` §4.5) y las relaciones del ensamblaje (C4).
- Ensamblado = explosionado al revés, en el orden inverso de los pasos, con las líneas de trayectoria opcionales.
- Necesita C4 para lo automático; con pasos guardados a mano funciona desde C2.

### 4.3 Giro alrededor

Cámara en órbita (360° en 8 s, extrapolación en ciclo) alrededor del centro de la caja envolvente, con altura y distancia que encuadran todo. Es lo que más se usa en una exposición.

### 4.4 La simulación grabada

- **Grabar toma:** con la simulación corriendo, «● Grabar» guarda cada `SimulationSnapshot` (cada 16 ms de pared, `diseno-micros-fisica.md` §8.1): tensiones y corrientes de redes, brillo de LED, LED quemados, ángulo de servos y rotores, poses de los cuerpos de la física (F5), lo que muestra la pantalla de un módulo (F4) y el estado de los avisos.
- **Tiempo:** se graba en **tiempo virtual** (D-016, decisión 10). Si la simulación iba a ×0,6, el vídeo sale a velocidad real igual; la toma guarda el factor por si el alumno quiere enseñarlo.
- **Reproducir la toma** no vuelve a simular: pinta los estados guardados (puntos de corriente por los cables a la velocidad de su corriente, LED encendidos, servos girando, piezas cayendo). Así el render fuera de línea es determinista y no depende del rendimiento del equipo.
- **Junto a claves:** la toma es una pista más; la cámara se anima encima con claves normales (acercarse al LED cuando se enciende).
- Los micros emulados (F1) no se vuelven a ejecutar: su efecto ya está en los estados.

## 5. Render a imágenes y vídeo

### 5.1 El bucle fuera de línea

Para cada cuadro `n` del rango: evaluar la animación en `t = start + n · tick_por_cuadro` → construir la escena → renderizar a una textura del tamaño pedido (no al `SwapChainPanel`: pasada aparte sin rejilla, sin interfaz, sin gizmos, como la cámara virtual de D-016 §6.1) → copiar a CPU por un anillo de 3 texturas de *staging* → escribir. Un hilo propio, prioridad baja, cancelable, con avance cada 100 ms (cuadros, fps, restante y miniatura), igual que `ExportJob` de Rodaje [V6].

### 5.2 Salidas

| Salida | Cómo | Peso en `dist\` | Licencia |
|---|---|---|---|
| **Secuencia PNG** (por defecto) | WIC de Windows; `cuadro_000001.png`; con **fondo transparente** opcional (alfa) | 0 MB | Del sistema |
| **MP4 H.264** (Main/High) y **HEVC** | `IMFSinkWriter` de **Media Foundation** por TerraFX; elige el codificador por hardware (NVENC, AMF, Quick Sync) si está y si no el de Windows [V4] | 0 MB | Del sistema. En las ediciones N de Windows hace falta el *Media Feature Pack* [V5]; si falta, la opción sale apagada con el motivo y el PNG sigue |
| **Proyecto de Rodaje** («Editar en Rodaje») | §5.4 | ~0 MB (código de `Rodaje.Core`) | GPLv3, mismo titular |
| **GIF animado** (para un README o una diapositiva) | Cuantización propia sobre el PNG, 15 fps, ≤ 640 px | 0 MB | Propio |

Cifra de referencia para el presupuesto (A3 lo mide): 1080p30 de 30 s son 900 cuadros; con el render en tiempo real de hoy (unos 200 fps con 20 piezas, `experimentos.md` §8) el cuello es la copia y la codificación, no el render; con 32 muestras de Render final, unos 6–8 fps (**medir**), unos 2 min.

### 5.3 ¿Reutilizar el FFmpeg de Rodaje?

Rodaje exporta componiendo en la GPU y pasando los cuadros a `ffmpeg.exe` por una tubería (`FfmpegPipeSink`, 1 300 líneas, con disco lleno, cancelación, temporales que sobreviven a un apagón y verificador) [V6]. Tres caminos:

| Camino | Coste | Lo bueno | Lo malo |
|---|---|---|---|
| a) Enlazar `FfmpegPipeSink` y su catálogo de codificadores y llevar el FFmpeg LGPL de Rodaje | ~1 semana de enlazar (arrastra `Rodaje.Media` y parte de `Rodaje.Core`) | ProRes, VP9, AV1, FFV1, todo lo de Rodaje y el mismo verificador | **+147 MB** en `dist\` (las DLL de FFmpeg de Rodaje miden 147 MB) y las obligaciones de la LGPL: fuente correspondiente de 2,1 GB, línea de configure, avisos y prohibición de `--enable-gpl` [V6][V7]. Con OCCT y el ESP32 `dist\` ya va hacia 170 MB |
| b) **Media Foundation propio (MP4) + PNG + «Editar en Rodaje»** | ~2 semanas en A3 | 0 MB, sin obligaciones nuevas, el codificador por hardware de la GPU | Solo H.264/HEVC en MP4; para efectos, títulos, música o voz, el alumno pasa a Rodaje |
| c) Usar el `ffmpeg.exe` de Rodaje si está instalado | Poco | Todos los formatos sin pesar nada | Depender de otra app instalada y de su versión |

**Recomendada: b.** Es lo profesional de verdad: un CAD no es un editor (SolidWorks, Fusion y Blender acaban en una secuencia o un MP4 que se edita en otro lado) y el editor de Daniel ya existe. Además es lo barato: 0 MB y ninguna obligación de licencia nueva. **c** queda como extra sin coste en A3 («Más formatos con Rodaje»): si `FfmpegLocator` del submódulo encuentra el FFmpeg de un Rodaje instalado y pasa la comprobación de licencia (`FfmpegExecutable`), aparecen ProRes 4444 con alfa y AV1. **a** solo si un día Unicomp tiene que exportar formatos que Rodaje no puede abrir después, que hoy no pasa.

### 5.4 «Editar en Rodaje»

- Unicomp escribe un **`.rodaje` válido** con el serializador de verdad: `externo/rodaje/src/Rodaje.Core` es `net10.0`, sin dependencias y `IsAotCompatible` (26 000 líneas, de las que el recorte de AOT deja solo lo usado). Entra como `ProjectReference` desde el submódulo, no copiado, cumpliendo la regla de la casa. Una prueba abre el archivo con `ProjectSerializer` y lo valida contra `schema/rodaje-proyecto.v13.schema.json`.
- **Contenido:** una secuencia con la tasa y el tamaño del render; **un clip por plano** (cada tramo entre marcadores de cámara es un plano, renderizado como MP4 de alta tasa —H.264 a 50 Mbps en 1080p— porque Rodaje no importa secuencias de imágenes [V8]); los **marcadores** de Unicomp como marcadores; los rótulos de los pasos como **títulos** editables en una pista superior; y la carpeta junto al proyecto (`video/plano_01.mp4`, rutas relativas como exige el formato).
- **Abrir:** si Rodaje está instalado, el botón lo lanza con la ruta del proyecto (`Rodaje.exe` acepta rutas por línea de órdenes, `AppOptions`) **(verificar que abre un `.rodaje` y no solo medios)**; si no, abre la carpeta.
- **Submódulo:** hoy está fijado al 1-nov (`91096d7`); A3 lo sube al commit de Rodaje que tenga el formato 13–15 y `KeyframeMath`.

## 6. Calidad de render

Hoy es un PBR simple con una luz y sin sombras (D-016 §7.2). Para pantalla basta; para la portada del informe, la exposición o un vídeo de proyecto no. Sí hace falta un **modo Render final**, que solo corre al exportar (y en una vista previa «Render» que se va refinando, como la de Cycles):

| Técnica | Qué da | Referencia | Coste |
|---|---|---|---|
| **Acumulación de N muestras con desplazamiento subpíxel** (16–64) | Antialias de calidad de película; con desplazamiento de la luz, **sombras suaves**; con desplazamiento de la lente, **profundidad de campo**; con subcuadros, **desenfoque de movimiento** | Técnica clásica del búfer de acumulación; la usan los renders «progresivos» de los visores CAD | Pequeño: un búfer de 16 bits flotante y un bucle; todo lo demás sale gratis |
| **Mapas de sombra** (en cascada para el sol, PCF) | Sombras de las piezas sobre la protoboard y la mesa | — | Medio; también sirve a pantalla y a la cámara virtual (F6) |
| **Oclusión ambiental** (GTAO o, en Render final, por acumulación de rayos cortos en pantalla) | El contacto entre patas, huecos y cables | Jiménez et al., *Practical Real-Time Strategies for Accurate Indirect Occlusion* (2016) | Medio |
| **Luz de imagen desde un HDRI** (difusa por armónicos esféricos, especular prefiltrada y tabla BRDF) | Reflejos realistas en el metal de los pines y el plástico | Karis, *Real Shading in Unreal Engine 4* (SIGGRAPH 2013) | Medio; los HDRI van como paquete de contenido (Poly Haven es CC0) |
| **Plano de sombra** (suelo invisible que solo recibe sombra) y fondo liso, degradado, HDRI o **transparente** | Fotos de catálogo y composición en Rodaje | — | Pequeño |
| **Tono AgX** y exposición | Los colores intensos (un LED) se van a blanco como en una cámara [V3] | — | Pequeño |

Fuera del alcance (para eso está «Render de calidad con Cycles» por Blender, D-016 §7.3): trazado de rayos, cáusticas, refracción física. **Decisión:** sin trazado de rayos propio; acumulación más rasterizado da el 90 % por el 10 % del coste.

**Importante para la parte 3:** estos efectos son casi todos shaders. Hoy los shaders son 77 líneas de HLSL; después de A4 serán unas 1 500. Por eso A4 se escribe **sobre el renderizador del motor de X0** (§9.5): si no, las apps de Mac y Linux tendrían que reescribirlos.

---

# Parte 2. Trabajo en grupo

## 7. Cómo lo hacen otros

| Producto | Simultáneo | Versiones y ramas | Comentarios | Lo que Unicomp toma |
|---|---|---|---|---|
| **Onshape** | En tiempo real en la nube, todos sobre el mismo documento | Versiones con nombre, historial completo, **ramas** como espacios de trabajo, **unir** solo Part Studios y ensamblajes; en las demás pestañas se elige una de las dos versiones y pisa la otra [G1][G2]; **Comparar** muestra diferencias de operaciones y bocetos en gráfico y lista, azul la base y rojo el destino, sin ensamblajes [G3] | Sobre la geometría | Unión por dominio, el comparador con colores y que se diga qué no se une |
| **Fusion** | No: **reserva implícita** del diseño al primer cambio guardable; los demás lo ven en solo lectura hasta que guarde o descarte [G4]. Las ediciones paralelas acaban en versiones separadas difíciles de juntar | Versiones al guardar | En la web | La reserva por sección y avisar quién la tiene; lo que falla (reservas que se quedan colgadas) |
| **Figma** | Tiempo real con **servidor central que ordena**: cada propiedad es un registro de «el último gana» y no hace falta reloj porque el orden lo pone el servidor; inspirado en CRDT sin serlo [G5] | Historial de versiones y ramas (de pago) | Chinchetas sobre el lienzo, hilos, menciones y resolver | El modelo de servidor que ordena y las chinchetas |
| **Google Docs** | Tiempo real por **transformación operacional** con servidor central [G6] | Historial por autor y colores | Anclados a un rango de texto | Comentarios anclados a texto para la pestaña Código |
| **Wokwi** | No hay edición simultánea: se comparte un enlace y el otro hace su copia [G7]; Wokwi Classroom es de pago (30 USD por estudiante y semestre) [G7] | Guardar copias | No | Lo que no basta: es exactamente «guardarlo y que otro lo abra» |
| **KiCad con Git** | No | Git; KiCad 9 ya enseña el estado de Git por archivo y la rama en el gestor de proyectos [G8]; los archivos son texto pero la unión por líneas de un esquema da conflictos que nadie entiende | No | Archivos de texto estables y que la unión no sea por líneas |

**Lectura:** lo que de verdad usan los grupos de estudiantes es el trabajo **por turnos y por partes** (uno el circuito, otro la caja, otro el código) y la entrega junta; el tiempo real es lo más vistoso y lo menos necesario. Fusion, que es lo que usan muchas universidades, ni siquiera lo tiene. Por eso el orden es: comentarios, historial y unión primero; tiempo real al final.

## 8. Propuesta

### 8.1 Antes de nada: identidad estable y proyecto en carpeta (E0)

- **`Uid` inmutable** en cada `ComponentInstance` (hoy el componente se identifica por `Reference`, `R1`, que el alumno renombra; los cables ya tienen `Id`). También en piezas de `Mechanics`, operaciones del CAD, bocetos y sus entidades (ya llevan `Id`, `diseno-cad.md` §4.7), pasos de guía y archivos de código. Sin esto, un comentario se pierde al renombrar y la unión confunde «renombrar R1» con «borrar R1 y crear R5». `montaje.json` v5; un v4 recibe `Uid` deterministas al abrir.
- **Formato de carpeta `.unicompdir`** (mismo contenido que el zip `.unicomp`, que sigue siendo el de entregar y el de un solo autor):

```text
estacion.unicompdir/
 ├ unicomp.json            versión, nombre, secciones presentes
 ├ circuito.json           Circuit (componentes ordenados por Uid, cables por Id)
 ├ montaje3d.json          Layout3D
 ├ esquema.json            Schematic
 ├ mecanica.json           Mechanics sin las definiciones
 ├ cad/<DefinitionId>.json una pieza por archivo
 ├ animacion.json          Animation (las tomas en anim/*.bin)
 ├ codigo/<placa>/…        los .ino, .py, .h tal cual (texto)
 ├ equipo/comentarios.json, equipo/tareas.json, equipo/miembros.json
 ├ .unicomp-cache/         cachés del CAD y teselaciones (ignoradas por Git)
 └ .gitattributes, .gitignore   escritos por Unicomp
```

  JSON con orden canónico (claves en orden fijo, listas por identificador, números con formato invariable y sin decimales de más), sangría de dos espacios y LF, como el `.rodaje` [V8]. Así un cambio en R2 es un cambio de tres líneas en `circuito.json` y Git, OneDrive y el comparador ven lo justo.

- **Identidad local:** en Preferencias › Equipo, un **alias** («Ana»), un color y unas iniciales. Sin correo, sin cuenta. Lo pide la primera vez que se comenta o se guarda una versión, nunca antes.

### 8.2 Comentarios (E1)

**Decisión: panel común + chinchetas en cada vista, no pestaña.** Una pestaña aparte obligaría a ir y volver entre el comentario y lo comentado; Figma, Onshape y Google Docs los ponen encima. El **panel «Equipo»** (lateral derecho, `Ctrl+Mayús+M`, en cualquier pestaña, con las secciones Comentarios, Historial y Tareas) es el mismo en todas, y filtra «en esta vista» o «todos».

**A qué se ancla** (por `Uid`, nunca por posición en pantalla):

| Ancla | Se ve en | Ejemplo |
|---|---|---|
| Componente | Montaje (chincheta sobre la pieza), Esquema (sobre el símbolo), inspector | «¿R3 no debería ser de 1 kΩ?» |
| Pin | Montaje y Esquema, junto al pin | «Este GPIO no aguanta 5 V» |
| Red | Montaje y Esquema; al pasar por encima se tiñe la red como hoy | «GND de la placa y de la fuente sin unir» |
| Cable | Montaje (en el punto medio de su Bézier), Esquema (en el segmento) | «Cambiar a rojo» |
| Punto 3D libre | Montaje y Mecánica (con su posición en la escena) | «Aquí va el tornillo» |
| Pieza mecánica, operación del CAD, boceto, cota | Mecánica y el árbol de operaciones (icono en la operación) | «El redondeo de 2 mm no se imprime bien» |
| Paso de la guía | Pestaña de la guía | «Este paso no se entiende» |
| Línea de código (archivo + rango + texto de contexto) | Código, en el margen | «Esto bloquea el loop» |
| Clave o marcador de animación | Panel de animación | «Más lento aquí» |
| El proyecto | Solo en el panel | «Falta el informe» |

- **Hilos:** respuestas en orden, **menciones** con `@Alias` (solo entre los miembros del proyecto, `equipo/miembros.json`; sin notificaciones por correo: la mención se ve al abrir y en el contador del panel), **resolver** (se oculta y queda en el historial) y reabrir.
- **Ancla perdida:** si el objeto se borra, el comentario queda «sin ancla» en el panel con lo último que se sabía («era R3, 10 kΩ»). En código, el ancla se reubica por el texto de contexto, como hace Google Docs al editar alrededor; si no lo encuentra, queda sin ancla.
- **Comentario con vista:** guarda la cámara y la pestaña; «Ir» lleva ahí.
- **En el informe:** opción «Anexo de comentarios resueltos» (por defecto, apagada).

### 8.3 Historial, diferencias y restaurar (E2)

- **Versión** = instantánea con nombre, autor (alias), fecha y nota, en `.unicomp-historial/` dentro de la carpeta (o en Git si lo hay, §8.5). El autoguardado sigue aparte; una versión es algo que el alumno decide («Antes de cambiar a ESP32-S3»). Una automática al exportar a fabricación y al entregar el informe.
- **Comparador semántico** (`Unicomp.Core.Collab.Diff`, sin interfaz, con pruebas): compara dos `montaje.json` por `Uid` y por sección y da una lista de cambios con dominio:
  - Circuito: componentes añadidos, quitados, con valor o modelo cambiado, renombrados (mismo `Uid`, otra `Reference`); cables; **redes** que se unen o se parten (las redes se recalculan, no se comparan en bruto).
  - 3D: piezas movidas (con la distancia), giradas, patas separadas; cables con otra ruta.
  - Esquema: símbolos movidos; si el esquema es automático (D-012) no se lista.
  - Mecánica y CAD: operaciones añadidas, quitadas, con parámetros cambiados («Redondeo 1: 2 → 3 mm»), cotas de boceto, material, piezas comerciales.
  - Código: diferencias por líneas.
  - Animación: claves añadidas o movidas.
- **Vista visual:** en Montaje y Mecánica, **lo añadido en verde, lo quitado en rojo fantasma y lo cambiado en ámbar**, con un **deslizador** entre las dos versiones como el de Onshape [G3]; en Esquema, igual sobre los símbolos; en Código, la vista lado a lado. Clic en un cambio de la lista lleva al objeto.
- **Restaurar:** la versión entera (crea una versión nueva, nunca borra) o **solo una sección** («restaurar el código de la versión 7») o **un objeto** («devolver R3 como estaba»). Pasa por `CircuitViews` y es un paso de deshacer.

### 8.4 Ramas y unión semántica (E3)

- **Rama** = línea de versiones con nombre («caja-acrilico»). Sin Git son carpetas de historial; con Git son ramas de Git.
- **Unión a tres bandas** (base común, mía, suya) por `Uid` y por sección, en `Unicomp.Core.Collab.Merge`. Reglas:
  - Cambios en objetos distintos se juntan solos (Ana mueve R1, Luis cambia el valor de C2).
  - **Propiedades distintas del mismo objeto** se juntan (Ana mueve R1, Luis le cambia el valor) — el criterio de Figma por propiedad [G5].
  - La **misma propiedad** con dos valores es conflicto.
  - Borrado contra edición es conflicto («Luis borró R1; Ana lo movió»).
  - **Derivados no se unen, se recalculan:** redes, esquema automático, teselaciones, nombres topológicos del CAD.
  - **Código** por líneas a tres bandas (como `git merge-file`), con los marcadores de conflicto en el editor y no en el JSON.
  - **CAD:** el árbol de operaciones se une por `Id` de operación; dos inserciones en el mismo sitio se ordenan por fecha y se avisa; si la pieza no regenera tras unir, conflicto.
- **Comprobación del dominio después de unir** (lo que una unión por líneas nunca ve): se recalculan las redes, los avisos (D-011, D-013), las comprobaciones de mecánica y el CAD. Lo nuevo en rojo se presenta como conflicto aunque el texto se haya unido limpio. Ejemplos: dos personas cablearon pines distintos a la misma red y ahora hay un corto entre 5 V y GND; Ana pasó U1 a ESP32-S3 y Luis usaba GPIO34 en el código, que el S3 no tiene; la caja de Luis ya no deja sitio al regulador que puso Ana.
- **Diálogo «Unir»:** la lista de cambios de cada lado con la vista visual, conflictos arriba con «quedarme con lo mío / con lo suyo / ver los dos» por conflicto, y Aceptar bloqueado mientras quede uno. Igual que Onshape avisa de que unir puede dar errores [G1], pero aquí se ven antes.
- **Git:** Unicomp escribe en la carpeta `.gitattributes` con `*.json merge=unicomp` y registra el controlador (`git config merge.unicomp.driver "Unicomp.exe --unir %O %A %B %P"`); Git lo llama con la base, la versión propia y la ajena, y el controlador deja el resultado en `%A` y sale con 0 si unió limpio o distinto de 0 si hubo conflicto [G9]. Con conflicto, deja `equipo/conflictos.json` y la app abre el diálogo al cargar. También un `diff=unicomp` con `textconv` para que `git diff` y GitHub muestren «R3: 10 kΩ → 1 kΩ» en vez de JSON.

### 8.5 Medio: dónde vive el proyecto compartido (E3 y E5)

| Medio | Qué hace falta montar | Coste | Simultáneo | Riesgo | Veredicto |
|---|---|---|---|---|---|
| **Carpeta compartida** (OneDrive, Drive) | Nada | 0 | No | Dos que guardan a la vez generan copias en conflicto que el servicio nombra a su manera; con el zip se pierde trabajo | **Solo con `.unicompdir` y un candado de archivo** (`equipo/abierto-por.json` con alias y latido cada 30 s): el segundo abre en solo lectura con «Ana lo tiene abierto desde las 10:42». Si aparece una copia en conflicto del servicio, Unicomp la detecta y ofrece unirla con E3 |
| **Git + GitHub** | Una cuenta gratis por alumno; repositorio privado con colaboradores ilimitados en el plan gratuito [G10] | 0 | No, por turnos con ramas | La consola de Git asusta; GitHub pide correo en la cuenta (no en Unicomp) | **Recomendado como medio principal.** Unicomp lo lleva por dentro: «Compartir en GitHub», «Traer cambios», «Enviar mis cambios», rama por persona o por parte, y el controlador de unión. Usa `git.exe` como proceso (como `arduino-cli`); si no hay Git instalado, ofrece MinGit (paquete descargable, GPLv2 por proceso, sin efecto en la licencia). El inicio de sesión lo hace el administrador de credenciales de Git, nunca Unicomp |
| **Anfitrión dentro de Unicomp** (§8.6) | Nada: la instancia de un alumno hospeda la «sala» y los demás entran con un enlace | 0 (relés públicos de respaldo; un relé propio opcional) | Sí | Lo de §8.6.6 | **Recomendado para el tiempo real** (E5) |
| Servidor de relevo central | Un servicio WebSocket que ordena ediciones y guarda el último estado; cabe en el plan gratuito de Cloudflare Workers y Durable Objects (100 000 peticiones al día, 5 GB SQLite) [G11] | 0 € pero **alguien tiene que vigilarlo** (abuso, caídas, datos de estudiantes en un servidor de Daniel) | Sí | Privacidad y responsabilidad | Descartado como camino por defecto: el anfitrión en la app hace lo mismo sin servidor |

### 8.6 Tiempo real: el anfitrión dentro de Unicomp (E5)

La idea de Daniel (15-nov): que una instancia de Unicomp, la del PC más potente del grupo, haga de anfitrión y los demás se conecten como en los juegos «de red local» que en realidad van por internet, al estilo de Tailscale pero integrado y con el alcance limitado al proyecto. Es viable y es el camino recomendado.

#### 8.6.1 Cómo conectar dos PC detrás de NAT: opciones

Dos portátiles en casas distintas están detrás de routers con NAT y no se ven. Lo que hace Tailscale: cada nodo descubre su dirección pública con STUN, los dos intentan a la vez («perforación de NAT») y, si no se puede (NAT simétrica, red universitaria que bloquea UDP), el tráfico va por un relé (DERP) que solo ve datos cifrados [G14]. Qué se puede meter dentro de Unicomp:

| Opción | Licencia | Cómo entra en .NET | Necesita servidor propio | Alcance | Veredicto |
|---|---|---|---|---|---|
| **Tailscale `tsnet` / `libtailscale`** | BSD-3 [G15] | `libtailscale` (C) arranca **un runtime de Go entero dentro del proceso**, que según Tailscale choca con otros runtimes [G16]; la versión en Rust está en vista previa, «inestable e insegura» [G16] | Sí: el plano de control de Tailscale (una cuenta por alumno) o **headscale** autoalojado (un servidor) [G15] | Una red IP completa entre los equipos | No: exige cuenta o servidor y mete Go en el proceso de .NET |
| **ZeroTier `libzt`** | **BSL 1.1**: no es software libre y limita usos comerciales [G17] | API en C | Su controlador | Red IP | **Descartado**: la BSL no se puede distribuir dentro de un programa GPLv3 |
| **WireGuard** (`wireguard-nt`, `wireguard-go`) | GPL-2 / MIT | Controlador de núcleo con permisos de administrador, o en espacio de usuario | No resuelve la NAT ni el intercambio de claves: hay que construirlo encima | Red IP (justo lo que no se quiere) | No |
| **libp2p** (rust-libp2p) | MIT | DLL propia en Rust | Relés públicos de libp2p o propios | Por protocolo | Posible, pero más piezas que iroh para lo mismo |
| STUN + TURN (coturn) + QUIC de .NET a mano | BSD-3 / MIT | `System.Net.Quic` (msquic) y perforación propia | Un TURN | Por protocolo | Lo más caro de escribir y de acertar |
| **iroh** (n0) | **MIT o Apache-2.0** [G18] | **Proceso aparte `dathinel-red` (de `Dathinel/sala`) en Rust** (decidido con Daniel el 15-nov, como en Rodaje), hablando con la app por tubería local | **No**: relés públicos de n0 de respaldo; relé propio opcional (binario abierto) [G19] | **Por conexión y por protocolo (ALPN)**: no hay red IP ni puertos abiertos al sistema | **Recomendado** |

**Por qué iroh:** se marca a una **clave pública, no a una IP** (cada instancia tiene un par Ed25519 y su «EndpointId»); intenta la conexión directa por perforación de NAT y, si no puede, usa un relé, que solo reenvía datos cifrados [G18]; va sobre QUIC con TLS 1.3 (cifrado de extremo a extremo entre los dos equipos); tiene la versión 1.0 publicada en 2026 [G18]; y su alcance es una conexión con un protocolo propio, no una red privada virtual: el anfitrión no expone el disco, ni puertos, ni la red de nadie. Es Rust: va como proceso aparte `dathinel-red` (de `Dathinel/sala`) (decidido con Daniel; un fallo de red o del runtime no tumba la app y se comparte con Rodaje), y la cadena de Rust se añade a `build\`, como MSVC para OCCT y MSYS2 para QEMU), con el inventario de crates y sus licencias como el de las DLL de FFmpeg de Rodaje.

**Relés:** los de n0 son públicos y gratuitos, con límite de tráfico y sin garantía; su documentación los recomienda para desarrollo y pruebas, no para producción [G19]. Para un grupo de estudiantes (unos KB por edición, el proyecto entero una vez al entrar) bastan, y solo se usan cuando la conexión directa falla. Unicomp los usa por defecto y deja poner un **relé propio** en Preferencias › Equipo (el binario abierto de iroh en cualquier VPS, con TLS automático [G19]); una universidad puede alojar el suyo. En la misma red del laboratorio, la conexión es directa por la red local, sin relé **(verificar el descubrimiento local en E5.1)**.

#### 8.6.2 La sala

- **Abrir sala** (Equipo › «Hospedar sesión»): la instancia pasa a anfitrión del proyecto abierto. Solo ese proyecto: no hay forma de pedir otro ni de listar archivos.
- **Invitación:** un **enlace** `unicomp://unirse/<billete>` (y su QR) con el EndpointId del anfitrión, su relé y un **secreto de sala** de 256 bits. Un código corto («7-pino-rojo») exigiría un servidor que lo traduzca: no se hace. El enlace se pasa por el chat del grupo. Caduca a las 24 h y puede ser de un solo uso.
- **Entrar:** el invitado abre el enlace; el anfitrión ve «**Luis** quiere entrar · huella *río-mesa-luna-ocho*» y acepta o rechaza. Desde entonces la **clave pública de Luis queda anclada** en `equipo/miembros.json` y vuelve a entrar sin aprobación. La huella (cuatro palabras derivadas de la clave) se puede comparar de viva voz si se quiere.
- **Al entrar,** el invitado recibe el proyecto entero (la carpeta `.unicompdir` sin cachés, por bloques con huella; si ya tiene una versión, solo lo que cambió) y luego el flujo de operaciones.
- **Límite:** 8 miembros por sala (un grupo de estudiantes); el anfitrión puede expulsar y **revocar** (cambia el secreto y saca la clave de la lista).

#### 8.6.3 Las ediciones

- **No un CRDT** (Yjs/Automerge). Hay bibliotecas utilizables desde .NET (YDotNet sobre `yrs`; Automerge con API en C) [G12], pero un CRDT une cualquier cosa sin mirar el dominio y `montaje.json` tiene invariantes (D-001: el `Circuit` es la única verdad; las vistas se sincronizan por `CircuitViews`; el CAD regenera). Con un anfitrión que ordena, un CRDT no hace falta [G5][G13].
- **Modelo Figma, con el anfitrión de servidor:** cada edición que hoy es un paso de deshacer se convierte en una **operación** (`SetProperty`, `AddComponent`, `Connect`, `AddFeature`, `EditCode`…) sobre `Uid`. El invitado la aplica en local (optimista) y la manda; el anfitrión la valida **con el motor de verdad** (la pasa por `CircuitViews`, recalcula redes y comprobaciones), le da un número de orden y la reenvía; si queda inválida (el objeto ya no existe), la rechaza y el autor ve por qué. Cada miembro aplica en el orden del anfitrión.
- **Código:** los archivos de texto van por operaciones de inserción y borrado por rango con el mismo orden central (lo de Google Docs [G6], pero sin transformar: con reserva por archivo no hay dos escribiendo a la vez el mismo).
- **Reserva suave por sección:** al entrar a editar el circuito, una pieza del CAD, un boceto o un archivo de código, se toma su **reserva** (como Fusion [G4], pero por sección): los demás ven «Ana edita Caseta › Muro largo» y pueden mirar pero no tocar. Se suelta al salir del contexto o tras 2 min sin actividad, para no repetir las reservas colgadas de Fusion. Así «uno en el circuito, otro en el CAD, otro en el código» va sin conflictos.
- **Presencia:** cursores y selección de los demás con su color en cada vista; avatar en la ruta del CAD.
- **Simulación:** cada uno simula en su equipo; no es parte del documento. El anfitrión no gasta su CPU en los demás (lo de «el PC más potente» importa para regenerar el CAD de validación, no para simular por otros).

#### 8.6.4 Cuando el anfitrión se apaga

- **Todos tienen la copia completa:** cada miembro guarda en su disco la carpeta del proyecto y el registro de operaciones confirmadas. Si el anfitrión se cae, nadie pierde nada: la app dice «Sin anfitrión: tus cambios se guardan aquí» y se sigue trabajando.
- **Reconexión:** cada invitado reintenta solo (1, 2, 4… hasta 30 s). Al volver el anfitrión, cada uno manda sus operaciones pendientes; el anfitrión las aplica en orden y, si alguna choca, la resuelve la unión semántica de E3 (conflictos en el diálogo «Unir»).
- **Traspaso de anfitrión:** «Pasar anfitrión a Ana» (con el actual conectado): Ana recibe el registro, abre la sala y todos se reconectan a ella por la conexión que ya tenían. Sin el anfitrión (apagado de golpe), el **suplente** que el anfitrión haya marcado (por defecto, el que más tiempo lleva) puede «Tomar el anfitrión»: como todos tienen las claves públicas de todos, se encuentran por su EndpointId sin enlace nuevo. Cada traspaso sube una **época**; si por un corte quedaran dos anfitriones a la vez, al reencontrarse manda la época mayor y lo del otro entra por la unión de E3.
- **Respaldo duradero:** la sala no sustituye a Git: el anfitrión puede «Enviar a GitHub» al final de la sesión (E3).

#### 8.6.5 Alcance limitado

- El protocolo (`dathinel/sala/1` (el campo `app` del saludo separa Unicomp de Rodaje) por ALPN; `dathinel-red` rechaza cualquier otro; contrato en `Dathinel/sala` `docs/api.md`, revisado el 16-nov en el buzón) **no tiene** operaciones de leer archivos, rutas ni comandos: solo saludo, instantánea del proyecto, operaciones, presencia, reservas y comentarios.
- Lo que llega se valida contra el esquema del proyecto antes de tocar nada; tamaños máximos (operación ≤ 1 MB, proyecto ≤ 500 MB, mallas importadas ≤ 100 MB), límite de ritmo por miembro.
- Rutas dentro del proyecto normalizadas: sin `..`, sin rutas absolutas, sin nombres reservados de Windows, solo extensiones de proyecto (JSON, `.ino`, `.cpp`, `.h`, `.py`, GLB, STL, 3MF, PNG).
- **Nada recibido se ejecuta solo:** el firmware de otro miembro se compila y se emula solo cuando el usuario local pulsa Compilar o Simular, en el emulador; instalar una biblioteca de Arduino que pide el proyecto exige confirmarlo en local; los comportamientos en WebAssembly ya corren aislados (D-016).

#### 8.6.6 Huecos de seguridad y su mitigación

| Hueco | Mitigación |
|---|---|
| El enlace se filtra (se reenvía a otro grupo) | Aprobación del anfitrión en la primera entrada, caducidad de 24 h, un solo uso opcional, revocar cambia el secreto |
| Suplantación («soy Luis») | El alias no es la identidad: lo es la clave anclada; huella de cuatro palabras; una clave nueva con un alias conocido se marca «otra clave» |
| Datos maliciosos de un miembro (JSON, mallas, código) que explotan un fallo | Validación de esquema y límites antes de aplicar; lectores fuzzeados (como las 1000 entradas dañadas de C0.3), mallas importadas solo a través de Manifold con su reparación; nada se ejecuta solo |
| Acceso al disco o a la red del anfitrión | No existe en el protocolo; no hay red IP virtual ni puertos abiertos a otros programas |
| La IP pública queda a la vista de los pares (inevitable en conexión directa) | Opción «Solo por relé» que la oculta a costa de latencia |
| Saturar al anfitrión | 8 miembros, límite de ritmo, expulsar |
| El operador del relé | Ve quién habla con quién y cuánto (metadatos), nunca el contenido; relé propio para quien lo quiera |
| Un anfitrión malicioso o equivocado | Cada miembro tiene su copia y el historial (E2): restaurar; las operaciones llevan autor |
| Versiones distintas de Unicomp | Negociación de versión del protocolo en el saludo; si no coinciden, no entra y dice cuál falta |
| Dependencias de Rust | Versión fijada, `cargo vendor`, inventario de licencias, `cargo audit` en la compilación |
| El cortafuegos de Windows pregunta al abrir la sala | Se explica antes («Windows te preguntará si Unicomp puede usar la red») |
| Pérdida del dispositivo de un miembro | El anfitrión lo revoca; las claves viven en el perfil del usuario, protegidas con DPAPI en Windows |

### 8.7 Roles, tareas y autoría (E4)

- **Miembros** (`equipo/miembros.json`): alias, color, iniciales y **partes** («Electrónica», «Caja», «Firmware», «Informe»). Sin roles con permisos: en un grupo de estudiantes todos pueden todo; los roles son para repartir y para el informe.
- **Tareas** (`equipo/tareas.json`): título, responsable, parte, estado (por hacer, en curso, en revisión, hecha), fecha opcional y **anclas** (los mismos de §8.2: «Hacer la tapa» anclada a la pieza Tapa). Hay tareas automáticas opcionales que salen de las comprobaciones en rojo («Corregir: LED sin resistencia en D2»).
- **Avance:** en el panel, por parte y por persona, y en la pantalla de inicio del proyecto.
- **Informe «quién hizo qué»** (opcional, apagado por defecto): una tabla en el informe con las partes y responsables declarados, más un resumen calculado del historial (objetos creados o cambiados por cada alias por sección). Lleva la nota de que mide cambios, no esfuerzo: el que pensó la solución puede tener pocas ediciones.

### 8.8 Privacidad

- Unicomp **nunca lee** el `user.email` de Git, el nombre de la cuenta de Windows ni el de GitHub para mostrarlos o guardarlos. El autor es el alias.
- Al compartir en GitHub, avisa una vez: «el historial de Git es permanente y lo ve quien tenga acceso; usa el correo privado `noreply` de GitHub». Unicomp configura `user.name` con el alias **solo en ese repositorio** y no toca el correo.
- Los comentarios y tareas viven en el proyecto; exportar a fabricación o al informe no los incluye salvo que se pida.
- En la sala (E5) no hay servidor que guarde nada: el proyecto vive en los equipos de los miembros, y el relé, si se usa, solo pasa datos cifrados. Lo único que se comparte de la persona es el alias, el color y la clave pública de su instancia.

### 8.9 Criterios que siguen sin evidencia

Actualización del inventario de `integracion/sala:docs/estado-colaboracion.md` (18-nov), contrastada con main a 10-dic. E1 y E2 están completas; E3 y E4 están unidas (`codex/uce3`), al igual que A1 y A3. Véanse las entradas «E1 y E2», «E3 y E4», «Ronda A1» y «Ronda A3» de `CHANGELOG.md`; sus encabezados históricos de revisión no describen el estado actual de integración. Extraer el protocolo a Sala no acredita la colaboración en red.

- **Rodaje 1a–6:** sigue sin evidencia aquí el criterio de 10 000 secuencias aleatorias con huella compartida igual, saneado de rutas y deshacer equivalente al historial local (1a); 10 000 mensajes entre dos procesos en dos equipos (1b); tres equipos durante 30 min, misma huella cada minuto y latencia de aceptación inferior a 30 ms p95 (1c). Después: seguridad hostil, relés (menos de 250 ms p95), proxy con audio, traspaso y render/caché del anfitrión (fases 2–6).
- **Unicomp E3:** hay 30 casos (cinco dominios por seis escenarios) en `tests/Unicomp.Core.Tests/Collab/MergeRoundsTests.cs`, comprobaciones de corto eléctrico y GPIO incompatible en `ProjectMergeRoundsTests.cs`, y un `git merge` real de la estación en `GitRoundsTests.cs`. Esos criterios tienen pruebas en main; no se mantienen como pendientes por el inventario antiguo. Las cifras filtradas de E3/E4 están en `CHANGELOG.md` (179 superadas); sigue pendiente el repaso con ratón de la interfaz.
- **Unicomp E5:** siguen pendientes E5.3 (tres equipos editando simultáneamente durante 30 min, huellas iguales cada minuto), E5.4 (corte del anfitrión con operaciones pendientes y convergencia al volver) y E5.5 (ninguna entrada hostil escribe fuera del proyecto). Ni las pruebas de unión local ni las del protocolo de módulos acreditan esos escenarios; no hay cifras de red real en `docs/experimentos.md`.
- **A3:** `tests/Unicomp.App.Tests/AnimationRenderStationTests.cs` exporta la estación a PNG, MP4 y `.rodaje`, comprueba 60 cuadros con `ffprobe` y reabre el proyecto con el serializador, con marcadores, rótulos y medios existentes. `tests/Unicomp.Core.Tests/Animation/AnimationRodajeTests.cs` comprueba el formato. Quedan abrir el proyecto en Rodaje y comprobar visualmente los títulos editables, cortes y medios relativos, y acreditar 1080p30 durante 30 s (900 cuadros) y ProRes 4444/AV1 reales, como detalla «Resultado de A3». La muestra de 60 cuadros no acredita los 900; `docs/experimentos.md` no aporta esa medición.
- **X0:** API en C consumida por un prototipo Qt y prueba de arquitectura, todavía sin acreditar.
- La aceptación de red real necesita los equipos de Daniel (casa, universidad, datos móviles) y las pruebas visuales necesitan repaso con ratón; no se deben sustituir por simulaciones locales.

Sin push, merge, release ni subida de Unicomp hasta aprobación de Daniel.

---

# Parte 3. Mac y Linux

## 9. Estado real

### 9.1 Lo que hay, medido (`main`, commit `081b7d7`, líneas de `.cs`, `.xaml` y `.hlsl` sin `obj` ni `bin`)

| Proyecto | Líneas | Portable |
|---|---|---|
| `Unicomp.Core` (`net10.0`; circuito, MNA, redes, avisos, esquema, guías, mecánica, CAD con OCCT y Manifold por `LibraryImport`) | 15 433 | **Sí**; solo los nombres de las DLL nativas cambian (`.so`, `.dylib`) |
| `Unicomp.App` › `Views/*/Logic` (lógica de vistas sin WinUI) | 999 | Sí |
| `Unicomp.App` › `Services` (ajustes, autoguardado, notificaciones, atajos, actualizaciones) | 3 112 | Casi todo; los atajos usan códigos de tecla de Windows y el sonido usa `Console.Beep(frecuencia, duración)`, que solo existe en Windows [P9] |
| `Unicomp.App` › `Shell` (ventana, barra de título, splash, acciones) | 6 419 | No (WinUI) |
| `Unicomp.App` › `Views` sin `Logic` (XAML y su código) | ~5 300 | No (WinUI) |
| `Unicomp.App` › `Theme` | 1 113 | No (recursos XAML) |
| `Unicomp.App` › `Gpu` (dispositivo D3D11, cadena de intercambio, `SwapChainPanel`, escena, `LabelAtlas` con DirectWrite) | 1 099 | No |
| `Unicomp.App` › `Shaders` (HLSL) | 77 | No, pero son 77 líneas |
| Pruebas `Unicomp.Core.Tests` / `Unicomp.App.Tests` | 19 673 / 3 616 | Las de Core sí |
| `native/unicomp_occt` (C++) | 650 | Sí con clang o gcc |
| Enlazados de Rodaje (`externo/rodaje`, 10 archivos de `Shell` y `Services`) | — | No (WinUI) |

**Del código de producto (33 855 líneas), unas 19 500 (58 %) son portables y unas 14 300 (42 %) son de Windows.** La mitad Windows es casi toda interfaz y crecerá con cada ronda de interfaz que viene: el CAD (C1–C9), el IDE con editor propio sobre DirectWrite (F2), la mecánica, el panel de animación (A1) y el de equipo (E1–E4). Si se sigue igual, al terminar las rondas la proporción se invierte.

### 9.2 Lo que se rompe en Mac y Linux

| Pieza | En Windows | En Mac / Linux | Arreglo |
|---|---|---|---|
| Interfaz | WinUI 3 | No existe | §9.3 |
| 3D | D3D11 en un `SwapChainPanel` | No existen | §9.4 |
| Texto | DirectWrite (etiquetas; el editor de código de F2) | No existe | Interfaz `ITextShaper` con DirectWrite en Windows y HarfBuzz + Skia (los usan Uno y Avalonia) fuera |
| Arquitectura de interfaz enlazada desde Rodaje | Compila | Con Uno compila igual (misma API); con Avalonia hay que reescribirla y Rodaje y Unicomp divergen | §9.3 |
| `Console.Beep(f, d)` | Sí | `PlatformNotSupportedException` [P9] | El audio de F6 (WASAPI) detrás de `IAudioOut`; fuera de Windows, miniaudio (dominio público/MIT‑0) |
| Cámara virtual (`MFCreateVirtualCamera`, D-016) | Windows 11 | No | MJPEG por HTTP (F6) funciona en todos; Mac: extensión de cámara de CoreMediaIO; Linux: `v4l2loopback` |
| Vídeo (§5) | Media Foundation | No | `IVideoSink`: Mac con AVFoundation; Linux con el `ffmpeg` del sistema por proceso (lo instala el usuario con su distribución: Unicomp no lo distribuye y no carga sus obligaciones) |
| Módulos por proceso (protocolo de Rodaje: tubería con nombre y memoria compartida con nombre) | Sí | La tubería de .NET va por sockets de dominio de Unix; la memoria con nombre **no existe** en .NET para Unix [P8] | Mapear un archivo de `/dev/shm` (Linux) o de `$TMPDIR` (Mac) por ruta; el protocolo de Rodaje lleva `SupportedOSPlatform("windows")` y se ampliaría allí |
| `arduino-cli`, `clangd`, QEMU de lcgamboa, Renode, Jolt, Wasmtime, OCCT, Manifold | Sí | **Sí, todos tienen versión para Linux y Mac** | Compilarlos en cada sistema (X1) |
| Diálogos de archivo, portapapeles, arrastrar y soltar, iconos, splash, Mica | WinUI y Win32 | Los da el marco elegido | — |
| Distribución | Carpeta con lanzador | `.app` firmada y **notarizada** (programa de desarrolladores de Apple, de pago anual), AppImage o Flatpak | X4 |
| Firmware real del ESP32 (`unicomp-mcu-esp32`) | Compilado con MSYS2 | lcgamboa lo compila en Linux (PICSimLab corre en Linux); Mac **(verificar)** | X1 |

### 9.3 La interfaz: comparación

| Camino | Qué es | Coste de traslado (semanas de agente, con la interfaz de hoy; crece con cada ronda) | AOT | 3D incrustado | Lo enlazado de Rodaje | Veredicto |
|---|---|---|---|---|---|---|
| **a) Avalonia** | Marco propio con XAML parecido, renderizado Skia, maduro en Linux (X11; Wayland en vista previa) [P1] | 8–12: reescribir Shell, Theme y Views en el dialecto de Avalonia | Sí, documentado [P1] | `NativeControlHost` aloja una vista nativa en Windows (HWND), Mac (NSView) y Linux (X11) [P2]; ahí se pinta con Metal o Vulkan | Se pierde: hay que reescribirlo y deja de compartirse con Rodaje | Plan C |
| **b) Uno Platform** | La **API de WinUI** en Mac y Linux con Skia; en Windows usa el Windows App SDK de verdad [P3] | 4–6: el XAML y el código compilan casi igual; se corrige lo que Uno no implemente | **Sí desde Uno 6.6 (agosto de 2026)** en Linux y Mac (en Windows ya lo es) [P3]; reciente | En Linux, elemento nativo X11 incrustado; **en Mac, no soportado todavía en 6.0** [P4]; alternativa: `GLCanvasElement` (OpenGL, obsoleto en Mac) o pintar el 3D a una textura y componerla con Skia **(verificar en X0)** | **Se conserva:** compila igual en las tres | **Plan B** si la vía nativa (§9.5) no aguanta en X0 |
| **c) .NET MAUI** | Marco de Microsoft | — | — | — | — | **Descartado:** no soporta Linux [P5] |
| **d) Interfaz web local** | Servidor local en C# y la interfaz en el navegador (o en una vista web) con WebGPU | 12–16: reescribir toda la interfaz en HTML/TS | El servidor sí | WebGPU del navegador | Se pierde | **Descartado:** vuelve a lo que D-002 descartó (WebView2) y pierde la sensación nativa que es la ventaja frente a Wokwi |

### 9.4 El 3D: comparación

| Camino | Mac | Linux | Estado | Veredicto |
|---|---|---|---|---|
| Vulkan y Metal directos (dos backends propios) | Metal | Vulkan | Lo más rápido; el doble de trabajo y de shaders | No |
| **Silk.NET** (enlaces de Vulkan, Metal, WebGPU) | — | — | La 3.0 sigue en vista previa [P6]; la 2.x funciona pero sin AOT probado (ya descartado en D-002) | No por ahora |
| **Veldrid** | — | — | Huérfano desde 2023 (`plan.md`) | No |
| **WebGPU nativo** (Dawn de Google o wgpu-native) por su API en C, con `LibraryImport` propio como OCCT | Metal | Vulkan | La cabecera `webgpu.h` del núcleo ya es estable [P7]; Dawn la implementa y publica binarios; wgpu-native aún no implementaba la versión estable a principios de 2026 [P7] | **Preferido** para Mac y Linux: una API, un lenguaje de shaders (WGSL) y además D3D12 en Windows si un día hace falta |
| **bgfx** (BSD-2) | Metal | Vulkan | Maduro, muchos backends; shaders en su dialecto con su compilador | Plan B |
| **Capa propia** sobre el renderizador actual | — | — | Es la condición para cualquiera de los anteriores | **Ya** (X0) |

**El renderizador hoy** son 1 099 líneas, de las que lo que llama a D3D11 está en `GpuDevice`, `CompositionSwapChain`, `ShaderCompiler` y la parte de dibujo de `SceneRenderer`. Separar una interfaz delgada (`IGpuDevice`: búferes, texturas, *pipelines*, pasadas, lecturas a CPU; `ISurface`: lo que presenta en la ventana) cuesta poco ahora y mucho después de A4 (Render final), F6 (cámara virtual), F12 (escena) y C* (sección con plantilla, selección por identificadores de cara).

### 9.5 La vía de Daniel: apps nativas por sistema sobre un motor compartido

Daniel, el 15-nov: prefiere «apps diferentes para cada sistema operativo, diseñadas pensando en el mejor lenguaje tanto para el sistema como para la app», no reescribir. Es como lo hacen muchas apps profesionales de Mac (y lo contrario de Blender o KiCad, que usan una sola interfaz propia o multiplataforma). Se evalúa en serio:

```text
              ┌──────────────── motor compartido (una sola vez) ────────────────┐
              │ unicomp_engine (C# Native AOT, biblioteca nativa, API en C)      │
              │  Core: circuito, MNA, redes, avisos, esquema, guías, mecánica,   │
              │        CAD, animación, equipo (Collab), cosimulación             │
              │  Lógica de vistas: selección, gizmos, comandos, atajos por id,   │
              │        inspector (descriptores), banco, informe                  │
              │  Renderizador 3D y del esquema (IGpu: D3D11 / Vulkan)                    │
              │  Nativos: OCCT, Manifold, Jolt, Wasmtime, iroh; procesos: QEMU…  │
              └───────▲────────────────────────▲────────────────────────▲───────┘
                      │ (C#, sin pasar por C)  │ unicomp.h              │ unicomp.h
          Windows: WinUI 3 (la de hoy)   Mac: Swift, AppKit+SwiftUI   Linux: C++, Qt 6
          superficie: SwapChainPanel     superficie: CAMetalLayer     superficie: QWindow Vulkan
```

**Cómo sale la biblioteca:** .NET publica una biblioteca de clases con Native AOT como `.dll`, `.so` o `.dylib` autocontenida (sin .NET instalado) que exporta las funciones marcadas con `UnmanagedCallersOnly(EntryPoint = "…")` [P10]. Límites: solo bibliotecas compartidas, no se puede descargar una vez cargada, y se compila en el sistema de destino (para la de Mac hace falta un Mac) [P10]. Un solo runtime de .NET por proceso, lo que sobra aquí.

**La API en C (`unicomp.h`):** pequeña y estable, versionada (`unicomp_api_version`), en tres grupos:

| Grupo | Forma | Ejemplos |
|---|---|---|
| Documento y comandos | Manejadores opacos; **comandos por id con argumentos en JSON** (los mismos ids de las acciones y atajos de hoy) y resultados en JSON con generador de fuente | `uc_open(path)`, `uc_command(doc, "circuit.rotate", "{\"uid\":…}")`, `uc_undo`, `uc_query(doc, "inspector", sel)` |
| Eventos | Una función de aviso registrada por la app; el motor avisa «cambió X» y la app pide lo que le haga falta en su hilo de interfaz | `uc_set_callback(doc, fn, ctx)` con `{"kind":"selection"}`, `{"kind":"warnings"}` |
| Vista 3D y esquema | La app da una **superficie nativa** y reenvía la entrada; el motor pinta y resuelve selección, gizmos, cámara | `uc_view_attach(view, kind, handle)` (HWND, `CAMetalLayer*`, `VkSurface`/Wayland/X11), `uc_view_pointer`, `uc_view_key`, `uc_view_resize` |

Así cada app nativa es **solo interfaz**: ventanas, menús, paneles, diálogos, listas del catálogo, el inspector dibujado desde descriptores, y la superficie. Todo lo que decide va en el motor y se escribe una vez.

> **Sustituido el 15-nov (D-017):** en lugar de WebGPU por Dawn se usa Vulkan directo con la `IGpu` de Rodaje.Render y los mismos HLSL compilados a SPIR-V por DXC; el razonamiento de abajo sobre tener el renderizador en el motor sigue valiendo.

**El renderizador tiene que estar en el motor:** si cada app pintara el 3D con su API (Metal en Swift, Vulkan en C++), los shaders, la selección, los gizmos, el Render final y la cámara virtual se escribirían tres veces. Con WebGPU por Dawn en el motor, el mismo código pinta con Metal en Mac y Vulkan en Linux [P7]; Windows sigue con D3D11 hasta que el backend de WebGPU iguale sus cifras y después puede pasar también (Dawn usa D3D12 en Windows). Lo mismo con el esquema y las etiquetas: el texto de la escena lo forma el motor (DirectWrite en Windows, HarfBuzz fuera, detrás de `ITextShaper`); el texto de la interfaz lo pone cada sistema con lo suyo.

**El mejor lenguaje e interfaz por sistema:**

| Sistema | Interfaz | Por qué | Alternativa |
|---|---|---|---|
| Windows | **WinUI 3 en C#** (la de hoy, con lo enlazado de Rodaje) | Ya existe y es la nativa; habla con el motor en C# directo, sin pasar por C, pero solo por la misma fachada que exporta `unicomp.h` (así la fachada se prueba cada día) | — |
| Mac | **Swift con AppKit** para la ventana principal, el lienzo y los paneles con mucho estado; **SwiftUI** para inspector, preferencias y diálogos; `CAMetalLayer` para la superficie | Es lo que espera un usuario de Mac (menús, atajos ⌘, barra de título, documentos, Spotlight); Swift llama a C sin envoltorio (importa `unicomp.h` como módulo). SwiftUI solo no basta todavía para un lienzo de CAD con este nivel de control | Mac Catalyst o Uno: menos nativo |
| Linux | **Qt 6 con Widgets en C++** y un `QWindow` con superficie Vulkan; Qt bajo LGPLv3, compatible con la GPLv3 de Unicomp [P11] | Es el estándar de las apps técnicas en Linux (FreeCAD, KDE); integra Vulkan en una ventana hija sin trucos; corre igual en GNOME y KDE, X11 y Wayland | GTK4 + libadwaita (en Rust, `gtk4-rs`): más «GNOME», pero su área 3D es OpenGL (`GtkGLArea`) y pasar Vulkan exige importar texturas dmabuf **(verificar)**; Avalonia o Uno en C#: más barato, menos nativo |

**Lo que cuesta.** La interfaz de Windows hoy son unas 14 300 líneas; al terminar las rondas C, F, A y E será del orden de tres veces eso. Con la lógica de vistas pasada al motor, cada app nativa reescribe solo la capa de widgets:

| Trabajo | Semanas de agente (con el alcance de hoy) | Con el alcance de las rondas C, F, A y E terminadas |
|---|---|---|
| Motor con API en C (X0–X1): fachada, lógica de vistas al motor, `unicomp.h`, la App de Windows pasada a la fachada | 4 (ya) | — |
| Renderizador WebGPU en el motor (X2) | 4 | 5 |
| App de Linux en Qt 6 (X3L) | 8–10 | 14–18 |
| App de Mac en Swift (X3M) | 9–11 | 15–20 |
| Distribución de las dos (X4) | 2 | 2 |
| **Mantener tres interfaces** | — | Cada pantalla nueva cuesta ~1,6–1,8 veces lo que costaría con una sola interfaz, aunque la lógica esté en el motor |

**Frente a una sola interfaz multiplataforma** (Uno, §9.3 b): Uno costaría 6–10 semanas y después cada pantalla nueva sale una vez, pero en Mac y Linux se ve «parecida a Windows» y su 3D en Mac está sin resolver [P4]. Las apps nativas cuestan unas 3 veces más al principio y ~1,7 veces por cada función nueva, a cambio de que cada sistema tenga la interfaz que su usuario espera, sin depender de un marco ajeno.

**Veredicto:** la vía de Daniel es **viable y es la más profesional** (es la de las apps que se sienten de su sistema), **siempre que la frontera se decida ya**: si la lógica sigue dentro de las vistas de WinUI, cada app nativa tendría que reescribirla y la vía deja de ser asumible. Con el motor delgado, la diferencia de coste es la capa de widgets. **Se recomienda la vía nativa**, con X0 que la valida antes de seguir haciendo interfaz: el motor como biblioteca con `unicomp.h`, la App de Windows ya hablando solo por la fachada, y un **prototipo mínimo en Qt** (abrir la estación, verla en 3D con el renderizador del motor, rotar una pieza y deshacer) en Linux por WSL2. Si el prototipo muestra que la frontera no aguanta (latencia de la entrada, eventos), queda Uno como plan B sin haber perdido nada: la fachada sirve igual.

### 9.6 ¿Decidirlo ya?

**Sí la frontera, no las apps.** Hacer las apps de Mac y Linux ahora retrasaría las tres pruebas de fuego, que son en Windows. Pero cada semana sin la frontera encarece las dos vías:

1. **Lógica de interfaz dentro de las vistas de WinUI.** Hoy `Views/*/Logic` son 999 líneas frente a ~5 300 de vistas; lo que se escriba nuevo en el código de las vistas habrá que reescribirlo en Swift y en C++.
2. **Shaders y llamadas a D3D11 fuera de una interfaz.** Hoy son 77 líneas de HLSL y 4 archivos; con A4, F6, F12 y el CAD serán miles.
3. **El editor de código de F2 sobre DirectWrite** dentro de la App: con la vía nativa, el editor (búfer, resaltado, plegado, LSP, depurador) va al motor y solo el dibujo del texto es de cada sistema.

**Lo que cambia ya (D-017):**

- **Core sin nada de Windows:** ya es `net10.0`; se mantiene así (prueba que compila el Core para `linux-x64` en cada `Probar.bat`).
- **Fachada `Unicomp.Engine`** (proyecto nuevo, `net10.0`, AOT): documento, comandos por id con JSON, consultas, eventos, vistas. La App de Windows solo habla con el Core a través de ella; una prueba de arquitectura falla si `Unicomp.App` usa un tipo de Core que la fachada no expone.
- **La lógica de vistas al motor:** selección, gizmos, cámara, hit-testing, el contenido del inspector como **descriptores** (campo, tipo, unidad, validación) que cada interfaz dibuja con sus controles, el banco y el informe. Regla: en las vistas de WinUI solo queda dibujar y enrutar entrada.
- **El renderizador fuera de la App:** `Gpu/` y `SceneRenderer` pasan al motor detrás de `IGpuDevice`/`ISurface`; los shaders nuevos en **HLSL de un subconjunto traducible** a WGSL en la compilación (Tint o Naga) **(verificar en X0)**.
- **Servicios de plataforma por interfaces** con su implementación de Windows: sonido (`Console.Beep(f, d)` solo existe en Windows [P9]), vídeo, cámara virtual, IPC de módulos (la memoria con nombre no existe en Unix [P8]), texto de la escena.
- **`unicomp.h` y una prueba en C** que la usa (compila un programa C mínimo contra la DLL, abre la estación y ejecuta un comando), para que la API no se rompa sin que se note.

---

# Plan

## 10. Rondas

Cada ronda en su rama (`anim/<ronda>`, `equipo/<ronda>`, `plataformas/<ronda>`), un commit por tarea con su prueba, verificación independiente y revisión de bloque al cerrar, como las C, M y F. Lo mecánico (tablas, el escritor del `.rodaje`, el canon del JSON, pruebas de diferencias) va a la Cuadrilla.

### 10.1 Dependencias y paralelismo

```text
X0 motor con API en C + frontera + prototipo Qt ──► (toda interfaz nueva pasa por la fachada)
A0 modelo y evaluador ─► A1 panel ─► A2 generadas (explosión con C4; toma con F5 para la física) ─► A3 render y vídeo ─► A4 Render final
E0 Uid + carpeta ─► E1 comentarios ─► E2 historial y diferencias ─► E3 unión + Git ─► E4 tareas y autoría ─► E5 sala entre pares
pruebas de fuego ─► X1 nativos en Linux/Mac ─► X2 WebGPU en el motor ─┬─► X3L app de Linux (Qt) ─┬─► X4 distribución
                                                                      └─► X3M app de Mac (Swift) ─┘
```

- **Ya, en paralelo con C0–C1, P0, M1 y F0–F2:** X0 y E0. E0 toca el formato (sube `montaje.json` a v5) y conviene juntarlo con la reserva de M1.1 (`diseno-micros-fisica.md` §9.3) para **no subir la versión dos veces**. X0 va **antes de las rondas grandes de interfaz** (C1 con interfaz, F2, A1, E1), que ya se escriben contra la fachada.
- **A0** en paralelo con todo (Core puro). **A1** después de X0. **A3** reemplaza la parte de vídeo de F12 y **F12 baja de 4 a 2,5 semanas** (queda mallas, modificadores y materiales). **A4** después de X0 (su renderizador ya vive en el motor) y antes de F6 (la cámara virtual reutiliza sombras y tono).
- **E1–E4** en paralelo con C*, M* y F* desde que exista E0; tocan el panel nuevo y Core (`Collab/`), no el CAD ni los micros. E3 necesita el `Id` estable de las operaciones del CAD (ya existe) y que C2 haya fijado el árbol. **E5** después de E3 (reutiliza su unión para reconectar) y de E0 (operaciones sobre `Uid`).
- **X1–X4** después de las tres pruebas de fuego; Linux primero (se prueba gratis con WSL2) y Mac después (§11).

### 10.2 Animación

| Ronda | Tareas | Terminado cuando | Semanas |
|---|---|---|---|
| **A0** modelo | `Animation` en `montaje.json` v5; evaluador de F-curves (constante, lineal, Bézier con los cinco tipos de manejador, facilidades de `KeyframeMath`, slerp, extrapolación y ciclo); tiempo en ticks | Pruebas contra curvas de Blender exportadas por su API (`fcurve.evaluate`) en 200 instantes: error < 1e-6; un cuadro a 29,97 fps cae en el tick exacto del cuadro de Rodaje | 1,5 |
| **A1** panel | Barra de tiempo, Hoja de claves, Curvas, autoclave, marcadores, cámaras y cambio por marcador, atajos; lógica en el motor y dibujo en WinUI | `pruebas-a-mano.md` con 15 puntos; 60 fps al reproducir la estación con 30 canales animados | 3 |
| **A2** generadas | Montaje desde la guía, explosionado y ensamblado (pasos guardados; automático con C4), giro, grabar toma (con F5, también la física) | La guía de la estación genera 60 s de animación sin tocar nada; una toma de 30 s de la estación se reproduce idéntica dos veces | 2 |
| **A3** render y vídeo | Bucle fuera de línea, PNG con alfa, MP4 por Media Foundation con hardware, GIF, cola y reanudar, «Editar en Rodaje» (`ProjectReference` a `Rodaje.Core`, submódulo actualizado), «Más formatos con Rodaje» | La animación de la estación sale a PNG, MP4 1080p30 y `.rodaje`; ffprobe cuenta los cuadros y Rodaje abre el proyecto con sus títulos y marcadores; cancelar no deja temporales | 2 |
| **A4** Render final | Acumulación con desplazamiento, sombras, oclusión, HDRI, plano de sombra, fondo transparente, AgX; vista previa progresiva | Portada de la estación a 4K con 64 muestras en < 30 s en la RTX 3050 (**medir**); comparación visual con el mismo encuadre en Cycles en `experimentos.md` | 3 |
| **Total** | | | **11,5** (10 netas: 1,5 salen de F12) |

### 10.3 Equipo

| Ronda | Tareas | Terminado cuando | Semanas |
|---|---|---|---|
| **E0** identidad y carpeta | `Uid` en componentes (v5, v4 migra con `Uid` deterministas), `.unicompdir` con JSON canónico, conversión ida y vuelta con `.unicomp`, alias en Preferencias | Ida y vuelta zip ↔ carpeta ↔ zip byte a byte igual; mover R2 cambia ≤ 5 líneas en `circuito.json`; renombrar R1 conserva su `Uid` | 1,5 |
| **E1** comentarios | Panel Equipo, chinchetas en las cinco vistas, anclas de §8.2, hilos, menciones, resolver, ancla perdida, candado de carpeta compartida | `pruebas-a-mano.md`: comentar un pin en Montaje y verlo en Esquema; borrar la pieza deja el comentario sin ancla con su texto | 2,5 |
| **E2** historial | Versiones con autor, comparador semántico, vista visual con deslizador, restaurar entero, sección u objeto | Entre dos versiones de la estación, el comparador lista exactamente los 7 cambios sembrados (de prueba) y la vista los colorea | 3 |
| **E3** unión y Git | Unión a tres bandas por dominio, comprobación posterior, diálogo, controlador `merge=unicomp` y `diff=unicomp`, «Compartir en GitHub» y traer/enviar con `git.exe`, MinGit como paquete | 30 casos de unión con su resultado esperado (incluidos el corto creado al unir y el GPIO que el S3 no tiene); un `git merge` real de dos ramas de la estación termina limpio o abre el diálogo | 4 |
| **E4** tareas y autoría | Miembros y partes, tareas ancladas, avance, tabla opcional en el informe | El informe de la estación sale con la tabla de partes y el resumen del historial, y sin ella por defecto | 1,5 |
| **E5.1** transporte | proceso `dathinel-red` (de `Dathinel/sala`) (Rust, iroh fijado, compartible con Rodaje; la app le habla por tubería local), relé configurable, solo ALPN `dathinel/sala/1` (el campo `app` del saludo separa Unicomp de Rodaje), inventario de crates y licencias; `build\compilar-p2p.ps1` | Dos instancias en redes distintas (casa y datos móviles) conectan directo o por relé y lo dicen; cifrado comprobado con una captura de tráfico | 1,5 |
| **E5.2** sala | Hospedar, enlace y QR con caducidad y un solo uso, aprobación, claves ancladas con huella, expulsar y revocar | Un enlace caducado, reutilizado o de una sala revocada no entra; una clave nueva con un alias conocido se marca | 1,5 |
| **E5.3** ediciones | Operaciones sobre `Uid` validadas por el motor en el anfitrión, orden central, reservas por sección, presencia, código por rangos | Tres equipos editan la estación a la vez (circuito, caja, código) 30 min sin divergir (huellas iguales cada minuto) | 3 |
| **E5.4** anfitrión que se va | Copia local y registro, operaciones pendientes, reconexión, traspaso, suplente, épocas | Apagar el anfitrión a mitad: nadie pierde cambios; el suplente toma la sala y, al volver el primero, todo converge por la unión de E3 | 1,5 |
| **E5.5** seguridad | Pruebas hostiles de §8.6.6 (como las 257 de paquetes y protocolo de Rodaje): mensajes dañados, rutas con `..`, tamaños, ritmo, versiones, mallas malformadas | Ninguna entrada hostil tumba al anfitrión ni escribe fuera del proyecto | 1,5 |
| **Total** | | | **21,5** (12,5 + 9 de la sala) |

### 10.4 Plataformas

| Ronda | Tareas | Terminado cuando | Semanas |
|---|---|---|---|
| **X0** motor y frontera (ya) | Proyecto `Unicomp.Engine` (fachada AOT con comandos por id y JSON, consultas, eventos, vistas); la App de Windows pasa a usarla; lógica de vistas al motor (selección, gizmos, cámara, inspector por descriptores); `Gpu/` y `SceneRenderer` al motor detrás de `IGpuDevice`/`ISurface`; servicios de plataforma por interfaces; `unicomp.h` y el motor publicado como biblioteca nativa; prueba en C; Core compilado para `linux-x64`; prototipo en Qt 6 (WSL2) que abre la estación, enseña catálogo e inspector y deshace por `unicomp.h` | Las 1 535 pruebas y la autoprueba siguen igual; la prueba de arquitectura no deja a la App usar tipos de Core fuera de la fachada; el prototipo Qt funciona y la latencia de la API va a `experimentos.md` | 4 |
| **X1** nativos | `unicomp_occt`, Manifold, joltc, Wasmtime, `unicomp_p2p` y QEMU compilados para `linux-x64`, `osx-arm64` y `osx-x64`; el motor publicado como `.so` y `.dylib` | Las pruebas de Core pasan en Linux y Mac con las mismas cifras de la estación (±2 mV contra ngspice) | 1,5 |
| **X2** Vulkan | Motor Vulkan de la `IGpu` común con Rodaje (por `externo/rodaje`), HLSL a SPIR-V con DXC, superficie Vulkan (MoltenVK en Mac) | Mismo cuadro que D3D11 con PSNR ≥ 40 dB en la estación; ≥ 60 fps con 20 piezas en Linux con una GPU integrada | 5 |
| **X3L** app de Linux | Qt 6 Widgets en C++ sobre `unicomp.h`: ventana, pestañas, catálogo, inspector desde descriptores, banco, guía, Código, Mecánica, animación, Equipo; servicios de Linux (audio, vídeo por el `ffmpeg` del sistema, IPC, cámara por MJPEG) | `pruebas-a-mano.md` completo en Linux (GNOME y KDE, X11 y Wayland) | 14–18 |
| **X3M** app de Mac | Swift con AppKit y SwiftUI sobre `unicomp.h`; lo mismo con los servicios de Mac (AVFoundation, CoreMediaIO) | Los tres momentos del estudiante y `pruebas-a-mano.md` en un Mac con Apple Silicon | 15–20 |
| **X4** distribución | AppImage o Flatpak; `.app` firmada y notarizada; autoprueba de fondo en las tres | Se instala y abre la estación en un Linux y un Mac limpios | 2 |
| **Total** | | | **4 ahora + 37,5–46,5 después** |

Con la vía de una sola interfaz (Uno, plan B), X3L y X3M se cambian por una ronda de 6–10 semanas y X0 baja a 2,5 (sin prototipo Qt ni `unicomp.h`).

### 10.5 Tamaño junto

| Bloque | Semanas de agente |
|---|---|
| Animación (A0–A4), menos 1,5 que se le quitan a F12 | 10 |
| Equipo (E0–E4) | 12,5 |
| Sala entre pares (E5) | 9 |
| Plataformas ahora (X0) | 4 |
| Plataformas después (X1–X4, apps nativas) | 37,5–46,5 |
| **Total** | **≈ 73–82**, de las que **≈ 35,5** van antes o en paralelo con las rondas C, M y F |

Con dos o tres ramas en paralelo (A ∥ E ∥ X0), lo de antes de las pruebas de fuego son unas 16 semanas de calendario, sin alargar el camino crítico de `diseno-micros-fisica.md` §9.2. Las apps de Linux y Mac pueden ir en paralelo entre sí tras X2.

### 10.6 Resultado de E0 y A0 (hechas el 17-nov en `equipo/e0-a0`)

**E0, hecha.** `ComponentInstance.Uid` (v5; un v4 recibe `ComponentUid.FromReference`, el SHA-256 de la referencia, siempre igual), `UnicompFolder` (`.unicompdir`) con JSON canónico, conversión ida y vuelta con el `.unicomp` (ahora determinista) y Preferencias › Equipo (`Collab/TeamIdentity`). Terminado cuando, medido: zip → carpeta → zip **igual byte a byte** (un montaje con todo y la estación de las guías); **mover R2 en el 3D cambia 3 líneas, todas en `montaje3d.json`, y 0 en `circuito.json`**; renombrar R1 → R7 conserva su `Uid` al guardar, deshacer y rehacer. La app abre y guarda carpetas (Abrir por su `unicomp.json`, Guardar como con el tipo «Proyecto en carpeta»), con autoguardado, Recientes y miniatura.

**A0, hecha (solo Core y formato).** `Animation/` con `AnimationModel` (§2), `FCurveEvaluator` y `AnimationSampler`; `Time`, `Rational`, `KeyframeMath` y `Effects.cs` de Rodaje enlazados al Core desde el submódulo. Terminado cuando, medido: 18 curvas exportadas de Blender 5.1 (`build\blender-fcurves.py`, `fcurve.evaluate` en 200 instantes) con **error < 1e-6 en todas** y manejadores a ±1e-5; un cuadro a 29,97 fps cae en el tick exacto de Rodaje (`Time.FromFrames`, 23 543 520 ticks por cuadro, probado de 0 a 200 000 cuadros).

Decisiones tomadas al hacerlas (sin cambiar lo que pide el diseño):

- **El orden de las listas no se reordena por `Uid`** (§8.1 decía «componentes ordenados por Uid»): el orden de `Circuit.Components` es el de colocación y lo usan el esquema automático y la lista de materiales; reordenarlo cambiaría resultados. Ya es estable (se añade al final y se edita en su sitio), que es lo que necesita un diff; la unión de E3 irá por `Uid`, no por líneas.
- **`unicomp.json` lleva el objeto raíz con cada sección sustituida por el nombre de su archivo** (`"circuit": "circuito.json"`): dice qué secciones hay y el `montaje.json` se rehace exacto. Las piezas del CAD cuyo id no sirve de nombre de archivo se quedan dentro de `mecanica.json`. La miniatura va a `.unicomp-cache/` (cambia en cada guardado).
- **`Vector3.Length` deja de escribirse** en el JSON (era calculado: cada movimiento cambiaba una línea más).
- **El evaluador de Bézier va en float, como Blender** (manejadores, `correct_bezpart`, `findzero` con la cúbica de Cardano en double y `berekeny`): en double la diferencia con Blender llegaba a 1,2e-6 en las curvas automáticas y a 1e-5 donde x(u) tiene tangente nula. Las facilidades de Rodaje siguen en double. Donde Blender no halla raíz y devuelve 0, Unicomp busca por bisección. Blender 5 limita cada manejador al tramo por separado (medido; no la suma de los dos, como en 2.x).
- **Con los dos manejadores alineados manda el izquierdo** (en Blender, el que esté elegido). **La rotación en cuaternión con Bézier usa la curva de tiempo de la clave** (no hay manejadores por componente; suave sin `Easing`); si los cuatro canales no comparten instantes va canal a canal y normalizada, como Blender.
- **El `Uid` va solo en los componentes:** piezas de `Mechanics` (`M1`), definiciones (`PD1`), operaciones, bocetos y cables ya tenían `Id` estable; pasos de guía y archivos de código se anclarán por ruta en E1.

Pendiente: el suavizado «Continuous Acceleration» de Blender (solo «None», el de fábrica); el panel, las cámaras por marcador y los atajos son A1; pedir el alias la primera vez que se comente o se guarde una versión es E1/E2.

### 10.7 Resultado de A1 (20-nov, `ronda/a1`)

**A1, hecha** (panel, lógica y reproducción; sin vídeo). Lo que hay:

- **Motor (`Unicomp.Core.Animation`):** `AnimationEdit` (insertar con las reglas de Blender, reemplazar, borrar, mover y escalar claves, manejadores arrastrados, tipos de interpolación y de manejador, portapapeles, marcadores, cámaras y `ActiveCamera`), `AnimationTransport` (reloj en ticks de Rodaje, bucle, «24 de 30 fps»), `AnimationSession` (I, Alt+I, autoclave, filas del panel, pose de cada objeto en el cabezal, cámara que manda y su `ViewPoint`) y `CircuitViews.EditAnimation` (cada edición, un paso del único historial). `EditorSession.Instances()` enseña la pose con el panel abierto (el `Layout` no se toca: D-001) y `Assembly3DView` la pinta también en las piezas de Mecánica.
- **WinUI (`Views/Timeline`):** barra de tiempo, regla con marcadores, Hoja de claves y Curvas, caja de selección, arrastre en tiempo y valor, manejadores, zoom y encuadre; bajo el lienzo (Ctrl+Mayús+T) en Montaje, Dividido y Mecánica, no en Esquema ni Código. Grupo de atajos `anim` con las teclas de Blender y contexto de teclado propio cuando el panel tiene el foco.
- **Pruebas** contra Blender 5.1 (`build\blender-edicion.py`: 15 secuencias de insertar, reemplazar, borrar, mover y escalar con la curva en 200 instantes a < 1e-5) y a mano (edición, reloj, sesión con guardar y abrir, deshacer, autoclave y cambio de cámara por marcador, eje del tiempo).

Decisiones tomadas al hacerla (las recomendadas del diseño, sin cambiarlas):

- **El panel va bajo el lienzo, no a todo el ancho de la ventana** (el banco ocupa el ancho; los dos conviven). Es el mismo patrón de separador y alto persistente (`TimelineHeight`).
- **El panel cerrado muestra el montaje tal cual; abierto, las claves mandan en pantalla.** En Blender un objeto con curvas siempre las obedece; aquí, mientras el alumno edita el montaje con el panel cerrado, nada se le escapa de las manos.
- **Una clave es de un canal; el rombo de un objeto es la unión de los suyos** en ese tick (Blender igual). La rotación va en cuaternión con el hemisferio de la clave anterior (camino corto del slerp).
- **Autoclave:** al soltar una pieza inserta ubicación (y giro si cambió o ya tenía) en el cuadro actual y, si la pieza no tenía animación y no es el primer cuadro, guarda también su posición del montaje en el primero. Es la única desviación de Blender (que no lo hace) y evita que la pieza «salte». Con el autoclave apagado, una pieza con claves no se deja mover a ciegas (avisa); no actúa en Mecánica (las piezas se mueven por relaciones: ahí se pone la clave con I).
- **Reproduciendo, la vista se evalúa entre cuadros** (fluida a 60 Hz con una animación a 30); parado, recorriendo y al renderizar, en el cuadro exacto.
- **Cámaras:** el objeto cámara tiene claves de ubicación y giro como una pieza y se crea desde la vista del lienzo; la cámara que manda sale del último marcador ligado (antes del primero, la del primero, como `BKE_scene_camera_switch_find`). Sin alabeo y con el sensor como altura del encuadre.
- **Portapapeles de claves propio** (`AnimationEdit.Copy/Paste`) en vez del `KeyframeClipboard` de Rodaje: ese trabaja sobre los `Keyframe<T>` de su modelo y arrastraría `Rodaje.Core.Commands`.
- **Un mismo `Time`/`KeyframeMath` de Rodaje** (enlazados desde A0) para el eje del tiempo y las facilidades.

**Cifras** (`experimentos.md`, «A1»): reproducir la escena de 20 piezas con **30 canales animados** da una media de **6,65 ms por cuadro (150 cuadros/s)** con la GPU terminando cada cuadro, p95 24,8 ms; sin animación, 7,4 ms y p95 27,5 ms. **El criterio de 60 fps se cumple de media pero no en el p95** (uno de cada veinte cuadros pasa de 16,7 ms): es la escena y la carga del equipo, no la animación, que cuesta 3 µs por cuadro. No se midió con vsync (la medición va con la ventana fuera de pantalla).

No entró (queda en A2/A3 o en pendientes):

- **Los cables, rótulos y avisos no siguen a la pieza animada** (se quedan en el montaje): la animación mueve la pieza, no lo conectado. Hace falta evaluar la ruta del cable con la pose (A2 o antes si molesta).
- **Opacidad y color de material** tienen canal en el archivo y en el evaluador, pero el 3D no los pinta; tampoco el explosionado (`explode.N`) ni el corte de sección ni la luz: son propiedades de A2.
- **Extrapolación en ciclo:** ya la ofrece el panel (Claves › Extrapolación, tras la unión con `main`). **Cables y rótulos que siguen a la pieza animada:** no entró (hay que transformar la ruta del cable con la pose, no es pequeño); queda para A2.
- **El panel no hace vídeo ni PNG, ni Editar en Rodaje** (A3), ni animación generada ni toma de simulación (A2).
- **Pruebas con ratón de verdad:** 15 puntos en `pruebas-a-mano.md` («Animación (A1)»); la ronda solo se vio con la autoprueba y las pruebas.
- **X0 (fachada `Unicomp.Engine`) no existía:** la lógica vive en `Unicomp.Core` (`AnimationSession`) con la forma que la fachada tomará (sin tipos de WinUI), así que pasarla al motor es mover una referencia, no reescribir.

#### Revisión ucrev4 de A1 (Devin, 22-nov)

Revisión de lectura de Devin (19 hallazgos de progreso, A1 y F7; los de F7 en `diseno-micros-fisica.md`, los de las barras en `diseno-progreso.md`). Los de A1:

| # | Hallazgo | ¿Real? | Arreglo | Commit |
|---|---|---|---|---|
| 11 (media-alta) | El giro animado de los componentes no se pinta | Sí: `Assembly3DView` usaba solo `RotationDegrees` | `SceneInstance.World` (giro de las claves si lo hay); lo usan el 3D, las cámaras virtuales (`PlacedPiece.Orientation`) y la caja del zoom de las capturas (`Aabb.Placed` con matriz). La radio solo usa la posición, que ya era la animada | `61b4471` |
| 12 (media) | El autoclave sobre un componente sin colocar pone claves y no lo coloca | Sí | `AutoKeyPlacement` devuelve false sin sitio en el montaje: se coloca como sin autoclave | `61b4471` |
| 13 (baja) | La lente de las cámaras no casa con Blender (`sensor_fit AUTO`) | Sin comprobar | Pendiente: verificarlo con el exportador de E0 antes de tocar `FovOf` | — |
| 14 (baja) | Pausar deja el cabezal antes del inicio de un rango que no empieza en borde de cuadro | Sí | `Pause` lo deja en `Range.Start` como ya hacía `Seek` | `61b4471` |

**Pruebas:** `AnimationSessionTests` (+2: la matriz `World` lleva el giro de R con el autoclave; una pieza sin sitio se coloca y no deja claves, vista fallar con el código de antes) y `AnimationTransportTests` (+1, vista fallar). El 3D va en la autoprueba `animacion`: R con el autoclave sobre la resistencia y el 3D la pinta girada (`Assembly3DView.PaintedWorld`) con el montaje sin cambiar.

### 10.8 Resultado de A2 (22-nov, `ronda/a2`)

**A2, hecha** (generadas y toma; sin vídeo). Lo que hay:

- **Motor (`Unicomp.Core.Animation`):** `AnimationGenerator` con `FromGuide` (§4.1), `Explode` con `assemble` (§4.2), `Turntable` (§4.3) y `AddTake`/`TakeAt`/`LoadTake` (§4.4); `SimulationTake` (grabar en tiempo virtual, reproducir por muestra y retención, formato binario `UCTK` v1). Canal nuevo `grow` de los cables (`WireRoute.Partial` parte la Bézier por De Casteljau o la poligonal por longitud) y `LiveSimulation.Replay`, que hace que `Snapshot` devuelva la toma con la simulación parada: el 3D (LED, al rojo, puntos de corriente), el esquema y el inspector la pintan sin cambios.
- **WinUI:** «Generar ▾» y «● Grabar toma» en el panel, Ver › Generar animación, paleta (`anim.generateGuide`, `anim.generateExplode`, `anim.generateAssemble`, `anim.generateTurntable`, `anim.recordTake` con Mayús+R en el grupo `anim`). La toma del cabezal se pinta en cada tic del panel (30 Hz) y solo si cambió el cabezal, la animación o el circuito.
- **Formato:** la toma (versión 3 desde F10: con el LED de la placa de los micros en cada estado; la 2 se sigue leyendo) va en `anim/<id>.bin` con los adjuntos del montaje (`Mechanics.Files`, como el BRep de un STEP importado): sobrevive a deshacer y solo se guarda si la animación la usa; `.unicompdir` reconoce la carpeta `anim/`. `GeneratedAnimation.Params` lleva el archivo, el inicio (`at`, ticks), la duración y la velocidad de la toma; en las generadas, los objetos, marcadores, cámara y la huella de lo generado.

**Terminado cuando, medido:**

- **La guía de la estación genera su animación sin tocar nada:** 78 pasos (29 «Coloca» y 49 «Conecta», todos encontrados en el montaje armado por la guía), **118,5 s** a 1,5 s por paso más uno de remate, 78 marcadores, cámara «Guía» ligada al cuadro 0; un paso de deshacer (`AnimationGeneratorTests`, autoprueba).
- **Una toma de 30 s de la estación se reproduce idéntica dos veces:** 1 798 estados grabados con el NTC subiendo a 60 °C a los 10 s, en **14,6 s de pared** (×2 del tiempo real, sin micro emulado), 1 366 KB sin comprimir; los 901 cuadros a 30 fps salen iguales en dos reproducciones, tras escribir y leer el binario, y tras guardar el proyecto y abrirlo en otra sesión (`SimulationTakeTests`). Con F5, una caja que cae de 60 mm: los marcos de la física se reproducen igual (`[JoltFact]`).
- **El explosionado de un ensamblaje C4 genera su animación:** la estación mecánica con sus 13 pasos guardados mueve 45 de sus 49 piezas en 19,5 s; sin pasos, los automáticos de `ExplodedView.Auto` animan sin escribirse en el montaje; el ensamblado es exactamente el explosionado al revés en el tiempo.
- **El giro funciona:** a 33 instantes de la vuelta la cámara está a la misma distancia del centro (±1 %) y lo mira (< 2,6°); a los 10 s está donde a los 2 s (ciclo).
- **Todo con deshacer:** cada generada y cada toma son un paso; regenerar es otro paso que Ctrl+Z devuelve.

Decisiones tomadas al hacerla:

- **El explosionado se hornea en claves de ubicación de cada pieza**, no en el canal `explode.N` de §2: así se retoca como cualquier clave y el plano de conjunto sigue leyendo `Mechanics.Explode` sin saber de animación.
- **1,5 s por paso dan 118,5 s, no 60:** el criterio era «60 s sin tocar nada» y se cumple de sobra. `stepSeconds` está en el motor; la App no pregunta (un diálogo de duración no se pidió).
- **Regenerar solo rehace lo suyo:** cada generada es dueña de unos canales (montaje: ubicación, visibilidad y `grow`; explosionado: ubicación; giro: su cámara). Los demás canales de esos objetos (un giro que puso el alumno) y los marcadores que ya había se respetan. Si pisa claves que estaban (antes de la primera generación o retocadas después), lo dice: la huella SHA-256 de sus canales va en `Params`.
- **La cámara del montaje se liga al cuadro 0 solo si ahí no manda otra; la del giro, siempre** (generarla es pedir verla). Su ubicación va en Bézier automática y su giro en lineal: el círculo sale a ritmo casi constante y mira siempre al centro. Con el giro también en Bézier, el giro se adelantaba hasta 4°.
- **La toma se graba desde la interfaz cada 16 ms con muestras cada 1/60 s de tiempo virtual,** y se reproduce por muestra y retención (el último estado en o antes del instante), sin interpolar: es lo que da la igualdad exacta.
- **Grabar se para solo** al parar o reiniciar la simulación, al cambiar el circuito (otros nodos) y a los 10 min de simulación. Una toma dañada u hostil da `InvalidDataException` (cuentas acotadas por el tamaño del archivo, intervalo, pines y tensiones validados) y la App la ignora.

Pendiente (honesto):

- **La toma no guarda los detalles de un LED quemado** (corriente y resistencia del mensaje; sí su estado, que es lo que se pinta).
- **Por encima de ×1** (Velocidad: lo más rápido), la interfaz muestrea cada 16 ms de pared y la toma queda con menos de 60 estados por segundo de simulación; no se pierde nada de lo que se vio, pero la reproducción es más escalonada.
- **La toma de 30 s se probó sin el micro emulado** (la prueba no arranca QEMU). Con el micro, la reproducción sigue siendo idéntica por construcción, pero dos grabaciones de la misma escena dependen del determinismo de QEMU con SLIRP (pendiente de F1).
- **Sin guía no hay montaje paso a paso:** **depende de E2** (el historial dice en qué orden se colocaron las piezas); E2 no está en `main`. Es lo único de §4 que queda fuera de A2.
- **Sin líneas de trayectoria** en el explosionado ni rótulos como títulos editables del `.rodaje` (A3); los cables siguen sin seguir a una pieza animada (en el montaje paso a paso no se nota: cada cable aparece con su pieza ya en su sitio).
- **El esquema y el inspector con la toma** solo se comprobaron por `Live.Snapshot`, que es lo que leen (no se miraron sus capturas); la capa viva del esquema solo se repinta con la simulación en marcha, así que con la toma se ve en los repintados completos. El repaso con ratón son los 5 puntos «Animaciones generadas (A2)» de `pruebas-a-mano.md`.
- **Unión con R4 (hecha, `ce8825a`):** A2 toca `AnimationSession` solo en `PoseAt` (caso `grow`), `TargetExists`, `TargetLabel` y `ChannelLabel` (los cables son objetos animables); no toca el autoclave ni `Assembly3DView`.

#### Revisión ucreva2 de A2 (Devin, 22-nov) y lo que faltaba

Lo que A2 había dejado fuera y es suyo: **la toma guarda también lo que pintan los dispositivos de F4** (el ángulo de servos y motores, el texto y la pantalla de los LCD y OLED, cada pantalla una sola vez mientras no cambia) **y los avisos** (formato `UCTK` v2; al reproducir, `LiveSimulation.DeviceVisuals` y `Snapshot.Warnings` devuelven lo grabado). Revisión de lectura de Devin (0 altos, 2 medios, 3 bajos-medios y 11 bajos), cada uno comprobado:

| # | Hallazgo | ¿Real? | Arreglo | Prueba (vista fallar antes) |
|---|---|---|---|---|
| M1 | Grabando, abrir otro montaje mete la toma en el nuevo | Sí | La App guarda qué `CircuitViews` grababa: si cambió, la toma se descarta y lo dice | Autoprueba `animacion` (grabar y Nuevo) |
| M2 | Una toma cortada por editar el circuito queda como pista muerta | Sí | `AddTake` devuelve null si la toma no encaja con el circuito; la App lo dice | `A_take_that_no_longer_fits…` |
| M3 | `ReadString` sin tope (OOM) | Sí | Cadenas con longitud propia acotada por lo que queda del archivo; UTF-8 estricto; se lee hasta el último byte | `A_hostile_name_length…` |
| M4 | El giro pisa la cámara del marcador del alumno y al rehacerlo la pierde | Sí | Apunta la cámara anterior y la devuelve al rehacer o quitar el giro | `The_turntable_gives_the_students_camera_back…` |
| M5 | La huella del montaje no cubre el giro de la cámara Guía | Sí | La huella cubre todos los canales de la cámara generada | `Turning_the_guide_camera_by_hand…` |
| B6 | Un «Conecta» con alias de pin no halla su cable | Sí | Pines por su nombre de catálogo (`PinIdentity`) en los dos lados | `A_connect_step_written_with_a_pin_alias…` |
| B7 | `CircuitNodes` en cada tic | Sí | `SimulationTake.NodesOf` y la App los rehace solo al cambiar el circuito | — (coste) |
| B8 | El multímetro lee la simulación parada, no la toma | Sí | V, A en un pin o cable y el ADC leen `Snapshot`; con toma, sin ventana ni corriente entre puntas | `Setting_another_circuit_drops_the_replay…` |
| B9 | `Live.Set` no suelta la toma | Sí | `Set` limpia `Replay` y `ReplayVisuals`; la App la vuelve a poner si encaja | ídem |
| B10 | Una pista muerta calla | Sí | `TakeProblemAt` y la barra de estado dicen por qué (falta el archivo, dañada, otro circuito) | — (App) |
| B11 | `ReadBytes` corto sin error | Sí | Lectura exacta o `InvalidDataException`; estados de LED validados | cubierto por M3 y los truncados |
| B12 | Tope por duración, no por bytes | Sí | `ApproxBytes` y tope de 256 MB además de 10 min | — |
| B13 | Pin con «.» se parte mal | Sí | Separador U+001F | `Pins_with_dots_warnings_and_device_visuals…` |
| B14 | La física no se retiene entre estados | Sí | Cada estado parte de las poses del anterior | `The_physics_is_held…` |
| B15 | Ids con coma en `Params` | Sí | Listas separadas por salto de línea | `A_part_id_with_a_comma…` |
| B16 | Un marcador del alumno en el tick de la toma la deja sin marcador | Sí, cosmético | Se deja así a propósito: se respeta el marcador del alumno (la pista se ve igual en la regla) | — |

Las pruebas de M3, B13, B14 y de los servos, pantallas y avisos usan el formato v2 y no compilan con el de antes; las demás se vieron fallar con el código anterior y pasar con el nuevo.

**Cierre (22-nov, tras unir `main` con R4):** `dotnet build Unicomp.slnx -warnaserror` limpio; suite de Core completa 2 930 (2 929 y 1 omitida a propósito); suite de App 569 con un fallo propio de A2 (`TitleBarMenuTests` no admitía los ids `anim.*` del submenú Ver › Generar animación; arreglado y vuelto a pasar solo); autoprueba completa en verde en 705 s. La captura `autoprueba-animacion-guia.png` salía con la escena de A1 (la interfaz no se había puesto al día tras armar la estación): ahora espera a que se vacíe la cola de la interfaz y comprueba la barra de estado, y la captura enseña la estación a los 59 s del montaje paso a paso (29 piezas, 49 cables, «78 pasos en 118.5 s»).

### 10.9 Resultado de E1 y E2 (22-nov, `ronda/e1`)

**E1 y E2, hechas con todas sus piezas del §8.2 y §8.3 salvo las anotadas al final.** Sin red y sin Sala (E3 y E5 van después). Lo que hay:

- **Comentarios (`Unicomp.Core.Collab.Comments`):** `CommentAnchor` por `Uid` del componente (o su pin), id del cable, pieza mecánica, pieza del CAD con su operación, punto 3D, paso de la guía (con su ruta), línea de código (con el texto de contexto que la reubica, como Google Docs) o acción de animación. Hilos con respuestas, resolver y reabrir (con quién y cuándo), menciones `@Alias` por el alias más largo que encaja y sin distinguir mayúsculas, con su contador (los miembros son los alias que han escrito: `equipo/miembros.json` es de E4). **Ancla perdida:** si se borra el objeto, se le cambia el modelo por uno sin ese pin o se abre otra guía, el hilo queda «sin ancla» con lo último que se supo. **Comentario con vista:** guarda la pestaña y la cámara del 3D; «Ir» vuelve a ellas. Se guardan en `equipo/comentarios.json` (JSON con generador, LF) leyendo, cambiando y escribiendo entero en cada acción (temporal con nombre único y reintentos si otra instancia lo tiene abierto); el repintado nunca escribe. Fuera de `montaje.json`: no se deshacen, restaurar no los pisa, no van en el `.unicomp`.
- **Candado de carpeta compartida (`ProjectLock`, §8.5):** `equipo/abierto-por.json` con alias, instancia y latido cada 30 s; quien abre una carpeta con el latido vivo (menos de 90 s) entra en **solo lectura** («Ana lo tiene abierto desde las 10:42»): Guardar no escribe en esa carpeta, Guardar como sí; al irse el primero, el segundo recupera el guardado y se le avisa.
- **Chinchetas en el lienzo:** en el 3D, un globo del color del autor sobre la pieza, en medio del cable o en el punto; en el esquema, junto al símbolo con el número de hilos y clic que abre el hilo en el panel. Capa «Comentarios» en Capas.
- **Historial (`ProjectHistory`):** cada versión es el `.unicomp` entero en `.unicomp-historial/vNNNN.unicomp` con su índice `versiones.json`; los números no se reutilizan aunque se pierda el índice; el `.gitignore` de la carpeta lo deja fuera de Git. Versiones automáticas al exportar a fabricación, STEP u OBJ y al guardar el informe. Se comprimen y escriben en otro hilo.
- **Comparador (`ProjectDiff`):** por `Uid` y por sección. Circuito (añadidos, quitados, renombrados, valor, modelo, otras propiedades, nombre del montaje; cables lógicos por `Uid`; **redes** que se unen, se separan, se forman o se deshacen, recalculadas como particiones); 3D (piezas movidas con los mm, giradas, de hueco, puestas o quitadas; cables con otra ruta o color; protoboards); esquema si es manual; Mecánica y CAD (piezas, pose, material, operaciones añadidas, quitadas, con parámetros, suprimidas, con boceto nuevo o sin él, cotas, orden, variables, relaciones, cargas…); animación (destino, claves añadidas, quitadas, movidas en el tiempo o cambiadas, extrapolación, cámaras y marcadores); código por líneas. Renombrar una pieza es un solo cambio (los extremos de cables, medidas y referencias de la mecánica se comparan por `Uid`).
- **Vista visual (§8.3):** el 3D tiñe lo añadido en verde y lo cambiado en ámbar, pinta lo quitado en rojo fantasma en su sitio de la versión, y el **deslizador** «Versión ◀ ▶ Ahora» lleva lo movido de un sitio a otro; el esquema enmarca los símbolos (rojo discontinuo lo quitado); Mecánica tiñe las piezas y las del CAD cambiadas. El código se ve **lado a lado**.
- **Restaurar (`CircuitViews.RestoreAll`, `RestoreSection`, `RestoreComponent`, `RestoreMechanics`, `RestoreFeature`):** la versión entera, **una sección** (circuito con 3D y esquema, mecánica, animación o código), una pieza («devolver R3 como estaba» deja sus cables lógicos y físicos y su símbolo como en la versión; si su hueco está ocupado o la placa no existe, vuelve suelta en su sitio y lo dice), una pieza mecánica, **una sola operación del CAD** (sin tocar las demás ni el material; si se quitó, vuelve tras la que la precedía) o la pieza del CAD entera (con confirmación). Cada una es un paso de deshacer; restaurar entero o una sección deja antes y después su versión automática.
- **Informe:** casilla «Anexo de comentarios resueltos» (apagada de fábrica, solo con proyecto en carpeta) en HTML y Word.
- **App (`Views/Team/TeamView`):** pestaña «Equipo» del panel derecho (Ctrl+Mayús+K). «Comentar en» ofrece lo elegido y, según la pestaña, la línea del cursor del código, el paso de la guía, el punto que mira el 3D y la animación de la pieza elegida. «Ir» elige el pin, abre la operación en su árbol, la línea del código, la guía o el panel de animación.

**Terminado cuando, medido:**

- E2: entre dos versiones de la estación de Sensores con **7 cambios sembrados**, el comparador da **exactamente esas 7 líneas** (`CollabTests.Diff_between_two_versions_of_the_station_lists_exactly_the_seven_seeded_changes`) y 0 sin cambios; **la vista los colorea**: la autoprueba pinta en el exe la pieza cambiada en ámbar en el 3D y la enmarca en el esquema.
- E1: comentar un pin de NTC1 lo ve en Montaje y Esquema, renombrarla lo sigue y borrarla deja el hilo **sin ancla con su texto** (`Comment_on_a_pin_shows_in_assembly_and_schematic_and_survives_deleting_the_part`); la autoprueba lo repite en el exe y pinta la chincheta en el 3D y en el esquema. El paso con ratón está escrito en `pruebas-a-mano.md` (E1-1 a E2-8) y **no se ha hecho**.
- Autoprueba (línea `equipo`): lo anterior más dos versiones con los 3 cambios sembrados, devolver R1 como un paso de deshacer, restaurar una operación del CAD sin tocar otra, el candado que deja al segundo en solo lectura y el anexo con el hilo resuelto.
- **Pruebas:** con `build\probar.ps1` tras unir `main` (1901f5a, octava tanda de F9) y la sexta revisión: **Core 3160 casos (3159 y 1 omitida), 0 fallos; App 587 (585, 1 omitida y 1 caída)**. La caída, `CompilacionRapidaRevisionTests.A_full_compile_reports_every_phase…` (F2/F9, no de E1/E2), esperaba las fases de compilar y enlazar y bajo carga la caché del núcleo ya estaba hecha; sola pasa (25 de 25). De Core, las de E1/E2: 30 + 11 + 12 + 4 + 4 + 3 + 4 + 4 en `CollabTests`, `CollabReviewTests` 1 a 6 y `CollabPendingTests`. Autoprueba: `build\app.ps1 -Autoprueba` correcta (23-nov, exe AOT de 45,9 MB, con la pantalla encendida mientras dura): la línea `equipo` (chincheta, ámbar y 1 cable quitado en fantasma) y las dos de `rp2040`.

#### Revisión ucreve1 de E1 y E2 (Devin, 22-nov)

Revisión de lectura de Devin sobre `ronda/e1`: 1 hallazgo alto, 7 medios y 13 bajos. Las 11 pruebas de `CollabReviewTests` se vieron **fallar con el código de antes** (`f437d3a`, en un worktree aparte) y pasan con el arreglo; lo que necesitó API nueva lleva sus pruebas en `CollabTests`.

| # | Hallazgo | ¿Real? | Arreglo |
|---|---|---|---|
| A1 (alta) | «Restaurar» en una línea de una operación del CAD devolvía la pieza entera | Sí | `RestoreFeature` devuelve solo esa operación (también la quitada, en su sitio); lo que no es de una operación dice «Restaurar la pieza entera…» y confirma |
| M1 | Excepción si una operación gana o pierde su boceto | Sí | «boceto nuevo» / «sin boceto» |
| M2 | `versiones.json` con campos nulos tumbaba el panel | Sí | `Load` rechaza los obligatorios nulos y rellena nota y tipo |
| M3 | «@Ana María» contaba como mención a «Ana» | Sí | El alias más largo que encaja tras la @ |
| M4 | El comparador no veía destino, extrapolación, cámaras; una clave movida salía como quitada y puesta | Sí | Animación por JSON con todo eso y «movidas en el tiempo» |
| M5 | «Devolver R3» unía cables en vez de dejarlos como en la versión | Sí | Quita los suyos y pone los de la versión (lógicos y físicos, con su id), y sus símbolos: comparar con la versión da 0 |
| M6 | La pieza devuelta podía caer en un hueco ocupado o en una placa que ya no está | Sí | Si no cabe, vuelve suelta en su sitio y lo dice |
| M7 | Temporal de nombre fijo, sin reintentos, y el repintado escribía `comentarios.json` | Sí | Temporal único, reintentos ante archivo ocupado, el repintado no escribe (las etiquetas se guardan al comentar y al guardar) y el candado de carpeta |
| B1 | El nombre del montaje no se comparaba | Sí | Se lista |
| B2 | Un pin que ya no existe en el modelo seguía «anclado» | Sí | Con el catálogo, queda sin ancla |
| B3 | «Ir» incompleto | Sí | Pin, operación en su árbol, línea del código, guía, panel de animación |
| B4 | El paso de la guía salía en todas las vistas | Sí | Sale en «todos los abiertos» |
| B5 | `RestoreAll` cambiaba la versión que recibía | Sí | Trabaja sobre una copia; las mallas se adoptan solo si hay paso |
| B6 | Restaurar a medias dejaba montaje y código desparejados | Sí | Si algo falla, se deshace el montaje y vuelve el código |
| B7 | Exportar a STEP u OBJ no dejaba versión | Sí | Versión automática tras exportar bien |
| B8 | La comparación y los borradores seguían al cambiar de proyecto | Sí | Se limpian |
| B9 | El comparador corría en cada repintado y la versión se comprimía en el hilo de la interfaz | Sí | Caché por versión del montaje y del código; la versión se escribe en otro hilo |
| B10 | El autor se comparaba distinguiendo mayúsculas | Sí | Sin distinguir |
| B11 | Una red que nace o desaparece entera no se anunciaba | Sí | «Se forma / se deshace la red de …» |
| B12 | El ancla de un paso de guía nunca se perdía | Sí | Lleva la ruta de la guía; con otra guía, sin ancla |
| B13 | Movimientos de micras decían «0 mm», el diff de código sin tope, versión futura sin aviso | Sí | «menos de 0,1 mm», tope de 2000 filas, error claro con una versión más nueva |

#### Segunda revisión ucreve1b (Devin, 22-nov, tras la primera tanda de arreglos)

Devin dio por cerrados los 21 hallazgos de la primera (B12 a medias, M7 con resto) y encontró 14 nuevos (5 medios, 9 bajos). Las 12 pruebas de `CollabReviewTests2` se escribieron antes del arreglo y se vieron fallar (11 por el comportamiento; la de N8 porque el método no existía); con el arreglo pasan.

| # | Hallazgo | ¿Real? | Arreglo |
|---|---|---|---|
| N1 (media) | El ancla de un paso de guía nacía «sin ancla» hasta guardar | Sí | `OpenGuide` pone la guía en el montaje y deshacer no la cambia (la guía no pasa por deshacer) |
| N2 (media) | Dos instancias perdían respuestas o versiones; la solo lectura escribía versiones y restauraba | Sí | Cerrojo de archivo (`<archivo>.lock` abierto en exclusiva) en comentar y en guardar versión: 2×25 comentarios y 2×10 versiones a la vez no pierden ninguno; en solo lectura no se guardan versiones ni se restaura (comentar sí, como dice el aviso) |
| N3 (media) | `.gitignore` sin `.unicomp-historial/` ni `equipo/` | En parte: el historial ya estaba en los proyectos nuevos, pero no en los viejos | El `.gitignore` que escribió Unicomp se completa al guardar (uno hecho a mano por el alumno no se toca) y deja fuera el historial, `equipo/abierto-por.json` y los cerrojos. **Rechazado** ignorar `equipo/` entero: `comentarios.json` es del grupo y Git es el medio recomendado para compartir (§8.5); los alias son lo único personal y se comparten por diseño (§8.8) |
| N4 (media) | Un candado que no se puede escribir congelaba la interfaz ~0,7 s en cada repintado | Sí | El candado se escribe sin reintentos (falla en el acto) y una carpeta que falla se avisa una vez y la reintenta el latido cada 30 s |
| N5 (media) y N14 | El latido resucitaba un candado borrado como «Sin alias» | Sí | Sin archivo, el latido no escribe; la ventana lo vuelve a tomar con su alias |
| N6 | Los cables no se coloreaban al comparar | Sí | Entran en las marcas; el 3D tiñe el tubo y el esquema la línea (el cable quitado sale en la lista, no en fantasma) |
| N7 | Piezas mecánicas y operaciones sin chincheta | Sí | Chincheta en Mecánica sobre la pieza (la operación, en la primera pieza que la usa) |
| N8 | «Ir» a un cable lógico sin tendido no hacía nada | Sí | Lo elige en el esquema (`SchematicSession.SelectWire`) |
| N9 | «Ir» a un paso de guía no saltaba al paso | Sí | Va al paso: atrás siempre; adelante solo por pasos cumplidos (la guía no deja saltar) y lo dice si no está abierto |
| N10 | Guardar el proyecto seguía con temporal fijo y sin reintentos | Sí | `UnicompFolder.Write` usa la misma escritura atómica con temporal único y reintentos |
| N11 | Un cable restaurado a un hueco que ya no existe volvía colgando | Sí | No vuelve |
| N12 | El anexo HTML juntaba las líneas de la conversación | Sí | `<br>` en las celdas |
| N13 | El foco de la chincheta no se soltaba | Sí | Se suelta al cambiar de filtro o de pestaña o al comentar |
| B12 (resto) | Una malla importada que cambia con el mismo nombre no se listaba | Sí | «Soporte: cambia su malla» |

Las pruebas de N2c, N4 (el aviso), N6 (el teñido), N7 (en Mecánica), N9 y N13 son de la ventana y no tienen prueba de Core propia; la autoprueba repinta la chincheta y el ámbar en el 3D y el esquema.

#### Tercera revisión ucreve1c (Devin, 22-nov, tras unir `main` con la tercera tanda de F9)

8 hallazgos (2 medios, 6 bajos), todos reales. Lo de Core lleva su prueba en `CollabReviewTests3`, vista fallar antes del arreglo (la del guardado mezclado hizo falta repetirla 400 veces para que la carrera saliera; con el arreglo pasa siempre).

| # | Hallazgo | Arreglo | Prueba |
|---|---|---|---|
| Media | El foco de la chincheta se perdía al venir de «Historial»: el cambio de pestaña que hace `FocusThread` lo soltaba | Ese cambio de pestaña y de filtro no suelta el foco; los de la persona, sí | De ventana (sin prueba de App: son manejadores de WinUI) |
| Media | `ProjectLock.Acquire` admitía dos dueños a la vez (y a veces la segunda fallaba al escribir) | Mirar y tomar bajo un cerrojo de archivo (`AtomicFile.Exclusive`, como mucho ~0,5 s de espera, que se mira desde la interfaz); latido y soltar, igual | 60 rondas de dos `Acquire` a la vez: siempre uno solo gana |
| Baja | Dos guardados del proyecto a la vez dejaban `circuito.json` de uno y `montaje3d.json` del otro | `UnicompFolder.Write` va entero bajo el cerrojo `.unicomp-guardar.lock` de la carpeta | 400 rondas de dos guardados a la vez: nombre, notas y protoboards siempre del mismo |
| Baja | «Ir» a un paso de una guía que no está abierta no hacía nada | Lo avisa; y si la guía aún se está comprobando, lo dice en vez de «el paso no está abierto» | De ventana |
| Baja | Guardar sin la guía cargada borraba `guidePath` (y las anclas de sus pasos) | Sin la guía cargada se guarda la del montaje tal cual | `Saving_without_the_guide_loaded_keeps_the_guide_of_the_file` |
| Baja | Comentar en el hilo de la interfaz podía congelarla ~5 s | Comentar, responder y resolver escriben en otro hilo con una copia del montaje | De ventana |
| Baja | `Writable()` podía lanzar `UnauthorizedAccessException` | `ProjectLock.Read` da «desconocido» con un candado ilegible (sin permiso o dañado) | Un `abierto-por.json` con la lectura denegada por ACL |
| Baja | El foco no se soltaba al cambiar de pestaña del panel derecho | Se suelta en cuanto el panel deja de verse | De ventana |

#### Cuarta revisión ucreve1d (Devin, 23-nov, tras unir `main` con F9 cuarta tanda y F10)

Antes de nada se comprobó `main` unida: con E1/E2 encima, `build\probar.ps1` (con -warnaserror) dio Core 3102 casos (3101 y 1 omitida) y App 576 (575 y 1 omitida), 0 fallos: la unión de F10 no rompía nada. Los 12 hallazgos (2 medios, 10 bajos) eran reales. Lo que se puede probar sin ventana lleva su prueba (`CollabReviewTests4` y `DocumentSessionTests`), vista fallar antes del arreglo.

| # | Hallazgo | Arreglo | Prueba |
|---|---|---|---|
| Media | Guardar en carpeta esperaba hasta ~5 s al guardado de otra instancia en el hilo de la interfaz | `DocumentSession.SaveAsync` toma el montaje en la interfaz y comprime y escribe en otro hilo; lo editado durante la escritura sigue contando como cambio | `Saving_to_a_folder_that_another_instance_is_saving_waits_off_the_calling_thread` (App): con el cerrojo de la carpeta tomado, guardar vuelve sin terminar en vez de bloquear |
| Media | «Guardar como» a la carpeta que otra instancia tiene abierta no se bloqueaba | `ProjectLock.HeldByOther` y `BlockedByLock` lo consultan para cualquier destino | `Save_as_onto_a_folder_another_instance_has_open_sees_its_holder` |
| Baja | Doble clic en Comentar o Responder duplicaba | Un clic mientras se escribe no hace nada | De ventana |
| Baja | Cerrar con un comentario en vuelo | Al cerrar se espera al comentario (hasta 6 s) y no se repinta una ventana cerrada | De ventana |
| Baja | El borrador que volvía tras un fallo pisaba uno más nuevo | Solo vuelve si no se escribió otro | De ventana |
| Baja | `ProjectLock.Read` con ACL denegada esperaba ~0,9 s | Se lee sin reintentos | `An_unreadable_lock_is_answered_at_once` (< 200 ms) |
| Baja | «Aún se está comprobando» para siempre si el análisis falló | Con el aviso `AVISOS_FALLO`, «Ir» dice que no se pudo comprobar la guía | De ventana |
| Baja | Abrir mientras otra instancia guarda podía leer una mezcla | `UnicompFolder.Read` lee bajo el mismo cerrojo que guardar | `Opening_while_another_instance_saves_never_reads_a_mix` (300 lecturas contra 2000 guardados) |
| Baja | `.unicomp-guardar.lock` y `*.unicomp-tmp` no estaban en el `.gitignore` | Añadidos | `The_gitignore_also_leaves_out_the_save_lock_and_temporary_files` |
| Baja | `Me!` en el hilo de fondo y un filtro de errores más corto que el de leer | El alias se toma en la interfaz y se pasa; el filtro es el mismo que el de leer | De ventana |
| Baja | La copia del montaje se hacía por JSON en la interfaz | Se pasa la instantánea de texto que ya guarda el historial y se lee en el otro hilo | De ventana |
| Baja | `SyncLabels` síncrono tras cada guardado | `SyncLabelsAsync` en otro hilo con la instantánea | De ventana |

Notas menores: la errata del CHANGELOG, corregida; `FocusThread` pone el foco antes de cambiar de pestaña (un repintado menos).

#### Quinta revisión ucreve1e (Devin, 23-nov) y el diseño que cierra la familia del guardado

La quinta revisión dejó 5 medios y 6 bajos, casi todos nacidos de haber movido el guardado a segundo plano: cerrar no esperaba al guardado en vuelo (M1), abrir esperaba el cerrojo en la interfaz (M2) y fallaba en una carpeta de solo lectura porque creaba el cerrojo (M3), «No guardar» no esperaba al autoguardado (M4), y un Guardar detrás de un «Guardar como» en marcha volvía a la carpeta vieja (M5). En vez de un arreglo suelto por caso, se cambió el diseño:

- **Una sola cola de guardado por documento** (`DocumentSession` con `SerialWork`): Guardar, Guardar como, el autoguardado y «No guardar» se encolan y corren de uno en uno, en orden. Cada turno toma el montaje en la interfaz y comprime y escribe en otro hilo. **Guardar como fija la ruta al encolarse**, no al terminar, así que lo que venga detrás va a la carpeta nueva. El candado de otra instancia se vuelve a mirar en el turno, justo antes de escribir (`SaveOutcome.Blocked`). **Cerrar espera a que se vacíe** (y la cola del equipo), con un tope de 20 s: si se pasa, avisa y la ventana sigue abierta, en vez de cerrar con la carpeta a medias.
- **Abrir no toma el cerrojo de escritura ni crea nada** (en la sexta revisión la marca y el sello se cambiaron por huellas en `unicomp.json`, ver abajo). Quien guardaba (con el cerrojo `.unicomp-guardar.lock` solo entre escritores) deja la marca `.unicomp-guardando` mientras escribe y al acabar un **sello** `.unicomp-sello` (un contador y la huella SHA-256 de lo escrito: el contador evita que un lector en medio de dos guardados A, B, A tome por coherente una mezcla). Quien lee mira la marca y el sello antes y después; si hubo un guardado en medio, vuelve a leer tras 50 ms. Si en un segundo no encuentra hueco (otra instancia guardando sin parar), toma el turno de los que escriben para leer, y si la carpeta es de solo lectura sigue mirando hasta ~5 s y luego dice que vuelva a intentarlo; nunca devuelve una mezcla (la suite completa lo cazó bajo carga con la primera versión, que leía lo que hubiera tras 5 s). Una marca de más de 2 min es de un guardado que murió y no se espera. Leer va en otro hilo (`OpenAsync`) y vale en una carpeta de solo lectura. Marca y sello empiezan por punto: guardar no los lee ni los copia al zip, y el `.gitignore` los deja fuera.
- **Una sola cola de escritura del equipo** (`TeamView`): comentar, responder, resolver, guardar versión y las etiquetas tras guardar van por ella en orden; ninguna se descarta (antes un segundo «Resolver» durante una escritura se perdía en silencio), y una acción igual que aún no ha terminado no se repite (doble clic en Comentar, Responder o Guardar versión). El montaje para poner al día las etiquetas se toma en su turno: dos guardados seguidos no dejan la etiqueta vieja.
- **Reintentos por tiempo**: escribir un archivo que otro proceso tiene abierto reintenta hasta 5 s (antes 8 intentos, ~0,7 s). `CollabReviewTests.M7` cayó una vez bajo carga al unir F10 por eso: el lector de la prueba podía tardar más que los reintentos.

| # | Hallazgo | Arreglo | Prueba (vista fallar antes) |
|---|---|---|---|
| M1 | Cerrar no esperaba al guardado en vuelo | Cola del documento y cierre que la vacía (tope y aviso) | `Closing_and_discarding_wait_for_the_save_in_flight` (App; la API no existía antes) |
| M2 | Abrir esperaba el cerrojo de guardar en la interfaz | Abrir no lo toma (marca y sello) y lee en otro hilo | `Opening_a_folder_whose_save_lock_is_held_does_not_wait` (App) y `Opening_does_not_wait_for_the_lock_of_writers_when_nobody_is_writing` (Core): antes, ~5 s y error |
| M3 | Abrir en una carpeta de solo lectura fallaba | Leer no crea nada | `A_project_in_a_read_only_folder_opens_and_nothing_is_created` (escritura denegada por ACL) |
| M4 | «No guardar» no esperaba al autoguardado | `DiscardChanges` va por la cola, detrás | La misma prueba de M1 |
| M5 | Guardar tras «Guardar como» en marcha escribía en la carpeta vieja | La ruta se fija al encolar | `Save_after_a_save_as_still_in_flight_goes_to_the_new_folder` (App) |
| B1 | Se bloqueaba por «solo lectura» con el candado ya libre | Si nadie lo tiene, se toma y se guarda | De ventana |
| B2 | Errores de datos al guardar o autoguardar salían como fallo | Se avisan (`InvalidDataException`, `ArgumentException`) | De ventana |
| B3 | Dos `SyncLabels` solapadas | Por la cola del equipo, con el montaje del turno | De ventana |
| B4 | Resolver o responder durante una escritura se perdían | Cola del equipo: nada se descarta | `The_serial_work_runs_in_order_and_does_not_repeat_a_pending_job` (App) |
| B5 | «Guardar versión» duplicable | Por la cola con su clave | La misma |
| B6 | `SaveAsync` asume el hilo de la interfaz | **Rechazado como fallo**: es el contrato (el montaje se toma en la interfaz; solo comprimir y escribir van a otro hilo), escrito en `DocumentSession` y `SerialWork` | — |
| M7 (primera revisión) | Caía una vez bajo carga | Reintentos por tiempo | `Writing_waits_for_a_reader_that_holds_the_file_for_a_while` (1,5 s) |

#### Sexta revisión ucreve1f (Devin, 23-nov): huellas en unicomp.json en vez de marca y sello

La marca y el sello de la pasada anterior dependían de tiempos (una marca «caducaba» a los 2 min con el guardado aún en marcha), no reintentaban si fallaba la propia lectura, el turno de los escritores podía lanzar un error crudo y no protegían frente a OneDrive (los archivos llegan en cualquier orden) ni frente a versiones viejas que escriben sin marca. Se quitaron y se cambiaron por un diseño sin tiempos:

- **Quien guarda** escribe cada archivo por temporal único y renombrado y, el último, `unicomp.json` con `"huellas"`: la SHA-256 de cada archivo del proyecto (todo menos la caché). Guardar borra los `.unicomp-guardando` y `.unicomp-sello` que hubieran quedado. Entre escritores sigue el cerrojo `.unicomp-guardar.lock`.
- **Quien abre** lee `unicomp.json`, lee solo los archivos que nombra (y la caché) y comprueba cada huella. Si una no cuadra o falta un archivo, vuelve a leer cada 100 ms fuera de la interfaz; tras 40 intentos (~4 s) dice «el proyecto se está guardando desde otro sitio; reintenta», o el archivo roto por su nombre si no se entiende. **Nunca devuelve una mezcla**: un circuito nuevo con el índice viejo (OneDrive a medias) no pasa. Leer no crea nada: vale en solo lectura.
- **Proyectos sin huellas** (de antes) se leen como siempre. Una unión de Git o una edición a mano cambian archivos sin rehacer las huellas: en esta pasada se aceptaba en Git si dos lecturas daban lo mismo; la séptima revisión lo cambió por preguntar a la persona (ver abajo).
- Coste: `unicomp.json` cambia en una línea (la huella) cada vez que cambia una sección; mover R2 cambia `montaje3d.json` y esa línea (la prueba de E0 se ajustó a eso). El zip de entregar sale igual byte a byte (las huellas son de la carpeta y se quitan al rehacer `montaje.json`).

| # | Hallazgo | Arreglo | Prueba (vista fallar antes) |
|---|---|---|---|
| 1, 2, 3, 8, 9, 10, 11 | Marca caducada, lectura que falla sin reintento, turno de escritores con error crudo, OneDrive y versiones viejas, marca huérfana, marca que tumba un guardado, sello ilegible | Desaparecen con las huellas (sin marca, sin sello, sin turno de lectores) | `CollabReviewTests6`: una sección más nueva que su índice nunca se lee mezclada; un guardado que acaba mientras se lee se lee entero; guardar borra marca y sello viejos (más la de Git, que ya pasaba) |
| 4 | `BlockedByLock` no miraba el resultado de `TakeLock` | Guardar solo lee el candado; tomarlo es cosa del latido | De ventana |
| 5 | Copia huérfana tras un «Guardar como» bloqueado | El documento vuelve a su ruta y se quita la copia hecha con la nueva | `A_save_as_that_ends_blocked_leaves_the_document_where_it_was` (App) |
| 6 | Un tic del autoguardado tras «No guardar» dejaba copia | «No guardar» marca lo de ahora como copiado | `An_autosave_tick_after_discarding_writes_no_copy` (App) |
| 7 | Dos aperturas seguidas: ganaba la que acababa | Abrir va por la cola del documento: gana la última elegida y cerrar la espera | `Of_two_opens_in_a_row_the_last_chosen_wins` (App) |
| 12 | El aviso de cierre podía tardar 40 s | Las dos colas se esperan a la vez | De ventana |
| 13 | `TakeLock` en el hilo de la interfaz al guardar | Ya no se llama al guardar (4) | De ventana |
| 14 | La pieza central sin prueba | `CollabReviewTests6` (secciones e índice que llegan a destiempo) y `Opening_while_another_instance_saves_never_reads_a_mix` (300 lecturas contra 2000 guardados) | — |

**Lo que quedaba de la ronda, hecho:** chinchetas en el **margen del código** (un punto del color del autor en la línea comentada, reubicada por su texto; `CommentAnchors.CodePins`) y en el **panel de animación** (una chincheta con el número de hilos en la fila del objeto; `AnimationPins`); el **cable quitado en rojo fantasma** al comparar, con su ruta de la versión (`ProjectDiff.GhostWires`, calculada una vez por comparación con el montaje de entonces); y el **límite del historial** (`ProjectHistory.Prune`): Preferencias › Equipo, 20 versiones automáticas de fábrica, las que tienen nombre siempre se guardan, los números no se reutilizan. Pruebas en `CollabPendingTests` y `SettingsStoreTests` (no compilaban antes: la API es nueva).

Decisiones tomadas al hacerlas:

- **Los comentarios no van en `montaje.json`** (el §8.1 ya los ponía en `equipo/`): no se deshacen con Ctrl+Z, restaurar no los pierde y el zip de entregar sale sin ellos. Por eso **comentarios, historial y candado solo existen en un proyecto en carpeta**; con un `.unicomp` el panel pide guardarlo como carpeta.
- **Atajo Ctrl+Mayús+K, no Ctrl+Mayús+M** (la M es el monitor serie). El panel es una **quinta pestaña del panel derecho** con Comentarios e Historial (Tareas llega con E4).
- **Versión = el `.unicomp` entero**, no un JSON por versión: compacto, guarda el código y las mallas. Con Git (E3) se podrá cambiar por commits.
- **El candado avisa, no bloquea el disco** (OneDrive no respeta cerrojos): el segundo no guarda en la carpeta desde Unicomp. Un latido de más de 90 s se da por muerto.
- **El deslizador** mueve lo movido entre sus dos sitios y deja lo añadido y lo quitado siempre a la vista (el rojo fantasma se aclara hacia «ahora»).
- `PartDefinition.Active` se escribe en el JSON (lista calculada): el comparador lo ignora para no contar dos veces el cambio de una operación.

#### Séptima revisión ucreve1g (ChatGPT, 23-nov): la generación del documento y nada fuera del índice

Esta vez revisó ChatGPT (`codex-ucreve1g`): 7 altos y 4 medios, todos arreglados. Las decisiones de fondo:

- **Una mezcla no se abre sin que la persona lo diga, tampoco en Git** (1). La regla de la sexta revisión («en Git, si dos lecturas dan lo mismo, se acepta») no distinguía una unión de ramas de una sincronización que se quedó a medias. Ahora, si tras ~4 s las huellas siguen sin cuadrar, `UnicompFolder.Read` lanza `ProjectMismatchException` con los archivos que no cuadran, y la App pregunta: **Esperar** (por defecto; otro equipo puede estar guardando) o **Abrir lo que hay en disco** (`Read(folder, acceptDisk: true)`; al guardar se rehacen las huellas). Se eligió preguntar, y no aceptar solo en Git, porque es la opción que nunca enseña una mezcla como si fuera el proyecto.
- **El índice no deja fuera nada de la carpeta** (2). Al abrir se leen también los archivos del proyecto que el índice no nombra (un `.h` traído por Git o creado con otro editor), y **guardar solo borra lo que escribió el guardado anterior** (lo que nombraban sus huellas) y ya no está; lo añadido por fuera se queda. Un proyecto sin huellas (de antes) se limpia como siempre.
- **La generación del documento** cierra la familia de la cola (4, 5, 6, 7, 9): `DocumentSession.Generation` sube con Nuevo, Cerrar, Recuperar, Abrir (al cargar) y «Guardar como» (al pedirlo). Un guardado que acaba con otra generación no toca la ruta ni la marca de guardado (son del «Guardar como» o del documento de después) ni deshace un «Guardar como» que no fue; una copia de autoguardado no repone su marca si mientras tanto «No guardar», un guardado u otro documento la movieron; el equipo guarda la versión o restaura solo si la generación es la de la petición (si no, avisa y no hace nada). Una excepción: a una apertura pendiente no la anula un «Guardar como» pedido después (la persona eligió abrir; el guardado queda superado), pero sí Nuevo, Cerrar o Recuperar: así gana siempre la última apertura elegida y nunca pisa lo editado en un documento nuevo.

| # | Hallazgo | Arreglo | Prueba (vista fallar antes) |
|---|---|---|---|
| 1 | En Git se aceptaba una mezcla | Nunca sin confirmar: `ProjectMismatchException` y diálogo «Esperar / Abrir lo que hay en disco» | `CollabReviewTests7.H1_in_git_a_half_arrived_save_is_not_accepted_as_good` y `H1_after_the_person_confirms_it_reads_what_is_on_disk` (Core); el diálogo, de ventana |
| 2 | Un código añadido por fuera se omitía al abrir y se borraba al guardar | Se lee lo no listado; guardar borra solo lo que escribió antes | `H2_a_code_file_added_from_outside_is_read_and_survives_saving`, `H2_saving_does_not_delete_a_file_it_never_wrote` |
| 3 | La poda borraba «Antes de restaurar» | Tipo nuevo `antes-de-restaurar`, que la poda no toca nunca | `H3_pruning_keeps_the_copy_made_before_restoring` |
| 4 | Un guardado superado devolvía la ruta vieja al documento abierto | `Undo` solo con la misma generación | `A_superseded_save_as_does_not_change_the_path_of_the_document_opened_meanwhile` (App) |
| 5 | Un Guardar anterior deshacía la ruta de un «Guardar como» posterior | Al acabar con otra generación no marca ni cambia la ruta | `An_earlier_save_finishing_late_does_not_undo_a_later_save_as` (App) |
| 6 | Una apertura pendiente borraba lo editado tras Nuevo o Cerrar | La apertura no carga si hubo Nuevo, Cerrar o Recuperar | `An_open_still_waiting_does_not_wipe_a_new_document` (App) |
| 7 | Las operaciones del equipo usaban otro documento | Versión y restauración comprueban la generación al empezar y tras escribir «Antes de restaurar» | De ventana (`TeamView` es WinUI); la generación que miran, con las pruebas 4 a 6 |
| 8 | El tope de 20 s no cubría Guardar ni «No guardar» | Al cerrar, las dos esperas tienen el tope y el mismo aviso | De ventana |
| 9 | Un autoguardado en vuelo deshacía la marca de «No guardar» | La copia solo pone su marca si nadie la movió | `An_autosave_in_flight_does_not_undo_the_mark_of_discarding` (App, con las continuaciones en una cola como la de la ventana) |
| 10 | Los números se reutilizaban tras podar | `versiones.json` guarda `Last`, el más alto dado | `H10_numbers_are_not_reused_after_pruning_every_automatic_version` |
| 11 | Las chinchetas del código quedaban en líneas viejas o en otro archivo | Se recolocan al escribir y al cambiar de archivo; mostrar otro archivo las limpia | De ventana (el cálculo ya tenía prueba) |

#### Octava revisión ucreve1h (ChatGPT, 23-nov): archivos ajenos y continuaciones de Shell

Los ocho hallazgos de `codex-ucreve1h-20261123-141421/final.txt` se atienden en `codex/uce1i`. Se conservan las huellas en `unicomp.json`, la generación del documento, la cola del documento y la cola del equipo. Cambian estas decisiones de la séptima pasada:

- **Un archivo sin inventariar también es una discrepancia (N2).** No se puede distinguir un `.h` externo estable de uno que llegó primero por sincronización. Se espera y se pregunta con el mismo `ProjectMismatchException`, con Git y sin él; solo «Abrir lo que hay en disco» incorpora ese archivo. El guardado posterior lo inventaría. La caché sigue sin huella y los archivos ajenos al montaje siguen fuera del zip. Se sustituye expresamente la incorporación automática de la séptima revisión, porque aceptaba mezclas y resucitaba borrados.
- **Un índice ilegible no equivale a uno antiguo sin huellas (N3).** Guardar lo rechaza antes de escribir archivos del montaje o borrar fuentes. La compatibilidad con un índice JSON válido sin huellas se conserva. Hay que reparar el índice o guardar como en otra carpeta.
- **El índice se publica después de borrar lo obsoleto (N4).** Si falla un borrado, queda el inventario anterior y el reintento sabe qué debía eliminar. La carpeta puede quedar incompleta tras un fallo de escritura; las huellas lo detectan al abrir. No se promete una transacción de toda la carpeta ni se añade una marca lateral.
- **La autorización de abrir pertenece a una petición (N1 y N6).** Se conserva desde la lectura hasta la respuesta al diálogo y el reintento. Nuevo, Cerrar, Recuperar u otra apertura la invalidan. El diálogo de discrepancias espera a que `DialogGate` quede libre y comprueba de nuevo esa vigencia antes de mostrarse y de aplicar la respuesta. No se recaptura el documento con una llamada recursiva de Shell.
- **Un solo presupuesto de cierre (N7 y N8).** `CloseBudget` mide tiempo monótono, comienza después de la elección humana y del selector de ruta y se comparte entre guardar/descartar y el drenaje simultáneo de ambas colas. `DocumentSaveWait` mantiene la observación del guardado tras vencer la espera, para que un error posterior llegue al aviso «No se pudo guardar el montaje» una sola vez. El vencimiento deja la ventana abierta.

La reproducción de N6 usa los fuentes de producción de `DialogGate` y del diálogo de discrepancias, enlazados con un doble mínimo de WinUI que rechaza dos diálogos simultáneos; no abre ventanas. Para N7 y N8 se extraen primero las esperas de Shell manteniendo sus límites independientes y su retorno sin observación tardía, y se ejecutan las regresiones antes de corregirlas. El reloj manual evita esperar cuarenta segundos para demostrar N7.

| # | Estado | Arreglo | Prueba de regresión y fallo observado antes del arreglo |
|---|---|---|---|
| N1 (alta) | Cerrado | Una misma petición conserva su vigencia durante lectura, diálogo y reintento; una petición superada devuelve `false` | `DocumentSessionTests.N1_una_discrepancia_invalidada_no_llega_al_dialogo`: escapaba `ProjectMismatchException` tras Nuevo. Se añaden respuesta tardía tras Nuevo u otra apertura y confirmación vigente |
| N2 (alta) | Cerrado | Los archivos sin huella requieren la misma confirmación que las huellas incorrectas | `CollabReviewTests8.N2_un_fuente_adelantado_no_autoriza_una_mezcla` (con Git y sin Git) y `N2_un_fuente_pendiente_de_borrar_no_resucita_sin_confirmacion`: las tres lecturas terminaban sin lanzar la discrepancia esperada |
| N3 (alta) | Cerrado | Índice ilegible: rechazo antes de escribir o borrar, distinto del formato antiguo válido | `N3_un_indice_ilegible_no_da_permiso_para_borrar_fuentes_externos`: `DirectoryNotFoundException` al comprobar el fuente externo, borrado junto con su directorio. Se amplía a raíz no objeto e inventarios nulos o de tipo incorrecto |
| N4 (alta) | Cerrado | El borrado precede a la publicación del índice; un fallo conserva el inventario para reintentar | `N4_reintentar_un_borrado_fallido_elimina_el_fuente_obsoleto`: `Assert.False` recibió `true`; el archivo seguía allí después del segundo guardado. Se comprueba además que el primer fallo conserva el índice anterior |
| N5 (media) | Cerrado | La lectura usa la misma identidad de rutas sin distinguir mayúsculas que la escritura | `N5_renombrar_solo_mayusculas_permite_abrir_y_volver_a_guardar`: `Assert.Single` encontró dos entradas, `pines.h` y `Pines.h` |
| N6 (media) | Cerrado | El diálogo de discrepancias usa `DialogGate`, espera al anterior y vuelve a comprobar la petición | `DocumentSessionDialogTests.N6_la_discrepancia_espera_el_dialogo_anterior_sin_perder_la_decision`: `InvalidOperationException`, «Ya hay otro ContentDialog abierto». Se añade cancelación mientras espera |
| N7 (media) | Cerrado | Un presupuesto monótono compartido por la operación y el drenaje de las dos colas | `DocumentSessionCloseTests.N7_las_dos_etapas_del_cierre_comparten_veinte_segundos`: tanto Guardar como No guardar dejaban 20 s, cuando debían quedar 1 s tras gastar 19 |
| N8 (media) | Cerrado | La observación del guardado comienza antes de esperar el plazo y continúa después de vencerlo | `N8_un_guardado_que_falla_tras_el_tope_sigue_avisando`: vencía la espera de la notificación sin recibir el error. Se añade aviso único para fallo inmediato y ausencia de aviso para éxito |

**Evidencia roja ejecutada:** `build\probar.ps1 -Filtro DocumentSession`, con compilación sin advertencias: 21 casos, 16 pasan y 5 fallan (N1, N6, N7 dos decisiones y N8). Sobre esa compilación, `build\dotnet-local.cmd test tests\Unicomp.Core.Tests\Unicomp.Core.Tests.csproj --no-build -c Debug --filter FullyQualifiedName~CollabReviewTests8 -m:2 -nodeReuse:false`: 6 casos, los 6 fallan por N2–N5. Antes hubo un intento de compilación fallido del arnés (fuentes añadidos mientras MSBuild ya había enumerado el proyecto y dos usos de `Assert.Single` señalados por xUnit); no se cuenta como reproducción de un hallazgo.

**Validación final (23-nov, `codex/uce1i`):** `build\probar.ps1 -Filtro Collab`: **77/77**; `build\probar.ps1 -Filtro DocumentSession`: **26/26**. Ambas compilaciones de la solución con `-warnaserror`: **0 advertencias y 0 errores**. Comprobación adicional sin recompilar, `build\dotnet-local.cmd test tests\Unicomp.Core.Tests\Unicomp.Core.Tests.csproj --no-build -c Debug --filter FullyQualifiedName~ProjectFolderTests -m:2 -nodeReuse:false`: **23/23**, incluidos ZIP↔carpeta byte a byte, limpieza de obsoletos y conservación de archivos ajenos. Ninguna prueba omitida en esos grupos; `git diff --check` limpio. Se usó `DOTNET_PROCESSOR_COUNT=2`, `-m:2` y `TEMP`/`TMP` en `D:\tmp-integracion\codex-e1`. `build/probar.ps1` limita los procesos a dos por defecto y desactiva la reutilización de nodos y el servidor de compilación. Los registros locales quedan en `.entorno/rojo-app.log`, `.entorno/rojo-core-pruebas.log`, `.entorno/verde-collab.log`, `.entorno/verde-document-session.log` y `.entorno/verde-project-folder.log`.

**Límites de esta validación:** el doble de WinUI prueba la exclusión y la continuación, no la presentación visual; el presupuesto de cierre se comprueba con reloj manual. No se ejecutaron la suite completa, la autoprueba, la app con ventana ni una publicación Native AOT. La integración, la revisión y la confirmación quedan para Claude; no se hicieron commits ni se cambió de rama.

#### Novena revisión ucreve1j (23-nov): propiedad tras fallos y presupuesto de cierre

Corrección sobre `352b60f`, en el worktree `codex/uce1i`. N1–N8 conservan el cierre de la revisión anterior. Esta tanda corrige únicamente los tres hallazgos medios N9–N11 y sus consecuencias directas al volver asíncrono el guardado de código.

| # | Corrección | Prueba vista fallar antes del arreglo |
|---|---|---|
| N9 (media) | Antes de escribir se publica `.unicomp-pendientes.json`, un inventario persistente de propiedad unido al de intentos anteriores. El siguiente guardado lo combina con el índice para borrar lo eliminado. Se retira después de publicar el índice nuevo; los archivos externos se conservan. | `CollabReviewTests9.N9_un_fuente_creado_por_un_guardado_fallido_se_elimina_en_el_siguiente`: `Assert.False` recibió `true`; `nuevo.cpp` seguía en disco tras quitarlo del documento y reintentar. |
| N10 (media) | Ambas rutas de Shell usan `DocumentSavePipeline`: el presupuesto empieza antes de guardar código y la observación incluye código y montaje. `CodeFile.SaveAsync` escribe fuera de la interfaz; la consulta del candado también es asíncrona. El cierre drena además la cola de código y conserva la ventana si quedan ediciones nuevas. | `DocumentSessionReview9Tests.N10_la_escritura_lenta_devuelve_el_control_al_hilo_que_guarda` no devolvía el control antes de liberar la escritura. Los dos casos de `N10_el_codigo_lento_comparte_el_tope_y_su_fallo_tardio_se_observa` seguían esperando fuera del presupuesto. |
| N11 (media) | `SerialWork.DrainAsync` usa `CloseBudget` con `TimeProvider.GetTimestamp`/`GetElapsedTime`, sin convertir el tiempo restante a hora civil. Cancela el temporizador de cada tramo cuando termina el trabajo. | Los dos casos de `N11_el_drenaje_ignora_saltos_del_reloj_civil` fallaron: con −60 s la espera seguía pendiente; con +60 s devolvía `false` antes de agotar el tiempo monótono. |

**Detalle del diseño.** El inventario pendiente de N9 sustituye la afirmación anterior de que no se necesita ningún archivo lateral. No es una marca de disponibilidad para lectores: no tiene caducidad ni fecha, no autoriza lecturas, se escribe bajo el cerrojo del guardado y solo conserva propiedad. Los lectores siguen comprobando las huellas del índice. Un inventario pendiente ilegible impide escribir o borrar. También permite reintentar el primer guardado cuando aún no llegó a publicarse el índice, sin adoptar archivos externos. Se excluye de Git. Una interrupción sigue pudiendo dejar contenido incompleto: no se promete una transacción de toda la carpeta.

En N10 se toma el texto en la interfaz y se escribe una copia en otro hilo. La finalización solo marca como guardada la versión que sigue vigente; una escritura antigua no puede sobreescribir otra más reciente del mismo `CodeFile`. Los errores de código ya no se reducen a una indicación que permita cerrar: llegan al mismo observador que el montaje, incluso después del vencimiento. La elección humana y el selector de destino preceden al presupuesto. La preparación del código forma parte del turno del documento: «Guardar como» sigue reservando el destino al encolarse. La consulta asíncrona del candado vuelve a comprobar la identidad del documento antes de escribir.

**Evidencia roja ejecutada.** Compilación inicial de la solución: 0 advertencias y 0 errores. `CollabReviewTests9`: 1 caso, 1 fallo de N9. `DocumentSessionReview9Tests`: 5 casos, 5 fallos de N10/N11. Para hacer comprobable el comportamiento anterior, se extrajo la secuencia de guardado sin corregirla y se inyectó `TimeProvider` conservando primero el cálculo con hora civil. Dos intentos iniciales de App se interrumpieron durante el descubrimiento, sin contarlos como evidencia; la ejecución aislada terminó por sí sola tras 81 s de descubrimiento y la posterior ejecución de los cinco casos completó el descubrimiento en unos 63 s. No había un bloqueo permanente.

**Cobertura adicional.** N9 contempla el fallo al publicar el índice, un primer guardado fallido, inventario pendiente corrupto, eliminación del inventario tras éxito y conservación de un fuente externo. N10 contempla edición mientras se escribe, presupuesto restante del montaje tras guardar código, sustitución del documento durante la consulta del candado y reserva del destino de «Guardar como». Una prueba integra `DocumentSession`, `CodeFile` y el coordinador de cierre: la espera vence con la escritura bloqueada, el documento sigue ocupado y termina guardando el montaje al liberar el escritor. N11 añade trabajo durante el drenaje y simula ambos sentidos del salto de hora sin tocar el reloj del equipo.

**Ajustes de la validación.** Los analizadores de recorte/AOT detectaron la sobrecarga genérica de `JsonArray.Add`; el inventario usa ahora explícitamente `JsonNode` con valores de cadena. Dos simulaciones adicionales de N9 se ajustaron al error `UnauthorizedAccessException` de Windows y a la limpieza de directorios vacíos. En `Save_after_a_save_as_still_in_flight_goes_to_the_new_folder`, una señal de miniatura evita que el arnés edite la lista de componentes a la vez que otro hilo la serializa: la producción mantiene el contrato de hilo único de interfaz. Ninguno de estos fallos intermedios se cuenta como evidencia roja de N9–N11.

**Archivos de esta tanda (14).** En Core, `Serialization/UnicompFolder.cs`. En App, `Services/Documents/DocumentSession.cs`, `SerialWork.cs` y el nuevo `DocumentSavePipeline.cs`; `Shell/MainWindow.Files.cs`, `MainWindow.Team.cs`, `MainWindow.xaml.cs`; `Views/Code/CodeView.cs` y `Views/Code/Logic/CodeFile.cs`. En pruebas, `Unicomp.Core.Tests/Collab/CollabReviewTests9.cs`, `Unicomp.Core.Tests/ProjectFolderTests.cs`, `Unicomp.App.Tests/Documents/DocumentSessionReview9Tests.cs` y `DocumentSessionTests.cs`. La expectativa de `.gitignore` en `ProjectFolderTests` incluye el inventario pendiente nuevo. Documentación: este archivo. Los registros locales están en `.entorno/`, excluido de Git.

**Validación final (23-nov): N9–N11 corregidos y comprobados.** `build\dotnet-local.cmd build Unicomp.slnx -c Debug --nologo -warnaserror -m:2 -nodeReuse:false -p:UseSharedCompilation=false`: **0 advertencias y 0 errores**. Solo se ejecutaron filtros, mediante `build\dotnet-local.cmd test <proyecto> --no-build -c Debug --filter FullyQualifiedName~<filtro> -m:2 -nodeReuse:false`:

| Proyecto | Filtro | Correctas | Fallidas | Omitidas |
|---|---|---:|---:|---:|
| `tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj` | `Collab` | 83 | 0 | 0 |
| `tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj` | `DocumentSession` | 36 | 0 | 0 |
| `tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj` | `ProjectFolder` | 23 | 0 | 0 |

**Total: 142/142.** Todas las ejecuciones usaron `DOTNET_PROCESSOR_COUNT=2`, `-m:2`, `-nodeReuse:false` y `TEMP`/`TMP` en `D:\tmp-integracion\codex-e1`. Tras pasar `Collab` y `DocumentSession`, el único cambio de prueba fue actualizar el `.gitignore` esperado de `ProjectFolder`; se recompiló la solución y se repitió ese filtro. `git diff --check` limpio. Evidencia roja: `.entorno/r9-rojo-core.log` y `.entorno/r9-rojo-app-completo.log`. Evidencia final: `.entorno/r9-build-entrega.log`, `.entorno/r9-verde-collab-final.log`, `.entorno/r9-verde-document-session-final.log` y `.entorno/r9-verde-project-folder-final.log`.

**Límites:** las pruebas usan el escritor y la coordinación de producción con E/S controlada y reloj inyectado; no se ha abierto WinUI ni se ha medido una carpeta de red real. No se ejecutan la suite completa, la autoprueba ni una publicación Native AOT. Revisión e integración corresponden a Claude; sin commits ni cambios de rama.

#### Décima revisión ucreve1k (23-nov): N12–N14, cola común y marca del texto escrito

Corrección en `codex/uce1i`, sobre `89397ed`, sin commits ni cambios de rama. Esta sección actualiza el resultado de E1 y E2 para los tres hallazgos medios del guardado asíncrono.

**Decisión común.** Sí: se resuelven en el punto que ordena los guardados. `DocumentSession.SaveCodeAsync` usa el mismo `SerialWork` que Guardar, Guardar como, autoguardado, apertura y descarte. Se elimina la cola `_savingCode` de la vista. Cuando se guarda código junto al montaje, `CodeView.PrepareSave()` captura los archivos al pedirlo y devuelve el trabajo que se ejecuta dentro del turno del montaje; no vuelve a encolarse dentro de ese turno. Así se conserva la reserva inmediata del destino de Guardar como y no se introduce una espera circular.

| Hallazgo | Corrección |
|---|---|
| N12 | `CodeFile.SaveAsync` captura los bytes y una marca de `CodeDocument` antes de escribir. Tras el éxito confirma esa marca, aunque el texto actual haya cambiado. Deshacer a A mientras se escribe B deja A modificado frente a B; rehacer a B lo deja limpio. Capturar separa la siguiente edición del grupo de deshacer guardado. Recargar obtiene una marca inicial nueva, sin reutilizar una que todavía pueda estar escribiéndose. Un fallo conserva la marca anterior. |
| N13 | El guardado exclusivo de código mantiene `DocumentSession.Busy`. `OnClosing` consulta además el código sin guardar y cancela el evento nativo antes de continuar asíncronamente. El cierre drena y después comprueba los cambios: una escritura que termina tras un deshacer no permite cerrar con una marca obsoleta. Si entra más trabajo, vuelve a drenar con el presupuesto restante. Los intentos simultáneos comparten una sola confirmación. |
| N14 | Se retiran `CodeFile.Save()`, `CodeView.SaveAll()`, `SaveFiles()` y `_writeGate`. Ctrl+S, los menús, la compilación, la depuración, MicroPython, la búsqueda en el proyecto y la preparación del historial esperan tareas. Los fallos llegan al consumidor y no permiten continuar como si el sketch estuviera guardado. |

La preparación del historial espera el código y vuelve a comprobar la generación del documento. `SaveFilesAsync` comprueba que el montaje y el micro sigan siendo los mismos y que no queden ediciones nuevas antes de permitir quitar, incrustar, extraer, compilar o cargar el programa; si el texto cambió, avisa y la acción no continúa con una copia anterior. El código incrustado conserva el texto actual mediante `KeepEmbedded`: no se recarga desde el disco una copia anterior al texto que se editó durante la escritura. `CloseBudget.Pause()` excluye los diálogos que puedan aparecer después del drenaje, conservando el tiempo ya consumido; no concede otros veinte segundos.

**Evidencia roja.** Antes de modificar producción se ejecutaron tres pruebas de `DocumentSessionReview12Tests`: **0 correctas, 3 fallidas**. N12 falló con disco «AB», editor «A» y `Modified == false`. Las otras dos eran comprobaciones del fuente: faltaba la consulta del código en el evento nativo y seguía existiendo la API síncrona. El registro es `.entorno/r12-rojo-ejecutado.log`. Un primer intento tenía llamadas de prueba a `Undo`/`Redo` sin su argumento `out`; se corrigió y no se cuenta como reproducción.

**Cobertura final.** La prueba de cierre ya ejecuta el `OnClosing` real, separado en `MainWindow.NativeClose.cs` y enlazado en las pruebas con dobles mínimos de WinUI. Cancela con código sin guardar y con una escritura pendiente después de agotar un drenaje, incluso si deshacer hizo que el código pareciera limpio. Otra prueba intercala código, montaje y código y comprueba el orden «AB → montaje → A», la ocupación y el drenaje común. El segundo guardado no impide el aviso de vencimiento; un fallo tardío se observa y la cola continúa. `CodeFileTests` cubre escritura continuada, deshacer/rehacer, una rama distinta de edición, recarga, fallo y reintento. Se conserva la prueba de BOM y CRLF, ahora asíncrona y seleccionable por `CodeFile`.

**Validación final ejecutada: 154/154, sin fallos ni omisiones.** Compilación de `Unicomp.slnx` con `-c Debug --nologo -warnaserror -m:2 -nodeReuse:false -p:UseSharedCompilation=false`: **0 advertencias y 0 errores**. Se usó `build\dotnet-local.cmd`, con `UNICOMP_ENTORNO` en `.entorno` de este worktree. Las pruebas se ejecutaron una a la vez con `test <proyecto> --no-build -c Debug --nologo --filter FullyQualifiedName~<filtro> -m:2 -nodeReuse:false`:

| Proyecto | Filtro | Correctas | Fallidas | Omitidas |
|---|---|---:|---:|---:|
| App | `DocumentSession` | 42 | 0 | 0 |
| App | `CodeFile` | 6 | 0 | 0 |
| Core | `Collab` | 83 | 0 | 0 |
| Core | `ProjectFolder` | 23 | 0 | 0 |

Todas las ejecuciones usaron `DOTNET_PROCESSOR_COUNT=2` y `TEMP`/`TMP` en `D:\tmp-integracion\codex-e1`. Registros finales: `.entorno/r12-build-entrega.log`, `.entorno/r12-verde-DocumentSession.log`, `.entorno/r12-verde-CodeFile.log`, `.entorno/r12-verde-Collab.log` y `.entorno/r12-verde-ProjectFolder.log`. `git diff --check` limpio. Una compilación intermedia no incluyó los fuentes añadidos mientras estaba en marcha; se repitió con el conjunto completo y no se cuenta como validación final. No hubo cambios de código después del build final y de estos filtros: solo se completó este informe.

**Archivos de esta tanda (21).** Core: `Code/CodeDocument.cs`. App: `Services/Documents/DocumentSession.cs` y `CloseBudget.cs`; `Shell/MainWindow.Actions.cs`, `MainWindow.Files.cs`, `MainWindow.Team.cs`, `MainWindow.xaml.cs` y el nuevo `MainWindow.NativeClose.cs`; `Views/Code/CodeView.cs`, `CodeView.Debug.cs`, `CodeView.Manager.cs`, `CodeView.MicroPython.cs`, `Logic/CodeFile.cs`; `Views/Team/TeamView.xaml.cs`. Pruebas de App: `Code/CodeLogicTests.cs`, el nuevo `Code/CodeFileTests.cs`, `Documents/DocumentSessionCloseTests.cs`, los nuevos `Documents/DocumentSessionReview12Tests.cs` y `Documents/NativeCloseDoubles.cs`, y `Unicomp.App.Tests.csproj`. Documentación: este archivo. Los registros de ejecución están en `.entorno/`, excluido de Git.

**Alcance de la comprobación.** No se abre la aplicación ni otra interfaz. El evento nativo se ejecuta con dobles; no se pulsa físicamente X o Alt+F4 ni se mide una carpeta de red real. No se ejecutan la suite completa, la autoprueba ni la publicación Native AOT. La revisión e integración quedan a cargo de Claude.

#### Corrección de N15 tras ucreve1m (23-nov): volver al sketch durante su guardado

**Base y alcance.** Trabajo en `codex/uce1i`, sobre `9f03bfb`, a partir del hallazgo medio N15 de `codex-ucreve1m-20261123-162348/final.txt`. Sin commits ni cambios de rama. La carpeta `.entorno-parcial/` ya estaba sin seguimiento al iniciar y no se modificó.

**Corrección.** `Refresh` espera asincrónicamente a `SaveFilesAsync` antes de eliminar los estados cuyo sketch cambió. Mientras espera conserva el `CodeFile` y su `CodeDocument`: P → Q → P reutiliza el texto editado de P en vez de reconstruirlo desde el disco antiguo. El cambio a Q queda aplazado hasta guardar correctamente. La cola sigue siendo la de `DocumentSession`, tanto si la escritura ya empezó como si todavía espera otro trabajo.

Cada refresco tiene un número de solicitud y captura el montaje. Después de cada espera comprueba ambos: una continuación anterior no puede sustituir la selección nueva. Si la escritura falla o quedan ediciones sin guardar, conserva el estado y permite reintentar; además comprueba de nuevo los archivos antes de descartarlos, por si se editó un micro mientras se guardaba otro. `_syncing` solo permanece activo al actualizar los controles, nunca durante la espera.

**Reproducción antes de corregir.** Se separaron `Refresh` y las funciones de guardado, sin cambiar su comportamiento, en `CodeView.Refresh.cs`. El proyecto de pruebas compila ese mismo fuente con dobles del entorno visual; usa `DocumentSession`, `CodeFile`, `CodeDocument` y archivos de disco reales. La prueba P → Q → P falló en sus dos variantes: escritura detenida y guardado esperando en la cola. Resultado: **0 correctas, 2 fallidas**; se esperaba «AB» y se obtuvo «A». Registro: `TestResults/n15-rojo-ejecutado.log`. Los intentos previos que no compilaron por el enlace del parcial y los analizadores de los dobles no se cuentan como evidencia roja.

**Cobertura añadida: siete casos.** Volver a P con escritura en curso o encolada; completar P → Q; sustituir una petición pendiente por P → R; conservar el documento ante un fallo de escritura o una edición durante el guardado, con reintento; y editar el primer micro mientras termina de guardarse el segundo. Se comprueban el texto visible, la marca de modificación, el archivo escrito, la ocupación de la cola y la conservación de la instancia al volver a P.

**Validación final: 138/138, sin fallos ni omisiones.** Build de `Unicomp.slnx`: **0 advertencias y 0 errores**.

| Proyecto | Filtro | Correctas | Fallidas | Omitidas |
|---|---|---:|---:|---:|
| App | `DocumentSession` (incluye los siete casos de N15) | 49 | 0 | 0 |
| App | `CodeFile` | 6 | 0 | 0 |
| Core | `Collab` | 83 | 0 | 0 |

Se utilizó `build\dotnet-local.cmd`, con `UNICOMP_ENTORNO=D:\Proyectos\Programas de uso libre\Unicomp\.claude\worktrees\codex-uce1i\.entorno`, `DOTNET_PROCESSOR_COUNT=2` y `TEMP`/`TMP=D:\tmp-integracion\codex-e1`. Build: `build Unicomp.slnx -c Debug --nologo -warnaserror -m:2 -nodeReuse:false -p:UseSharedCompilation=false`. Pruebas, una ejecución tras otra: `test <proyecto> --no-build -c Debug --nologo --filter FullyQualifiedName~<filtro> -m:2 -nodeReuse:false`, con registros TRX en `TestResults/`.

Evidencia final: `TestResults/n15-build.log`, `n15-verde-DocumentSession.log`, `n15-verde-CodeFile.log` y `n15-verde-Collab.log`, más `n15-DocumentSession.trx`, `n15-CodeFile.trx` y `n15-Collab.trx` en la misma carpeta, excluida de Git. `git diff --check` limpio. Después del build y los filtros solo se completó este informe, sin cambios adicionales de código.

**Archivos de esta tanda (6).** `src/Unicomp.App/Views/Code/CodeView.cs`; nuevo `src/Unicomp.App/Views/Code/CodeView.Refresh.cs`; nuevos `tests/Unicomp.App.Tests/Code/CodeViewRefreshDoubles.cs` y `tests/Unicomp.App.Tests/Documents/DocumentSessionReview15Tests.cs`; `tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj`; y este documento.

**Límites y entrega.** No se abrió ninguna interfaz, ni se ejecutaron la suite completa, la autoprueba o la publicación Native AOT. Las esperas de E/S se controlan en pruebas; no se midió una carpeta de red real. La revisión y confirmación quedan a cargo de Claude; no se hicieron commit, push, merge, rebase ni cambio de rama.

No entró (pendiente honesto):

- **Dos equipos por OneDrive** escribiendo el mismo segundo: el cerrojo de archivo ordena a dos instancias en el mismo equipo o red local; en una carpeta sincronizada entre equipos solo lo evita el candado (que avisa) y, si aun así chocan, el servicio crea su copia en conflicto (unirla es E3).
- **Las piezas mecánicas quitadas** no se pintan en rojo fantasma (la escena de Mecánica solo tiene las mallas de lo de ahora); salen en la lista.
- **Restaurar entero no deshace el código con Ctrl+Z**: el código de antes queda en la versión «Antes de restaurar».
- Al restaurar, una malla importada con el mismo nombre en las dos versiones se queda con la de ahora (anotado en el código).
- **Repaso con ratón**: nada de esto se ha visto con la app visible (E1-1 a E2-8 de `pruebas-a-mano.md`).

### 10.10 Resultado de E3 y E4 (23-nov, `codex/uce3`)

**Implementación:** unión a tres bandas por identidad y propiedad en `Collab/Merge`, propuesta completa y comprobación en `ProjectMerge`, Git del sistema en `ProjectGit`/`GitMerge`, y miembros, tareas y autoría en `ProjectTeam`. Se conserva la cola de trabajo y la generación del documento de E1/E2; no se modifican `UnicompFolder`, `DocumentSession` ni `MainWindow.Files`.

- **E3, unión:** cambios independientes, la misma propiedad con valores distintos, borrado frente a edición, reordenaciones y anexos binarios. Circuito y montaje se normalizan por `Uid`, incluyendo los nombres usados en referencias; el esquema automático se vuelve a calcular. El código usa unión por líneas, con marcadores únicamente en el código. El CAD une operaciones por `Id`, fecha de inserción (`Feature.CreatedAt`, conservada en JSON) y desempate por identificador para operaciones antiguas; avisa si ambos insertaron en el mismo hueco. Las claves de animación quedan ordenadas por tiempo.
- **Comprobación posterior:** errores eléctricos y corto estructural, pines y usos literales de GPIO, regeneración del CAD, relaciones e interferencias mecánicas. Los errores nuevos impiden aceptar aunque el JSON se haya unido sin conflicto. Si falta el kernel o la biblioteca mecánica, no se omite la comprobación. Los avisos ya presentes en las entradas se distinguen de los introducidos por la unión. La comprobación de GPIO es léxica: reconoce `GPIO34`, `GPIO_NUM_34` y llamadas con pin literal; no sustituye al compilador ni resuelve macros o variables.
- **Interfaz:** Equipo › Tareas y Git permite unir la base y otra versión del historial con lo abierto, compartir, traer, enviar, crear rama y retomar una unión. El diálogo muestra conflictos, ambas alternativas y los cambios en el lienzo; Aceptar queda bloqueado mientras falte resolver o comprobar. La unión local conserva «Antes de unir» en el historial. Se capturan controles, catálogo y sesión desde el hilo de interfaz antes de ejecutar Git; tras los trabajos de disco se comprueba otra vez la generación antes de aplicar al documento.
- **Git:** `git.exe` por proceso, argumentos separados, sin shell, límite de dos minutos y sin pedir entrada por consola. Configuración solo local, alias como `user.name`, sin leer ni cambiar el correo. «Compartir en GitHub» usa una URL de repositorio existente y avisa de la permanencia y privacidad del historial. La app despacha `--unir` y `--diff` antes de iniciar WinUI; `Unicomp.Git` ofrece la misma entrada sin interfaz para las pruebas. `*.json` usa `merge=unicomp diff=unicomp`; los conflictos se guardan en `equipo/conflictos.json` sin romper el JSON. `textconv` sirve al Git local; GitHub no ejecuta controladores locales.
- **Traer y aceptar:** las tres instantáneas quedan en `.unicomp-union/`, excluida de Git y separada de la caché que limpia el guardado. Se pueden volver a abrir; una unión pendiente bloquea enviar y crear rama. Antes de guardar se exige resolver también cualquier conflicto de Git ajeno a los archivos del proyecto. Aceptar guarda y añade al índice; enviar termina el commit y el envío. Las pruebas usan únicamente repositorios locales temporales y un remoto `file://`.
- **E4:** `equipo/miembros.json` guarda alias, color, iniciales y partes; `equipo/tareas.json`, título, responsable, parte, estado, fecha opcional y ancla. Escritura atómica con el mismo cerrojo de comentarios, fuera del montaje. El panel ofrece tareas opcionales desde los avisos rojos y avance por persona y parte; Inicio muestra el avance de los proyectos recientes. No hay permisos por rol.
- **Informe:** «Quién hizo qué» apagado por defecto, tanto en HTML como en Word. Al activarlo incluye partes declaradas y objetos creados o cambiados por alias y sección del historial local disponible, con la nota «mide cambios, no esfuerzo». No analiza el esfuerzo ni atribuye commits de Git.

**Validación de esta entrega (23-nov):** build de toda `Unicomp.slnx` correcto, **0 advertencias y 0 errores**, con `-warnaserror`. Core: **160 superadas, 0 fallos, 0 omitidas**, filtradas por `Collab`, `PartModelTests` y `ReportWriterTests` (también selecciona `DocxReportWriterTests`). Dentro de ellas, los **55 casos de E3/E4** son:

| Grupo | Casos | Qué comprueba |
|---|---:|---|
| `MergeRoundsTests` | 33 | Matriz de 30 uniones (cinco dominios × seis situaciones), código por líneas, inserciones del CAD por fecha y reordenaciones |
| `ProjectMergeRoundsTests` | 9 | Mover y cambiar valor, borrar frente a mover, corto nuevo, GPIO34 no disponible tras cambiar al S3, claves de animación, CAD que deja de regenerar, interferencia nueva, adjuntos y STL conservados al guardar y abrir |
| `GitRoundsTests` | 8 | Los dos `git merge` reales de la estación, `diff --textconv`, compartir con remoto de archivo sin cambiar el correo, traer/reabrir/aceptar con y sin conflicto, conflicto binario real, rechazo previo de conflictos ajenos y JSON legible |
| `TeamRoundsTests` | 5 | Tareas ancladas y avance, persistencia de miembros y tareas sin tocar montaje ni comentarios, tabla de autoría escapada y opcional, informe de la estación en HTML y Word con partes e historial solo al activarlo |

App: **19 superadas, 0 fallos, 0 omitidas**: las tres de `TeamGitThreadTests` y las 16 de `DocumentSessionTests`, con la cola, la generación del documento y continuaciones en contexto de interfaz simulado. Las tres de Git inspeccionan el fuente; no ejecutan controles WinUI. En total, **179 pruebas filtradas superadas**.

La primera ejecución confirmó los **tres accesos inseguros al hilo de interfaz** antes de corregirlos. Las regresiones añadidas también se vieron fallar antes del arreglo: aceptar escribía antes de detectar conflictos ajenos; una unión limpia se podía enviar sin revisar; guardar limpiaba las instantáneas pendientes; se perdían mallas importadas; una malla ya resuelta seguía bloqueada por Git. Se corrigió además la limpieza cuando no existe `equipo/conflictos.json` y la eliminación de objetos de solo lectura de Git en Windows, limitada a la raíz temporal de cada prueba.

Comandos finales, desde el worktree, con el SDK de `.entorno/dotnet/dotnet.exe`, `UNICOMP_ENTORNO` apuntando a la unión permanente del propio worktree, `DOTNET_PROCESSOR_COUNT=2`, `TEMP` y `TMP` en `D:\tmp-integracion\codex-e3`, las cachés NuGet dentro de `.entorno/nuget`, `DOTNET_CLI_HOME=.entorno` y reutilización de nodos desactivada:

```powershell
dotnet build Unicomp.slnx -m:2 -nr:false -p:UseSharedCompilation=false -warnaserror
dotnet test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~Collab|FullyQualifiedName~PartModelTests|FullyQualifiedName~ReportWriterTests" -m:2 -nr:false -p:UseSharedCompilation=false -warnaserror
dotnet test tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj --no-build --no-restore --filter "FullyQualifiedName~TeamGitThreadTests|FullyQualifiedName~DocumentSessionTests" -m:2 -nr:false -p:UseSharedCompilation=false -warnaserror
```

Evidencia local en `D:\tmp-integracion\codex-e3\resultados`: `e3-e4-build.log`, `e3-e4-core.trx` y `e3-e4-app.trx`; fallos previos en `e3-ui-before.trx`, `e3-e4-core-before.trx`, `e3-e4-core-review.trx` y `e3-mesh-git-before.trx`. No se cambió de rama ni se hicieron commits, push, merge o rebase en el worktree; las operaciones de Git de las pruebas se limitaron a los repositorios de TEMP. `.entorno-parcial` quedó intacta.

**Límites y comprobaciones no realizadas:** no se ha abierto la app con ventana, ejecutado autoprueba, publicado AOT ni corrido la suite completa. No se han usado cuentas ni remotos reales. MinGit como paquete queda anotado, conforme al encargo. La creación del repositorio de GitHub y su autenticación se realizan fuera de Unicomp. Sin Git se unen instantáneas del historial: no hay gestor de ramas locales con nombre ni detección automática de copias en conflicto de OneDrive. La sala simultánea sigue en E5. Falta la revisión de Claude y el repaso manual del diálogo WinUI.

#### Corrección 3 de la revisión de E3/E4 (23-nov)

Se conserva la unión con E1 ya presente en `ac96ceb` y el trabajo del intento anterior. Las dos llamadas de E3 esperan `FlushCodeAsync` y comprueban otra vez la generación del documento. La integración añade un turno de `DocumentSession` para preparar las operaciones de Git y aceptar las uniones, compartido con Guardar, el código y el autoguardado.

| N.º | Prioridad | Hallazgo y corrección | Regresión |
|---|---|---|---|
| 1 | Alta | API retirada de E1: ambas rutas esperan `FlushCodeAsync` y descartan continuaciones de otro documento. | Build anterior con `CS0103`; comprobación del contrato y build conjunto. |
| 2 | Alta | Instantáneas antiguas: huellas del árbol y de las revisiones al iniciar la revisión; retomar y aceptar se bloquean si cambiaron. Copia «Antes de unir», con los documentos de equipo sustituidos. Escritura en la cola de `DocumentSession`, con control de generación y versiones antes y después. | Cambios posteriores de montaje y código; edición o sustitución mientras se espera la cola; edición durante la escritura; Guardar detrás de una unión. |
| 3 | Alta | Una mezcla JSON limpia deja señal de revisión. También se detectan uniones externas por `MERGE_HEAD` o el último commit de unión, aunque falte esa señal. Enviar queda bloqueado hasta validar y aceptar el proyecto completo. | Unión externa limpia y corto nuevo, antes y después del commit; resolución del circuito; primer envío sin historial. |
| 4 | Alta | Un pin inválido ya existente no cuenta como validación eléctrica completada: se conserva un bloqueo explícito de comprobación incompleta. | Pin inválido previo, esquema manual y corto introducido al combinar cables. |
| 5 | Alta | Se normalizan y restauran `device`, `sensor` y `bodyReference`; se comprueban referencias mecánicas colgantes. | Renombrado con nuevos enlaces de pieza, motor y carga; componente borrado con pieza nueva. |
| 6 | Media | Una base Git vacía representa ausencia. Los lados de tareas y miembros se recuperan también del índice cuando falta el registro auxiliar. | Primeras tareas y miembros creados a la vez; resolución con y sin `conflictos.json`. |
| 7 | Media | Se conserva la secuencia interna de cada rama; fecha e identificador solo desempatan las inserciones disponibles entre ramas. | Inserciones de una y dos ramas con orden deliberadamente distinto del cronológico; matriz previa de uniones. |
| 8 | Media | Leer y comparar carpetas, cargar la biblioteca y revalidar elecciones van fuera del hilo de interfaz. El diálogo serializa las elecciones, bloquea aceptar/cerrar durante la validación y descarta resultados de otro documento. | Guardas del fuente, cola real del documento y build WinUI; no se ejecuta la ventana. |
| 9 | Media | La autoría se calcula solo al activar la casilla, en otro hilo. Un historial ilegible muestra un error de esa sección y permite entregar el resto. | Historial con una versión ausente, opción activada/desactivada, salida HTML y Word y lectura que cede el hilo. |

La corrección conservadora del punto 4 exige reparar los pines inválidos antes de aceptar. Una revisión pendiente cuyo árbol cambió se detiene sin sustituir archivos; no se reconstruye automáticamente sobre esas ediciones. Las pruebas del punto 8 que inspeccionan WinUI son estáticas; las de `DocumentSession` sí ejecutan la coordinación asíncrona.

Los once casos iniciales de Core fallaron por las regresiones esperadas con `TEMP` y `TMP` en `D:\tmp-integracion\codex-e3`, sin rechazo del hook. En App fallaron las tres nuevas guardas y pasaron las tres anteriores. Se conserva además el build del intento previo que demuestra la incompatibilidad con E1. Evidencias en `dist/correccion3/`.

#### Corrección 4 tras ucreve3b (23-nov, sobre `46fdba7`)

Esta tanda corrige los cinco hallazgos de `codex-ucreve3b-20261123-175158/final.txt`. Conserva la rama `codex/uce3` y la integración con E1; no crea commits.

**Aceptar y editar comparten el mismo turno.** La preparación de Git usa `DocumentSession.MergeReadAsync`: espera los guardados de código y montaje, trabaja fuera de la interfaz y comprueba generación, instancia y versión al volver. La aceptación local y la de Git usan `MergeWriteAsync` en esa misma cola, con la misma generación. Al llegar su turno se comprueba que la propuesta siga vigente y se ejecutan escritura y aplicación en memoria sin `await` ni salto a otro hilo entre ambas. Una edición o un Guardar de la interfaz espera hasta después de aplicar la unión; ya no hay una comprobación tardía que descarte en memoria lo escrito en disco. Si el documento cambió durante la preparación, el diálogo o la espera de la cola, se pide guardar y revisar de nuevo antes de escribir. Este tramo indivisible hace esperar a la interfaz mientras se acepta; la preparación y las elecciones costosas siguen siendo asíncronas. No se ha medido la pausa con proyectos grandes.

**La primera revisión incluye el trabajo actual.** `Resume` lee el árbol actual junto con las tres instantáneas originales. La unión por propiedades conserva la diferencia entre el resultado inicial de los padres y el árbol actual, incluidas las ediciones que revierten un valor al de la base. Resolver un conflicto de los padres puede abrir otro conflicto con esa edición posterior: hay que elegir explícitamente. El código y los adjuntos actuales también se conservan, manteniendo las elecciones exigidas por los conflictos originales. La validación de dominio sigue tomando como errores conocidos únicamente los de las tres entradas originales; un corto producido por la unión no queda legitimado por estar ya en disco. Se mantiene «Antes de unir».

**Volver a revisar recalcula.** Las huellas siguen rechazando aceptar una propuesta si el proyecto cambió. `Resume` puede reconstruir otra sobre el árbol nuevo mientras `HEAD` y `MERGE_HEAD` sigan siendo los mismos; obliga a repetir las elecciones. Cada propuesta queda ligada a su lectura y una propuesta anterior no puede aprovechar las huellas de otra revisión.

| Hallazgo | Corrección y comprobación |
|---|---|
| Alta: ediciones anteriores a la primera revisión sobrescritas | Unión con árbol actual y diferencias posteriores. Regresiones con unión limpia, conflicto real y reversión de un valor recibido. |
| Alta: aceptación escrita pero descartada en memoria | Turno indivisible de E1. Regresión con Git real, interfaz simulada, edición solicitada dentro de la aceptación y Guardar posterior; comprueba los dos componentes en memoria y en disco y el estado de revisión de Git. |
| Media: resolver `notas.txt` invalida la revisión | Las huellas protegen archivos del proyecto y del equipo, no archivos ajenos. Se sigue rechazando cualquier conflicto externo sin resolver. Regresión: conflicto de circuito y notas, primer rechazo sin escritura, resolución externa y `git add`, nueva revisión y aceptación. |
| Media: clon bloqueado por una unión histórica | Sin señal pendiente ni `MERGE_HEAD`, solo se exige revisar si la última unión es `HEAD`. No se reproducen padres antiguos encima de commits posteriores. Regresión con clon real, trabajo posterior conservado y creación de rama permitida; se mantienen las pruebas de revisión obligatoria de una unión recién confirmada. |
| Baja: autoría con `InvalidDataException` | El cargador captura el formato corrupto, informa del fallo y devuelve la sección vacía. Regresiones con ZIP existente corrupto e índice inválido, casilla activada/desactivada y exportación HTML/Word. |

**Prueba de E1 bajo carga.** `Writing_waits_for_a_reader_that_holds_the_file_for_a_while` conserva el bloqueo real de 1500 ms. Un hilo dedicado espera a que la escritura llegue al cambio y libera al lector, sin depender de la disponibilidad del pool para completar un `Task.Delay`. La prueba exige que el escritor no termine antes de esa liberación y comprueba ambos comentarios. El lector y el hilo se liberan también si falla la prueba; no se amplió el plazo de escritura del producto.

**Validación final de esta corrección:** build de `Unicomp.slnx` con **0 advertencias y 0 errores**; Core **197 superadas**, App **67 superadas**, en total **264 pruebas filtradas**, **0 fallos y 0 omitidas**. La prueba del lector pasó en 1,68 s dentro de la tanda de Core. La primera pasada de App tuvo seis fallos por la aserción heredada que buscaba el título Word en minúsculas iniciales; el exportador ya lo convierte a mayúsculas. Se corrigió solo esa expectativa y se repitieron los 67 casos de App, todos en verde. No se repitió Core después de ese cambio exclusivo de prueba.

Comandos ejecutados secuencialmente mediante `build/dotnet-local.cmd`, con `UNICOMP_ENTORNO` en el `.entorno` de este worktree, `DOTNET_PROCESSOR_COUNT=2` y `TEMP`/`TMP=D:\tmp-integracion\codex-e3`:

```powershell
build/dotnet-local.cmd build Unicomp.slnx -c Debug --no-restore -m:2 -nr:false -p:UseSharedCompilation=false -warnaserror --nologo
build/dotnet-local.cmd test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore -c Debug --filter '"FullyQualifiedName~Collab|FullyQualifiedName~PartModelTests|FullyQualifiedName~ReportWriterTests"' -m:2 -nr:false -p:UseSharedCompilation=false -warnaserror --logger 'trx;LogFileName=e3-c4-core.trx' --results-directory D:\tmp-integracion\codex-e3
build/dotnet-local.cmd test tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj --no-build --no-restore -c Debug --filter '"FullyQualifiedName~Documents|FullyQualifiedName~CollabAuthorshipTests|FullyQualifiedName~TeamGitThreadTests"' -m:2 -nr:false -p:UseSharedCompilation=false -warnaserror --logger 'trx;LogFileName=e3-c4-app-final.trx' --results-directory D:\tmp-integracion\codex-e3
```

Evidencia exclusivamente en TEMP: `e3-c4-build-verified.log`, `e3-c4-core.log`/`.trx`, `e3-c4-app-final.log`/`.trx`; la primera pasada fallida de App se conserva en `e3-c4-app.log`/`.trx`. `git diff --check` limpio. Rama y `HEAD` conservados en `codex/uce3`, `46fdba7`; `.entorno-parcial/` ya existía y no se modificó. Sin commits, push, merge, rebase ni cambios de rama en el worktree.

**Alcance:** no se ejecutan la suite completa, WinUI con ventana, autoprueba ni publicación AOT. La prueba de concurrencia ejecuta `DocumentSession` y Git reales con un contexto de interfaz simulado; el enlace de los controles WinUI se compila, pero queda para el repaso manual. No se usan cuentas ni remotos de red. Las operaciones Git de las pruebas se limitan a repositorios bajo `TEMP`.

#### Cierre de los cuatro hallazgos de `codex-ucreve3d` (23-nov, sobre `e5612f2`)

Esta corrección sustituye el turno indivisible de interfaz descrito en las correcciones anteriores. El informe revisado es `codex-ucreve3d-20261123-190623/final.txt`: un hallazgo alto y tres medios. ChatGPT dejó el cierre sin confirmar al acabarse su cuota; Claude lo revisó, lo confirmó en `codex/uce3` y le pasó otra revisión de lectura (abajo).

| Hallazgo | Fallo observado antes de corregir | Corrección de la causa |
|---|---|---|
| Alto: un error después de tocar el árbol permite sobrescribir lo recibido | `Correction6_error_after_disk_write_blocks_every_save`, en escritura y aplicación, devolvió `Saved` donde debía devolver `Blocked`. | `DocumentSession` marca `DiskStale` antes del trabajador. Guardar, Guardar como, código y autoguardado consultan la marca, incluidos los guardados que ya estaban en cola. Ni una excepción, ni revisar, ni recuperar un autoguardado la eliminan. Solo una carga completa desde disco habilita guardar; restaurar «Antes de unir» escribe esa copia y pasa por la misma recarga. |
| Medio: reutilizar un nombre desvía un enlace | `Correction6_git_tree_cannot_redirect_a_reused_name(true)`, con Git real, produjo `U1` en lugar de `U3`. | Cada enlace serializado lleva el `Uid` del destino junto al nombre legible. La lectura usa ese `Uid`; la unión conserva las identidades originales del JSON y une ambos niveles por identidad. Un destino borrado no se sustituye por quien hereda el nombre. Los nombres repetidos se presentan como problemas de validación, sin `ToDictionary` que aborte la revisión. |
| Medio: un comentario con siete `=` se considera conflicto | Los tres casos de `Correction6_code_not_reported_by_git_is_not_a_marker_conflict` bloquearon comentarios, cadenas y texto no declarado conflictivo. | `GitMerge.Resume` obtiene los archivos con `git diff --name-only --diff-filter=U -z`. Solo en ese conjunto se buscan líneas `<<<<<<< `, `=======` y `>>>>>>> `, completas y en ese orden. Se comprueban LF y CRLF, marcas incompletas, orden incorrecto, espacios y comentarios. La unión de código que calcula Unicomp conserva sus conflictos semánticos independientes. |
| Medio: Git y su preparación bloquean la interfaz | `Correction6_write_and_preparation_release_the_UI` detectó el contexto de interfaz en el trabajador. La prueba de los botones reales falló en siete de ocho recorridos; la preparación de la unión local ya cedía la interfaz. | Los turnos de escritura y preparación ejecutan su trabajo con `Task.Run`. El panel captura controles, generación, catálogo e instantáneas ya disponibles; historial, archivos, descompresión, biblioteca, Git y validación van al trabajador. No se serializa la sesión viva para preparar Git. La preparación de la recarga está separada de su aplicación al editor. |

**Estado del documento.** Preparar una propuesta mantiene la marca, incluso si termina correctamente: un árbol provisional puede ser inválido. Se puede abrir el diálogo y resolverlo mientras Guardar está bloqueado. Aceptar escribe y recarga desde disco; cerrar con «Revisar después» conserva la marca. Compartir, enviar y crear rama recargan al terminar. Si cambia la generación o se edita durante el trabajo, la propuesta no se aplica y el documento afectado sigue bloqueado. Nuevo o abrir otro documento no hereda la memoria del anterior. «Antes de unir» conserva la versión propia previa a Git; la copia del árbol previo a la aceptación se llama «Antes de aceptar la unión» para no confundir ambos momentos.

**Identidad y compatibilidad.** Los campos aditivos `componentUid`, `referenceUid`, `deviceUid`, `sensorUid` y `bodyReferenceUid` viajan con el enlace correspondiente. Los datos anteriores se importan desde su propia instantánea cuando la identidad es inequívoca. Una referencia antigua ambigua entre los padres se rechaza y pide recuperar/guardar las versiones originales. No se usa el nombre actual del árbol para elegir entre dos identidades. La prueba de persistencia cubre cables, posiciones, cuerpos, cargas y borrado del destino; la regresión con Git comprueba revisión, aceptación y recarga.

**Prueba de interfaz.** Las pruebas enlazan el `TeamView.Git.cs` de producción con controles de prueba, sin cargar WinUI ni abrir ventanas. Invocan Compartir, Enviar, Traer, Crear rama, Revisar, comprobación al abrir, unión local y Aceptar. La preparación espera una señal publicada al contexto de interfaz: solo continúa si la interfaz la procesa mientras el trabajador está ocupado. Se comprueban también los botones de recarga y recuperación con un archivo bloqueado, y aceptación/pull reales con edición y guardado concurrentes. Las verificaciones de texto quedan como comprobaciones complementarias, no como prueba de que la interfaz responde.

**Evidencia anterior a la corrección**, exclusivamente en `D:\tmp-integracion\codex-e3`: `e3-c6-core-red.trx` (4 fallos de 5 casos), `e3-c6-app-red.trx` (3 fallos de 3) y `e3-c6-panel-red.trx` (7 fallos de 8). Para la tercera corrida se recompilaron temporalmente el panel y el cuerpo de la cola originales de `e5612f2`, conservando las declaraciones necesarias para enlazar las nuevas pruebas; después se restituyó la corrección. No se cambió de rama ni se modificó el índice del worktree.

Las pruebas `Correction6_*` se vieron fallar otra vez quitando cada arreglo del código (10 de 17 en Core y 16 de 19 en App, con el resto como casos de control que pasan con y sin el arreglo).

#### Revisión de lectura del cierre (Claude, 23-nov, sobre `c71c118`)

Una revisión de lectura con ojos nuevos encontró 2 altos y 5 medios. Las pruebas `Review7_*` se vieron fallar quitando cada arreglo.

| # | Hallazgo | Arreglo | Prueba |
|---|---|---|---|
| A1 | La comprobación al abrir marcaba y recargaba **todo** proyecto de carpeta, aunque no tuviera Git ni unión pendiente: perdía la oferta de Recuperar y podía bloquear lo editado al abrir | Antes de marcar, mira en el trabajador si hay algo que revisar (Git y `NeedsProjectReview`, que no toca el árbol); si no, no marca ni recarga | `Review7_checking_on_open_without_a_pending_review_touches_nothing` (App) |
| A2 | «Volver a Antes de unir» estaba siempre visible, sobrescribía sin preguntar ni guardar lo de ahora y dejaba la unión de Git a medias | Solo con el documento desfasado; pregunta; lo de la carpeta queda en Historial como «Antes de volver a Antes de unir»; `GitMerge.Abandon` olvida la unión (`merge --quit` e índice a HEAD, sin borrar nada del árbol) y la revisión pendiente | `Review7_going_back_before_the_merge_asks_and_keeps_what_was_there` (App), `Review7_abandon_aborts_the_half_done_git_merge_and_forgets_the_review` (Core, Git real) |
| M3 | Lo editado durante una operación de Git no se puede guardar | **Rechazado como cambio, por la regla (a)**: el encargo pide que con el documento desfasado no se guarde nada y que la única salida sea recargar o volver. Se probó a permitir «Guardar como» en otra carpeta y se quitó por esa regla. Mientras Git trabaja, el panel dice que el documento está desfasado | — |
| M4 | «Recargar desde disco» descartaba cambios sin guardar sin preguntar | Con cambios, pregunta (Cancelar por defecto) | `Review7_reloading_with_unsaved_changes_asks_first` (App) |
| M5 | Recargar con una unión de Git pendiente desbloqueaba guardar el árbol provisional (con nombres repetidos, `Capture` perdía la identidad de los enlaces) | Si hay unión pendiente, recargar enseña el árbol pero vuelve a marcar el documento: solo aceptar (escribe y recarga) o volver lo desbloquean | `Review7_reloading_a_pending_git_review_keeps_saving_blocked` (App, Git real) |
| M6 | Un proyecto sin `*Uid` con un nombre reutilizado dejaba la revisión fallando siempre tras el `git merge` | Salida: «Volver a Antes de unir» (A2) olvida la unión y vuelve a lo de antes | La de `Abandon` |
| M7 | La recarga tras Git cambiaba el montaje sin subir la generación | `Generation++` al recargar | `Review7_reload_after_git_is_a_new_generation` (App) |

Bajos atendidos: el aviso «desfasado» solo sale cuando lo está; si el documento cambió antes de tocar disco, se dice eso. Bajos que quedan: pulsar dos acciones de Git seguidas une la segunda a la primera (misma clave de cola); el coste de `Capture`/`Restore` en cada edición y deshacer no se ha medido; la unión local con `CachedSnapshot` nulo tras recuperar no se ha reproducido (la segunda revisión vio que no se reproduce).

#### Segunda revisión de lectura (Claude, 23-nov, sobre `888795a`)

Otra revisión con ojos nuevos: 1 alto, 5 medios y 5 bajos. Las pruebas `Review8_*` se vieron fallar quitando cada arreglo.

| # | Hallazgo | Arreglo | Prueba |
|---|---|---|---|
| A1 | Abrir otra vez el mismo proyecto quitaba la marca y no se volvía a comprobar (el candado no cambia y `SyncLock` no llama a la comprobación) | Tras cada apertura correcta se comprueba si queda una unión de Git; si queda, vuelve la marca | De ventana (`MainWindow`); la comprobación misma, con `Review7_*` y `Review8_checking_on_open_read_only_still_marks_a_pending_review` |
| M2 | «Recargar» pulsado mientras Git trabajaba no esperaba: podía cargar el árbol provisional y desbloquear | Recargar y volver van por la cola del panel, detrás de lo de Git | `Review8_reload_pressed_during_git_waits_for_it` |
| M3 | En solo lectura, comprobar al abrir no marcaba una unión pendiente | Si hay algo que revisar y no se puede escribir, se marca igual (sin hacer Git) | `Review8_checking_on_open_read_only_still_marks_a_pending_review` |
| M4 | `Abandon` dejaba sucio lo que la unión trajo fuera del proyecto (un README) | Se añade lo que la unión trajo y la revisión reescribió y se aborta la unión: todo vuelve a HEAD; lo que la persona tuviera sin confirmar y la unión no tocó se queda | `Review8_abandon_leaves_the_tree_clean_outside_the_project_too` (Core, Git real) |
| M5 | Volver sobre una unión ya confirmada sin revisar se repetía en cada apertura | Se da por revisada; la copia «Antes de unir» queda como cambio sobre ella | `Review8_abandon_on_a_committed_unreviewed_merge_stops_asking` (Core) |
| M6 | La unión local tras Recuperar unía lo del disco, no lo recuperado | **No se reproduce**: la prueba mostró que tras Recuperar la instantánea ya está calculada (cargar la rellena). Queda una guarda: sin instantánea y con cambios, «lo mío» se serializa de la pantalla | — (la prueba escrita para verlo pasaba sin el arreglo y se quitó) |

Bajos atendidos: recargar un árbol inválido avisa (`InvalidDataException`) en vez de caer como fallo; el catálogo se toma en la interfaz; volver busca la copia antes de abandonar la unión; la unión local se niega con el documento desfasado. Bajos que quedan: el instante entre recargar y volver a marcar con una unión pendiente (corre seguido en la interfaz y no se cuela nada de la cola, pero no tiene prueba propia); los nombres repetidos en archivos antiguos se resuelven por nombre en la unión (regla de compatibilidad, y una referencia ambigua se rechaza); la prueba de los botones de Git no detectaría Git movido fuera de los ganchos que mide.

#### Tercera revisión de lectura (Claude, 23-nov, sobre `559a0f1`)

Sin altos; 3 medios, arreglados. Las pruebas `Review9_*` se vieron fallar quitando cada arreglo.

| # | Hallazgo | Arreglo | Prueba |
|---|---|---|---|
| M1 | «Volver a Antes de unir» con el documento desfasado pero sin unión (un «Traer cambios» sin red) restauraba la última «Antes de unir» del Historial, quizá de hace días | Cada unión de Git apunta en `.unicomp-union/antes-de-unir.txt` el número de su copia; «Volver» solo restaura esa, y sin unión pendiente avisa y no toca nada | `Review9_going_back_without_a_pending_merge_restores_nothing` |
| M2 | `Abandon` devolvía a HEAD también lo que la persona cambió encima de la unión (un comentario escrito durante la revisión, un LEEME) | Antes de abortar se copia cada archivo tocado a `.unicomp-union/antes-de-abandonar/` (fuera de Git); `git add` con `--literal-pathspecs` | `Review9_abandon_keeps_a_copy_of_what_was_edited_over_the_merge` (Core, Git real) |
| M3 | Todas las acciones de Git compartían la clave de cola `git|carpeta`: una pulsada mientras otra trabajaba se tragaba sin aviso (y una comprobación tras reabrir podía perderse) | Sin clave para las acciones; solo la comprobación al abrir se agrupa consigo misma. Una acción pedida sobre el documento de antes de una recarga no se hace y se avisa | `Review9_a_git_action_pressed_during_another_one_is_not_swallowed` |

Bajos atendidos: recargar o volver sobre un árbol inválido avisa; `Accept` lista los conflictos con `-z` (rutas con tildes). Queda: si `merge --abort` falla a medias, reintentar «Volver» falla igual (los archivos ya están copiados y en Historial).

#### Cuarta revisión de lectura (Claude, 23-nov, sobre `bdac9fa`)

Sin altos; 2 medios, arreglados. Las pruebas `Review10_*` se vieron fallar quitando cada arreglo.

| # | Hallazgo | Arreglo | Prueba |
|---|---|---|---|
| M1 | `antes-de-unir.txt` sobrevivía a Aceptar: un Git fallido después dejaba «Volver» restaurando la copia de una unión ya aceptada | Aceptar lo borra, y el número solo vale si la unión sigue pendiente (`suyo.unicomp`) | `Review10_a_leftover_number_from_an_accepted_merge_restores_nothing` |
| M2 | Reabrir la carpeta mientras la comprobación anterior esperaba (con su diálogo abierto) se tragaba la nueva comprobación | La generación va en la clave: solo se agrupan las dos llamadas de una misma apertura | `Review10_reopening_while_the_previous_check_waits_checks_again` |

Bajos atendidos: `.unicomp-union/` va en el `.gitignore` que escribe Unicomp (también en un repositorio creado fuera); cada abandono copia en su propia subcarpeta con fecha. Bajos que quedan: pulsar dos veces «Revisar unión pendiente» justo tras aceptar puede abrir otra revisión (la unión de Git no se confirma hasta «Enviar»); un «Volver» pulsado dos veces deja la marca puesta y se sale con «Recargar»; un `git add` con miles de rutas podría pasar el límite de la línea de órdenes de Windows.

Una quinta revisión de lectura (sobre `c7816e8`) no encontró altos ni medios. Bajos que quedan: en un repositorio cuyo `.gitignore` no traía `.unicomp-union/`, el primer guardado lo añade y «Traer cambios» pide confirmarlo una vez; una comprobación automática que se queda vieja tras reabrir avisa «No se ejecutó Git» de sobra (la nueva sí corre); `antes-de-abandonar/` no se limpia sola.

### 10.11 Resultado de A3 (23-nov; acreditación del 9-dic, `codex/uca3`)

Implementación y correcciones ya registradas en la rama; `main` está unido en `9e998e6`. Esta acreditación deja sus cambios sin commit para revisión y confirmación de Claude. Worktree actual: `C:\Programas de uso libre\Unicomp\.claude\worktrees\codex-uca3`. El submódulo permanece en `564236a`, sin cambios de fuentes.

- **Render fuera de línea:** `AnimationRenderPlan` recorre el rango semiabierto en ticks exactos, con tasas racionales y cortes por marcadores de cámara. Un dispositivo D3D11 propio renderiza a textura, con tres texturas de lectura; no crea ventanas ni usa el SwapChainPanel. La cola usa un hilo de prioridad baja, una instantánea `.unicomp` por trabajo y avisos de avance cada 100 ms (cuadros, fps, restante y miniatura). No modifica el montaje que se edita ni vuelve a simular la toma.
- **Salidas:** PNG RGBA con alfa directa, escrito con el codificador PNG ya existente de Unicomp; MP4 H.264/HEVC con Media Foundation y transformaciones de hardware habilitadas; GIF propio de 15 fps y lado máximo 640. Los formatos de Windows se sondean escribiendo y cerrando un cuadro 1080p; si faltan, la interfaz muestra el motivo y permite PNG/GIF.
- **Cola y reanudación:** instantáneas y estados guardados atómicamente, exclusión por carpeta y trabajos incorporados durante la ejecución. Pausar o cerrar conserva el trabajo. PNG usa un registro SHA-256 de las opciones, la instantánea, la biblioteca y cada cuadro: salta los válidos y rehace los dañados. Los vídeos incompletos reinician; se escribe a un temporal y solo se sustituye el destino al terminar. Los fallos de un trabajo quedan visibles y se sigue con los demás.
- **Rodaje:** `ProjectReference` a `Rodaje.Core` del submódulo, en lugar de duplicar los tipos enlazados de tiempo (la entrega inicial usaba `91096d7`). Un clip MP4 a 50 Mbps por plano, rutas relativas `video/plano_NN.mp4`, marcadores y títulos editables de los pasos en la pista superior. Abrir el resultado usa la asociación `.rodaje` de Windows y, si falta, abre la carpeta. No se ejecutó Rodaje con interfaz.
- **Más formatos con Rodaje:** referencia a `Rodaje.Media`; reutiliza `FfmpegLocator` mediante `FfmpegExecutable`, su validación de licencia/versión/DLL, las sondas de codificador, el catálogo y `FfmpegPipeSink`. ProRes 4444 con alfa y AV1 solo se habilitan cuando funciona la instalación compatible. No se incluyen ni descargan binarios de FFmpeg. No fue necesario cambiar `Rodaje.Core` ni otro fuente del submódulo.
- **Interfaz y escena:** Exportar, Cola de render y Trayectorias en el panel y la paleta. Las trayectorias de Mecánica y del archivo salen de las claves actuales del explosionado. La escena incluye cámaras, visibilidad, cables crecientes, poses físicas grabadas, LED y LED de placas, calor, partes móviles de servo/motor, pantallas, bandas propias, patas dobladas, referencias, avisos y corriente evaluada por tiempo de animación.

Esta sección reúne los cuatro informes anteriores de A3 y distingue sus evidencias históricas de la acreditación actual. No se ejecutan la suite completa, la autoprueba ni pruebas con ventanas. A4 conserva la calidad final (sombras, acumulación, profundidad de campo y desenfoque); los canales de material y corte de sección que el lienzo aún no pinta tampoco se añaden en A3.

Corrección de la revisión de A3 sobre `879672c` (23-nov):

| Hallazgo | Corrección | Prueba de regresión |
|---|---|---|
| 1 · Alto · Datos dañados bloquean la cola | `InvalidDataException`, `JsonException` y `KernelException` quedan como fallo del trabajo; se continúa y no se reintenta automáticamente un fallo de datos | Trabajo dañado seguido de uno válido y nueva reanudación |
| 2 · Alto · Publicación separada del estado | Área temporal exclusiva y diario durable con rutas y SHA-256; intención antes de mover, confirmación después, retirada del diario después de persistir `Completed` | Salida ya publicada y Rodaje antes del primer movimiento, entre medios y proyecto, después del proyecto y después de confirmar; no se invoca el exportador al recuperar |
| 3 · Medio · Recursos D3D11 parciales | Limpieza al fallar el constructor, al subir un asset y al crear parcialmente sus búferes | Fallo inyectado en la tercera subida de un asset y en la segunda trayectoria; los punteros de los búferes anteriores quedan nulos |
| 4 · Medio · Compresión en la interfaz | `UnicompFile.Prepare` captura el estado y `EnqueueAsync` comprime y persiste fuera del hilo llamador | Escritor bloqueado en otro hilo; la operación devuelve control y solo termina después de persistir |
| 5 · Medio · Pausa y cierre bloqueantes | `CancelAsync`, cierre sin `Join`, liberación diferida del bloqueo de cola y token hasta la regeneración CAD | Callback de cancelación bloqueado, render que no coopera y cancelación de la espera del análisis |
| 6 · Medio · Colisión de temporales | Área de vídeo reservada con creación exclusiva; PNG usa nombres aleatorios y `CreateNew`; los bloqueos no borran archivos preexistentes | Archivo ajeno `.tmp` y cancelación real MP4/GIF con un resultado en el antiguo nombre temporal |
| 7 · Medio · Avisos variables según el análisis | Espera cancelable del análisis y copia fija de sus iconos estáticos; se añaden los avisos de cada cuadro grabado | Análisis retenido mediante una barrera, ausencia de consultas al análisis vivo e imágenes diferentes con/sin aviso grabado, repetibles en el mismo cuadro |
| 8 · Medio · Historial e instantáneas sin retirada | Botón para retirar trabajos terminales y sus instantáneas; limpieza de instantáneas huérfanas al abrir | 1.000 trabajos completados, retirada, reapertura y admisión del siguiente trabajo |

Los fallidos con un diario de publicación pendiente se conservan para poder reconciliarlo al reanudar o descartarlo explícitamente. Retirar el historial no borra los resultados exportados. El cierre devuelve el control sin esperar una llamada nativa no cancelable; el bloqueo de la cola se mantiene hasta que terminan el trabajador, los callbacks y la persistencia en curso.

Validación final de la corrección: build con analizadores y `-warnaserror`, **0 advertencias y 0 errores**; **71 pruebas filtradas aprobadas** (44 App y 27 Core), sin fallos ni omisiones. Registros históricos detallados más abajo.

Corrección posterior de los cuatro hallazgos medios de `codex-ucreva3b`, sobre `4c40906`. Cierra también los originales 2, 5 y 8 que aquella revisión dejaba parciales.

| Hallazgo pendiente | Resultado de esta ronda |
|---|---|
| PNG incompleto aceptado por un diario vacío | La recuperación vuelve a validar la identidad, el registro y los cuadros mediante el exportador; solo rehace los perdidos o dañados. |
| Vídeos huérfanos antes de preparar el diario | Un recibo de propiedad se guarda antes de crear la carpeta y codificar. El arranque limpia los temporales acreditados que no tienen publicación pendiente. |
| Pausa/cierre bloqueados por el cerrojo de E/S | Cancelación y cierre usan un cerrojo separado; la interfaz lee una copia del último estado persistido. El cierre conserva la propiedad hasta terminar toda operación en curso. |
| Fallido con diario irrecuperable ocupa un puesto para siempre | «Descartar» por trabajo borra instantánea, diario y temporales propios; `Discarding` se persiste antes de borrar y el arranque termina una retirada interrumpida. Los metadatos inválidos pueden descartarse sin borrar carpetas no acreditadas. |

El ciclo durable es pendiente → en curso → publicando → hecho, con una salida explícita de descarte. Se conservan los estados existentes de cola: `Rendering` se guarda antes de exportar, el recibo precede a la carpeta temporal, el diario de publicación precede a los movimientos y `Completed` precede a la eliminación del diario. «Publicando» sigue representado por ese diario, evitando dos autoridades para la misma fase. El único valor nuevo de cola es `Discarding`, añadido al final para mantener compatibilidad. Se preservan los resultados publicados y los archivos ajenos; sin un registro válido de propiedad no se borran carpetas solo por su prefijo.

Validación final de esta ronda: **90 pruebas filtradas aprobadas** (63 App, incluidas 19 nuevas, y 27 Core), **0 fallidas y 0 omitidas**; build completo de la solución con analizadores y `-warnaserror`, **0 advertencias y 0 errores**. Cada hallazgo tuvo una regresión vista fallar antes de la corrección. Los fallos intermedios y la carrera de finalización corregida se recogen más abajo.

Corrección de los tres hallazgos medios de `codex-ucreva3c`, sobre `c57c9b1`:

| Hallazgo medio | Resultado de esta corrección | Regresión vista fallar antes |
|---|---|---|
| Recuperación de arranque bloquea la interfaz | Apertura asíncrona compartida; constructor privado y toda su recuperación en el pool. El cierre no espera la E/S. | Apertura con persistencia retenida: devuelve el control mientras el trabajador sigue bloqueado. |
| Unidad ausente hace perder la propiedad del temporal | Solo se retira el recibo tras borrar o comprobar la ausencia del temporal con el destino accesible; ante errores queda pendiente. | Destino ocultado y restaurado: conserva el recibo y limpia en la siguiente apertura. |
| Error transitorio de limpieza deja el trabajo fallido | `CleanupPending` durable, independiente del estado; reintento al abrir y antes de renderizar. Los trabajos recuperables, terminados y en retirada conservan su estado correspondiente. | Archivo bloqueado, liberación y reanudación en la misma sesión o tras reabrir, conservando la instantánea. |

Se reintenta también la limpieza de publicaciones confirmadas sin recodificar el resultado y la retirada interrumpida sin borrar archivos ajenos. El booleano opcional mantiene la compatibilidad de la cola y la interfaz muestra «pendiente de limpiar».

Validación de esta corrección: **101 pruebas filtradas aprobadas** (74 App, incluidas 11 nuevas de limpieza, y 27 Core), **0 fallidas y 0 omitidas**. Build completo con analizadores y `-warnaserror`: **0 advertencias y 0 errores**. Los tres hallazgos tuvieron una regresión vista fallar antes.

#### Evidencia histórica consolidada (23-nov)

Las cifras de cada ronda se solapan: no se suman como pruebas distintas ni acreditan la rama tras unir `main`. Los registros siguientes son referencias históricas de las entregas anteriores; no se regeneraron en esta acreditación.

| Ronda | Resultado final (superadas / fallidas / omitidas) | Build | Registros y resultados históricos |
|---|---|---|---|
| Entrega inicial | 47 / 0 / 0 (27 Core, 20 App) | 0 advertencias, 0 errores; 3 min 16,96 s | `dist/a3-final.log`; `dist/a3-resultados/`; `dist/a3-filtradas.log`, `a3-detalles.log`, `a3-paleta-rojo.log` |
| Ocho hallazgos sobre `879672c` | 71 / 0 / 0 (27 Core, 44 App) | 0 advertencias, 0 errores; 5 min 59,73 s | `dist/a3-revision-build.log`, `a3-revision-app.log`, `a3-revision-core.log`; `dist/a3-revision/revision-{app,core}.trx` |
| Ciclo de vida sobre `4c40906` | 90 / 0 / 0 (27 Core, 63 App) | 0 advertencias, 0 errores; 3 min 04,88 s | `dist/a3-lifecycle-build.log`, `a3-lifecycle-app.log`, `a3-lifecycle-core.log`; `dist/a3-lifecycle/lifecycle-{app,core}.trx` |
| Limpieza sobre `c57c9b1` | 101 / 0 / 0 (27 Core, 74 App) | 0 advertencias, 0 errores | `dist/a3-cleanup-build-final.log`, `a3-cleanup-app.log`, `a3-cleanup-core.log`; `dist/a3-cleanup/cleanup-{app,core}.trx` |

La entrega inicial exportó una muestra de estación generada desde la guía: 2 s, 60 cuadros a 1920 × 1080 y 30 fps, PNG/MP4/`.rodaje`, primer y último PNG distintos y montaje original intacto. `ffprobe` comprobó los cuadros del MP4 y otra muestra independiente de 30 cuadros. El GIF se decodificó con 15 cuadros y un segundo de retardos. El proyecto se leyó con `ProjectSerializer`, sin errores de `ModelValidator`, y se contrastó con el esquema v13; no se abrió el editor. H.264 y HEVC codificaron con las transformaciones de hardware habilitadas; no se midió qué fabricante de hardware se seleccionó. ProRes/AV1 solo se probaron como configuración, alfa, rechazo de ruta ausente y limpieza de estados de disco: faltaban las DLL LGPL compatibles de FFmpeg.

Regresiones iniciales vistas fallar: acciones `anim.render` ausentes; trabajo añadido durante la ejecución no procesado; títulos sin `TextStyle` rechazados por Rodaje; LED de placa sin cambio en imagen; rótulo residual de una pieza oculta; falso positivo de paleta con `leg.Colors.FirstOrDefault` (se cambió el acceso, sin relajar la prueba). Evidencias: `dist/a3-resultados/a3-rojo.trx`, `a3-escena-rojo.trx`, `a3-detalles.trx`.

La revisión de ocho hallazgos comenzó con 10 fallidas, 0 superadas y 0 omitidas (`dist/a3-revision-red.log`, `dist/a3-revision/revision-red.trx`). Se añadieron dos regresiones de diario vacío/carpeta ajena (`journal-red.trx`) y la de avisos grabados (`warnings-red.trx`): con y sin aviso la imagen era idéntica. Se corrigieron antes los supuestos de las pruebas sobre el servo y `TaskCanceledException`. Las comprobaciones estructurales de recursos, encolado, avisos y retirada se complementaron con subida GPU parcial, instantánea bloqueada, análisis retenido y 1.000 trabajos retirados. Solo la comprobación intermedia de los dos diarios desactivó analizadores; los builds finales los mantuvieron activos.

El ciclo de vida comenzó con 13 fallidas (`dist/a3-lifecycle-red.log`, `dist/a3-lifecycle/lifecycle-red.trx`), luego 13 superadas (`lifecycle-green.trx`). La ampliación dejó 18 superadas y una fallida por recibo inválido que impedía descartar (`lifecycle-boundaries.trx`): se permitió retirar metadatos sin borrar carpetas no acreditadas. El filtro ampliado dejó 58 superadas y 5 fallidas por señalar la finalización antes de liberar el cerrojo de E/S (`dist/a3-lifecycle-completion-race.log`, `dist/a3-lifecycle/lifecycle-completion-race.trx`); se corrigió el orden sin cambiar expectativas. Las 19 nuevas pruebas incluyen cuatro formatos con temporal anterior al diario, cuatro combinaciones de pausa/cierre con E/S retenida, PNG ausente/dañado conservando cuadros intactos y notas, y las fronteras del descarte. Estos fueron defectos reales corregidos, no fallos atribuidos a carga.

La limpieza comenzó con 4 fallidas (`dist/a3-cleanup-red.log`, `dist/a3-cleanup/cleanup-red.trx`); después pasaron 8 (`a3-cleanup-green.log`, `cleanup-green.trx`) y se amplió a 11 nuevas. Usa bloqueos reales de archivos de Windows y una barrera de persistencia; el destino ausente se simula renombrando y restaurando una carpeta. Incluye publicación confirmada sin recodificar, retirada interrumpida, metadatos huérfanos bloqueados, ausencia comprobable del temporal, idempotencia y confirmación aunque no pueda borrarse el diario.

Compatibilidad y límites comunes: `CleanupPending` es opcional y vale `false` por defecto; no cambian los valores numéricos anteriores del enum. `Discarding` se añade al final. Un diario pendiente conserva los medios preparados; un recibo inválido no autoriza borrar carpetas ajenas. La recuperación representa interrupciones mediante estados de disco y barreras de E/S, sin acreditar atomicidad física ante un corte eléctrico. El cierre no puede interrumpir una llamada nativa que no coopere, pero devuelve el control y retiene la propiedad de la cola hasta terminar el trabajador y sus callbacks. Las pruebas históricas no publicaron Native AOT ni abrieron ventanas.

Los comandos históricos usaban el SDK directo, restauración desde la caché local y filtros App `AnimationRender|FullyQualifiedName~NoLooseColorsTest` y Core `AnimationRender|FullyQualifiedName~AnimationRodaje|FullyQualifiedName~AnimationSessionTests`, con `--no-build --no-restore`, `-m:2`, `-nr:false`, TRX por proyecto y analizadores activos en los builds finales. Las rutas antiguas de D: y los parámetros retirados `-SinRestaurar`/`-Dotnet` del primer informe no son instrucciones vigentes. `build/probar.ps1` no se modifica en esta acreditación.

El código acreditado se reparte entre `Unicomp.Core/Animation` (sesión, plan, Rodaje y trayectorias), `Unicomp.App/Services/Animation` (exportación, formatos, PNG/GIF/MP4, escena, publicación y cola), `Gpu/SceneRenderer`, el panel de animación y sus acciones. La revisión también propagó cancelación por `Cad/Part/PartSession` y compartió la conversión de avisos en `Editor/EditorSession`. Sus regresiones están en `tests/Unicomp.App.Tests/AnimationRender*` y `tests/Unicomp.Core.Tests/Animation`; la guía está en `docs/guia/animacion.md`.

#### Acreditación del 9-dic: bloqueo del entorno

Base comprobada: `codex/uca3`, HEAD `9e998e66e9ab19fd9aa1f4d4e8ae8a7bfca8fba2`, árbol inicialmente limpio. Se conservan la rama y el submódulo; no se hacen operaciones de integración de Git.

Entorno utilizado para la compilación:

```powershell
$env:UNICOMP_ENTORNO = 'C:\Programas de uso libre\Unicomp\.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:TEMP = Join-Path $PWD 'dist/acreditacion-a3/tmp'
$env:TMP = $env:TEMP
build\dotnet-local.cmd build Unicomp.slnx -c Debug --nologo -warnaserror -m:2 -nodeReuse:false -p:UseSharedCompilation=false
```

**Resultado del build:** código 0, **0 advertencias y 0 errores**, tiempo informado por MSBuild **00:07:48.74**. Se dejó terminar la compilación iniciada antes de detectar el bloqueo; no quedan compilaciones propias en marcha. Registro: `dist/acreditacion-a3/build.log`. `git diff --check` termina sin incidencias.

**Bloqueo:** no existe `dist/biblioteca/catalogo.json` en este worktree. `AnimationRenderStationTests` lo lee directamente y `build/app.ps1 -SoloPublicar` llama primero a `build/empaquetar.ps1`, cuyo empaquetador también lo exige. El exportador de biblioteca necesita Blender y un origen externo indicado mediante `UNICOMP_MODELADO` o `--origen`; esos modelos no están dentro del ámbito autorizado. No se sustituyó la biblioteca real por los datos reducidos de pruebas ni se copiaron archivos de otro worktree.

Por la instrucción de parar ante un bloqueo, no se lanzan los filtros ni la publicación. **Animation y Render: sin ejecución, sin cifras de superadas/fallidas/omitidas acreditables. Native AOT: sin ejecutar; no se acredita ausencia de IL2xxx/IL3xxx.** Las órdenes pendientes son:

```powershell
powershell -File build\probar.ps1 -Filtro Animation
powershell -File build\probar.ps1 -Filtro Render
$env:UNICOMP_MSBUILD_NODOS = '2'
$env:UseSharedCompilation = 'false'
powershell -File build\app.ps1 -SoloPublicar
```

El ejecutable de referencia `C:\Programas de uso libre\Unicomp\dist\Unicomp\Unicomp.exe` mide **44.518.912 bytes (42,4565 MiB)**. No existe todavía `dist/Unicomp/Unicomp.exe` en este worktree: no se puede calcular su diferencia de tamaño. Evidencia local de ausencia y tamaño de referencia: `dist/acreditacion-a3/entorno.json`; compilación: `dist/acreditacion-a3/build.log`. No se presenta la rama como lista para unir mientras falten pruebas y publicación.

#### Pendientes de acreditación manual

- **ProRes 4444 y AV1 reales:** falta acreditar una instalación LGPL compatible de FFmpeg y codificar/decodificar ambos formatos; las pruebas de configuración y limpieza no prueban esos codificadores.
- **1080p30 durante 30 s:** falta exportar los 900 cuadros y comprobar resolución, tasa, duración y número de cuadros con `ffprobe`. La muestra histórica de 60 cuadros no acredita ese presupuesto ni la guía completa de 118,5 s.
- **Abrir el `.rodaje` en Rodaje:** falta revisar medios relativos, cortes, marcadores y títulos editables en el editor y probar la asociación de Windows. La lectura con serializador y esquema no acredita el recorrido visual; este encargo prohíbe abrir programas con interfaz.
- **Recorrido de Unicomp:** PNG/MP4/GIF, pausa/reanudación, cancelación y trayectorias quedan enumerados en `docs/pruebas-a-mano.md` para Claude. La autoprueba y la medición de arranque quedan fuera de este encargo por instrucción expresa.
- **Límites de animación:** los cables no siguen piezas desplazadas; material, opacidad y corte de sección no se pintan todavía. Sombras, acumulación y desenfoque corresponden a A4.

## 11. Preguntas para Daniel

Todo lo demás se decide con la opción recomendada de cada apartado (modelo de Blender, PNG y Media Foundation con «Editar en Rodaje», Render final por acumulación, panel común con chinchetas, carpeta y Git, sala entre pares con iroh y sin CRDT, alias sin correo, motor con API en C ya y apps nativas después). Queda una que depende de dinero y de hardware, no de un criterio:

1. **Mac.** Linux se prueba gratis en el equipo de Daniel (WSL2). La biblioteca del motor para Mac se compila en un Mac (Native AOT no compila de Windows a Mac [P10]) y la app en Swift exige Xcode, que solo existe en Mac; para que abra sin avisos hace falta el programa de desarrolladores de Apple (cuota anual) para firmar y notarizar.
   - **a) (recomendada)** Linux primero; Mac con un Mac prestado o cuando el repositorio sea público (GitHub da ejecutores de macOS gratis a los repositorios públicos), y sin notarizar hasta que haya usuarios de Mac que lo pidan (se abre con clic derecho › Abrir).
   - b) Mac a la par que Linux: conseguir un Mac y pagar la cuota ya.
   - c) Solo Windows y Linux por ahora.

## Fuentes

**Animación y vídeo**
- [V1] Manual de Blender, propiedades de las F-curves (interpolación, facilidades, manejadores, extrapolación): https://docs.blender.org/manual/en/4.1/editors/graph_editor/fcurves/properties.html
- [V2] Manual de Blender, renderizar animaciones (secuencia de imágenes sin pérdida mejor que vídeo directo): https://docs.blender.org/manual/es/2.80/render/output/animation.html
- [V3] Notas de Blender 4.0, gestión de color (AgX sustituye a Filmic por defecto): https://wiki.blender.org/release_notes/4.0/color_management/
- [V4] Codificador H.264 de Media Foundation (perfiles, entradas, preferencia por el de hardware): https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-encoder
- [V5] *Media Feature Pack* para las ediciones N de Windows: https://support.microsoft.com/en-us/topic/78cfeea5-c7d9-4aa8-b38f-ee4df1392009
- [V6] Rodaje: `docs/arquitectura/exportacion.md`, `src/Rodaje.Media/Export/FfmpegPipeSink.cs`, `docs/legal.md` (FFmpeg LGPL v3, fuente de 2,1 GB) y `dist/Rodaje/app/ffmpeg` (147 MB medidos el 15-nov)
- [V7] FFmpeg, licencia y cumplimiento: https://ffmpeg.org/legal.html
- [V8] Rodaje: `docs/formato-proyecto.md` (ticks, fracciones, rutas relativas, esquema v13–v15), `docs/formatos.md` (no importa secuencias de imágenes), `src/Rodaje.Core/Model/Effects.cs` y `KeyframeMath.cs`
- Jiménez, Wu, Pesce, Jarabo, *Practical Real-Time Strategies for Accurate Indirect Occlusion* (SIGGRAPH 2016); Karis, *Real Shading in Unreal Engine 4* (SIGGRAPH 2013).

**Trabajo en grupo**
- [G1] Onshape, unir ramas: https://cad.onshape.com/help/Content/Document/merging.htm; consejo técnico: https://www.onshape.com/en/resource-center/tech-tips/tech-tip-a-guide-to-successful-merging-in-onshape
- [G2] Onshape, versiones e historial: https://cad.onshape.com/help/Content/Document/versions_and_history.htm
- [G3] Onshape, comparar: https://cad.onshape.com/help/Content/Document/compare.htm; https://onshape.com/en/resource-center/tech-tips/tech-tip-comparing-design-changes
- [G4] Fusion, reserva de diseño: https://help.autodesk.com/cloudhelp/ENU/Fusion-Designs/files/ASM-DESIGN-RESERVATION.htm; foro sobre ediciones paralelas: https://forums.autodesk.com/t5/fusion-hub-data-project/two-users-working-in-parallel-amp-save-conflicts/m-p/7322496
- [G5] Figma, *How Figma's multiplayer technology works* (2019): https://www.figma.com/blog/how-figmas-multiplayer-technology-works/ (resumen del autor: https://madebyevan.com/figma/how-figmas-multiplayer-technology-works/)
- [G6] Google Drive Blog, *What's different about the new Google Docs: Making collaboration fast* (2010): https://drive.googleblog.com/2010/09/whats-different-about-new-google-docs.html
- [G7] Wokwi, documentación (compartir por enlace): https://docs.wokwi.com; Wokwi Classroom: https://wokwi.com/classroom
- [G8] Manual de KiCad 9.0 (Git en el gestor de proyectos): https://docs.kicad.org/9.0/en/kicad/kicad.html
- [G9] Git, `gitattributes` (controladores de unión y `textconv`): https://git-scm.com/docs/gitattributes; ejemplo real, `git-lfs-merge-driver`: https://www.mankier.com/1/git-lfs-merge-driver
- [G10] GitHub, repositorios privados gratis (2019) y sin límite de colaboradores (2020): https://github.blog/news-insights/product-news/new-year-new-github/; https://cnx-software.com/?p=76683
- [G11] Cloudflare Durable Objects, precios y límites del plan gratuito: https://developers.cloudflare.com/durable-objects/platform/pricing/; https://developers.cloudflare.com/durable-objects/platform/limits/
- [G12] YDotNet (enlaces .NET de `yrs`): https://github.com/y-crdt/ydotnet; Automerge 2.0 con API en C: https://automerge.org/blog/automerge-2/
- [G13] Jamsocket, *You might not need a CRDT*: https://jamsocket.xyz/blog/you-might-not-need-a-crdt
- [G14] Tailscale, tipos de conexión (directa, DERP, relés entre pares) y STUN: https://tailscale.com/kb/1257/peer-relays; https://tailscale.com/docs/reference/stun-protocol; mejoras de NAT: https://tailscale.com/blog/nat-traversal-improvements-pt-1
- [G15] `tsnet` (BSD-3): https://pkg.go.dev/tailscale.com/tsnet; headscale (servidor de control autoalojado): https://github.com/juanfont/headscale
- [G16] Tailscale, `libtailscale` arranca un runtime de Go en el proceso: https://tailscale.com/blog/libtailscale; `tailscale-rs` en vista previa (abril de 2026): https://tailscale.com/blog/tailscale-rs-rust-tsnet-library-preview
- [G17] ZeroTier `libzt`, licencia BSL 1.1: https://www.github.com/zerotier/libzt/blob/main/LICENSE.txt
- [G18] iroh 1.0 (MIT o Apache-2.0; conexión directa por perforación y relés de respaldo; se marca a una clave): https://docs.rs/crate/iroh/1.0.0; https://pinggy.io/blog/iroh_1_0_dial_keys_not_ips/
- [G19] iroh, relés públicos (desarrollo y pruebas, con límite de tráfico y sin garantía) y relé propio: https://docs.iroh.computer/iroh-services/relays/public; https://docs.iroh.computer/add-a-relay; https://docs.iroh.computer/deployment/dedicated-infrastructure

**Plataformas**
- [P1] Avalonia, Native AOT: https://v11.docs.avaloniaui.net/docs/deployment/native-aot; plataformas: https://docs.avaloniaui.net/docs/supported-platforms
- [P2] Avalonia, interoperabilidad nativa (`NativeControlHost`): https://docs.avaloniaui.net/docs/app-development/native-interop
- [P3] Uno Platform 6.6 (Native AOT en escritorio Skia): https://infoq.com/news/2026/08/uno-platform-6-6; escritorio Skia: https://platform.uno/docs/articles/features/using-skia-desktop.html; cómo funciona: https://platform.uno/docs/articles/how-uno-works.html
- [P4] Uno, elementos nativos en Skia (X11 sí, macOS no en 6.0): https://platform.uno/docs/articles/features/using-skia-hosting-native-controls.html; `GLCanvasElement`: https://platform.uno/docs/articles/controls/GLCanvasElement.html
- [P5] .NET MAUI sin soporte oficial de Linux: https://learn.microsoft.com/en-us/answers/questions/1637588/will-net-maui-include-official-support-for-linux
- [P6] Silk.NET 3.0 en vista previa: https://dotnet.github.io/Silk.NET/docs/v3/CHANGELOG
- [P7] `webgpu.h` estable (Chrome 141): https://developer.chrome.com/blog/new-in-webgpu-141; cabeceras y estado de wgpu-native: https://github.com/webgpu-native/webgpu-headers; Dawn: https://dawn.googlesource.com/dawn; bgfx: https://github.com/bkaradzic/bgfx
- [P8] .NET, mapas de memoria con nombre no soportados en Unix: https://source.dot.net/System.IO.MemoryMappedFiles/System/IO/MemoryMappedFiles/MemoryMappedFile.Unix.cs.html
- [P9] `Console.Beep(Int32, Int32)`, solo Windows: https://learn.microsoft.com/en-us/dotnet/api/system.console.beep
- [P10] Native AOT, bibliotecas nativas con `UnmanagedCallersOnly` (solo compartidas, sin descarga): https://learn.microsoft.com/dotnet/core/deploying/native-aot/libraries; interoperabilidad: https://learn.microsoft.com/dotnet/core/deploying/native-aot/interop
- [P11] Qt 6, licencias (LGPLv3 o comercial) y obligaciones: https://doc.qt.io/qt-6/licensing.html; https://www.qt.io/licensing/open-source-lgpl-obligations
- Unicomp: conteo de líneas de `main` en `081b7d7` (15-nov), `docs/plan.md` (Veldrid huérfano, D-002).
