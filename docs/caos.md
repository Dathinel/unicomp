# Modo caos

La prueba de fuego 4 (`hoja-de-ruta.md`): una persona errática con la app real, de fondo (la ventana no se ve), hasta que algo
cierre, cuelgue o estropee Unicomp. Es el modo caos de Rodaje (`Rodaje\docs\caos.md`) con la base de la autoprueba: el exe AOT
publicado, la ventana fuera de pantalla y los datos aislados.

## Cómo se lanza

```powershell
# Varias semillas seguidas sobre la estación, con resumen (publica antes si src\ cambió)
powershell -NoProfile -ExecutionPolicy Bypass -File build\caos.ps1 -Desde 1 -Hasta 3 -Minutos 10
# Otra semilla u otro proyecto (siempre se trabaja sobre una copia)
powershell -NoProfile -ExecutionPolicy Bypass -File build\caos.ps1 -Semillas 7 -Minutos 2 -Proyecto guias\monedas-mecanica.unicomp -SinPublicar
# El exe a mano (exige UNICOMP_DATOS: la carpeta de la corrida)
dist\Unicomp\Unicomp.exe --caos 7 10 --proyecto estacion
```

`--proyecto estacion` arma la estación de su guía (`guias\estacion-meteorologica.json`) con una copia del sketch del entorno
(`UNICOMP_ESTACION_FIRMWARE` o `.entorno\estacion\estacion_meteo`) en su ESP32 y la guarda en la carpeta de la corrida. Con una
ruta (`.unicomp` o `.unicompdir`) se copia allí antes de abrirla: el original no se toca nunca.

Las corridas largas (3 × 60 min por proyecto de prueba) se hacen tras cada unión, no en cada tanda.

## Qué hace

`MainWindow.Chaos.cs` elige con `Random(semilla)` y pesos de persona real; cada paso va a `caos.log` con su número antes de
ejecutarse (`n<TAB>acción`) y su detalle (`n<TAB>  …`), escrito hasta el disco:

| Peso | Acción | Por dónde |
|---|---|---|
| 20 | Un control a la vista o en el menú o diálogo abierto: botones, conmutadores, desplegables (abre y elige al azar), deslizadores, campos con valores absurdos (`NaN`, `1e9`, `-1`, texto, 400 nueves, emojis, rutas) | `AutomationPeer` (Invoke, Toggle, ExpandCollapse, SelectionItem) |
| 14 | Una tecla: la de una acción registrada o una al azar con modificadores | `KeyboardShortcutHost.Press` (el camino de `PreviewKeyDown`) |
| 12 | Una acción del catálogo de atajos (los 228 ids de `ShortcutCatalog`) | `ShortcutRouter.Invoke` (lo que hacen menús y botones) |
| 7 / 5 | Clic, arrastre o clic derecho en el 3D y en el esquema, también fuera del visor | `Assembly3DView.ChaosDrag`, `SchematicView.ChaosDrag` (lo mismo que los manejadores del ratón) |
| 6 | Una pieza del catálogo y un clic donde caiga | `OnCatalogPicked`, lo mismo que el clic en el catálogo |
| 6 | Abrir una página (Preferencias, Atajos, Informe, Planos, Equipo, Ficha…) y tocar muchos de sus controles | |
| 5 / 5 / 5 | Deshacer y rehacer en ráfagas de hasta 50; simular, pausar, paso, reiniciar, velocidades e instrumentos; archivo (guardar, guardar como, abrir, nuevo, cerrar, importar, guía, señal) | |
| 4 / 4 | Vistas y pestañas (Montaje, Esquema, Dividido, Mecánica, Código, Boceto, Pieza, Planos, banco, línea de tiempo, paneles); editar el código con trozos absurdos | `CodeEditor.ChaosType` (el camino de la tecla) |
| 3 × 4 | Compilar y cargar; animaciones y tomas; exportar (PNG, SVG, CSV, STEP, OBJ, Word, informe, planos); cerrar a medias (Esc, ocultar un diálogo, cerrar un emergente) | |
| 2 × 5 | Depurar (empezar, pasos, puntos, parar); cancelar a mitad (lanza algo con barra y pulsa Cancelar a destiempo); matar un proceso hijo (QEMU, Renode, gdb, arduino-cli, clangd, OpenSCAD, servidores de lenguaje); tamaño de la ventana; esperar | `ProcessTree` (solo los descendientes de la app) |

Al terminar: la comprobación pesada, una ráfaga de 30 deshacer/rehacer, a veces Ctrl+S justo antes, la lista de procesos hijos
(«hijos al cerrar») y Archivo › Salir contestando «No guardar» o «Guardar» como una persona. `Program.Main` y el cierre de la
ventana anotan sus etapas (`cierre<TAB>…`).

## Invariantes

Tras cada paso (y cada 25, los caros). Cada fallo va a `caos.log` con su etiqueta y la app sale con 2:

| Etiqueta | Qué se comprueba |
|---|---|
| `EXCEPCIÓN`, `INESPERADO` | Una acción lanzó, o la app informó de un error que nadie esperaba (`App.UnexpectedReported`: excepción sin manejar, continuación de la interfaz, tarea de `UiTask`) |
| `CUELGUE`, `ATASCADO` | El hilo de la interfaz no atiende en 10 s, o un paso no termina en 90 s aunque la interfaz atienda: el vigilante anota, deja `fallos\cuelgue-paso-N.dmp` y termina el proceso |
| `DESHACER`, `REHACER` | Deshacerlo todo devuelve exactamente el montaje del principio (desde que se abrió o creó) y rehacerlo todo, el de antes; se compara el `montaje.json` canónico sin la guía abierta ni su paso (no son ediciones), con su huella y el primer sitio donde difiere |
| `GUARDAR` | Lo que se acaba de guardar, leído del disco, es lo que hay delante |
| `ILEGIBLE` | Todo proyecto que escribió la app en la carpeta de la corrida se puede leer |
| `MEMORIA`, `HIJOS` | Memoria privada por debajo de 6 GB y como mucho 24 procesos hijos |
| `INGLÉS` | Cada aviso del InfoBar dice la causa en español (`ChaosChecks.LooksEnglish`: una frase típica de .NET o de Windows, o dos palabras inglesas fuera de lo citado y las rutas) |
| `CIERRE`, `PREPARAR` | La ventana se cerró antes de tiempo; no se pudo preparar el proyecto |

`caos.ps1` añade: el proceso terminó a tiempo y con 0, ningún proceso hijo quedó huérfano (los de «hijos al cerrar» y los que
tienen al exe por padre; se matan y se cuenta el fallo), nada escrito con ruta relativa (la carpeta de trabajo del proceso), nada
dejado en su `TEMP` al cerrar bien, ni `unicomp-error.txt`.

## Corpus hostil

`ChaosCorpus.Generate` lo saca del proyecto de partida y de la semilla: `vacio`, `texto`, `danado` (bytes al azar), `truncado`,
`json-cortado`, `version-futura`, `version-vieja` (v2, sin mecánica ni animación), `json-null`, `piezas-desconocidas`,
`cientos-de-piezas` (300), `enorme` (1500 piezas y 2 MB de notas), `faltan-archivos` (mallas y firmware fuera del zip),
`proyecto en carpeta.unicompdir` y `carpeta sin archivos.unicompdir`; el proyecto en una ruta de más de 260 caracteres con tildes,
espacios y emojis; y para los demás diálogos de abrir, un STEP cortado, STL roto y uno bueno, OBJ vacío, `.scad`, WAV roto, señales
buena y vacía, guía rota y un `.py`. Los diálogos de abrir eligen de ahí (a veces un archivo del tipo equivocado o cancelan);
los de guardar, `salidas\` o la carpeta larga, a veces encima de algo ya guardado.

## Sin rastro

Cada semilla trabaja en `%TEMP%\unicomp-caos\<semilla>`: `UNICOMP_DATOS` (ajustes, autoguardado, informes, `caos.log`, la copia
del proyecto, el corpus y lo guardado), `TEMP`/`TMP`, la caché de compilación de arduino-cli (`ARDUINO_BUILD_CACHE_PATH`) y la
carpeta de trabajo; se borra al terminar. En el modo caos `SystemAccess.Sandbox` hace que el portapapeles sea uno propio y que lo
que se abriría (navegador, explorador, el informe, la guía de usuario) solo se anote; el micrófono del PC no se abre, el sonido
queda apagado y no se tocan la placa real por USB, los gestores de placas y bibliotecas (descargan), las actualizaciones ni la sala.
Sin red: `HTTP(S)_PROXY` a un puerto cerrado. `caos.ps1` compara antes y después `%LOCALAPPDATA%\Unicomp`, Documentos, Escritorio,
la caché de arduino-cli (`%LOCALAPPDATA%\arduino\sketches`), lo de Unicomp en `%TEMP%` y las claves de Unicomp en HKCU, y falla si
quedó algo (puede ser de otra tanda que corre a la vez: se revisa a mano).

## Reproducir una semilla

Repetir una semilla da las mismas elecciones y el mismo corpus, pero el estado depende del tiempo (cuadros, compilación, tareas
de fondo). Para reducir un fallo:

1. `build\caos.ps1 -Semillas N -Minutos M -SinPublicar` guarda en `-Resultados` el `caos.log`, `fallos\` y el minivolcado.
2. Se lee `caos.log` hasta el paso que cayó (`n<TAB>ETIQUETA<TAB>…`) y los anteriores que tocan lo mismo.
3. Se escribe la prueba con esa secuencia contra la lógica sin WinUI (`tests\Unicomp.App.Tests\Chaos\` y las del módulo que falló),
   se ve fallar, se arregla y la semilla queda anotada en la tabla de abajo.

## Lo que encontró

| Ronda | Semillas | Síntoma | Causa | Arreglo |
|---|---|---|---|---|
| 1 | 1 (1 min), 2 (3 min) | Abrir una guía o un montaje con el JSON cortado avisaba en inglés («Expected depth to be zero…», «Expected start of a property name…»; semilla 1, pasos 60 y 159) | Los avisos llevaban `ex.Message` de System.Text.Json tal cual (la app corre con globalización invariante) | `ErrorText.Of`: la causa en español por el tipo de la excepción (JSON con su línea, zip dañado, archivo o carpeta que no está, permisos, disco lleno, en uso…); lo que ya está en español se queda. En todos los `Notify` con un mensaje de excepción (`ErrorTextTests`) |
| 1 | todas | La compilación del caos dejaba `%LOCALAPPDATA%\Unicomp\cerrojos\*.cerrojo` y buscaba la imagen en `%LOCALAPPDATA%\arduino` aunque arduino-cli compilaba en `ARDUINO_BUILD_CACHE_PATH` | `ArduinoCli` fijaba la caché de arduino-cli y la carpeta de cerrojos en `%LOCALAPPDATA%` | `ArduinoCli.ArduinoCache` y `CompileLockFile` siguen a `ARDUINO_BUILD_CACHE_PATH`, como arduino-cli (`La_cache_y_los_cerrojos_siguen_a_ARDUINO_BUILD_CACHE_PATH`) |
| 1 | 1, 2, 11-13, 21-24 | Cerrar la ventana termina en 0xC000027B sin informe ni minivolcado, siempre, también con 0 pasos y sin proyecto | Al desmontar WinUI tras `Closed` (las marcas llegan a «ventana soltada» y «ventana cerrada», nunca a «Main termina»). No es la cadena de intercambio del 3D (soltarla antes no cambia nada) ni la ventana deshabilitada de fondo (habilitarla tampoco). La autoprueba, la medición y la captura salen con `Environment.Exit` y nunca pasan por ahí | **Abierto** (otra ronda: desmontaje de WinUI): el caos sale con `Environment.Exit` tras un `Closed` limpio; queda por ver si pasa con la ventana a la vista (no se lanza visible mientras se usa el equipo). Para reproducir: `Unicomp.exe --caos 5 0.0001` con `UNICOMP_DATOS` |
| 2 | 101-103 × 10 min (estación) | Hasta 21 `arduino-language-server` vivos a la vez (semilla 102), con sus `arduino-cli` | Ir y volver de micro o de placa mientras el servidor arrancaba: dos puestas en marcha con la misma clave y la segunda pisaba `_server` sin cerrar la primera | `LatestStart` cancela la puesta en marcha anterior y la que sobra se cierra (`Only_the_latest_start_stays_alive`, `Cambiar_de_placa_enseguida_cierra_el_servidor_anterior`) |
| 2 | 103 | «Algo falló»: `PhysicsException` «Lectura de poses no válida» en el reloj de la física (paso 559, tras Archivo › Cerrar con la física encendida) | Un mundo sin cuerpos pasaba un arreglo vacío, que llega a Jolt como puntero nulo | `PhysicsWorld.ReadPoses` no lee nada sin cuerpos (`Reading_the_poses_of_an_empty_world_reads_nothing`) |
| 2 | 101 | «No se pudo importar el malla» | El nombre del tipo iba tras «el» fijo | Cada tipo lleva su artículo |
| 2 | 101-103 | `HIJOS` en las tres: 33-56 procesos | Falso: `g++` y `cc1plus` de arduino-cli, uno por núcleo | El tope no cuenta los obreros del compilador |
| 2 | 102 | `CUELGUE` al abrir `enorme.unicomp` (1500 piezas; paso 943) | Leerlo y analizarlo tarda menos de 5 s fuera de la ventana: el resto es de la interfaz (mallas, catálogo y paneles con 1500 piezas en el hilo de la interfaz) | **Abierto** (otra ronda: rendimiento con montajes grandes). `build\caos.ps1 -Semillas 102 -Minutos 10` |
| 2 | 103 | `CUELGUE` en una ráfaga de 44 deshacer tras `part.livingHinge` (paso 680) | Cada deshacer regenera la pieza modelada en el hilo de la interfaz | **Abierto** (otra ronda: regenerar el CAD fuera del hilo o una sola vez al final de la ráfaga) |
| 2 | 101 | «No se pudo exportar a STEP: el kernel tuvo un fallo interno» (pasos 1134, 1238, 1413), justo tras lanzar FEM o el estudio de movimiento | No es la ruta (`Exporta_a_rutas_con_tildes_emojis_y_largas` pasa con tildes, emojis y más de 260): todo apunta al kernel usado a la vez por la exportación y el estudio | **Abierto** (otra ronda: acceso concurrente al kernel OCCT) |
| 3 | 101-103 × 10 min | `CUELGUE` antes del primer paso (semilla 101) | Del arnés: armar la estación esperaba el análisis en el hilo de la interfaz con el vigilante ya en marcha | El vigilante arranca después de preparar y la preparación espera con `await` |
| 3 | 103 | Al cerrar quedaron huérfanos `arduino-cli.exe` y su `conhost.exe` | Las órdenes de arduino-cli (compilar por la línea de órdenes, placas, bibliotecas, subir) no iban a ningún Job Object: una compilación en marcha seguía sola | `ArduinoCli.Job` con «matar al cerrar» para las tres formas de lanzarlo (`Lo_que_lanza_arduino_cli_muere_con_Unicomp`) |
| 3 | 102 | Cierre nativo 0xC000027B a mitad de la corrida (paso 987), sin informe | Tras abrir el menú «Editar» y una ráfaga de 11 Ctrl+Z con teclas y un clic en el 3D; misma familia que el de Rodaje (deshacer con un emergente abierto) | **Abierto** (otra ronda: WinUI). `build\caos.ps1 -Semillas 102 -Minutos 10` |
| 4 | 101-103 × 10 min | Las tres llegan a los 10 min y cierran limpias, sin un fallo dentro de la app; `caos.ps1` las da por malas por lo que queda en su `TEMP`: carpetas `arduino-language-serverNNN` (de cada servidor cerrado) y unas numéricas | arduino-language-server deja su carpeta de trabajo en `%TEMP%` y no la borra al cerrarlo | Cada servidor trabaja con su `TEMP` en una carpeta propia que se borra al cerrarlo (`Cerrar_el_servidor_no_deja_nada_en_TEMP`). Las numéricas son de arduino-cli matado a mitad (por el propio caos o por el Job Object al cerrar): **abierto**, menor |
| 2-4 | | `%LOCALAPPDATA%\Unicomp\cerrojos\*.cerrojo` nuevos en la comparación | De la otra tanda que compila a la vez (sus pruebas no llevan `ARDUINO_BUILD_CACHE_PATH`); el caos ya los deja en su carpeta | Se revisa a mano, como dice `caos.ps1` |
