# Diseño: barras de progreso (20-nov)

Encargo de Daniel (20-nov, prioridad alta): **toda operación larga enseña una barra de progreso con porcentaje o fases, nunca solo una rueda**, para que se sepa que no se quedó trabado. Decidido sin preguntar, como pidió; lo que sigue es lo decidido y por qué.

## 1. El componente común (`Unicomp.Core.Progress`, sin WinUI)

- **`OperationProgress`** lleva un **plan de fases** (`ProgressPhase`: clave, texto, segundos por omisión, grupo opcional) y da, en cualquier momento, un **`ProgressSnapshot`**: fracción 0–1, la fase («Paso 3 de 6: enlazando…»), el tiempo transcurrido, el que queda, la última actividad y si se puede cancelar.
  - **El porcentaje sale de las duraciones**: cada fase pesa lo que tardó en las últimas ejecuciones (`IPhaseHistory`/`PhaseHistory`: media de las últimas 5; la primera vez, el valor por omisión del plan, que son las medidas de `experimentos.md`). Dentro de una fase, o lo dice la tarea (`Advance(0..1)`: una descarga) o se estima por el tiempo (hasta el 90 % de la fase, sin llegar a su final). Nunca retrocede y no llega a 100 % hasta `Finish(true)`.
  - **El tiempo que queda**: lo que falta de la fase en curso más las fases de después. Si la fase ya tardó más de lo esperado y no sabe su avance, no se dice («quedan ~N s» desaparece) en vez de mentir.
  - **«Sigue trabajando»**: más de 8 s sin actividad (`Phase`, `Advance`, `Activity` o `Detail`) el texto pasa a «37 % · Sigue trabajando · último avance hace 12 s»; así se distingue de un cuelgue. Las tareas llaman a `Activity()` cuando ven vida (un archivo nuevo en la carpeta de compilación, un fragmento descargado).
  - **Sin plan** (`OperationProgress.Unknown`) el avance es desconocido y solo cuentan el texto y el tiempo.
  - **Cancelar**: un `CancellationToken` enlazado al de fuera; `Cancel()` lo dispara y el snapshot lo recuerda.
  - **`Replan(grupo, fases)`** cambia las fases de un grupo sin mover la barra hacia atrás: compilar no sabe si irá por la vía rápida (receta) o por arduino-cli completo hasta que empieza.
- **`IOperationReporter`** es lo que reciben las tareas largas (`Phase`, `Advance`, `Activity`, `Detail`, `Replan`, `Cancellation`); `SilentReporter` si nadie mira. Las pruebas usan un reloj a mano (`TimeProvider`).
- Las duraciones se guardan en los ajustes (`AppSettings.PhaseDurations`, un diccionario clave → últimas 5 duraciones).

## 2. La interfaz

Se reutiliza el **InfoBar único** (el de los avisos; ya tenía una barra determinada, el texto, la cola de avisos y el botón secundario) en vez de crear una barra nueva en la barra de estado: es el sitio que Daniel ya ve para avisos y acciones largas, se adapta a los cinco temas por los recursos de siempre y no toca el XAML de la ventana (F6 y A1 también tocan la UI).

- `ProgressPresenter` (Shell, archivo propio) corre la operación, crea su `OperationProgress`, repinta **cada 400 ms** desde el hilo de la interfaz (así cambian solos el «quedan ~6 s» y el «Sigue trabajando» aunque la tarea no diga nada), da **Cancelar** (el segundo botón del InfoBar) y al acabar guarda lo que tardó cada fase. Se llama `servicios.Progress.RunAsync(título, plan, reporter => …)`.
- La línea: **«37 % · enlazando · quedan ~6 s»**, con la barra fina determinada encima. Sin porcentaje conocido, la barra indeterminada (animación de línea, no rueda) con la fase y el tiempo.
- **Accesibilidad:** el nombre de la barra y del texto para el Narrador es «título, 37 %, Paso 3 de 6: enlazando…»; el botón dice «Cancelar: título».
- **Sin `ProgressRing` indefinido**: el de la pestaña Código ya no se enciende (queda el código por si hiciera falta una espera de menos de 1 s).
- La barra segmentada por fases del encargo es la determinada por fases: cada fase pesa lo suyo, y el «Paso N de M» dice dónde va.

## 3. Dónde se aplica

| Operación | Fases | Barra | ¿Cancelar? |
|---|---|---|---|
| Verificar, Compilar y cargar, Simular con programas sin cargar, «Programa…», Fijar versiones | preparar · (rápida: prototipos, sketch, enlazar, imagen) o (completa: bibliotecas y prototipos, compilar, enlazar, imagen) · cargar en el micro · arrancar | InfoBar | sí |
| Depurar | las de compilar con -Og · arrancar el micro · abrir gdb · leer los símbolos · conectar | InfoBar | sí |
| Instalar, quitar y actualizar índices (gestor) | preparar · descargar (porcentaje de arduino-cli) · instalar | dentro del diálogo | sí |
| Subir a la placa real | las de compilar · conectar · escribir (porcentaje de esptool) · reiniciar | dentro del diálogo | sí |
| Esfuerzos (elementos finitos) | preparar · voxelizar · ensamblar · resolver (avance del gradiente conjugado) | InfoBar | sí |
| Estudio de movimiento | pasos (cada paso da su avance) | InfoBar | sí |
| Comprobar choques; exportar a STEP, OBJ; importar; Fabricar; plano a PDF y DXF; informe | las de `MechanicsPlans` (regenerar, copiar, escribir…; vistas, esquema, tablas, osciloscopio) | InfoBar | no (no se pueden parar a medias) |

**Sin barra, y por qué:**

- **Abrir un proyecto grande** (`MainWindow.OpenFile`): lee y arma todo en el hilo de la interfaz, que no repintaría una barra; hay que separar la lectura del zip (en otro hilo) de aplicarla al editor. Pendiente.
- **Miniaturas del catálogo:** se piden una a una, por demanda, al pintar la cuadrícula; no hay una operación con principio y fin que contar. Pendiente de decidir si merece un «Preparando miniaturas».
- **Exportar SVG, PNG, CSV y la lista de materiales:** escriben un archivo pequeño; no se midieron por encima de 1 s (el criterio del encargo deja la rueda o nada para esperas menores de 1 s). El PNG del montaje renderiza en el hilo de la interfaz: si tarda, tampoco se repintaría.
- **Regenerar piezas al editar:** es incremental y sale en la exportación (fase «regenerar» del STEP); sola no es una operación larga.
- **Descargar e instalar el ESP32 de verdad (2 GB):** la lectura de las líneas de arduino-cli está probada con un arduino-cli falso y con el texto que se esperaba, **no con una descarga real**.

**Compilar por dentro.** La rápida cuenta sus fases tal cual las corre. La completa de arduino-cli (línea de órdenes o daemon) **no cuenta nada** por dentro con `--format json`: sus fases se leen de lo que va dejando en la carpeta de compilación (`BuildWatcher`, cada 400 ms: el `.ino.cpp` de los prototipos o los primeros `.o` dicen que compila; el `.map`, que enlaza; el `.elf`, que hace la imagen) y cada archivo nuevo cuenta como actividad. Límites que se midieron: en una compilación incremental arduino-cli no rehace los `.o` al día y esa fase no se ve; el enlace no siempre se ve (el `.map` sale con el `.elf` en el ESP32). En esos casos la barra salta de fase pero nunca retrocede.

## 4. Pruebas

- Lógica con reloj a mano (`OperationProgressTests`): monotonía, 100 % solo al acabar, estimación de la primera vez y de las medidas, memoria de las últimas 5, cancelación, «sigue trabajando» y su vuelta, formato de la línea, avance desconocido, `Replan`.
- Compilar con los `arduino-cli` falsos (`CompilacionRapidaRevisionTests.Progreso`): una completa deja los archivos de cada fase y la barra pasa por todas con porcentajes crecientes hasta 100 %; con arduino-cli de verdad (`CompilacionRapidaTests`, la de QEMU): la completa por el daemon y la rápida toman al menos 4 valores distintos y acaban en 100 %.
- Ajustes: las duraciones de las fases dan la vuelta por `ajustes.json`.
- Autoprueba: línea `progreso:` (compila algo y comprueba que la barra tomó al menos 4 valores y terminó en 100 %).
- A mano: «Barras de progreso» en `pruebas-a-mano.md`.

## 5. Revisión ucrev4 (Devin, 22-nov)

Revisión de lectura de Devin (19 hallazgos de progreso, A1 y F7; los de F7 en `diseno-micros-fisica.md` y los de A1 en `diseno-equipo-animacion-plataformas.md` §10.7). Los de las barras:

| # | Hallazgo | ¿Real? | Arreglo | Commit |
|---|---|---|---|---|
| 15 (baja-media) | Una tarea que devuelve false se apunta como buena (100 % y su fase en las estimaciones) | Sí | `ProgressPresenter.RunAsync`: `ok = result is not false` | `84b4ddc` |
| 16 (baja-media) | Instalar una plataforma llena la fase de descarga con el primer paquete | Sí | `ArduinoCli.InstallFollower`: cada paquete acabado (o un porcentaje que baja) deja hecha la mitad de lo que faltaba de la fase (½, ¾, ⅞…). «Sigue trabajando» no sale mientras llegan líneas porque sí hay actividad: eso es correcto | `84b4ddc` |
| 17 (baja) | Cancelar deja las cosas a medias | Sí | Compilar y cargar y Depurar reanudan la simulación si corría; Esfuerzos y Estudio dicen «Cálculo cancelado»; el estudio solo enseña pasos crecientes y nada tras acabar | `ec214a2`, `84b4ddc` |
| 18 (baja) | Dos operaciones a la vez se pelean por el InfoBar | Sí | Pendiente (`pendientes.md`): una pila de operaciones en el presentador | — |
| 19 (baja) | `Replan` vuelve a contar desde 0 la fase en curso aunque no sea del grupo | Sí | Solo se reinicia la medida si la fase en curso era del grupo cambiado | `84b4ddc` |

**Pruebas:** `OperationProgressTests` (+1, vista fallar: «preparar» medía 1 s en vez de 3), `CompilacionRapidaRevisionTests.Several_packages_in_a_row_do_not_fill_the_download_phase_with_the_first` (nueva) y, en la autoprueba `progreso`, una tarea que devuelve false no acaba en 100 % ni como buena. Lo del 17 (la simulación reanudada, los textos de Esfuerzos y Estudio) es de interfaz y depende de cuándo se pulse Cancelar: **sin prueba automática**; queda para el repaso con ratón («Barras de progreso» en `pruebas-a-mano.md`). Sigue sin probarse con una descarga real de arduino-cli.
