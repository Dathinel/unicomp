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

Para leer un cuelgue o un cierre nativo hacen falta los símbolos: se publica el exe con sus PDB en otra carpeta
(`dotnet publish src\Unicomp.App -c Release -o dist\Unicomp-dbg`; `app.ps1` los borra) y se corre con
`build\caos.ps1 -Exe dist\Unicomp-dbg\Unicomp.exe`. El minivolcado del vigilante se lee con el `cdb.exe` del paquete WinDbg
(`cdb -z cuelgue-paso-N.dmp -c "~0s; kn 80; q"` con `_NT_SYMBOL_PATH` en esa carpeta). Un cierre 0xC000027B se ve corriendo
el exe dentro de `cdb` con `sxe -c "kn 40;g" 40080201`: la pila del «Windows Runtime Originate Error» es la de la excepción que
WinUI convirtió en cierre. Con el depurador puesto el vigilante no puede escribir su minivolcado (se queda esperando): para un
cuelgue, sin depurador; o se muestrea en vivo con `cdb -pv -p <pid> -c "~0s; kn 60; qd"`.

## Lo que encontró

| Ronda | Semillas | Síntoma | Causa | Arreglo |
|---|---|---|---|---|
| 1 | 1 (1 min), 2 (3 min) | Abrir una guía o un montaje con el JSON cortado avisaba en inglés («Expected depth to be zero…», «Expected start of a property name…»; semilla 1, pasos 60 y 159) | Los avisos llevaban `ex.Message` de System.Text.Json tal cual (la app corre con globalización invariante) | `ErrorText.Of`: la causa en español por el tipo de la excepción (JSON con su línea, zip dañado, archivo o carpeta que no está, permisos, disco lleno, en uso…); lo que ya está en español se queda. En todos los `Notify` con un mensaje de excepción (`ErrorTextTests`) |
| 1 | todas | La compilación del caos dejaba `%LOCALAPPDATA%\Unicomp\cerrojos\*.cerrojo` y buscaba la imagen en `%LOCALAPPDATA%\arduino` aunque arduino-cli compilaba en `ARDUINO_BUILD_CACHE_PATH` | `ArduinoCli` fijaba la caché de arduino-cli y la carpeta de cerrojos en `%LOCALAPPDATA%` | `ArduinoCli.ArduinoCache` y `CompileLockFile` siguen a `ARDUINO_BUILD_CACHE_PATH`, como arduino-cli (`La_cache_y_los_cerrojos_siguen_a_ARDUINO_BUILD_CACHE_PATH`) |
| 1 | 1, 2, 11-13, 21-24 | Cerrar la ventana termina en 0xC000027B sin informe ni minivolcado, siempre, también con 0 pasos y sin proyecto | Al desmontar WinUI tras `Closed` (las marcas llegan a «ventana soltada» y «ventana cerrada», nunca a «Main termina»). No es la cadena de intercambio del 3D (soltarla antes no cambia nada) ni la ventana deshabilitada de fondo (habilitarla tampoco). La autoprueba, la medición y la captura salen con `Environment.Exit` y nunca pasan por ahí | Ronda 5 (abajo) |
| 2 | 101-103 × 10 min (estación) | Hasta 21 `arduino-language-server` vivos a la vez (semilla 102), con sus `arduino-cli` | Ir y volver de micro o de placa mientras el servidor arrancaba: dos puestas en marcha con la misma clave y la segunda pisaba `_server` sin cerrar la primera | `LatestStart` cancela la puesta en marcha anterior y la que sobra se cierra (`Only_the_latest_start_stays_alive`, `Cambiar_de_placa_enseguida_cierra_el_servidor_anterior`) |
| 2 | 103 | «Algo falló»: `PhysicsException` «Lectura de poses no válida» en el reloj de la física (paso 559, tras Archivo › Cerrar con la física encendida) | Un mundo sin cuerpos pasaba un arreglo vacío, que llega a Jolt como puntero nulo | `PhysicsWorld.ReadPoses` no lee nada sin cuerpos (`Reading_the_poses_of_an_empty_world_reads_nothing`) |
| 2 | 101 | «No se pudo importar el malla» | El nombre del tipo iba tras «el» fijo | Cada tipo lleva su artículo |
| 2 | 101-103 | `HIJOS` en las tres: 33-56 procesos | Falso: `g++` y `cc1plus` de arduino-cli, uno por núcleo | El tope no cuenta los obreros del compilador |
| 2 | 102 | `CUELGUE` al abrir `enorme.unicomp` (1500 piezas; paso 943) | Leerlo y analizarlo tarda menos de 5 s fuera de la ventana: el resto es de la interfaz (mallas, catálogo y paneles con 1500 piezas en el hilo de la interfaz) | Ronda 5 (abajo) |
| 2 | 103 | `CUELGUE` en una ráfaga de 44 deshacer tras `part.livingHinge` (paso 680) | Cada deshacer regenera la pieza modelada en el hilo de la interfaz | Ronda 5 (abajo) |
| 2 | 101 | «No se pudo exportar a STEP: el kernel tuvo un fallo interno» (pasos 1134, 1238, 1413), justo tras lanzar FEM o el estudio de movimiento | No es la ruta (`Exporta_a_rutas_con_tildes_emojis_y_largas` pasa con tildes, emojis y más de 260): todo apunta al kernel usado a la vez por la exportación y el estudio | Ronda 5 (abajo) |
| 3 | 101-103 × 10 min | `CUELGUE` antes del primer paso (semilla 101) | Del arnés: armar la estación esperaba el análisis en el hilo de la interfaz con el vigilante ya en marcha | El vigilante arranca después de preparar y la preparación espera con `await` |
| 3 | 103 | Al cerrar quedaron huérfanos `arduino-cli.exe` y su `conhost.exe` | Las órdenes de arduino-cli (compilar por la línea de órdenes, placas, bibliotecas, subir) no iban a ningún Job Object: una compilación en marcha seguía sola | `ArduinoCli.Job` con «matar al cerrar» para las tres formas de lanzarlo (`Lo_que_lanza_arduino_cli_muere_con_Unicomp`) |
| 3 | 102 | Cierre nativo 0xC000027B a mitad de la corrida (paso 987), sin informe | Tras abrir el menú «Editar» y una ráfaga de 11 Ctrl+Z con teclas y un clic en el 3D; misma familia que el de Rodaje (deshacer con un emergente abierto) | Ronda 5 (abajo) |
| 4 | 101-103 × 10 min | Las tres llegan a los 10 min y cierran limpias, sin un fallo dentro de la app; `caos.ps1` las da por malas por lo que queda en su `TEMP`: carpetas `arduino-language-serverNNN` (de cada servidor cerrado) y unas numéricas | arduino-language-server deja su carpeta de trabajo en `%TEMP%` y no la borra al cerrarlo | Cada servidor trabaja con su `TEMP` en una carpeta propia que se borra al cerrarlo (`Cerrar_el_servidor_no_deja_nada_en_TEMP`). Las numéricas, de arduino-cli matado a mitad: ronda 5 (abajo) |
| 2-4 | | `%LOCALAPPDATA%\Unicomp\cerrojos\*.cerrojo` nuevos en la comparación | De la otra tanda que compila a la vez (sus pruebas no llevan `ARDUINO_BUILD_CACHE_PATH`); el caos ya los deja en su carpeta | Se revisa a mano, como dice `caos.ps1` |
| 5 | 0 pasos, 21, 22, 11 | **Cerrar terminaba siempre en 0xC000027B** (el de la ronda 1) | Con `cdb`: tras `Closed`, el temporizador del osciloscopio (cada 100 ms) seguía dando tics y ponía un texto ya desmontado; el E_UNEXPECTED salía del tic de un `DispatcherQueueTimer`, que no pasa por `Application.UnhandledException`, y WinUI lo convierte en cierre | Todos los temporizadores se crean por `UiTimers`, que los para en `Closed` (también los `DispatcherTimer` de la física y el estudio) y lleva lo que lance un tic al informe de fallos (`UiTimers.Guarded`). `--caos 5 0.0001` y las semillas 21, 22 y 11 cierran con 0 y llegan a «Main termina»; el caos ya no sale con `Environment.Exit` |
| 5 | 102 | 0xC000027B a mitad, con el menú Editar abierto y Ctrl+Z en ráfaga | La misma familia: una excepción que sale de lo puesto en la cola (`TryEnqueue`) también cierra la app sin informe | Todo `TryEnqueue` pasa por `UiTimers.Guard`: lo que lance va al informe de fallos y el caos lo cuenta como `INESPERADO`, con su pila |
| 5 | 102, 31, 32 (`enorme.unicomp`) | Abrir 1500 piezas: 114 s sin atender | Con `cdb -pv`: `NetBuilder.PinsOf` tiraba su índice por cada pin nuevo (la tabla de conexiones era cuadrática); 2 MB de notas en un cuadro de texto; la tabla armaba una celda por fila; seleccionar con un rectángulo rehacía las redes del esquema por símbolo | El pin nuevo entra en el índice (`Preguntar_por_miles_de_pines_sueltos_es_lineal`: 33 s → ms); notas de más de 100 000 caracteres se dicen y no se editan (`Las_notas_enormes_no_van_al_cuadro_de_texto`); la tabla virtualiza y se rehace una vez en baja prioridad; `Seleccionar_con_un_rectangulo_entre_cientos_de_simbolos_es_lineal`. Abrir: 114 s → 0,5 s |
| 5 | 31, 32 | Con 1500 piezas aún se cuelgan «Ordenar el esquema» (`edit.arrange`) y colocar otra pieza (maquetar paneles) | Cálculo de disposición y maquetado de WinUI con miles de elementos | **Abierto** (otra ronda: montajes de más de 1000 piezas). `build\caos.ps1 -Exe dist\Unicomp-dbg\Unicomp.exe -Semillas 31,32 -Minutos 3 -Proyecto <enorme.unicomp del corpus>` |
| 5 | 101, 103 | `CUELGUE` en ráfagas de deshacer (con la bisagra viva o la tabla de conexiones) | Del arnés: las 40 deshacer iban seguidas en un solo turno de la cola, cosa que nadie teclea; la regeneración de la pieza ya iba en segundo plano | Las ráfagas van al ritmo de la repetición del teclado (0-33 ms entre una y otra) y la tabla de conexiones se rehace una vez por ráfaga |
| 5 | 101 | STEP con «el kernel tuvo un fallo interno» tras FEA o el estudio de movimiento | No se reprodujo fuera de la app: `El_kernel_atiende_de_uno_en_uno_aunque_lo_llamen_varios_hilos` (siete hilos sobre la misma forma) pasa con y sin el arreglo | Todas las llamadas al kernel OCCT, de cualquier hilo, van por un único turno (`OcctNative.Gate`; el error de la DLL es por hilo); la prueba queda de guarda |
| 5 | 101-103, 11, 21, 22 | Carpetas `unicomp-lsp-…` y numeradas en TEMP al cerrar o al matar arduino-cli | Los servidores de lenguaje y arduino-cli seguían vivos al salir y no borraban su carpeta | arduino-cli, su daemon y cada servidor de lenguaje trabajan con un TEMP propio (`ProcessTemp`) que se borra al acabar; al cerrar se matan los que queden y se borran (`Lo_que_arduino_cli_deja_en_TEMP_se_borra_al_terminar`) |
| 5 | 101-103 × 10 min (estación, sin `Environment.Exit`) | Pasada de cierre de la ronda: 102 llega a los 10 min y cierra con 0 (solo dejó `unicomp-atajos.html` en TEMP); 103 también, con un `DESHACER` por el esquema ordenado solo; 101 se cuelga en un Ctrl+Z suelto con la simulación en marcha (paso 753, «2 de 23») | Hoja de atajos en TEMP; el esquema derivado; el Ctrl+Z, sin pila (el exe publicado no lleva PDB) | La hoja va a la carpeta de datos; el esquema que ordena la app sola no cuenta (`El_esquema_ordenado_solo_no_cuenta_al_deshacerlo_todo`); el Ctrl+Z, leído con el exe con símbolos (semilla 101, paso 365, `ATASCADO`): la interfaz esperaba el candado de la simulación, que un tramo de la marcha tenía decenas de segundos con un paso del integrador diminuto (un valor absurdo en Preferencias); el tramo tiene tope de 50 ms de pared (`Un_tramo_de_la_marcha_suelta_el_candado_a_tiempo_aunque_el_paso_sea_diminuto`) |
