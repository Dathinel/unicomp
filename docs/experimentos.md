# Experimentos de la fase 0

## 1. Exportar a GLB desde Blender (31-oct): funciona

`blender -b --python exportar.py -- <blend> <glb>` con `export_extras=True` (Blender 5.1, exportador glTF incluido, usado como herramienta).

| Componente | Nodos | Mallas | Materiales | Texturas | Peso |
|---|---|---|---|---|---|
| `FC-51` | 50 | 45 | 15 | 2 (serigrafía) | 151 KB |
| `Resistencia_axial` (12 variantes en el archivo) | 120 | 84 | 10 | 0 | 1,2 MB |

- Los `Empties` `pin_*` llegan como nodos con `extras` `{pin, tipo, dir}` y su `translation` en metros: `pin_OUT` del FC-51 en (0,0232, 0,0029, 0,0025), `tipo` macho, `dir` +x. Los `<Nombre>_Origen` también llegan.
- **Ojo con los ejes:** el GLB sale con y arriba (`export_yup`), pero `dir` en `extras` sigue en el marco de Blender (z arriba). La app convierte `dir` con (x, y, z) → (x, z, −y), igual que ya hace `importar_pieza.py` al revés.
- Las variantes (`Resistencia_220`, `_330`, …) se exportan todas juntas con nombres `pin_1.001`, `pin_1.002`…: el exportador por lote debe exportar **una colección por GLB** (ocultar las demás o `use_active_collection`), no el archivo entero.
- Las mallas repetidas no se instancian (84 mallas para 12 resistencias iguales): conviene exportar una variante y aplicar el color por material, o decimar; la `Protoboard_830` (891 objetos) necesita instancias sí o sí.

Decisión: la ruta de datos es GLB + `extras`, con un script bpy por lote que exporte por colección y genere `catalogo.json` (pines con `dir` ya convertido, alias, interno, valor eléctrico y límites desde `ajustes.json` y a mano).

### Ampliación (31-oct): exportador por lote (`build/exportar-biblioteca.py`) y lector GLB propio

Corrido entero sobre las 7 categorías electrónicas (sin `mecanica`), Blender 5.1.2:

| Cifra | Valor |
|---|---|
| Componentes (una colección = un GLB) | **131** (69 básicos, 19 sensores, 12 alimentación, 10 actuadores, 10 drivers, 7 módulos, 4 micros), 1.067 pines |
| Peso total | **16,5 MB** de GLB + 304 KB de `catalogo.json`; mediana 80 KB por componente |
| Tiempo | **9 s** todo el lote (abrir cada `.blend`, exportar, catálogo) |
| Más pesados | Motor_TT_1-48 662 KB, Placa_drivers_A4988x2 536 KB, Webcam_1080p_anillo 533 KB, LCD_1602_I2C 503 KB, Motor_DC_JGA25-370_encoder 453 KB, LCD_1602 388 KB, Placa_GVS_38P 357 KB, Electrolitico_1000uF 333 KB, Protoboard_830 332 KB |

- `Protoboard_830` (891 objetos): los 830 huecos ya son duplicados enlazados y el exportador los comparte solo (830 nodos → 1 malla de 48 vértices). Lo que pesaba eran los **rótulos** (54 textos a resolución de curva 12, 700 vértices por número): 963 KB con todo → 764 KB sin UV (no usa texturas) → **332 KB** con los textos a resolución 3; de eso 158 KB es el JSON de los 891 nodos.
- `export_apply=True` rompe las instancias (cada objeto evaluado es una malla distinta): se exporta sin aplicar modificadores.
- Las resistencias bajan de 1,2 MB (archivo entero, 12 variantes juntas) a 76 KB cada una.
- `catalogo.json`: 59 componentes con descripción `[inferido]`, 19 pines con `alias`, 32 `interno` (los A4988 enchufados en `Placa_drivers_A4988x2`); ningún pin quedó con `dir` inferido. Formato en `biblioteca.md`.
- Lector GLB propio (`Unicomp.Core/Geometry/GlbReader.cs`, ~200 líneas, JSON con generador de fuente, sin reflexión): nodos con TRS y `extras`, mallas con POSITION/NORMAL/TEXCOORD_0 e índices (8/16/32 bits, con `byteStride`), materiales PBR. Pruebas contra `FC-51.glb` y `Resistencia_330.glb` (copias en `tests/Unicomp.Core.Tests/Datos`): 50 nodos, 45 mallas, 15 materiales, `pin_OUT` con `extras` {pin, tipo, dir} en (0,0232, 0,0029, 0,0025). No lee imágenes ni animaciones.

## 2. WinUI 3 + TerraFX + AOT con un cubo (31-oct): funciona, 4,4 MB de exe

`src/Unicomp.App` (rama `app-cubo`): WinUI 3 sin empaquetar (Windows App SDK por componentes, los mismos paquetes y versiones que Rodaje), `PublishAot=true`, un `SwapChainPanel` con Direct3D 11 por TerraFX (dispositivo, cadena de composición flip model con `ISwapChainPanelNative` por tabla virtual, `D3DCompile` en ejecución) y un cubo con luz que se orbita con el ratón; la cámara (`OrbitCamera`) vive en `Unicomp.Core/Geometry` con pruebas de matrices.

| Cifra | Valor |
|---|---|
| `Unicomp.exe` (código nativo, sin `Unicomp.dll`) | **4,4 MB** (5,5 MB con el visor de GLB y el catálogo) |
| Carpeta `dist\Unicomp` completa (Windows App SDK autocontenido) | 61,4 MB en 236 archivos |
| Advertencias de recorte y AOT | 0 (`CsWinRTAotWarningLevel` 2, `-warnaserror`) |
| Publicación (`Unicomp.bat -SoloPublicar`) | unos minutos, con el enlazador de VS Build Tools |

- El exe propio pesa poco: lo gordo es el runtime de WinUI (`Microsoft.ui.xaml.dll` 15 MB, `Controls` 7 MB) y trae cosas que no se usan (`WebView2Loader`, `WinUIEdit`, `PushNotifications`); recortarlas es trabajo para la distribución, no para el experimento.
- Solo se pinta cuando cambia la cámara o el tamaño (bandera en `CompositionTarget.Rendering`); el cubo quieto no gasta GPU.
- Sin probar con ratón todavía (no había nadie en el PC): lo que hay que mirar es que el cubo se vea iluminado, que arrastrar con el izquierdo orbite, la rueda acerque y el derecho o el central desplacen, y que el tema siga al del sistema.

Decisión: el stack queda confirmado (WinUI 3 + TerraFX + Native AOT). El código GPU es propio y mínimo; cuando Daniel apruebe `Rodaje.Gpu`, se cambia por el paquete.
## 3. MNA de divisor y LED (31-oct): funciona, motor propio confirmado

`src/Unicomp.Core/Simulation` (~1.090 líneas, 11 archivos): análisis nodal modificado con Newton-Raphson, LU densa con pivoteo (`DenseLu`), Euler hacia atrás o trapezoidal, y modelos R/C/L, fuentes DC/seno/pulso y controladas, diodo/LED, BJT, MOSFET nivel 1, interruptor, potenciómetro, fusible, relé, motor DC y sondas. Sin ngspice ni SpiceSharp.

| Prueba (`SimulationTests`) | Resultado |
|---|---|
| Divisor 10 V con 2 × 1 kΩ | 5,000 V en el nudo, 5 mA y 25 mW en R1 (a 6 y 9 decimales) |
| LED (Vf 1,8 V) con 330 Ω a 5 V | ≈10 mA; el mismo montaje desde el `Circuit` da 10,23 mA en la autoprueba |
| RC y RL | 63 % en τ con los dos integradores |
| Puente de diodos, seguidor de emisor, astable con 2 BJT, óhmetro/amperímetro, potenciómetro y fusible, MOSFET, relé con motor | pasan (9 pruebas) |
| 200 nodos, 10.000 pasos | prueba de rendimiento con `UNICOMP_PRUEBAS_LARGAS` |

Decisión: el motor queda confirmado (D-002). Límite conocido: en astables con BJT Newton no converge en algunos subpasos (se acepta).

## 4. Dependencia de FFmpeg en el código GPU de Rodaje (31-oct): extracto viable con un corte

- `Rodaje.Media/Gpu/GpuDevice.cs` (518 líneas): solo ~10 líneas tocan FFmpeg (el contexto D3D11VA para decodificar por hardware, `_hardwareDevice`, creado si `videoSupport`). El resto es D3D11 puro por TerraFX. Sacarlo a `Rodaje.Gpu` exige mover esa parte a una extensión en `Rodaje.Media` (`GpuDevice.CreateHardwareContext`), cambio pequeño.
- `CompositionSwapChain.cs` (308 líneas), `ShaderCompiler.cs` (60), `ShaderCache.cs` (160): sin FFmpeg.
- `TitleRasterizer` (4 archivos, ~1.960 líneas): 1 mención de FFmpeg en `.Text.cs`; depende de `Rodaje.Render` entero (fuentes, estilos). Para Unicomp basta un rasterizador de etiquetas mucho más simple: no se extrae.

Decisión: el paquete compartido sería `Rodaje.Gpu` con `GpuDevice` (sin la parte D3D11VA), `CompositionSwapChain`, `ShaderCompiler` y `ShaderCache`, ~1.000 líneas, y Rodaje lo consume. Queda para cuando Daniel apruebe el plan (regla de código compartido).

## 5. Cifras de partida de la fase 4 (1-nov): 20 piezas y 30 cables en la RTX 3050

Tarea 0.2 de `diseno.md` §5. Montaje generado por código: fuente de 12 V, `Pulsador_6x6` cruzando el canal (girado 90° desde e32) y nueve ramas de `Resistencia_1k` + `LED_5mm_Rojo` en paralelo sobre la `Protoboard_830` (20 piezas, 30 cables, 39.178 triángulos). Dos fuentes: el exe publicado (`Unicomp.bat -Medir` → `dist\medir.txt`, Native AOT, NVIDIA GeForce RTX 3050 Laptop GPU, lienzo 924×645) y `BenchmarkTests` del Core (`-c Release`, 1000 repeticiones con `Stopwatch`; las cifras salen con `--logger "console;verbosity=detailed"`). Dos corridas del exe dieron lo mismo a ±5 %.

| Cifra | Valor | Presupuesto (0.2) | Estado |
|---|---|---|---|
| fps orbitando 5 s sin vsync, 20 piezas y 30 cables | **8.877 fps** (0,11 ms por cuadro; pintar en CPU 0,01 ms) | ≥ 60 | holgado ×150 |
| fps igual, simulando con la animación de corriente | **236 fps** (4,2 ms de CPU por cuadro: `RebuildFlowMesh` rehace y sube la malla de puntos cada cuadro) | ≥ 60 | holgado ×4 |
| Tiempo hasta el primer cuadro (protoboard vacía) | **847 ms** desde que arranca el proceso (322 ms desde el constructor de la ventana: 525 ms son WinUI antes de la ventana) | ≤ 1 s | dentro, al 85 % |
| `dist\Unicomp` | **66,9 MB en 236 archivos**, exe 9,9 MB (+ `dist\biblioteca` 17,0 MB aparte) | ≤ 80 MB | dentro |
| Alternar el pulsador por el camino de la app (`SetClosed` → deshacer → reconciliar → avisos → `Live.Set` → paso) | **12,8 ms** (exe AOT; 19 ms en la prueba del Core) | — | ver C3 |
| …de eso, rearmar el MNA (`Live.Set` + primer paso) | **0,06 ms** (0,12 ms en el Core: `CircuitAnalysis.Simulation` + `Rebuild` + LU) | — | despreciable |
| Un paso de 0,1 ms simulados, simulador armado | 0,005 ms (0,013 ms en el Core) | tiempo real | holgado ×20 |
| Una edición 3D (`AddComponent`/`Connect3D` con deshacer) | **7,2 ms** de media al montar las 50 (7,05 ms un `Connect3D` con las 20 piezas ya puestas) | < 16 ms | dentro, crece con las piezas |
| `GuideProgress` (`GuideRunner.Evaluate`) por edición | **0,44 ms** (0,4-0,7 ms según carga) | — | despreciable |
| `NearestHole` | **37 µs** por llamada; cada edición la llama unas 120-200 veces (`PinHoles` de todas las patas en cada pasada de `AutoPlace3D.Nets`, `Fill` y los avisos) | — | es el grueso de la edición |
| `AutoPlace3D.Nets` / avisos con `Layout3D` / JSON del montaje ida y vuelta (deshacer) | 1,5 ms / 1,7 ms / 0,4 ms | — | — |
| Avisos sin `Layout3D` | 0,09 ms | — | despreciable |
| 131 GLB leídos y subidos a la GPU (477.762 triángulos) | **108 ms** con los archivos en caché de disco | — | ver B2 |
| `NearestHole` tras B0 (1-nov): columna por redondeo al paso y sus dos vecinas en las 14 filas (≤ 42 candidatos; hueco y distancia idénticos a recorrer los 830, prueba con 1000 puntos por protoboard) | **0,14 µs** por llamada en Release (antes 37: ×250; en Debug 2,1 frente a 123 µs); `PinHoles` de las 20 piezas 16 µs y `Fill` 0,1 ms, así que no hace falta caché. Exe AOT, mismo día con B1-B5 unidas: **edición 3D 7,59 → 0,65-0,67 ms** (×11) y alternar el pulsador 17,2 → 1,9 ms (dos corridas) | ≤ 2 ms por edición | dentro |
| Tras B′ (1-nov, verificador): edición 1,48 ms (0,65 tras B0; B8 ruta con cajas y B10 `Fill` idempotente), pulsador 2,50 ms, rearmar MNA 0,07 ms, 4.503 fps orbitando y 143 con animación de corriente (`RebuildFlowMesh` 6,9 ms por cuadro tras B8), primer cuadro 706 ms, mallas 313 ms con caché fría; presupuestos cumplidos | ≤ 2 ms por edición, ≥ 60 fps, ≤ 1 s | dentro |

| Cifra | Valor | Presupuesto | Estado |
|---|---|---|---|
| Edición 3D tras RB (1-nov): Core Debug, catálogo real de pruebas, 20 piezas y 30 cables, rejilla a medio paso | Montar por `CircuitViews` (`AddComponent`/`Connect3D`, historial y `Reconcile`/`Fill` incluidos): **3,29 y 3,73 → 1,81 y 1,70 ms por edición**. Mover una pieza con `Place3D` sobre las 20 piezas y 30 cables: **2,48 y 2,00 → 2,75 y 2,72 ms**. **(exe AOT, `--medir`, dos corridas del 1-nov: 0,76 y 1,51 ms por edición; pulsador 3,57 y 2,86 ms; 5.139/5.054 fps y 163/156 con animación)** | ≤ 2 ms en el exe; margen de regresión del Core: 20 ms en ambas medidas | Core en verde; exe AOT y capturas del esquema pendientes de Claude |

| C1 (1-nov): avisos y `GuideProgress` fuera del hilo que edita (`EditorSession.Analysis`, un `Task` sobre `CircuitViews.Snapshot`) y `NetBuilder.PinsOf` indexado por red | Core Debug, 20 piezas y 30 cables (`BenchmarkTests.Coste_de_editar_y_alternar_el_pulsador_con_20_piezas_en_la_protoboard`): `Connect3D` + `ViewsChanged` en el hilo del editor **5,2 ms** frente a **9,4 ms** esperando además los avisos y la guía (la diferencia, 4 ms de Debug, es lo que el hilo ya no paga); avisos con `Layout3D` 1,7 → **0,92 ms** y `AutoPlace3D.Nets` 0,31 ms. Exe AOT, `--medir`, dos corridas: **edición 0,87 y 0,94 ms** (≤ 2), pulsador 3,02 y 3,28 ms, 4.813/4.957 fps y 159/156 con animación, primer cuadro 746 ms, mallas 320 ms | ≤ 2 ms por edición en el exe | dentro; el `--medir` no separa el hilo del Task, la separación la demuestra el benchmark del Core |

La fila «tras RB» usa `BenchmarkTests.Coste_de_edicion_3D_completa_con_20_piezas_y_30_cables`: fuente de siete pines, pulsador y nueve ramas de resistencia de 330 Ω + LED del catálogo de pruebas (el exe usa 1 kΩ). Se ejecutó `build\probar.ps1 -Filtro Benchmark` antes y después; las dos cifras de cada versión se recogieron en ejecuciones separadas de esa misma prueba con `build\dotnet-local.cmd test tests\Unicomp.Core.Tests\Unicomp.Core.Tests.csproj --no-build -c Debug --filter Coste_de_edicion_3D_completa --logger "console;verbosity=detailed"`, con `UNICOMP_ENTORNO` apuntando al entorno compartido. Cada corrida calienta 150 ms y mide diez montajes de 50 ediciones (media por edición) y cien movimientos entre c1 y d1 con la escena completa; no incluye abrir ni pintar la ventana. El montaje baja al diferir el trazado hasta consultar `Views.Schematic` o guardar; los símbolos se siguen colocando en cada `Fill`, y las rutas ya existentes se conservan. El movimiento medido conserva la conectividad, no necesitaba Dijkstra y no mejora en estas corridas de Debug. Estas cifras del Core no certifican el presupuesto del exe: faltan sus dos corridas de `--medir` y la autoprueba con `autoprueba-esquema-solapado/ordenado.png`.

### Conclusiones

- **C3: no hace falta re-stamping.** Rearmar el simulador cuesta 0,06 ms; lo que cuesta alternar el pulsador (12,8 ms) es el camino de edición (instantánea JSON para deshacer, `Reconcile` con sus pasadas de `AutoPlace3D` y los avisos), no el MNA. `Stamper` se queda como está. Para el pulsador mantenido y el potenciómetro por rueda (muchos eventos por segundo) lo que conviene es que la interacción en vivo no pase por `CircuitViews.Edit`: cambiar el valor directamente en `Live` (o en el elemento del simulador) y dejar un solo paso de deshacer al soltar. Con eso cada cambio cuesta lo que un rearmado, 0,06 ms.
- **B2: entra de sobra.** Las 131 mallas se cargan en 108 ms (0,8 ms por pieza) y un cuadro entero con 20 piezas tarda 0,1 ms de GPU, así que 131 miniaturas de 64×64 con lectura a CPU (`Map` sincroniza la GPU, del orden de 0,2-1 ms cada una) rondan los 0,3 s incluso seguidas; por lotes de 10 entre cuadros son unos 10 ms por cuadro y los 30 fps no peligran. La caché PNG por hash sigue valiendo para el disco frío (17 MB de GLB), no para el presupuesto de 2 s.
- **Lo que sí hay que vigilar: el coste por edición.** 7-19 ms con 20 piezas, lineal con el número de patas, porque cada pasada de `PinHoles` recorre los 830 huecos por pata (`Breadboard.NearestHole`) y una edición hace 4-6 pasadas. Con 40 piezas se pasa de un cuadro. El arreglo es corto y previo a C1 (que quería sacar avisos y `GuideProgress` del hilo de UI: no hace falta, pesan 1,7 y 0,4 ms): `NearestHole` en O(1) invirtiendo `Position` (columna y fila por redondeo al paso) o `PinHoles` cacheado por colocación. Entra como tarea de la ronda 0. **Hecho en B0** (fila al pie de la tabla): lo que queda de cada edición son las instantáneas JSON de deshacer y, en los avisos, `NetBuilder.PinsOf` por cable (`pendientes.md`).
- **`GuideProgress`** se reevalúa en cada acceso al getter (`GuideMarkers` lo llama en cada repintado): 0,4 ms no se notan, así que el «incremental» de C2 se reduce a cachearlo por `ElectricalVersion`.
- **Hallazgo para C2:** `guias\led-con-pulsador.json` dice «pata 1 en j10 (la 2 queda en e10)», pero las patas 1-2 del `Pulsador_6x6` real van a 4,5 mm (dos pasos), no cruzan el canal: desde j la 2 cae en el riel `top-` y la 4 fuera de la protoboard (el primer intento de este montaje dio 0 LED encendidos por eso). La colocación correcta es girado 90° a caballo del canal (1/3 a un lado, 2/4 al otro). `GuideValidator` debe detectarlo y la guía corregirse.

Presupuestos fijados: ≥ 60 fps (hoy 236 con animación), `dist\Unicomp` ≤ 80 MB (hoy 66,9), primer cuadro ≤ 1 s (hoy 0,85: D5 mide el splash contra esta cifra) y, nuevo, **≤ 2 ms por edición con 20 piezas** una vez arreglado `NearestHole` (hoy 0,67 tras B0).

## 6. Render fuera de pantalla (1-nov): 2 ms a 64×64, 8 ms a 1080p

Tarea A7 de `diseno.md` §5. `SceneRenderer.RenderToTexture(ancho, alto, cámara, escena)` crea una textura B8G8R8A8 con su búfer de profundidad, la limpia a (0, 0, 0, 0), pinta lo mismo que el cuadro de pantalla (las mallas escriben alfa 1 sin fundido; los rótulos se funden premultiplicados) y la lee a CPU por una textura de staging (`Map` espera a la GPU). El PNG lo escribe el codificador WIC que ya usaba la app (`BitmapAlphaMode.Premultiplied`). Medido en el exe AOT por `Unicomp.bat -Autoprueba` (`dist\autoprueba.txt`), NVIDIA GeForce RTX 3050 Laptop GPU, escena de la autoprueba (3 piezas, 5 cables, 38.758 triángulos, rótulos del multímetro).

| Cifra | Valor |
|---|---|
| Render 64×64 con lectura a CPU (media de 10 seguidos; textura, profundidad y staging se crean en cada llamada) | **2,06 ms** |
| Render 1920×1080 con lectura a CPU | **7,9 ms** |
| Codificar el PNG de 1920×1080 con alfa | 45 ms |
| Comprobación | las cuatro esquinas con alfa 0 y algún píxel opaco en el BGRA de los dos tamaños y en el PNG de 1080p decodificado; la imagen queda en `dist\autoprueba-alfa.png` |

- **Exportar PNG y Ctrl+C** (vista 3D al portapapeles) usan este camino al tamaño del lienzo: 8 + 45 ms a 1080p, no se nota. Hasta D4 el fondo transparente no es opcional.
- **B2:** 131 miniaturas de 64×64 seguidas rondan los 0,27 s; por lotes de 5 entre cuadros son unos 10 ms por cuadro (dentro de los 30 fps que pide B2) y 27 cuadros, medio segundo. De los 2 ms, la GPU pinta en 0,1 (§5): el resto es crear los tres recursos y el `Map`; si B2 lo necesitara, bastaría con reutilizar textura y staging entre llamadas del mismo tamaño (sin medir).

## 7. Miniaturas del catálogo (1-nov): 131 PNG en 0,65-0,74 s sin bajar de 56 fps, 40 ms en caliente

Tarea B2 de `diseno.md` §5. `Services/Thumbnails/ThumbnailCache` (sin WinUI, con pruebas) guarda `miniaturas\<id>-<hash>.png` bajo `AppDataPaths.Root`, con el hash (SHA-256, 16 hex) del contenido del GLB: un GLB regenerado da otra ruta y la vieja se borra; `Invalidate(glb)` fuerza releer el hash aunque tamaño y fecha no cambien. `Views/Canvas/Thumbnails` (WinUI) pinta cada pieza sola con `Assembly3DView.RenderComponent` (cámara en tres cuartos, `OrbitCamera.Frame` sobre `ComponentDefinition.Bounds`, `RenderToTexture` a 64×64 con fondo transparente, A7) en lotes de 10 ms por tic de `CompositionTarget.Rendering`, codifica el PNG con WIC y devuelve un `BitmapImage` por `Uri` (XAML decodifica cuando un `Image` lo muestra). `EditorServices.Thumbnails.GetOrRender(definición)` → `Task<ImageSource?>`. Medido en el exe AOT por `Unicomp.bat -Autoprueba` (`dist\autoprueba.txt`, dos corridas), NVIDIA GeForce RTX 3050 Laptop GPU, las 131 piezas del catálogo pedidas a la vez.

| Cifra | Valor | Criterio (B2) |
|---|---|---|
| En frío (caché borrada): 131 PNG, con leer y subir las 131 mallas (108 ms, §5) | **647 y 743 ms** | < 2 s |
| Hueco más largo entre dos tics de `CompositionTarget.Rendering` mientras tanto | **14,6 y 18,0 ms** (69 y 56 fps mín.) | ≥ 30 fps |
| En caliente (servicio nuevo sobre los PNG ya hechos: hash de los 131 GLB, 17 MB, y `BitmapImage` por ruta) | **39 y 41 ms**, 0 pintadas | < 50 ms |
| Caché en disco | 131 PNG, 138 KB en total (0,6-2,5 KB cada uno) | |
| Comprobación | la miniatura del LED tiene las cuatro esquinas con alfa 0 y píxeles opacos tras decodificar el PNG; las 131 vuelven como `ImageSource` en frío y en caliente | |

- En caliente, casi todo es el hash de los GLB (17 MB): si en el equipo de Intel integrada pasara de 50 ms, bastaría con fiarse de tamaño y fecha (ya se memorizan por sesión) y hashear solo lo que cambió.
- La invalidación con un archivo temporal está en `ThumbnailCacheTests` (GLB reescrito → PNG nuevo y el viejo borrado; mismo tamaño y fecha → solo con `Invalidate`).
- Sin vista todavía: B1 pedirá las miniaturas por celda; mientras no está hecha no hay avance en el InfoBar (`LongActionStatus`), porque el lote entero dura menos de un segundo.

## 8. Portada de arranque y presupuesto (6-nov): armazón a los 41 ms, primer cuadro 0,73 s, dist 71,3 MB

Tarea D5 de `diseno.md` §4. `Program.Main` propio (`DISABLE_XAML_GENERATED_MAIN`) carga los ajustes y levanta `StartupSplash`: una ventana Win32+GDI oscura con los paneles dibujados en su sitio (catálogo, lienzo, panel derecho y banco con los anchos guardados) y el icono en el centro del lienzo — la adaptación de `Rodaje.App/Shell/StartupSplash.cs`. Después inicializa `ComWrappers`, pone el `DispatcherQueueSynchronizationContext` y arranca WinUI con `Application.Start`. `MainWindow` se coloca sobre el armazón con `MoveAndResize`, queda oculta para DWM (`DwmSetWindowAttribute` cloak) hasta el primer `Assembly3DView.Painted` y entonces se muestra y el armazón se cierra; un temporizador de 3 s la muestra igual si el lienzo nunca pintara. `Diagnostics/Metrics` anota cada hito desde el arranque del proceso y `--medir` los vuelca al final de `dist\medir.txt`. Medido en el exe AOT (`build\app.ps1 -Medir`, tres corridas), NVIDIA GeForce RTX 3050 Laptop GPU: la primera corrida tras publicar es la fría (Defender y caché de disco), las otras dos en caliente.

| Cifra | Valor | Presupuesto (0.2) |
|---|---|---|
| Armazón visible desde el arranque del proceso | **41 y 41 ms** en caliente; 87 ms en frío | sin cuadro blanco (el parpadeo blanco lo comprueba Daniel, `pruebas-a-mano.md`, punto 1) |
| Primer cuadro del lienzo 3D desde el arranque | **727 y 730 ms** en caliente (226-234 ms desde la ventana); 1.238 ms en frío | ≤ 1 s |
| Hitos intermedios en caliente | `main` 21 ms, `ajustes` 23 ms, `winui_start` 41 ms, `ventana_xaml` 325-330 ms | |
| Escena y render (sin cambios respecto a §5) | 20 piezas y 30 cables: edición 0,91-1,75 ms, 196-204 fps (193-201 con corriente animada), 284-291 ms las 150 mallas | ≥ 60 fps |
| `dist\Unicomp\Unicomp.exe` | **14,2 MB** | |
| `dist\` completa | **71,3 MB** en 237 archivos | ≤ 80 MB |

- En frío el primer cuadro pasa del segundo (1,24 s) por la lectura inicial del exe y los DLL de Windows App SDK; el armazón tapa ese tiempo igual: a los 87 ms ya hay ventana oscura con la distribución en su sitio.
- La parte legal de D5 ya estaba cerrada: `LICENCIAS.md` documenta las fuentes Segoe del sistema (no se redistribuyen), la biblioteca y las guías de serie como obra propia CC BY 4.0 y el icono propio; `docs\legal.md` trae la lista de comprobación de publicación.
- `--autoprueba` sigue en verde con el `Main` propio (sale con código 0 y todas las comprobaciones de `dist\autoprueba.txt`).
- 11-nov (D6, con C3 y la ronda D dentro), dos corridas de `-Medir`: **198 y 206 fps con la animación de corriente** (214 y 202 sin ella; presupuesto ≥ 60), edición 0,91 y 1,28 ms, primer cuadro 823 y 955 ms en caliente. C3 no empeoró la animación: el punto de `pendientes.md` queda cerrado.

## 9. Arranque: primer cuadro a los 0,39 s en caliente y a los 0,67 s con los archivos recién escritos (11-nov)

Tarea D6-arranque. En §8 el primer cuadro en frío medía 1,24 s contra 1 s de presupuesto. Cuatro cambios, ninguno quita nada de lo que se ve:

- **`StartupWarmup`**: lo que el primer cuadro necesita y no depende de WinUI corre en otros hilos desde `Program.Main`, mientras carga la ventana: leer `catalogo.json`, crear el dispositivo Direct3D, compilar los cuatro shaders y leer la malla de la protoboard. Además mapea como imagen (sin ejecutar nada) los ocho DLL de más de 1 MB de Windows App SDK, para que su lectura y el antivirus corran a la vez que el armazón y no en fila en el hilo de la interfaz.
- **El catálogo se adjunta después del primer cuadro** (`MainWindow.FinishStartup`, en baja prioridad): sus 150 celdas, el menú de guías y el aviso de versión no hacen falta para pintar la protoboard.
- **Con Grafito y su acento no se recorren los ~1.800 pinceles** al arrancar: los XAML ya traen esos colores byte a byte (`ControlColors.xaml` lleva ahora la mezcla exacta de los cuatro tonos intermedios del acento, y `ControlTintTests` lo exige sin tolerancia). Con otro tema o acento se recorren como antes.
- La ventana se muestra con el primer cuadro presentado también si se arranca en Esquema (segundo tic de XAML), con el tope de 3 s de siempre.

**Método.** `main` (677a130) y la rama publicados en carpetas distintas y medidos alternando (A, B, A, B…) con `--medir`, para que la carga del equipo, que estaba en uso, afecte a las dos por igual. Todas las corridas fuera de pantalla (`Program.Background`), con un vigía que muestrea las ventanas del proceso cada 10 ms y lo habría matado al asomar: 0 ventanas en pantalla en todos los lanzamientos. Mediana y rango; RTX 3050 Laptop.

| Primer cuadro desde el arranque del proceso | `main` | Rama | Mejora |
|---|---|---|---|
| En caliente, 8 parejas | 727 ms (724-767) | **379 ms** (376-383) | −48 % |
| En caliente, 9 parejas más con el equipo más cargado | 803 ms (745-863) | **388 ms** (375-439) | −52 % |
| Archivos recién escritos (frío de antivirus), 8 copias nuevas de la carpeta por variante | 1.262 ms (1.207-1.460) | **669 ms** (620-2.055; siete de ocho por debajo de 1 s) | −47 % |
| La misma, sin el mapeo previo de los DLL | | 833 ms (781-3.474) | el mapeo aporta 165 ms |
| Primera corrida tras publicar (el «frío» de §8), una por publicación | 1.297 ms | 732 y 677 ms | |

| Hito en caliente (mediana de 9) | `main` | Rama |
|---|---|---|
| Armazón visible | 27 ms | 29 ms |
| Catálogo leído / shaders compilados / protoboard leída (otros hilos) | | 31 / 42 / 42 ms |
| `OnLaunched` | | 67 ms |
| `InitializeComponent` de la ventana | | 151 ms |
| Dispositivo Direct3D creado (otro hilo) | | 193 ms |
| Ventana montada (`ventana_xaml`) | 345 ms | 290 ms |
| Lienzo cargado | | 368 ms |
| **Primer cuadro y ventana a la vista** | **803 ms** | **388 ms** |
| Catálogo con sus 150 celdas | antes del primer cuadro | 605 ms (587-672) |

- El catálogo completo llega a los 0,61 s en caliente y a los 0,93 s con los archivos recién escritos (833-2.447): antes que el primer cuadro de `main` en los dos casos. Entre el primer cuadro y ese momento el panel del catálogo está vacío (0,2 s).
- Lo demás no empeora (mediana de las 9 parejas, `main` → rama): 175 → 236 fps orbitando y 171 → 217 con la animación de corriente (≥ 60), edición 0,94 → 0,59 ms (≤ 2), pulsador 3,10 → 3,15 ms, las 150 mallas 297 → 257 ms. La ventaja en fps no es mérito de la rama: la escena y el pintado son los mismos, y probablemente se debe a que en la rama las miniaturas del catálogo aún no han llegado cuando empieza la medición. `--medir` espera a `FinishStartup` para medir con el catálogo adjunto.
- 1029 pruebas y autoprueba completa en verde; exe 14,3 MB, `dist\` 71,4 MB.
- **Lo que no se midió: el frío de verdad**, con la caché de disco vacía tras reiniciar el equipo. No se puede provocar sin reiniciar. Las copias nuevas reproducen el coste del antivirus (en `main` dan 1,26 s, lo mismo que la primera corrida tras publicar: 1,24-1,30 s) pero se leen de memoria. Para cerrarlo: tras un reinicio, antes de abrir nada, `Unicomp.bat -Medir -SinPublicar` (corre fuera de pantalla) y mirar `primer_cuadro_ms` en `dist\medir.txt`.
- Las dos corridas lentas de la rama (0,96 y 2,06 s) y las dos de la variante sin mapeo (1,72 y 3,47 s) coinciden con carga del equipo; en la peor de la rama el armazón estaba a la vista a los 0,49 s.

## 10. Estación meteorológica a tiempo real (15-nov): 11 µs por paso en Release

La estación de Sensores (ESP32, LM358 con sus dos mitades, NTC, LDR, monitor de 3V3 y el KY-024) con paso de 100 µs, que es el de fábrica de `LiveSimulation`: para ir a tiempo real cada paso tiene que costar menos de 100 µs, y menos de 32 µs para que la barra de estado no la marque lenta (16 ms por tramo de 50 ms). Medido con `EstacionMeteoTests` en este equipo, en un hilo y con otras tareas compilando a la vez (las cifras bailan un 10–20 %); la primera fila es el mejor tramo de 1000 pasos y las demás la media de cuatro pasos de imán:

| Montaje | Nodos | Iteraciones/paso | µs/paso (Release) | µs/paso (Debug) |
|---|---|---|---|---|
| Con el módulo `KY-024` del catálogo a 150 km/h (113,7 Hz) | 43 | 1,63 | **11** | 50 |
| Con el `LM393` del catálogo y las piezas del KY-024 sueltas, 150 km/h | 46 | 2,12 | 12 | 75 |
| Con el LM358 de comparador + BC547, 150 km/h | 48 | 2,42 | 17 | 105 |
| Con el 393 discreto (BC557/BC547), 150 km/h | 48 | 5,15 | 33 | 220 |
| Con el 393 discreto, 20 km/h | 48 | 3,27 | 25 | 137 |

- El evaluador había medido 175 µs/paso con el 393 discreto y pasos sin converger; con el comparador como behavior son 11–12 µs y con el discreto 33, todos convergidos (`La_estacion_con_el_KY024_a_150_kmh_va_a_tiempo_real_con_el_paso_de_fabrica` exige menos de 100 µs y ningún paso sin converger en un segundo simulado).
- El 393 discreto es regenerativo y sin capacidades: cada flanco cuesta entre 20 y 70 solves de la continuación en pseudo-tiempo (antes, siete Newton fallidos de 200 vueltas y un iterado a medias); de ahí sus 5 iteraciones por paso a 113 Hz.
- El punto de operación de los avisos simulados cuesta una solución de continua por edición: en la escena de 20 piezas de la sección 5, «avisos con Layout3D» pasa de unos 1,2 a 1,5 ms (dos corridas de cada; la diferencia es del orden del ruido de la medida).
- La onda de archivo de 12 000 puntos (`Piecewise`) costaba unos 20 µs por consulta recorriéndola (cifra del evaluador); con bisección no se nota.


## 11. Kernel del CAD (15-nov, ronda C0): OCCT 8.0.1 + Manifold 3.5.5 suman 48,5 MB; 22 ms de carga en caliente y 9–11 ms por booleana

Compilado con `build\compilar-occt.ps1` (MSVC 19.44 de Build Tools 2022, CMake 3.31 y Ninja que trae, 6 hilos, Release con las excepciones de OCCT activas). OCCT tardó **27,4 min** en este equipo con otros agentes compilando a la vez; Manifold, 0,4 min; el envoltorio, segundos.

**Peso en `dist\Unicomp`** (diseno-cad.md §2.3 estimaba 35–50 MB):

| Carpeta | DLL | MB |
|---|---|---|
| `occt\` (27 toolkits, `unicomp_occt.dll` y el runtime de C++) | 31 | **45,2** |
| `manifold\` (`manifold.dll` con Clipper2 estático, `manifoldc.dll` y el runtime de C++) | 5 | **3,3** |
| Las dos sin el runtime de C++, comprimidas en zip | | 18,3 |

Por toolkit (MB): TKDESTEP 5,27 · TKGeomAlgo 4,22 · TKGeomBase 4,18 · TKBool 3,39 · TKShHealing 2,42 · TKV3d 2,41 · TKTopAlgo 2,33 · TKFillet 2,20 · TKBRep 2,01 · TKBO 1,92 · TKOffset 1,69 · TKernel 1,50 · TKXSBase 1,49 · TKMath 1,38 · TKG3d 1,28 · TKService 0,97 · TKFeat 0,96 · TKHLR 0,95 · TKXCAF 0,76 · TKMesh 0,62 · TKLCAF 0,61 · TKCAF 0,46 · TKG2d 0,42 · TKPrim 0,30 · TKCDF 0,25 · TKVCAF 0,19 · TKDE 0,17 · `unicomp_occt` 0,11. Runtime de C++ en cada carpeta: `msvcp140` 0,53 · `vcruntime140` 0,12 · `vcruntime140_1` 0,05 (Windows no lo garantiza; va local).

- `dist\Unicomp` pasa de 74,3 a **122,8 MB** (276 archivos; exe AOT 17,2 MB), dentro de los 140 MB que aprobó Daniel. La biblioteca (19,8 MB) va aparte, en `dist\biblioteca`.
- TKV3d, TKService, TKVCAF y TKCDF (3,8 MB) no estaban en la lista del diseño: los arrastra TKXCAF, del que depende TKDESTEP. Van sin OpenGL ni FreeType. Quitarlos exigiría parchear OCCT; no compensa.

**Tiempos** (exe AOT, `build\app.ps1 -Autoprueba`, línea `kernel:` de `dist\autoprueba.txt`):

| Medida | Cifra |
|---|---|
| Primera carga de `unicomp_occt.dll` y sus 27 TK*.dll, con los archivos recién escritos (dos corridas) | 392–425 ms |
| La misma carga en la segunda corrida (caché de disco caliente) | **22 ms** |
| Booleana típica (placa de 80×60×5 menos un taladro de M3 o un hueco rectangular, media de 5; tres corridas) | **8,8–11,4 ms** |
| Teselación de esa tapa para el visor (0,05 mm / 0,35 rad) | 624 triángulos |

- El kernel se carga la primera vez que se usa, no al arrancar: no toca el primer cuadro (§9).
- Pruebas (Debug, `tests\Unicomp.Core.Tests\Cad`): las 17 tardan 6 s; las 1000 entradas dañadas y las 2000 regeneraciones en 8 hilos (10 000 operaciones) son la mayor parte.

**Lo que confirmó C0** (lo marcado «verificar» en diseno-cad.md):

- **AP242:** OCCT 8.0.1 escribe `AP242DIS` (`DESTEP_Parameters::WriteMode_StepSchema_AP242DIS`) y lo vuelve a leer con el mismo volumen; el de serie sigue siendo AP214IS.
- **Contención:** `OSD::SetSignal` no se usa: su traductor de SEH es por hilo y se quedaría puesto en los hilos de .NET. El envoltorio pone el suyo (`_set_se_translator`) al entrar en cada función y devuelve el anterior al salir; un acceso indebido provocado vuelve como `Crash` (0xC0000005) y el kernel sigue.
- **Lo que no se contiene es un desbordamiento de pila:** la primera tanda de entradas dañadas tumbó el proceso con una extrusión de dirección NaN (OCCT recurre sin fin). Por eso el envoltorio rechaza en la frontera todo valor no finito o fuera de ±10 km (`InvalidArgument`), con su prueba.
- **Hilos:** 8 hilos con formas propias dan las mismas huellas (volumen, área y caras, bit a bit) que un hilo. STEP va con un candado porque registra estado global.

## 12. Resolvedor de bocetos (C1, 15-nov): 201 entidades y 651 restricciones en 12,8 ms

`SketchSolverTests.Two_hundred_entities_solve_in_under_50_ms`: placa con 25 rectángulos y 25 ranuras tangentes, todo acotado desde un origen fijo (una sola componente de 902 incógnitas y 902 ecuaciones), desde el dibujo a mano sin resolver. Lo mejor de cinco en este equipo:

| Configuración | Resolver y analizar | Volver a analizar ya resuelto | Arrastre de una esquina (sin análisis) |
|---|---|---|---|
| Release | 12,8 ms | 8,2 ms | 11,6 ms |
| Debug (pruebas) | 15,4 ms | 9,1 ms | 15,4 ms |

Criterio de la ronda: < 50 ms. El objetivo de `diseno-cad.md` §3.3 (< 5 ms con 400 restricciones) no se alcanza aún: el coste se va en evaluar las ecuaciones con duales (≈ 1,2 ms por pasada de las 902) y en la eliminación dispersa del análisis; el muro de la autoprueba (9 entidades, 28 restricciones) se resuelve en 0,2 ms.

## 13. Ronda F0 de micros y física (15-nov): QEMU arranca la estación y MicroPython; con icount, 0,15–0,27× tiempo real

Plan en `diseno-micros-fisica.md` §9.2. Las seis tareas tienen resultado. Cada informe lo repitió un segundo agente con los mismos binarios (o desde cero, en motores), y **sus correcciones mandan**: donde una cifra no se reprodujo, aquí va la del verificador o el intervalo de las dos, y se anota. Las dos tandas se midieron con el equipo cargado por otros procesos (del 32 al 100 % de CPU), así que **ninguna cifra de tiempo es de un equipo en reposo**.

### 13.1 QEMU-ESP32 de lcgamboa (F0.1–F0.4)

Rama `micros/f0-qemu`. Fork `lcgamboa/qemu`, rama `picsimlab-esp32`, commit `885a6e7`, compilado con MSYS2 UCRT64 (gcc 16.2, glib 2.90.1, slirp 4.9.7) **sin `--enable-debug`** (QEMU por omisión: `-O2 -g`; el verificador lo comprobó en `meson-log` y `config.log`). Todas las cifras son de esta variante; la de depuración del fork (`-Depuracion`) no se midió. Firmware: `estacion_meteo` con el `arduino-cli` 1.6.0 del Arduino IDE, núcleo esp32 3.3.12 y `nodemcu-32s` (ya trae DIO y 4 MB), imagen unida `*.merged.bin` de 4 MiB. Las capturas están en `docs/evidencia/f0-qemu/`.

#### 13.1.1 Compilación (F0.1)

- `build\compilar-qemu-esp32.ps1` (con `-Depuracion` sale la variante del fork) más `build\compilar-qemu-esp32.sh`. Instala MSYS2 y sus paquetes en `.entorno`, fija el commit, usa las opciones de `build_libqemu-esp32.sh` (todo desactivado salvo TCG, sistema, gcrypt y slirp; solo `xtensa-softmmu`) y monta la DLL con la orden de enlace del exe, sin `system_main` y con `-shared`.
- **No es reproducible bit a bit**: instala `msys2-x86_64-latest` y los paquetes de pacman sin fijar versión. gcc 16.2 y glib 2.90.1 son lo que había el 15-nov.
- Parches locales, todos en el `.sh` (el verificador confirmó que el único cambio en las fuentes es `meson.build`, dos líneas):
  - la ruta real de `.entorno` tiene espacios y MSYS2 y meson no los admiten: unidad `subst Q:`, `WINDRES` llamado por `Q:`, ninja desde la ruta real y fuera el postconf `symlink-install-tree`;
  - el fork pide **slirp estática**, que con MSYS2 duplica la glib, así que va dinámica.
- Tamaños (confirmados al byte):
  - `libqemu-xtensa.dll`: 63 671 962 B, **13 415 936 B tras `strip`**;
  - `qemu-system-xtensa.exe`: 62 873 853 B;
  - DLL de MSYS2 (`ntldd -R`): 10 que suman **6 340 201 B**. Lista, versiones y licencias en `LICENCIAS.md`.
- El anfitrión `tools\qemu-anfitrion\anfitrion.c` (GPL-2.0-or-later, proceso aparte; compila con `-Wall -Wextra -Werror` sin avisos) carga la DLL, registra `qemu_picsimlab_register_callbacks` y llama a `qemu_init` y a `qemu_main_loop`. Los temporizadores de reloj virtual los crea desde fuera con `timer_init_full` y `timer_mod`, que la DLL exporta.
- **Hace falta un eFuse** (`efuse.py`): la MAC con su CRC8 (sobre la MAC en orden normal; si no, el IDF aborta en `esp_phy`) y **`ADC_VREF` = 0b10000 («−0», 1100 mV)**. Sin él, `analogReadMilliVolts` da 0 y pierde memoria hasta abortar a los ~22 s.
- **`-nic user,model=esp32_wifi` es obligatorio** para la estación: sin él aborta con Guru Meditation (EXCCAUSE 0xf) y rearranca en bucle (verificador; el informe decía que «reintentaba el Wi-Fi» y daba 0,15× con shift=5 sin `-nic`, cifra sin fichero que se retira).
- **Resultado:** la estación arranca, levanta el softAP y escribe la cabecera y una trama CSV por segundo (`estacion-uart.txt`).

#### 13.1.2 Inventario de periféricos (F0.2)

| Qué usa el firmware | Estado | Evidencia |
|---|---|---|
| `analogReadMilliVolts` a 11 dB (G32–G35) | **Funciona** con el eFuse de arriba. `qemu_picsimlab_set_apin(canal, cuenta)` fija la cuenta cruda de 12 bits. La curva sale de Vref = 1100 mV: 100 → 223 mV, 1500 → 1350, 1900 → 1673, 2000 → 1753 | `estacion-uart.txt` |
| `attachInterrupt` en G27 (FALLING) | **Funciona.** Pulsos de 50 Hz desde un temporizador virtual del anfitrión (`qemu_picsimlab_set_pin`). Con icount el firmware mide **50,00 Hz** exactos en todas las tramas; en TCG libre, entre **41,3 y 47,1 Hz según la carga** (corregido: el informe daba 44,6–47,1) | `estacion-icount2-tramas.txt`, `estacion-uart.txt` |
| `Wire` a 100 kHz contra un esclavo falso | **Funciona por transacción, sin sensor real.** El escaneo encuentra 0x38 y 0x77; START, dirección, bytes y lecturas llegan a `picsimlab_i2c_event`, y el ACK o NACK lo decide el anfitrión. Pero el esclavo falso responde con un contador (no con 0x00 como dice su comentario): el BMP280 sale «no encontrado» aunque 0x77 haga ACK, P sale `nan` y el AHT20 da basura cíclica (verificador). La velocidad del bus no se modela. Falta un esclavo con registros | `estacion-i2c.txt` |
| `WiFi.softAP` + servidor en el 3333 con reenvío | **Funciona con parche.** Con AP abierto, `hostfwd=tcp:127.0.0.1:P-192.168.4.1:3333` da TCP en los dos sentidos. Con contraseña (la estación usa «sensores26») **no**: el modelo de AP no hace WPA2, slirp acepta la conexión y no llega nada. Hay que añadir WPA2 en `esp32_wifi_ap.c` o hacer que el módulo ignore la clave | `wifi-wifi_ap.txt`, `wifi-wpa.txt`, `wifi-est-wifi.txt` |
| `Preferences` (NVS) | **Funciona.** `p0=1000.50` por UART se guarda, y al rearrancar con la misma flash sale `# p0 = 1000.50 hPa` | `nvs.txt` |
| `ledcWrite` | **Funciona, por sondeo.** `qemu_picsimlab_get_internals(4/5/6)` da los registros de configuración, la frecuencia y el ciclo de trabajo: 25,10 % a 5000 Hz y 75,07 % a 1000 Hz. No avisa de los cambios: el parche de §2.2 sigue haciendo falta | `perifericos-ledc.txt` |
| Pull-ups y pull-downs internos | **No.** El firmware escribe el registro (IO_MUX de G5 con FUN_WPD), pero la lectura del pin solo refleja lo que fija el anfitrión: G4 con INPUT_PULLUP lee 0. Además G4 y G13 son pines RTC, cuyo pull-up va en RTC_IO y no en IO_MUX. Parche: exponer FUN_WPU y FUN_WPD y los de RTC_IO al anfitrión | `perifericos-icount2-uart.txt` |

#### 13.1.3 Velocidad (F0.3)

Firmware de la estación, mediana de 3 corridas, ventana de 5 a 8 s virtuales, `-icount shift=N,sleep=off`. `loop()` de la estación **no duerme**, así que la CPU invitada va al 100 %: es el peor caso real. Primera tanda con el equipo al 59 % de carga ajena; las repeticiones (la del propio agente y la del verificador), con el equipo entre el 32 y el 100 %. Corridas en `velocidad-icount.txt` y `barrera-cuanto.txt`.

| Modo | Factor (s virtuales / s de pared) | Verificado |
|---|---|---|
| shift=0 (1 ns/instr) | **0,052–0,067×** | Refutado a ±15 %: 0,067× en la 1.ª tanda, 0,052× (0,047 / 0,052 / 0,064) en la del verificador |
| shift=1 | 0,133× | No repetido |
| **shift=2 (4 ns ≈ 240 MHz)** | **0,15–0,27× según la carga** | Refutado a ±15 %: 0,268× solo en la 1.ª tanda (≈ 11 s de CPU por 3 s virtuales); 0,147× en su repetición y **0,152×** (0,137 / 0,152 / 0,190) en la del verificador (16–18 s de CPU) |
| shift=3 | 0,335× | No repetido |
| shift=4 | 0,396× | No repetido |
| shift=5 | 0,654–0,686× | Confirmado (verificador: 0,654×, −5 %) |
| shift=6 | 0,645× | No repetido |
| TCG libre | 1,000× por construcción (0,999× en la verificación), porque el reloj virtual sigue al de pared; pero el invitado se queda atrás (abajo) | Confirmado |

- **Con icount los tiempos del invitado son exactos.** `delayMicroseconds(1000)` mide 1000 µs (shift 0 y 2) y 1001 µs (shift 3); `delay(10)` da 2 383 413 / 2 291 051–2 291 079 / 2 474 176 ciclos de CCOUNT (shift 0 / 2 / 3; `perifericos-icount{0,2,3}-uart.txt`). El anemómetro da 50,00 Hz.
- **TCG libre no es fiable para tiempos.** `delayMicroseconds(1000)` mide 3130 µs en una corrida y 1113–1145 µs en otras tres (1130 en la verificación). La primera línea sale entre 1,6 y 7,5 s según la carga. El anemómetro lee de 41,3 a 47,1 Hz en vez de 50.
- **Un firmware que duerme va sobrado:** `perifericos.ino` (`delay(1000)` en `loop`, `--medir 5000,8000`) corre a **5,75×** con shift=2 (4,90 / 5,75 / 6,39) y **5,94×** con shift=5 (5,94 / 5,82 / 6,47). Son las cifras del verificador: el informe daba 4,8× y 3,5×, que no tienen fichero que las respalde (`p-2.err` dice 4,65× con una ventana de 1 s, y el de 3,5× no dice qué shift usó).
- Por encima de shift=5 el factor se estanca en ~0,65×: el coste ya no lo pone el número de instrucciones sino lo que avanza con el reloj virtual (Wi-Fi, temporizadores).
- El TCG de xtensa da entre **52 y 67 M instrucciones/s** (de shift=0); 67 M es la cota con el equipo menos cargado, no una cifra estable.
- **Criterio de §9.2 (≥ 0,5× con icount): no se cumple** con shift=2 para un firmware que no duerme (0,15–0,27×). Con shift=5 sí se pasa (0,65–0,69×), pero cada instrucción cuenta 32 ns: el código de usuario corre 8 veces más lento que en la placa, y un bucle con contador ya no da lo mismo que en la placa.

**Barrera por cuanto** (shift=2; temporizador de QEMU en el reloj virtual, que se ejecuta en el bucle principal; espera activa de 2000 vueltas y después evento de Windows; el hilo del mundo no hace nada). Equipo al **100 % de CPU por otros procesos**:

| Cuanto | Sin cuanto | Solo temporizador | Temporizador + barrera | Coste por cuanto |
|---|---|---|---|---|
| 2 µs (0,5 s virtuales = 250 000 cuantos) | 3,3–3,4 s (deducido del factor de la ventana de 5 a 8 s, **no medido** en la de 5 a 5,5 s) | 13,52 s (verificador: 14,15 s) | 17,85 s (verificador: 18,83 s) | **≈ 40–43 µs** el temporizador + **≈ 17–19 µs** la barrera ≈ **58–62 µs** (meta: < 3 µs). Confirmado a ±6 % |
| 1 ms (3 s = 3000 cuantos) | 20,44 s | 16,15 s | 22,93 s | **No concluyente:** las corridas van de 15,6 a 29,5 s y el ruido de la carga tapa la diferencia. Sin repetir |

Con la barrera, el proceso gasta 1,5 veces más CPU que tiempo de pared (`cpu_s` de 27–32 s por 18–20 s): la espera activa ocupa un segundo núcleo.

Para reproducir:

```text
build\compilar-qemu-esp32.ps1
python tools\qemu-anfitrion\efuse.py Q:\qemu-esp32\esp32.efuse
bash tools/qemu-anfitrion/medir.sh Q:/qemu-esp32 libre icount:0 … icount:6 cuanto:2:1000000 sincuanto:2:1000000 cuanto:2:2000 sincuanto:2:2000
```

`medir.sh` necesita `corridas/args-estacion.txt` con los argumentos de QEMU que vienen en `docs/evidencia/f0-qemu`.

#### 13.1.4 MicroPython (F0.4)

**Sí.** `ESP32_GENERIC-20260824-v1.29.0.bin` (de micropython.org, SHA-256 `e67ad6015a0a504c1fec9aa9bbf589d0432ed28e62546f4f8dd8a147f8bd95f6`, cabecera DIO) va en 0x1000 de una flash de 4 MiB rellena de 0xFF. Arranca («Performing initial setup», crea su sistema de archivos), da `>>>` por UART0 y responde: `print(1+1)` → `2`; `machine.freq()` → 160000000 (`micropython-uart.txt`). Confirmado.

#### 13.1.5 Qué cambia para §2.4

1. **El cuanto no puede ser un temporizador de QEMU que pase por el bucle principal.** A 2 µs cuesta unos 40–43 µs solo despertar ese bucle. El paso cerrado tiene que pararse dentro del hilo de la vCPU: presupuesto de icount hasta `t+Q` y barrera en ese mismo hilo, con un parche en `tcg-accel-ops-rr`/icount del fork.
2. **La barrera con evento de Windows ya pesa:** ~17–19 µs a 2 µs, en un equipo cargado. El modo fino necesita espera activa pura mientras dure (y contar el segundo núcleo en el presupuesto de CPU) o un cuanto fino más largo (20–50 µs).
3. **Con shift=2, un firmware que no duerme va a 0,15–0,27×**, y la cifra depende de lo que haga el resto del equipo, cosa que en Unicomp pasará siempre (render y física compiten por la CPU). Se diseña con 0,15× como peor caso. Opciones: aceptar menos de tiempo real con la barra que lo marca (como dice §2.4, pero será lo normal para un `loop()` activo, no un caso raro); un shift mayor con la velocidad de la CPU declarada en la tarjeta de la placa; o acelerar el TCG de xtensa.
4. Antes de F1.6 hay que parchear: WPA2 en el AP, los pull-ups, el aviso de LEDC, una forma de que el montaje fije la clave del softAP y un esclavo I2C con registros.

**Sin verificar:** la barrera a 1 ms, la variante `--enable-debug`, la compilación de QEMU desde cero por el verificador (no la repitió para no pisar los artefactos), y shift 1, 3, 4 y 6.

### 13.2 Motores (F0.5): joltc 1,95 MB, Wasmtime 20,27 MB, 0 advertencias de AOT

Rama `micros/f0-motores`. Verificado desde cero (`git archive 564fcf4` con un `.entorno` vacío): hashes de los zips, tamaños al byte, dependencias, exportaciones, 0 advertencias y las salidas de los dos exes coinciden. **Los tiempos no se pudieron confirmar**: el verificador midió con la CPU al 99 % y le salieron entre 1,3 y 4 veces más altos (también con los exes del autor), así que van marcados como «en reposo, este equipo» y quedan sin verificar.

Dos exes de prueba Native AOT con `LibraryImport` propio y sin reflexión, fuera de `Unicomp.slnx` (no tocan `build\probar.ps1`): `experimentos\JoltCubo` y `experimentos\WasmCombustible`. Las DLL salen como las de OCCT: script en `build\`, descarga y obra en `.entorno\`, DLL y licencias en `native\bin\<motor>` (sin versionar).

**Jolt.** `build\compilar-jolt.ps1` compila Jolt 5.7.0 (zip de la etiqueta, SHA-256 fijado) estático dentro de `joltc` (amerkoleci, commit `2bbcf73` del 15-oct, el último) como `joltc.dll` x64 Release: precisión simple, `CROSS_PLATFORM_DETERMINISTIC`, `OBJECT_LAYER_BITS=32` (lo que espera `joltc.h`), sin cómputo en GPU (DX12/Vulkan), CRT estático. 0,4–0,5 min con 6 hilos (MSVC 19.44). La obra da avisos C4530 de MSVC (`/EHsc` en `__msvc_ostream.hpp`): inocuos, pero no sale limpia. **joltc no compila contra Jolt 5.7.0 tal cual** (sigue en 5.6.0): `native\jolt\joltc-jolt-5.7.patch` lo adapta sin cambiar `joltc.h` — `CreateJobs` nuevo en el `JobSystem` de retrollamadas (bucle de `CreateJob`), `mDeterministicSimulation` ya no existe (5.7 es siempre determinista: el getter devuelve `true`) y `EstimateCollisionResponse` recibe `ContactSettings` y da la fricción como un vector (se pasa en `tangent1`/`frictionImpulse1`; `tangent2` e impulso 2 quedan a cero).

Cubo de 1 m soltado a 10 m sobre un plano (caja estática con la cara a y = 0), `mLinearDamping = 0`, 60 pasos de 1/60 s y un paso de colisión:

| Medida | Cifra |
|---|---|
| y(1 s) de Jolt | **5,01325 m** |
| Caída analítica 10 − ½·9,81·1² | 5,09500 m (Jolt queda 0,08175 m por debajo) |
| Euler semiimplícito con el mismo paso (v += g·dt; y += v·dt) | 5,01325 m (diferencia < 0,00001 m) |
| y(3 s): apoyado y dormido | 0,49999 m, `IsActive` = falso |
| Coste por paso (2 cuerpos, `JobSystemThreadPool`) | 56–71 µs en reposo; 71–180 µs con la CPU al 99 % (verificador) |

La diferencia con la analítica es la del integrador (O(dt), −0,0817 m a 60 Hz), no un error: con el paso de 1 ms del §5.5 baja a ≈ 0,005 m. Con el amortiguamiento de serie (0,05) la caída sale más corta: hay que ponerlo a 0 en los cuerpos que deban caer libres.

**Wasmtime.** `build\obtener-wasmtime.ps1` baja `wasmtime-v50.0.1-x86_64-windows-c-api.zip` (SHA-256 `8b461d9d…7802`, el que publica GitHub) y copia `lib\wasmtime.dll` (con Cranelift y `wat2wasm`). Solo pide DLL de Windows (`kernel32`, `ntdll`, `bcrypt`, `ws2_32`…): ni runtime de C++ ni nada aparte. El exe compila un WAT con `wasmtime_wat2wasm` (118 bytes de wasm), lo instancia en un `Store` con `consume_fuel` y llama a dos funciones:

| Medida | Cifra |
|---|---|
| `suma` (bucle de 1 a 1000) con 100 000 de combustible | 500 500, sin trampa, **12 002** de combustible gastado |
| `infinito` (`loop br`) con 10 000 000 de combustible | trampa `WASMTIME_TRAP_CODE_OUT_OF_FUEL` (11) a los **4,9–5,9 ms** en reposo; 10,7–14,7 ms con la CPU al 99 % |
| `wat2wasm` + compilar + instanciar | 2,4–3,3 ms |

El combustible corta el bucle infinito y el proceso sigue: el `Store` se puede recargar con `wasmtime_context_set_fuel` y volver a llamar. ≈ 12 unidades por vuelta (una por instrucción del cuerpo del bucle). Cuántas unidades caben en un segundo depende del equipo y de su carga (de ≈ 0,7 a ≈ 2 millones por ms aquí): el combustible sirve para cortar por instrucciones, no como reloj.

**Tamaños y arranque** (`dist\experimentos\`, Release; «proceso» = `Measure-Command` del exe completo, cinco corridas en caliente):

| Archivo | Bytes | MB |
|---|---|---|
| `joltc.dll` (Jolt 5.7.0 dentro, CRT estático) | 2 046 464 | **1,95** |
| `wasmtime.dll` v50.0.1 completa | 21 257 728 | **20,27** |
| `wasmtime.dll` de `min\` del mismo zip (sin compilador ni `wat2wasm`: solo `.cwasm` precompilados) | 716 800 | 0,68 |
| `JoltCubo.exe` (AOT) | 1 017 856 | 0,97 |
| `WasmCombustible.exe` (AOT) | 1 032 192 | 0,98 |

| Arranque | JoltCubo | WasmCombustible |
|---|---|---|
| Carga de la DLL + `JPH_Init` / `wasm_engine_new` (en caliente) | 2,5–3,3 ms | 2,1–2,4 ms |
| Lo mismo, primera carga en frío | 39–142 ms | 0,8–1,4 s |
| Proceso completo (en caliente) | 27–30 ms (53 la primera de la tanda) | 27–31 ms |

- **0 advertencias de AOT ni de recorte**: los dos se publican con `-warnaserror` y `AnalysisLevel latest-recommended`. Como `Unicomp.App`, fijan `Microsoft.DotNet.ILCompiler` 10.0.14 (el 10.0.12 del SDK tiene una CVE: `NU1903` es error con `-warnaserror`) y por eso suprimen el aviso «Delete explicit ILCompiler package reference», que es justo lo que se quiere.
- **Wasmtime pesa 20 MB**, casi todo Cranelift (el compilador); con la cifra del §11 (`dist\Unicomp` 122,8 MB de los 140 aprobados), sumar `wasmtime.dll` y `joltc.dll` da 145,0 MB: **no entra**. La salida es la DLL de `min\` (0,68 MB) con los comportamientos compilados a `.cwasm` al publicarlos; pero entonces la app no compila `.wasm` de terceros sin una segunda DLL. Decisión para F4.
- La primera carga en frío de `wasmtime.dll` tarda de 0,8 a 1,4 s **aunque la DLL no sea nueva** (el verificador la repitió con la DLL escrita horas antes: 1 412,9 ms; el informe lo achacaba a «la DLL recién escrita»). La causa probable es el antivirus o la caché de disco; no se aisló. En las corridas siguientes no se repite. Igual que el kernel del CAD, se carga cuando se usa, no al arrancar.
- **«Jolt es determinista» no está medido**: solo se compiló con `CROSS_PLATFORM_DETERMINISTIC`. Falta una prueba de dos corridas que compare la traza de posiciones bit a bit, con `JobSystemThreadPool` y con un solo hilo.
- Pendiente para distribuir (no para F0): `THIRD-PARTY-wasmtime.txt` con `cargo about` (legal.md); aquí no hay Rust instalado.

Reproducir (desde un worktree; `UNICOMP_ENTORNO` al `.entorno` de `main`; `link.exe` necesita `vswhere.exe` en el PATH, como en `build\app.ps1`):

```
powershell -NoProfile -ExecutionPolicy Bypass -File build\compilar-jolt.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File build\obtener-wasmtime.ps1
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
build\dotnet-local.cmd publish experimentos\JoltCubo\JoltCubo.csproj -c Release -r win-x64 -warnaserror -o dist\experimentos\JoltCubo
build\dotnet-local.cmd publish experimentos\WasmCombustible\WasmCombustible.csproj -c Release -r win-x64 -warnaserror -o dist\experimentos\WasmCombustible
dist\experimentos\JoltCubo\JoltCubo.exe; dist\experimentos\WasmCombustible\WasmCombustible.exe   # imprimen OK y salen con 0
```

### 13.3 Licencias (F0.6): hecho y verificado

24 archivos de licencia descargados de las fuentes primarias y cotejados uno a uno por un segundo agente (24 de 24 coinciden). Resultado en `docs/legal.md` («Micros, IDE y física») y `LICENCIAS.md`. La conclusión que importa al diseño: QEMU es GPL-2.0 en conjunto y `Unicomp.exe` ya lleva Apache-2.0 (Manifold), así que libqemu **no puede** cargarse en el proceso de la app; el proceso aparte de D-016 es obligatorio. Para reproducir: `curl -sfL https://raw.githubusercontent.com/<repo>/<rama|etiqueta>/LICENSE | head -4`; commit del fork: `curl -sf https://api.github.com/repos/lcgamboa/qemu/commits/picsimlab-esp32`.

## 14. Ensamblajes (C4, 15-nov): 6–8 ms al arrastrar con 20 relaciones; interferencias de la estación en 0,5–0,9 s

Release, en la máquina de siempre con otras compilaciones en marcha (las cifras bailan el doble entre corridas), medido con una prueba de desarrollo que no quedó en el repositorio (tras la revisión, el arrastre con 20 relaciones se mide con `AssemblyReviewTests.Twenty_mates_drag_median_is_under_10_ms_in_release`: `build\dotnet-local.cmd test tests\Unicomp.Core.Tests -c Release --filter Category=Medida`, que exige 10 ms de mediana en 31 cuadros; con el jacobiano por bloques da 6,6 ms de mediana, 16-nov, con otras compilaciones en marcha; antes de él, 30–45 ms en las mismas condiciones):

| Escena | Medida | Objetivo (`diseno-cad.md` §8.5) |
|---|---|---|
| Resolver la estación (8 relaciones, 4 cuerpos libres) con grados de libertad y conflictos | 3,8–6,0 ms | — |
| Arrastrar con 20 relaciones (cadena de 10 cuerpos, concéntrica y distancia) | 5,8–7,6 ms | < 10 ms |
| Interferencias de la estación (57 instancias, 114 pares cerca de 1 596) | 0,49–0,87 s (3,3 s en Debug) | < 2 s |
| Estudio de 120 pasos (el rotor a 2274 rpm, 0,1 s) | 0,12–0,44 s | — |
| El mismo buscando choques en cada paso | 8,4 s (24 s sin reutilizar lo quieto; 52 s antes de la caché) | — (en otro hilo) |

El estudio con choques gasta casi todo en las booleanas del rotor contra su eje y sus tuercas, que se tocan a propósito: cada paso el 608 gira 11,4° y el común de sus 36 lados con los del tornillo hay que rehacerlo. Ver el primer choque en un mecanismo de la escuela sigue siendo cuestión de segundos; si un ensamblaje grande lo necesita más rápido, el siguiente paso es saltarse los pares que ya se tocaban al empezar y solo mirar si se cruzan.

## 15. Cosimulación F1.1 (16-nov): barrera en proceso con el micro falso, 5 µs por cuanto con espera activa y 14–24 µs con evento

`CosimCoordinatorTests.Coste_de_la_barrera_en_proceso` en Release (`build\dotnet-local.cmd test tests\Unicomp.Core.Tests -c Release --filter Coste_de_la_barrera`), tres corridas seguidas con el equipo al 14–20 % de CPU: mundo vacío (solo el reloj) y el micro falso de `Unicomp.Core.Cosim` en su hilo, por la misma región de 344 064 B que usará el módulo. «Evento» fuerza que los dos lados duerman enseguida (`SpinLimit = 0`), como cuando el otro tarda más que la espera breve; con la espera breve de fábrica y un micro que contesta enseguida, nadie llega a dormir y el coste es el de la espera activa.

| Q | Espera activa (`SPIN`) | Evento |
|---|---|---|
| 2 µs | 5,1–7,1 µs | 18,5–24,1 µs |
| 5 µs | 5,0–6,9 µs | 16,0–38,7 µs |
| 10 µs | 4,9–7,2 µs | 15,2–26,9 µs |
| 20 µs | 4,7–6,3 µs | 13,9–24,1 µs |
| 50 µs | 4,6–6,6 µs | 17,4–24,3 µs |

- Es el coste entero de una corrida, no solo la barrera: fase W (pista analógica de 18 filas, W2M, flags), publicación, lectura de M2W y la barra «×0,15», más el trabajo del micro falso (validar W2M, escribir `STATS` y `PINS`). Unos 2,7 µs son de la fase M del micro falso.
- El evento confirma F0 (17–19 µs): la escalera del §2.4.4 se sostiene. 20 µs con evento es ~100 % de sobrecarga y se queda como el límite; por debajo, la espera activa.
- La meta de < 3 µs por cuanto y micro en modo fino no se cumple en proceso con este coordinador (≈ 5 µs): lo que más pesa son las líneas de caché del otro lado (cada campo publicado es un fallo de caché cruzado) y la pista analógica completa en cada corrida. Medirlo otra vez con QEMU en F1.2 (las cifras del corte en la vCPU del §2.4.3 van aparte) antes de mover la escalera; si se confirma, el 1-Wire pasa a respuesta agendada en el módulo (§2.4.4, salida de F4).

## 16. Módulo del ESP32 y corte del cuanto en la vCPU (F1.2, lado C, 16-nov): 0,30× con cuantos de 1 ms, 4,5–5,4 µs por corte

Rama `micros/f1-c`. `libqemu-xtensa.dll` del fork de lcgamboa (`885a6e7`) con los parches `0001-unicomp-parada` y `0002-unicomp-ganchos-es` (`native\qemu-esp32\parches`), el módulo `unicomp-mcu-esp32` y `mundo-prueba.exe` como mundo (no hace nada en la fase W salvo escribir las entradas guionadas, así que estas cifras son el coste del micro y de la sincronización, sin el MNA). Firmware de la estación de F0 (`estacion_meteo.ino.merged.bin`, núcleo 3.3.12), `icount shift=2`, ADC con 1350/1673/223/1650 mV, anemómetro a 50 Hz en G27 e I²C con 0x38 y 0x77. **El equipo no estaba en reposo** (navegador y otros procesos: 20 % de CPU al empezar, y la cifra baila hasta un 40 % entre tandas), así que las comparaciones válidas son las de la misma tanda y, mejor, alternadas. Todo en `docs/evidencia/f1-cuanto/`; para repetir, `tools\qemu-anfitrion\medir-f1.sh` (casos abajo) desde `.entorno\qemu-esp32`.

**Factor de tiempo real de la estación** (ventana de 5 a 8 s virtuales, mediana de 3; `loop()` no duerme):

| Caso | Tanda 1 (más carga) | Tanda alternada |
|---|---|---|
| Cuantos de 1 ms (`cuanto:1000000`, 3000 corridas) | 0,221× (0,208–0,245) | **0,304×** (0,304–0,309) |
| Una sola corrida, solo las paradas internas de las entradas (`sinparada`) | 0,236× (0,224–0,237) | 0,308× (0,307–0,317) |
| Anfitrión de F0 con la misma DLL, sin ganchos ni parada (`f0`) | 0,326× (0,245–0,327) | 0,334× (0,333–0,337) |

- **Con el corte nuevo la estación va a 0,30× con cuantos de 1 ms** cuando el equipo está poco cargado y a 0,22× con más carga: dentro del 0,15–0,27× de F0 (que no tenía cuanto) o por encima. El cuanto de 1 ms cuesta un 1–2 % (≈ 45 µs por cuanto, casi todo el despertar del mundo dormido en su evento: la corrida dura ~4 ms de pared, más que las 2000 vueltas de espera breve). El temporizador de F0 costaba 40–43 µs **más** la barrera.
- **Sin paradas del mundo el módulo queda por debajo del anfitrión de F0**: −8 % en la tanda alternada; con el I²C igual en los dos (NACK) y alternados, del −4 al −20 % (`velocidad-otros.txt`), con mucho ruido. La causa no está aislada: no parece ser `-seed` (alternados: 0,297–0,317× con él y 0,316× sin él; otra corrida sin él cayó a 0,135× por la carga) ni el cuanto; quedan las llamadas I²C entre procesos (~34 por segundo), el `qemu_clock_get_ns` de más que P2, P4 y P5 añaden en cada vuelta del bucle de la vCPU y la diferencia de lo que hace el firmware según lo que contesta el I²C. Pendiente de medir con un perfilador en un equipo en reposo.
- `perifericos.ino` (duerme con `delay`) va a **6,6–6,8×** con cuantos de 1 ms y a 7,6–8,3× sin ellos (≈ 23 µs por cuanto, con la vCPU dormida y el salto de reloj de `sleep=off` cortado en la parada): la meta de ≥ 5× se cumple.

**Coste del corte** (ventana corta de 5 a 5,5 s; arranque con cuantos de 1 ms; diferencia de pared contra la misma ventana a 1 ms, `finoref`, dividida entre las corridas o paradas de más):

| Caso | Pared (mediana) | Coste por corrida o parada | Meta (§2.4.3) |
|---|---|---|---|
| Ventana a 1 ms (referencia), tanda 1 / alternada | 2,45 s / 1,67 s | — | — |
| **Parada interna sin barrera** cada 2 µs (`paradas:2000`, 249 500 de más; alternada) | 3,03 s | **≈ 5,4 µs** | < 3 µs: **no se cumple** |
| Cuanto de 2 µs con **espera activa** (`fino:2000:spin`, tanda 1) | 3,58 s | **≈ 4,5 µs** (corte y barrera) | barrera < 1 µs |
| Cuanto de 2 µs con espera breve y evento (`fino:2000`) | 3,63 s | ≈ 4,7 µs (el mundo contesta dentro de las 2000 vueltas) | se anota |
| Cuanto de 20 µs con espera breve y evento (`fino:20000`) | 2,90 s | ≈ 18 µs (la corrida dura más que la espera breve: el mundo duerme y hay que despertarlo) | se anota |
| Cuanto de 50 µs con espera breve y evento (`fino:50000`) | 2,39 s | dentro del ruido (±15 µs) | se anota |

- **Frente a F0**, un cuanto de 2 µs pasa de 58–62 µs (temporizador de QEMU y barrera) a **4,5–4,7 µs**: 13 veces menos.
- **El corte solo no baja de 3 µs**: ≈ 5 µs por parada, que son una vuelta entera del bucle de la vCPU con sus dos CPU (soltar y tomar el BQL, `icount_account_warp_timer`, `icount_handle_deadline`, el presupuesto partido entre los dos núcleos y dos entradas y salidas de `cpu_exec`); la barrera con espera activa casi no añade. Según el §2.4.4, si la espera activa a 2–5 µs no baja de 3 µs por cuanto, el 1-Wire pasa a respuesta agendada en el módulo (F4); el modo fino a 20–50 µs con evento sí cabe.
- **Exactitud del corte:** `reachedNs − targetNs` quedó en [0, 3] ns en todas las corridas de todas las pruebas (más de 1,5 × 10⁶ con cuantos de 2 µs; `mundo-prueba` lo comprueba en cada una). Se pasa de 4 ns porque los saltos de `sleep=off` dejan el reloj fuera de los múltiplos de 4.
- **Determinismo:** dos corridas de 10 s de la estación con las mismas entradas (incluida una orden por UART) dan **M2W idéntico** (SHA-256 `21e5d5f9…4a8e6f`, 10 000 corridas, 2 494 768 754 instrucciones en las dos) y la misma salida de UART (`determinismo.txt`).

**Funcionamiento** (`tools\qemu-anfitrion\humo.ps1`, 16-nov: todo bien):

| Qué | Resultado |
|---|---|
| Abrir | 98–108 ms de `open` a la barrera 0; 137–174 ms desde lanzar el proceso |
| Arranque | `boot:0x13 (SPI_FAST_FLASH_BOOT)`, como la placa, con G0, G5 y G15 altos y G2, G4 y G12 bajos en la corrida 1 (orden de `GPIO_STRAP`: MTDI, G0, G2, G4, MTDO, G5) |
| ADC | La estación imprime 1350, 1673, 223 y 3300 mV con 1350, 1673, 223 y 1650 mV en la pista (la inversa provisional del ajuste lineal del IDF, sin ruido) |
| Flancos | `flancos.ino`: 20 000 µs exactos entre flancos a 50 Hz y 21 276–21 278 µs a 47 Hz; la estación da 50,00 y 47,00 Hz |
| I²C | El escaneo encuentra 0x38 y 0x77 por llamada síncrona (268 inicios y 568 llamadas en 4,5 s) |
| UART_RX y NVS | `p0=1000.50` a los 1,5 s se guarda y, tras un reinicio por EN a los 2,5 s, sale `# p0 = 1000.50 hPa`; `RESET` motivo 2 a los 2500,100 ms exactos (la vCPU no corre ni una instrucción entre el flanco de EN y el reinicio) |
| Corte anticipado | `conmuta.ino` (G2 tan rápido como puede): 8070 cortes en 1,5 s y 132 millones de `PIN_STATE` sin un sello fuera de orden |
| Wi-Fi | `wifi_ap.ino` con `forward` 13333→3333: el cliente TCP recibe el saludo y el eco |
| Cierre | `shutdown` → sale con 0 en 8–32 ms; matar el proceso lo ve el `WaitForMultipleObjects` de la barrera en el acto |

## 17. F1 de punta a punta (16-nov): el firmware real de la estación contra el MNA, a ×0,12–0,2

Rama `micros/f1`, módulo con los parches 0001–0003, `estacion_meteo.ino` (núcleo esp32 3.3.12, `esp32:esp32:nodemcu-32s`) y la estación armada por `guias\estacion-meteorologica.json`. **El equipo no estaba en reposo** (otros procesos y, en la autoprueba, la propia ventana). Paso del MNA de 100 µs, cuantos de 1 ms.

**Exactitud** (`EstacionFirmwareTests`, App, con QEMU):

| Caso | MNA | `prueba_firmware.py` con las tensiones del MNA | Firmware |
|---|---|---|---|
| NTC a 10 °C | G32 205,5 mV, G35 1650,0 mV | 10,071 °C | 10,09 °C, vT 206 mV, 3V3 3300 mV |
| NTC a 25 °C | G32 730,2 mV | 25,057 °C | 25,05 °C, vT 730 mV |
| NTC a 60 °C | G32 1965,4 mV | 60,073 °C | 60,06 °C, vT 1965 mV |
| Viento 20 km/h | 13,78 Hz | — | 20,0 km/h |
| Viento 150 km/h | 103,35 Hz | — | 150,0 km/h |
| AHT20 + BMP280 | 31,5 °C, 72,5 %, 905,4 hPa | — | 31,50 °C, 72,50 %, 905,40 hPa |

**Velocidad y tiempos:**

- Pruebas (Debug, JIT): cada una arranca el micro y simula de 4 a 8 s en 31–43 s de reloj (≈ 0,17×; el primer segundo, con el arranque y el escaneo I²C, va a ≈ 0,05–0,08×).
- Autoprueba (AOT): 10 s simulados en 62,5 s (×0,16) avanzando de forma síncrona; con el hilo de la simulación en tiempo real la barra marca ×0,12. Toda la autoprueba pasa de ~100 a 158 s; el límite de `app.ps1` sube de 120 a 300 s.
- **F1.7, del clic a la estación corriendo** (hasta su primera salida serie, que el ROM da a ≈ 0,3 s simulados): **9,4 s** con la imagen ya compilada (caché propia, o la compilación del Arduino IDE para ese sketch, que se reutiliza si es más nueva que sus fuentes); casi todo es arrancar la emulación a ×0,05. Si `arduino-cli` tiene que compilar, se suman **16,6 s** con su caché de compilación caliente (3,8 s de arranque del propio `arduino-cli`, 6,4 s de enlazado) y **≈ 90 s** en frío: la meta de < 15 s se cumple solo cuando el sketch ya estaba compilado.
- Wi-Fi (parche 0003): el saludo WPA2 y la primera trama por `127.0.0.1:<puerto>` a los ≈ 4,7 s simulados.

**Fallos que solo se vieron al unir** (cada uno con su prueba): el módulo se cerraba al primer milisegundo por un sello 2 ns antes de su `T_m0`; el registro de arranque salía `0x3f` (MNA sin resolver en t = 0); y en el exe AOT el hilo de la simulación moría al publicar la velocidad del primer micro (`CultureInfo.GetCultureInfo("es-ES")` lanza en globalización invariante) y la interfaz quedaba esperando su candado para siempre. Además, con el hilo siempre por detrás, volvía a tomar el candado enseguida y la interfaz no entraba: ahora suelta 1 ms entre tramos.

## 18. Elementos finitos (M4, 16-nov): 60 000 nodos en 1,8 s; la viga del pórtico cruza con el nivel 1 a ± 5 %

Rama `mecanica/m4-fem`. Tetraedros de Kuhn sobre vóxeles con su fracción llena, CSR por bloques de 3 × 3 (triángulo superior) y gradiente conjugado con precondicionador multimalla, en Release (`DOTNET_PROCESSOR_COUNT=4`, el equipo con otras cuatro rondas compilando a la vez: las cifras de tiempo son de techo).

**Tamaños y tiempos** (`FemTimingTests`, con `UNICOMP_MEDIR_FEM=1`: un cilindro macizo de Ø 20 × 80 mm en voladizo, voxelizado desde su malla), frente a la tabla estimada de `diseno-mecanica.md` §5.2:

| Nodos | Grados de libertad | No nulos (matriz entera) | Memoria CSR | Iteraciones de CG | Voxelizado | Ensamblado | Solución | Estimado |
|---|---|---|---|---|---|---|---|---|
| 9 876 | 29 628 | 1,2 M | 6 MB | 74 | 0,14 s | 0,03 s | 0,9 s | < 0,5 s, ≈ 300 it. |
| 57 968 | 173 904 | 7,4 M | 34 MB | 75 | 0,45 s | 0,09 s | 1,8 s | 3–6 s, ≈ 800 it. |
| 190 456 | 571 368 | 24,8 M | 113 MB | 66 | 0,36 s | 0,21 s | 4,7 s | 30–60 s, ≈ 1500 it. |

La memoria es un tercio de la estimada porque solo se guarda el triángulo superior (≈ 7,5 bloques por fila en vez de 15). Las iteraciones no crecen con la malla gracias al multimalla; con Jacobi por bloques solo (lo que pedía §5.2) la placa con agujero de 30 366 nodos iba en 1128 iteraciones y la viga del pórtico de 59 150 nodos (365 mm de largo, paredes de 2 vóxeles) **no llegaba** a 1e-8 en 5000 iteraciones (‖r‖/‖f‖ = 7,5e-2): con el multimalla, 50 y 192. En piezas largas de pared fina la iteración cuesta más (la viga: 192 iteraciones en 13,5 s, frente a 75 en 1,8 s del cilindro macizo): el ciclo en V hace 5 productos en el nivel fino y los gruesos de una pared fina engordan. `Multigrid_and_Jacobi_reach_the_same_answer` comprueba que los dos dan la misma solución (56 frente a 648 iteraciones).

**Voxelizado (M4.1).** Volumen frente al de la malla: esfera −0,00 % y cilindro −0,01 % con 19 000 nodos; las **234 piezas estancas de las monedas**, con solo 8000 nodos cada una, a **± 1,21 %** la peor (`mon_bancada`) y 0,13 % de media, en 7–14 s todas. Con el centro del vóxel lleno o vacío (lo primero que se probó) la media era 6,8 % y la peor +78 % (`tap_pre_suplemento_05`, más fina que el vóxel); con 3 × 3 rayos solo en z, 1,5 % y −9,1 % (las paredes paralelas al rayo solo se muestrean). Lo que quedó: 3 × 3 rayos en cada eje, y cada vóxel toma el eje que más rayos cruzan a medias (el que corta su superficie).

**Pruebas de libro** (`FemTests`, `FemBookTests`):

| Caso | Libro | Nivel 2 | Error |
|---|---|---|---|
| Parcela (deformación constante impuesta) | exacta | desplazamientos a 1e-9, σ a 1e-6 relativo | — |
| Barra a tracción, δ = FL/EA | 0,025000 mm | 0,025000 mm | < 0,1 % |
| Voladizo, PL³/3EI, 3 capas en el canto | 1,6000 mm | 1,0991 mm | −31,3 % |
| Voladizo, 6 capas | 1,6000 mm | 1,4329 mm | −10,4 % (§5.2 estimaba < 10 %) |
| Voladizo, 8 capas (ancho 9,75 mm) | 1,6410 mm | 1,5402 mm | −6,1 % |
| Placa con agujero a tracción, Kt (Peterson, W = 10 d) | 3,03 | 2,61 | −13,8 % (< 15 %) |
| Cilindro de Lamé, u(b) en deformación plana | 0,000607 mm | 0,000616 mm | +1,5 % |
| Lamé, σθ medio en r ∈ [a + h, a + 2h] | 14,94 MPa | 15,16 MPa | +1,5 % (el peor nodo de la escalera, +20,6 %) |
| Viga en tres puntos, PL³/48EI | 0,0844 mm | 0,0803 mm | −4,8 % |
| Viga en tres puntos, σx abajo en el centro | 56,25 MPa | 48,28 MPa | −14,2 % (la carga en una línea de nodos) |

**Prueba cruzada con el nivel 1 en las monedas (M4.5, `FemCrossTests`).** El nivel 1 con la sección llena (`solid` = 1) y el nivel 2 con el material macizo, para comparar lo mismo; las piezas, las cargas y los puntos del ensamble de `guias\monedas-mecanica.unicomp`:

| Fila | Qué se cruza | Nivel 1 | Nivel 2 | Diferencia y por qué |
|---|---|---|---|---|
| E1, viga del pórtico | reacción del puntal | 20,9 N | 19,93 N | −4,6 %: el apoyo del nivel 2 es una franja de nodos de 1 vóxel, no un punto |
| E1 | flecha del tramo P1-puntal | 0,29 mm | 0,289 mm | −0,4 %. La viga real son dos tubos (`t_P1-P2_1` y `_2`); el nivel 1 la toma entera con la sección de `_2`, y el nivel 2 calcula esa misma viga ideal (tubo de 16 mm con la pared del área cortada, 59 150 nodos, 2 capas) |
| E2, columna F4-P1 | compresión R/A con R = 6,4 N | 0,058 MPa | 0,058 MPa | −0,1 %. El pandeo (Pcr 811 N) **no se cruza**: el nivel 2 es lineal (falta el análisis de pandeo por autovalores) |
| E4, remaches del colgante | τ medio en el corte | 4,04 MPa | 4,13 MPa | +2,3 % (el área en vóxeles es 7,52 mm² frente a 7,42) |
| E4 | τ pico en el corte | 4,04 MPa (medio) | 13,7 MPa | ×3,4: las esquinas de la ranura y el borde entre la placa y la carga; el nivel 1 usa la media, como `esfuerzos.py` |
| E5, bajada del retorno A | σ en la raíz | 2,07 MPa | 2,68 MPa | +29 %: el nivel 2 ve la concentración en el codo de la raíz que la fórmula M·c/I no ve |
| E6, rosca del M3 del tensor | presión en la pared del agujero (mediana de la mitad cargada) | 0,57 MPa | 2,02 MPa | ×3,5: el agujero de Ø 2,55 cabe en unos 4 vóxeles (0,665 mm) y la carga en coseno se concentra en pocos nodos; el pico, 45 MPa, es de la escalera. Hace falta afinar la malla cerca del agujero para cruzarlo bien |

Conclusión: donde el nivel 1 es una cuenta de equilibrio (reacciones, compresión, cortante medio) los dos cruzan a ± 5 %; donde hay concentraciones (raíz, ranura, agujero) el nivel 2 da más, como debe; la flecha cruza porque la viga ideal es esbelta y lineal. Lo que no se puede cruzar todavía: el pandeo (E2) y un agujero pequeño con la malla uniforme (E6).

**Autoprueba (AOT).** La línea `esfuerzos:` arma con clics en el 3D el estudio de la viga `t_P1-P2_2` (empotrada, apoyada y 20 N arriba) y lo calcula en el exe AOT: 54 460 nodos de 0,8 mm (2 capas en la pared, con aviso), 265 iteraciones en 6,8 s, σ de von Mises máxima 3,28 MPa y desplazamiento 0,348 mm; el mapa usa la escala entera (1333/3457/663/180/31 vértices de azul a rojo) y la captura 3D tiene 2607 píxeles fríos (la prueba exige que el mapa se vea, no solo que esté en la lista: en una primera versión MateRefresh cambiaba el estudio por una copia en cada vuelta del panel, la pestaña daba el resultado por viejo y quitaba el mapa antes de pintarlo).

## 19. Editor de código y pestaña Código (F2.1, F2.2 y F2.4, 16-nov): ≥ 374 cuadros/s al desplazar 10 000 líneas y ≤ 3 ms por tecla; compilar la estación, 23 s

Equipo de Daniel (Ryzen 7 7435HS, RTX 3050), exe AOT, con otras cuatro rondas compilando a la vez. Lo mide la línea `codigo` de la autoprueba con el `CodeEditor` de verdad (Direct2D, DirectWrite, `Present` sin esperar al vsync) sobre un archivo de 10 011 líneas (la estación repetida).

| Presupuesto (§8.3) | Objetivo | Medido |
|---|---|---|
| Desplazar 10 000 líneas, 3 filas por cuadro, 300 cuadros | ≥ 60 cuadros/s (≤ 16,7 ms) | media 1,6–2,7 ms (374–617 cuadros/s en dos corridas), p95 2,3–3,6 ms |
| Escribir con 10 000 líneas (de la orden al cuadro presentado), 200 teclas | < 16 ms | media 1,74–2,97 ms, p95 2,3–4,4 ms, peor 5,8–8,0 ms |
| Lo mismo en Core sin pintar (`CodeTextTests`, JIT) | — | < 1 ms de media con las 60 líneas de alrededor leídas tras cada tecla; 1400 saltos de línea en < 50 ms |
| Compilar la estación (incremental) | < 10 s | **no se cumple**: 22,7–24,4 s con `arduino-cli compile` sin cambios o con el `.ino` tocado (CPU al 39 %); 35–68 s dentro de la autoprueba con el equipo cargado. Casi todo es arrancar `arduino-cli`, buscar bibliotecas y enlazar; pide el `arduino-cli daemon` (pendiente) |

- La tabla de piezas no crece al escribir seguido (la pieza de la última inserción se alarga): 500 letras en el mismo sitio dejan 3 piezas.
- La primera tecla en Debug tarda ~22 ms por el JIT; en el exe AOT no hay JIT y el peor caso medido es 8 ms.
- `-fdiagnostics-format=json` en `compiler.cpp.extra_flags` hace que `arduino-cli` 1.6 entre en pánico (`detector.findIncludeForOldCompilers`: índice fuera de rango al leer la salida del preprocesador). Los diagnósticos se toman de `builder_result.diagnostics` del JSON de `arduino-cli`, que ya trae archivo, línea y columna del `.ino` por las `#line` del preprocesado: el error de prueba de la estación sale en `estacion_meteo.ino:481:10`.
- UI Automation: el patrón de texto da la línea del cursor (lo que lee Narrador al bajar) y mover el rango una línea da la siguiente; el contexto de TSF (`CoreTextServicesManager.GetForCurrentView().CreateEditContext()`) se crea también en una app de escritorio sin `CoreWindow` (probado en Windows 11 26200, en consola y en el exe).

## 20. Servidor de lenguaje, bibliotecas y monitor (F2.3, F2.5, F2.7; 16-nov): clangd listo en ≈ 60 s en frío, 150–200 ms por autocompletado; la estación con el E01 compila en 114 s en frío

Mismo equipo, con otras rondas compilando a la vez. `arduino-language-server` y `clangd` 14 del Arduino IDE 2.3 (`arduino-cli` 1.6.0, núcleo `esp32:esp32` 3.3.12), sobre una copia de `estacion_meteo.ino`; registros del servidor con `UNICOMP_LSP_LOG`.

| Medida | Medido |
|---|---|
| `initialize` contestado | 3–5 ms (el servidor contesta enseguida) |
| `didOpen` hasta que el servidor lo pasa a clangd (base de compilación con `arduino-cli compile --only-compilation-database`) | 61–63 s en frío |
| Primeras propuestas de verdad (métodos de `TwoWire` tras `Wire.`) | ≈ 60–65 s desde lanzar el servidor; antes, clangd contesta con las palabras del archivo (`kind` 1, `deprecated`) |
| Cada petición de autocompletado después | 150–210 ms del envío a la respuesta (100 propuestas, `isIncomplete`) |
| Error al escribir (`funcionQueNoExiste(3);`) hasta su `publishDiagnostics` | por debajo de 2 s |
| Errores falsos de clangd sobre la estación sin tocar | 5 o más (`isnan` sin declarar, `HardwareSerial` que no es `Print`), todos en la base (`DiagnosticBaseline`): 0 enseñados |
| `initialize` con la capacidad `semanticTokens` del cliente | **no contesta** (60 s y 5 min probados): se quitó |
| Compilar la estación con `USAR_E01 = 1` y `--dump-profile` | 113,7 s en frío (RF24 1.6.2 del bloc del usuario, `Wire`, `WiFi`, `Networking`, `Preferences` y `SPI` de la plataforma) |
| Tamaño de la cadena para el paquete (`arduino-cli`, `arduino-language-server`, `clangd`, `clang-format`) | 86 MB |

- El servidor de lenguaje procesa los mensajes en orden: mientras genera la base de compilación, `didOpen` y lo que venga detrás esperan. El cliente no bloquea al editor: cada petición tiene 4 s de paciencia y si no, contestan las palabras de Arduino.
- clangd 14 no rellena `labelDetails`: la firma va en la etiqueta («` begin(…)`», con espacio o «•» delante) y el nombre en `filterText`.
- El monitor marca cada línea con el instante simulado de su primer carácter (el del registro de UART más un cuadro por byte, 86,8 µs a 115 200 baudios).

## F4. MNA disperso y combustible de Wasm (17-nov, `micros/f4-comportamientos`): la escena de 200 nodos ≈ 10× más rápida; un bucle sin fin se corta en milisegundos

Mismo equipo, con otras tres rondas compilando y probando a la vez. MNA en Release con la compilación por niveles apagada (`DOTNET_TieredCompilation=0`, lo más parecido al exe AOT; con ella encendida los métodos llamados menos de 30 veces quedan en el nivel 0 y las cifras salen 3–10 veces peores), mejor de 5 tandas de 50 pasos de 1 µs. Escena sintética: rejilla de filas × columnas con resistencias entre vecinos, un condensador a tierra por nodo, un diodo por columna en la última fila (Newton refactoriza en cada vuelta: 2–3 vueltas por paso) y 4 fuentes (`SparseMnaTests.Scene`).

| Nodos (incógnitas) | Densa (µs/paso) | Dispersa (µs/paso) | Ganancia |
|---|---|---|---|
| 10 (14) | 4,5 | 4,1 | 1,1× |
| 18 (22) | 9,5 | 6,7 | 1,4× |
| 40 (44) | 27,6 | 15,6 | 1,8× |
| 80 (84) | 115,7 | 33,3 | 3,5× |
| 120 (124) | 483,8 | 92,4 | 5,2× |
| **200 (204)** | **1587** | **164** | **9,7×** |
| 300 (304) | 5257 | 300 | 17,6× |
| 500 (504) | 15 270 | 851 | 17,9× |

- 200 nodos: A con 948 no nulos, L 1467 y U 1472 (diagonales incluidas) con el orden de mínimo grado: el relleno es del 55 %. Por factorización, 42 µs reutilizando pivotes y 112 µs con pivoteo completo (Gilbert-Peierls con su recorrido por columna); la refactorización con los mismos pivotes (como `klu_refactor`) fue lo que bajó el paso de 352 a 164 µs. Resolver, 8–9 µs. El orden de mínimo grado de esos 204 se calcula en 1–12 ms, una vez al rearmar.
- El §8.2 estimaba 20–40 µs por paso para 120 nodos «por factorización»; aquí son ≈ 30 µs por vuelta de Newton, con 2–3 vueltas por paso por los diodos. La tarea siguiente para bajar más es saltarse los dispositivos que no cambian y las islas sin conexión (§8.2).
- La dispersa ya gana con 14 incógnitas; `Simulator.SparseThreshold` queda en 20 (`MnaSolver.Auto`). La estación (52 incógnitas) pasa a dispersa y da los mismos valores: diferencia máxima 0,000 µV en todos los nodos en 20 ms de transitorio (`SparseMnaTests.La_estacion_da_los_mismos_milivoltios_con_el_MNA_disperso`).

Wasmtime 50.0.1 (la DLL completa de `native\bin\wasmtime`, 20,27 MB), mismo equipo, pruebas en Debug:

| Medida | Medido |
|---|---|
| `wat2wasm` del módulo de prueba (registros por I²C con agenda, salida y magnitud) | 28,6 ms la primera vez (incluye cargar la DLL) |
| Compilar el módulo con Cranelift | 11,1 ms; el mismo contenido otra vez sale de la caché por SHA-256 |
| Instanciar el primer dispositivo (almacén, límites y enlazador con las 9 funciones `host_*`) | 10,7 ms; el segundo del mismo módulo, 0,35 ms |
| Una llamada `dev_i2c` (escritura de un byte) de ida y vuelta | 1,35 µs, 23 unidades de combustible |
| Bucle sin fin con 5 000 000 de combustible por llamada | cortado con `OUT_OF_FUEL` en 8,0 ms; el dispositivo queda en rojo y las llamadas siguientes contestan NACK sin entrar al módulo |
| La estación con el firmware de prueba y un dispositivo Wasm colgado en 0x40 | el escaneo I²C sigue encontrando 0x38 y 0x77, temperatura de referencia 25,00 °C, aviso `MICRO_BUS` «sin combustible» (`DeviceBankTests.Un_dispositivo_Wasm_con_un_bucle_sin_fin_no_cuelga_la_estacion`) |

- Con 1,35 µs por byte, una transacción de lectura de 6 bytes del BMP280 cuesta ≈ 10 µs en Wasm: por debajo de un cuanto de 20 µs del §2.4. El combustible por llamada (5·10⁶) deja ≈ 200 000 veces el trabajo de una llamada normal antes de cortar.
- Peso: se distribuye la DLL completa (20,27 MB) y no la de `min\` (1,95 MB), que solo carga módulos ya compilados (`.cwasm`) y los ata a la versión exacta de Wasmtime: un paquete de terceros dejaría de cargar en cada actualización. Con ella el total medido en F0 queda en 145,0 MB frente a los 140 aprobados; ver «Resultado de F4, primera mitad».

## F5. Física con Jolt (primera mitad, 17-nov): la misma traza bit a bit con 0, 2 y 4 hilos; la estación, 88 µs por paso

`unicomp_jolt.dll` (API propia en C, Jolt 5.7.0 estático, `CROSS_PLATFORM_DETERMINISTIC`, CRT estático): **1,17 MB**, compila en 0,7 min con 4 hilos (MSVC 19.44). Pruebas en `tests\Unicomp.Core.Tests\Physics` (Debug, con el equipo cargado por otras tres rondas: ninguna cifra es de un equipo en reposo).

| Medida | Medido |
|---|---|
| Determinismo: 12 cajas que caen y chocan, 600 pasos de 1 ms, las 13 poses en cada paso | **idéntica bit a bit** con 0 (un hilo), 2 y 4 hilos del JobSystem; lo mismo armado desde `MechanicsModel` |
| Caída libre 1 s (paso de 1 ms) | Euler semiimplícito exacto: y = 10 − g·dt²·n(n+1)/2 a 1 mm |
| Péndulo compuesto (varilla de 0,2 m; paleta de MDF de 60 × 10 × 3 mm armada desde las relaciones) | periodo a ± 1 % del de libro |
| Plano inclinado a 30° con μ = 0,3 del par de materiales | aceleración a ± 3 % de g·(sin θ − μ·cos θ) |
| Rebote con e = 0,8 del par | altura a ± 10 % de e²·h |
| Engranaje 10:20 y piñón-cremallera de r = 10 mm | razón −0,5 a ± 0,01; 100 rad/m |
| Moneda de 1000 COP (Ø 26,7 × 2 mm) de canto a 40 m/s contra una pared de 1 mm | sin CCD la atraviesa; con CCD (`LinearCast`) no |
| La estación (8 cuerpos, 4 uniones: 3 fijas y la bisagra del rotor) | **88 µs por paso** de 1 ms, con 2 subpasos de colisión y 2 hilos |

- **Jolt y las piezas pequeñas.** En metros y kilogramos, `MotionProperties` toma por nula una inercia por debajo de 1e-6 kg·m² (una pieza de 5 g y 2 cm) y la cambia por la de una esfera de 1 m: un brazo de servo de 5 g giraba 5000 veces más despacio. La DLL trabaja dentro en **milímetros y gramos** (la API sigue en el SI) con escalas de contacto de montaje: contacto especulativo 1 mm, holgura de penetración 0,1 mm, reposo por debajo de 2 mm/s y restitución desde 50 mm/s (`Small_parts_keep_their_own_inertia`).
- El motor de posición de una deslizadera acoplada a un piñón-cremallera oscila lento (≈ 0,5 Hz con un muelle de 20 Hz): el muelle de Jolt no ve la inercia que le suma la otra unión. El de una bisagra (el servo) llega al ángulo sin oscilar.
- Sin medir aún: la escena de las monedas (60 cuerpos y ≈ 200 contactos; meta de 50–100 µs por paso, §8.2) y las cifras con el equipo en reposo.

**Segunda mitad (17-nov): actuadores y sensores.** Pruebas en `tests\Unicomp.Core.Tests\Physics\DeviceTests.cs` y `AcceptanceTests.cs`, con el equipo cargado (cuatro rondas a la vez).

| Medida | Medido |
|---|---|
| Servo SG90 sin carga, pulso de 1,5 ms | llega a 90° ± 0,9° (banda muerta de 10 µs); 45° entre 75 y 82 ms (libro: 75 ms a 0,1 s/60°) |
| SG90 bloqueado a 30° a 5 V | par = 1,8 kgf·cm·5/4,8 a ± 2 %, 650 mA; aviso `FISICA_SERVO_TOPE` a 1 s |
| Pulsador 6×6 empujado con 1,4 N y con 1,8 N | no cierra / cierra al fondo (0,25 mm) dentro de los 10 ms siguientes |
| Imán Ø5 × 3 N42 en su eje y en su ecuador a 20 mm | el dipolo de libro a 1e-5 |
| Encoder de 20 ranuras a 1 vuelta/s | 40 flancos alternos por vuelta, separados 25 ms ± 2 % |
| Paso a paso de 0,4 N·m, 200 pasos en 1 s | una vuelta ± 1 paso; con 1 N·m en contra pierde los pasos de 4 en 4 y avisa |
| Motor TT 1:48 con 9 V moviendo una barra de acero | V = R·I + ke·ω del motor a ± 2 % con ω de la física |
| Bloque de PLA en una banda de goma a 0,2 m/s (μ = 0,6) | llega a 0,1 m/s en 17,0 ms (libro: v/(2μg) = 17,0 ms) |
| VL53L0X (9 rayos en 25°) contra una pared a 100 mm | 100 ± 0,5 mm y la reflectancia del PLA |
| MPU6050 quieto / en caída libre | +9,81 ± 0,05 m/s² hacia arriba / 0 ± 0,1 |
| `servo-boton.unicomp` (§5.4), 10 corridas de 1 s con el micro falso | LED 333,5 ms después de la orden (0,25–0,45 s), paleta a 61°; las diez iguales hasta el ns |
| Moneda de 1000 COP lanzada al azar en una canaleta con banda a 0,2 m/s, 10 000 corridas de 0,25 s | ninguna atraviesa; lo más que se mete es 1 mm (el centro baja a 0); 33–56 µs por paso y escena con 4 escenas en paralelo |
| KY-024 de la estación con el rotor en la física (150 km/h) | DO a 113,703 Hz con el estímulo en 113,682 (0,02 %); 92 mT con el imán encima del 49E |

- **Fijos convexos como sólidos.** Con la banda como `MeshShape` (una malla no tiene dentro), una moneda que gira a 50 rad/s la cruzaba en 6 de 10 000 corridas: el CCD de Jolt (`LinearCast`) barre la traslación, no el giro. Ahora una pieza fija convexa (placas, paredes) va como su casco y solo la cóncava como malla; con eso, ninguna.
- **Acoplamiento explícito al milisegundo.** El servo lee el pulso, el motor DC su corriente y el paso a paso sus pasos al principio del milisegundo; la física devuelve velocidades y contactos al final. Es estable mientras la constante de tiempo mecánica pase de 1 ms: una barra de acero de 1,7·10⁻⁴ kg·m² en un TT 1:48 sí (la fem amortigua con b = kt·ke·48²/R ≈ 0,12 N·m·s: hace falta J > b·dt/2 = 6·10⁻⁵); una paleta de 1,5 g directamente en el eje, no. El paso a paso no puede ir explícito (su rigidez de pequeño ángulo, retención·50, da ≈ 300 Hz con la inercia de un NEMA 17): va como motor de posición de Jolt hacia el equilibrio más cercano con el par limitado.
- El pulsador es un émbolo propio en una deslizadera con un motor de posición rígido (5 kHz) y la fuerza limitada a la de accionamiento: con un muelle de 200 Hz cedía con 0,01 N (el muelle de Jolt escala con la masa del émbolo, 0,05 g).

## F3. Depurador, tabla del ADC y compilar por el daemon (17-nov): parado en la ISR del viento a los 44–65 s, dt_previo a 0,02 %; compilar por el daemon, sin conclusión con el equipo cargado

Mismo equipo, **con cuatro rondas trabajando a la vez** (la CPU entre el 80 y el 100 % en todas las medidas): ninguna cifra de tiempo es de un equipo en reposo. Módulo del ESP32 con el parche 0005 en `.entorno\qemu-esp32\modulo-f3` (`UNICOMP_MODULO_ESP32`), `xtensa-esp-elf-gdb` 17.1_20260402 del núcleo `esp32:esp32` 3.3.12, `arduino-cli` 1.6.0.

| Medida | Medido |
|---|---|
| Criterio de F3 (`DepuradorTests`): conectar gdb, punto de parada en `dt_previo = dt;` con «dt_previo > 0» y contador 3, seguir hasta que pare | 44–65 s de pared (la estación arranca a ×0,12–0,2 y para en el quinto pulso, t = 0,69–4,18 s simulados según cuándo se conecta) |
| `dt_previo` a 20 km/h (13,780 imanes/s, periodo 72 571 µs) | 72 557, 72 570 y 72 503 µs en tres corridas (−0,02 %, −0,001 %, −0,09 %) |
| El mundo parado | el instante de la instantánea y el número de muestras del osciloscopio no cambian en 1,5 s de pared; la traza acaba en el paso del MNA anterior al flanco de bajada de G27 (3,28 V) y el primer paso tras la parada ya está en 0,08 V |
| Puntos de parada del mundo con el micro falso (`CosimDebugTests`) | parada por pin de entrada a [t, t + 3 ns] del flanco; por pin de salida, en el instante exacto de la escritura; parar y seguir dan la misma traza que sin parar |
| Primer intento sin la guarda `unicomp_debug_pending` (parche 0005) | 1 de 1: un punto de parada que cae justo en la parada del mundo deja el micro en la barrera (`state` = 1) y el mundo lo da por colgado a los 5 s; con la guarda, 0 en las corridas siguientes |
| Tabla del ADC (`build\medir-tabla-adc.ps1`, 4096 cuentas × 8 columnas por la UART a 921 600 baudios) | 6 s simulados; ADC1 a 11 dB reproduce los cuatro puntos de F0 (100 → 223, 1500 → 1350, 1900 → 1673, 2000 → 1753 mV); ADC2 sale con sus propios coeficientes (cuenta 0: 63 mV a 0 dB frente a 75 de ADC1) |
| F1.3 con la tabla medida | 10,09 / 25,05 / 60,06 °C (las mismas que con el ajuste lineal: ADC1 ya era ese ajuste) |
| `arduino-cli compile` de la estación por la línea de órdenes, equipo al 90 % | en frío 156 s; sin cambios 35 s; con el `.ino` tocado 77 s (arranque 12,7 s, ganchos previos 4,3 s, detección de bibliotecas 11 s, prototipos 13 s, sketch 12,6 s, núcleo 2 s, enlace 13 s, imagen y unión 5 s) |
| Incremental, línea de órdenes frente a `arduino-cli daemon` (`ArduinoDaemonTests`, el mismo equipo cargado) | **corrección de la revisión:** esas tres corridas (110,5/53,8, 62,5/86,0 y 150,6/125,7 s) eran las dos por la línea de órdenes, porque el daemon salía al arrancar (entrada estándar cerrada) y el mensaje gRPC iba en HTTP/1.1; arreglado, 48,1 s frente a 46,2 s con el equipo cargado; en las dos, mismo tamaño, misma carpeta de compilación y mismas bibliotecas. **Ni la meta de < 10 s ni el ahorro del daemon se pudieron medir**: con la CPU ocupada por otras rondas ni la línea de órdenes baja de 35 s sin cambios (F2 midió 22,7–24,4 s) |
| Cierre del módulo con un firmware ocioso | 8 de 9 corridas salen en 12–88 ms; 1 no salió en 5 s (con el equipo cargado; también con el módulo de F1 se vio una vez en F1, ver pendiente) |
| Determinismo (`Diez_corridas_con_tramos_distintos_dan_la_misma_traza`) con el equipo cargado | la traza (M2W, serie, instante final) igual en todas; el contador de instrucciones difiere en 14 con el módulo de F1 y en 4 643 con el de F3, ambos fuera del ±4 de la prueba (residuo ya anotado en la revisión de F1) |

## Ronda del emulador (17-nov, `main`): la misma cuenta de instrucciones en las diez corridas; DallasTemperature lee bien la primera vez

Equipo con la sesión de Rodaje trabajando a la vez (`DOTNET_PROCESSOR_COUNT=2`, QEMU con 2 trabajos de ninja). Módulo con los parches 0001–0009 (layout 1.2) en `.entorno\qemu-esp32\modulo`. Las pruebas, con `build\probar.ps1 -Filtro` o `dotnet test --filter` sobre el módulo de trabajo.

| Medida | Medido |
|---|---|
| Recompilar `libqemu-xtensa.dll` tras tocar 3–6 archivos del fork (ninja -j2, enlace incluido) | 28 s |
| Corrida de 2 s de la estación con el fork instrumentado: vueltas del hilo de turnos / ejecuciones de una CPU / saltos de `unicomp_warp` / temporizadores virtuales | 77 289 / 153 814 / 29 / 3 334, todos los temporizadores en el hilo de la vCPU; fecha límite de `QEMU_CLOCK_REALTIME` −1 en todas las vueltas |
| `cpu_exit` desde otro hilo durante la corrida | 223 + 223 al arrancar (antes de la primera instrucción); después, solo los de `pause_all_vcpus` del reinicio del APP CPU |
| Diferencia entre corridas iguales sin el parche 0006 | la CPU 1 ejecuta 0 o 1 instrucción antes de que el bucle principal la pare (2 de 10 corridas, en reposo); con 0–4 ms de retraso inyectado antes del reinicio, +17 (497 675 415 frente a 497 675 398) |
| `Diez_corridas_con_tramos_distintos_dan_la_misma_traza` con 0006 | 497 264 213 instrucciones en las diez, en reposo y con el retraso inyectado; M2W `F10A206E…075F` con el módulo final (el `PIN_STATE` de G3 lleva ya la señal de RX de la UART0), 353 llamadas, 256 conversiones, 1 999 000 003 ns |
| DS18B20 con `DallasTemperature` 4.0.6 y `OneWire` 2.3.8 sin cambios (`El_DS18B20_se_lee_por_1_Wire_desde_el_ESP32`) | primera lectura 25,0000 °C; luego 23,5 y −10,125; 23 152 llamadas en la prueba (dos por franja; DallasTemperature espera la conversión sondeando con franjas de lectura); 79 s de pared |
| Franjas en el ESP32 emulado (registro de 1-Wire del módulo) | con OneWire: reinicio 481 µs bajo, escribir 0 68 µs, leer 2,3–2,9 µs; con `pinMode`/`digitalWrite` a mano: escribir 1 19 µs, escribir 0 74 µs, leer 12 µs (por eso el sketch a mano de F4 leía a los ≈ 30 µs, al borde de la respuesta de 30 µs) |
| `ModuloEsp32Tests` (SPI, UART, G27, PCNT, EN) | «FF BE DF», «HOLA», G27 a 3,3 V y 0 V tras EN, PCNT 0 con un NOTICE 3; 32 s |
| Lo mismo con el módulo de F3 (`mundo-prueba`) | G27 = 1 (el pull-up ya iba), SPI «FF FF FF» y el programa no llega a «# listo» en 2 s (el acceso al PCNT sin mapear lo tumba) |
| ESP32 DevKit (`esp32:esp32:esp32`, flash QIO) | arranca y llega a «# listo»; 32 s |
| `servo_boton.ino` con ESP32Servo en QEMU | orden 0,864 s, botón 1,1939 s, LED 331,0 ms después, paleta 61,3° |
| PCA9685 con Adafruit PWM Servo Driver 3.0.3 de verdad | 0,00 / 29,84 / 59,89 / 89,94 / 119,99 / 150,04°; 11 s |
| VL53L0X de Pololu 1.3.1 (`El_VL53L0X_se_lee_con_la_biblioteca_de_Pololu`) | 500 y 1234 mm; 40 s |
| Cierre del módulo con un firmware ocioso (`mundo-prueba`, 2 s simulados) | 12 de 12 en 6–11 ms (8 de ellas en 8 ms); ninguna se quedó colgada |

## Compilar la estación incremental (§8.3, 17-nov, `main`): un cambio de una línea, de 28 s por el daemon a 7,3–7,4 s por la compilación rápida

> **Nota del 20-nov:** la cabecera precompilada de fondo que da las cifras de 7,3–7,4 s **se quitó** (ver «Sin cabecera precompilada» al final de esta sección): la compilación rápida de ahora tarda en torno a 10 s. Lo de abajo es el histórico de la ronda del 17-nov.

**Equipo en reposo** (la CPU al 1–8 % antes de cada medida; la sesión de Rodaje no compilaba). `arduino-cli` 1.6.0 del Arduino IDE, núcleo `esp32:esp32` 3.3.12, `esp32:esp32:nodemcu-32s`, la estación de `.entorno\estacion\estacion_meteo` copiada a una carpeta temporal. «Cambio de una línea»: un comentario al final o una línea nueva dentro de `setup()` (todo lo de debajo baja una línea). Reparto de arduino-cli por las marcas de tiempo de su salida con `-v`; el de la compilación rápida lo escribe ella en el log (`CompilacionRapidaTests`).

| Fase | `arduino-cli compile` (línea de órdenes) | Por el daemon | Compilación rápida |
|---|---|---|---|
| Arranque, índices y plataforma | 3,7 s | — (instancia viva) | — |
| Ganchos previos (particiones, bootloader con esptool) | 2,6 s | 2,6 s | — (no cambian) |
| Detección de bibliotecas (5 pasadas de `g++ -E`, ~2,5 s cada una) | 9,0–9,8 s | 9,0–9,8 s | — (directivas iguales) |
| Prototipos (`g++ -E` + ctags) | 3,5–4,2 s | 3,5–4,2 s | 0,08–0,09 s (ctags sobre el .ino, dos veces) |
| Compilar el sketch | 3,8–4,3 s | 3,8–4,3 s | 0,58–1,27 s con la cabecera precompilada; 3,9 s sin ella |
| Núcleo precompilado (comprobarlo) | 2,1–2,7 s | 2,1–2,7 s | — |
| Enlace | 4,7–4,8 s | 4,7–4,8 s | 4,32–4,70 s (la misma orden) |
| Imagen, particiones, merged.bin y tamaño | 2,3 s | 2,3 s | 1,64–1,79 s (sin `gen_esp32part`) |
| **Total** | **32–34 s** | **28,1–28,7 s** (6 corridas) | **7,3–7,4 s** (3 corridas); 10,1–10,3 s sin la cabecera precompilada |

| Otras medidas | Medido |
|---|---|
| `skip_libraries_discovery` (`--skip-libraries-discovery`, campo 28) con los `#include` iguales | **no vale para compilar:** quita la detección (el enlace empieza a los 19,3 s en vez de a los 24,7 s), pero el enlace falla con referencias sin definir: no compila ni enlaza las bibliotecas, solo lee las carpetas de `libraries.cache` (es para el servidor de lenguaje) |
| `g++ -ftime-report` del .ino.cpp de la estación | 3,85 s de CPU, 3,57 s (93 %) en leer cabeceras (Arduino.h, WiFi, FreeRTOS, ESP-IDF) |
| Cabecera precompilada solo de `Arduino.h` / de todo el principio del sketch (directivas hasta la primera línea de código) | compilar el sketch 2,4 s / 0,5–0,6 s; precompilarla 3,4 s / 5,1–5,3 s (89,7 MB) |
| Fallos de la cabecera precompilada («PCH allocation failure»: el GCC de MinGW no puede mapearla en su dirección) | 3 de 12 a mano; desde la App, a veces todas las de una misma cabecera; cada fallo tarda 2,1 s (4 esperas de 0,5 s). Por eso: dos con ella y una sin ella a la vez, y se rehace la cabecera si gana la de sin ella |
| El ELF con y sin la cabecera precompilada, sin la información de depuración (`objcopy --strip-debug`) | idéntico byte a byte; las secciones del .o también (`objdump -s -r`) |
| La imagen de la compilación rápida sin la cabecera precompilada frente a la de arduino-cli | merged.bin idéntica byte a byte, mismo .ino.cpp, mismo tamaño (962 360 B de programa, 49 888 B de datos) |
| Enlace sin `--Map` ni `--cref` | 4,2 s frente a 4,6 s (no se cambió: `--cref` va en el `@ld_flags` del núcleo y sin `--Map` sale por la salida estándar, 6,4 s) |
| `ld --stats` | 4,07 s dentro de `ld`: leer los ~100 archivos de ESP-IDF con información de depuración y escribir el ELF de 12 MB |

**Con el equipo cargado no se midió de nuevo.** Las cifras de F3 con cuatro rondas a la vez eran 46–48 s para el mismo cambio, con el arranque 12,7 s, la detección 11 s, los prototipos 13 s y el enlace 13 s: la carga multiplicaba cada fase por 2,5–3. Si la proporción se mantiene, la compilación rápida (casi todo enlace) quedaría en ~20 s con el equipo así de cargado; la meta de < 10 s se cumple en reposo.

**Cabos de la misma ronda (17-nov, la otra sesión trabajando: CPU al 9–29 % antes de cada medida):**

| Medida | Medido |
|---|---|
| Compilación rápida con dos compiladores a la vez como mucho (una sin cabecera precompilada y una con ella, otra por cada fallo) | total 7,7–9,7 s, sketch 0,75–2,82 s (CPU al 9–23 %); con tres a la vez y en reposo eran 7,3–7,4 s y 0,75–1,27 s. Se nota poco: lo que pesa es el enlace, que con carga sube a 4,8–5,3 s |
| Una vez fallaron las dos con la cabecera y ganó la de sin ella | 12,0 s; la cabecera se rehízo de fondo y la siguiente compilación salió con ella en 7,7 s |
| Arreglar un error dentro de `setup()` tras una compilación que falló | 8,0 s por la vía rápida (CPU al 29 %; la completa de la misma corrida, 42,6 s); antes, 29,3 s por arduino-cli porque el fallo borraba la receta |
| Autoprueba, «deshecho, compila en» (CPU al 18 %) | 17,3 s (antes 40,8 s) |
| La imagen de la vía rápida con la cabecera precompilada en QEMU (la estación con un `Serial.println` nuevo en `setup()`) | arranca, llega a la primera trama e imprime la línea nueva, sin fallo del micro |
| Lo instalado fuera de Unicomp | se ve en la fecha de las carpetas de bibliotecas (bloc e integradas, con cada biblioteca) y de `packages` (fabricante, `hardware`, `tools` y cada plataforma y herramienta): unas 100 fechas por consulta |

### Sin cabecera precompilada (20-nov, `main`): un cambio de una línea en torno a 10 s

Tres revisiones de lectura seguidas (ucrev1-3, `diseno-micros-fisica.md`) encontraron unos siete defectos en la cabecera precompilada de fondo (marca de fallo, huella de dependencias, reintentos, límite de procesos) a cambio de ~2 s de unos 8; se quitó con todo lo que solo la servía (la huella de dependencias del `.d`, la marca de fallo, `PrecompilablePrefix`, el proceso de fondo y sus pruebas). Se conservan la receta, la huella de los datos, los prototipos con ctags y el replay de las órdenes de enlace.

**Equipo casi en reposo, no del todo:** la CPU al 11–17 % antes de la medida (otra sesión con sus procesos de fondo, sin compilar); misma estación, mismo `arduino-cli` 1.6.0, mismo núcleo 3.3.12 y misma línea nueva en `setup()` que arriba, con el daemon para la completa previa (`CompilacionRapidaTests.La_estacion_recompila_un_cambio_de_una_linea_por_la_via_rapida`, que lo escribe en su salida):

| Medida | Medido |
|---|---|
| Completa por el daemon (la receta) | 29,5 s |
| Compilación rápida, un cambio de una línea | **10,5 s** (prototipos 0,09 s, sketch 4,05 s, enlace 4,50 s, imagen y tamaño 1,87 s) |
| Arreglar un error de `setup()` tras una compilación que falló | **10,5 s** por la vía rápida (sketch 4,05 s, enlace 4,55 s, imagen y tamaño 1,86 s) |
| Imagen de la vía rápida en QEMU (la estación con la línea nueva) | arranca, llega a la primera trama e imprime la línea nueva, sin fallo del micro; la imagen es byte a byte la de arduino-cli, con el mismo `.ino.cpp` y el mismo tamaño |

Es lo que decía la medición de antes sin cabecera (10,1–10,3 s en reposo) más ~0,3 s por la carga de esta corrida: compilar el sketch (4 s, casi todo leer las cabeceras del núcleo, de WiFi y de ESP-IDF) y enlazar (4,5 s) son el 80 %. **La meta de «< 10 s» no se cumple por poco: queda en «en torno a 10 s».** Frente a 28 s del daemon sigue siendo casi tres veces menos. Con el equipo cargado no se midió de nuevo (la estimación de ~20 s de arriba cambia a ~22 s por el sketch).


## A1. Panel de animación (20-nov, `ronda/a1`): 30 canales reproduciendo, cuadro medio 6,7 ms con la GPU terminando cada uno; evaluar los 30 canales, 3 µs

Equipo de Daniel (Ryzen 7 7435HS, RTX 3050), exe AOT, `Unicomp.bat -Medir` (la escena de §5: 20 piezas, 30 cables, 39 178 triángulos, lienzo de 814×790), con otras dos sesiones usando el equipo (la CPU baila). El montaje de prueba anima **la ubicación de 10 piezas (30 canales, 5 claves cada uno, a 30 fps)** y se reproduce 5 s por el mismo camino del panel (`AnimationSession.Tick` + `Paint` con la pose de `EditorSession.Instances()`), contra el mismo bucle con el panel cerrado. Cada cuadro se **lee a CPU** (`Paint(read: true)`), así que lo medido incluye que la GPU lo termine; con `Present(0)` y la ventana fuera de pantalla el bucle solo mide lo que tarda la CPU en mandar las órdenes (0,4–0,8 ms por cuadro y 2 000 cuadros/s en dos corridas anteriores, sin que la GPU frenara) y no vale como cifra de fluidez.

| Medida | Resultado |
|---|---|
| Reproducir 30 canales (5 s, 752 cuadros) | **media 6,65 ms (150 cuadros/s), p95 24,83 ms, máximo 31,51 ms** |
| El mismo bucle sin animación | media 7,42 ms, p95 27,52 ms |
| Evaluar los 30 canales en un instante (`PoseAt`, 20 000 evaluaciones) | **3,3–4,1 µs** |
| Insertar una clave con 30 canales (dos instantáneas del montaje, un paso de deshacer) | 4,0–5,3 ms |
| Armar los 30 canales (150 claves) en una sola edición | 2,4–3,0 ms |

- **60 fps: se cumple de media y no en cada cuadro.** La media (6,65 ms) cabe cuatro veces en el cuadro de 16,7 ms, pero el p95 (24,8 ms) lo pasa: uno de cada veinte cuadros tarda más. **Lo causa la escena y la carga del equipo, no la animación**: sin animación el p95 es peor (27,5 ms) y la media también (7,4 ms; la diferencia entra en el ruido). El cuadro de la reproducción de verdad (con `Present` y sin la lectura a CPU, 1–2 ms menos) no se midió con vsync: la ventana de la medición va fuera de pantalla.
- Animar no cuesta casi nada: evaluar 30 canales son 3 µs por cuadro, el 0,05 % de un cuadro a 60 Hz. Lo que pesa es pintar, igual que en §5 (6,6–8,6 ms por cuadro con 20 piezas, 115–150 cuadros/s).
- La edición con 30 canales (4–5 ms) cuesta lo que cuestan las instantáneas de `montaje.json` de deshacer (D-014), no el evaluador; un arrastre de claves es un solo paso al soltar, no uno por movimiento del ratón.
- Un detalle de la medición: después de `PreloadMeshes` el mismo bucle de orbitar dio 0,2 ms por cuadro en vez de 7–8 (sin saber por qué); la animación se mide antes.

## F6. Cámara y audio virtuales (20-nov, `ronda/f6`): el marcador ArUco sale a 0,2 mm a 30 cm; `tone(25, 440)` mide 440,000 Hz; el aplauso enciende el LED a los 10 ms

Equipo de desarrollo con la otra sesión trabajando a la vez, `DOTNET_PROCESSOR_COUNT=2`; pruebas en Debug (el AOT irá más rápido). OpenCV 5.1.0 (`opencv-contrib-python-headless`, NumPy 2.5.5) en `.entorno\python-opencv`; Python 3.14. Cifras de `ITestOutputHelper`, no de un banco aparte.

**Cámara (CPU, `CameraRenderer`):**

| Medida | Medido |
|---|---|
| Un cuadro de 1280 × 720 de la escena de prueba (marcador de 6 × 6 celdas y fondo), submuestreo 1 / 2 | 74 ms / 122 ms (dos hilos; antes de quitar el `Sample` genérico y con la DCT escalar eran 262 / 298 ms y 296 ms de JPEG) |
| JPEG de 1280 × 720, calidad 85 (DCT con `Vector256`) | 124–156 ms (antes 296–304 ms), 34–36 KB |
| JPEG de 640 × 360, calidad 90, decodificado por `cv2.imread` | PSNR de 47,4 dB contra el cuadro sin comprimir |
| Servidor MJPEG: cuadro suelto, `.json` y rechazo de `Host` ajeno, flujo `multipart/x-mixed-replace` en orden | 23–48 ms por petición; cada cuadro nuevo llega en su parte, en orden |
| Pintado determinista | el mismo cuadro da los mismos bytes; el ruido cambia con el número de cuadro (el error cuadrático medio queda entre 2 y 4 niveles con `ReadNoise = 3`) |

**ArUco con OpenCV** (`DICT_4X4_50`, id 7, lado de 40 mm, cámara a unos 30 cm con focal de 4 mm y sensor de 3,63 mm: 1410 px de focal, el marcador ocupa 188 px; `cv2.VideoCapture` del MJPEG, esquinas a subpíxel, `solvePnP` con `IPPE_SQUARE`):

| Escenario | Error de posición (norma de los tres ejes) |
|---|---|
| Cámara inclinada, marcador girado 20°, JPEG 85, ruido de lectura 1,5 y de disparo 0,3 | **0,19–0,23 mm** (casi todo en z: 297,87 mm de verdad, 298,06–298,10 medidos; x e y a 0,01 mm) |
| Con distorsión `k1 = −0,12`, `k2 = 0,03`, `p1 = 0,0004`, `p2 = −0,0003`, marcador hacia la esquina (73, 39, 295 mm) | **0,22–0,24 mm** |
| Por el servicio de cámaras con la webcam del catálogo, marcador girado 25° a (15, 10, 300) mm, submuestreo 2 | 0,05 mm |
| Lo mismo con submuestreo 1 (el del flujo de la App al principio) | 0,50 mm (con ruido ninguno): por eso el servicio usa 2 |
| Control: la focal declarada en el `.json` un 1 % mal | **3,21 mm** (el criterio de 1 mm es sensible) |
| Bordes del marcador contra la proyección de la lente, sin OpenCV (submuestreo 4) | 546,000 px medidos contra 545,969 proyectados y 734,000 contra 734,031: 0,03 px, 0,006 mm |
| Distorsión: el borde del marcador cae donde dice Brown–Conrady | medido 1009,07 px, fórmula 1009,25, sin distorsión 1016,12 |

**Audio:**

| Medida | Medido |
|---|---|
| FFT de una senoidal de 1234,5 Hz (1 s) | 1234,5 Hz a 0,05 |
| Zumbador pasivo con PWM de 440 Hz (1 s al `IAudioSink`) | 440,00 Hz a 0,05; pico 0,50 |
| Zumbador activo alimentado | 2300,00 Hz a 0,05 |
| `tone(G25, 440)` en el ESP32 emulado (QEMU, NodeMCU-32S, un segundo tras 2,5 s simulados; 43 s de pared) | **440,000 Hz**, pico 0,50, 48 000 muestras; sin el motor de audio, 0 muestras |
| Con el micro falso (`FakeMicro`, PWM por G25) | 440 Hz a ±0,1; el activo con 5 V, 2300 Hz a ±0,2 |
| Cuadrada de 6,1 kHz: 5.º armónico plegado (17,5 kHz) respecto del fundamental | −27,7 dB con PolyBLEP (la ingenua: −14 dB) |
| MAX4466 sin sonido | 1,650 V ± 0,01 con 3,3 V |
| MAX4466 a 94 dB SPL, 500 Hz | 221 mV de pico (esperado 0,223 × 0,99 por el filtro de caja de 100 µs); 1000 Hz, 0,2227 × 0,984 |
| MAX4466 a 130 dB SPL (63 Pa) | recorta en 3,0–3,2 V y 0,05–0,3 V |
| Un aplauso de 6 Pa de pico en la salida del MAX4466 | > 0,5 V de oscilación (el ruido de 40 dB, < 50 mV) |
| `f6_aplauso` en QEMU (G34, umbral 250 cuentas, 300 ms) con el aplauso a los 2,500 s | LED encendido a los **2,510 s**, apagado a los 2,820 s; ninguna vez encendido antes (37 s de pared) |
| WASAPI compartido, 48 kHz mono, búfer de 100 ms | abre el dispositivo predeterminado y consume 0,3 s de silencio sin vacíos; con un productor a ×0,5 la razón de consumo converge a 0,50 (4 s) |

## F7. MicroPython en el ESP32 emulado (20-nov, `ronda/f7`): el DS18B20 se lee con `onewire` y `ds18x20`; el REPL en crudo sube 3 KB en 0,7 s simulados

Todo con `ESP32_GENERIC-20260824-v1.29.0.bin` (SHA-256 `e67ad601…8bd95f6`, dos descargas iguales: micropython.org no publica ninguno) en una flash de 4 MiB, el módulo con el parche 0012, el equipo con otras sesiones trabajando (no es una medida en reposo). Salen de `MicroPythonTests` (líneas «MEDIDA»).

| Qué | Cifra |
|---|---|
| Firmware ESP32_GENERIC 1.29.0 | 1 790 544 bytes; instalar lo baja con barra y lo comprueba (SHA-256) |
| Arranque hasta el primer `>>> ` (crea su sistema de archivos) | 0,70 s simulados en 14,3 s de reloj (×0,05) |
| Entrar en el REPL en crudo (Ctrl+C, Ctrl+A) y `print(1 + 1)` | 0,40 s simulados |
| Subir 3 025 bytes (120 líneas con tildes) por el REPL en crudo con «raw paste» | 0,72 s simulados (≈ 4,2 KB/s: base64 y una ida y vuelta por cada KiB) |
| Bajar los mismos 3 025 bytes (hexadecimal, 512 B por lectura) | 0,90 s simulados |
| Reinicio en blando (Ctrl+D) hasta la primera `T_C=` de `f7_ds18x20/main.py` | 1,22 s simulados (la conversión del DS18B20 son 0,75 s) |
| Lecturas del DS18B20 desde MicroPython (`onewire` + `ds18x20`) con T = 25, 23,5 y −10,125 °C | 25,0000, 23,5000 y −10,1250 exactas; ni −127 ni 85; sin fallo del dispositivo |
| El mismo `main.py` con el módulo SIN el parche 0012 | `ow.reset()` da True pero `readbit()` da siempre 1: `scan()` devuelve `[]` y el programa dice «sin sensor» |
| `ReadROM` (0x33) con el parche | bits 0 0 0 1: la familia 0x28 |
| `hasattr(sys, 'settrace')` | `False`: sin puntos de parada por línea |
| Jedi (`jedi-language-server` 0.47.0 y los stubs 1.29.0): arrancar, completar `machine.` (Pin, ADC, I2C), `p.` (value, irq), `ds18x20.` y subrayar y desubrayar un error de sintaxis | 5 s la prueba entera (la primera vez, 34 s con el disco en frío) |
| Suite completa de la rama (con el equipo cargado) | Core 2 818 (2 816 pasan, 1 omitida a propósito, 1 que cae bajo carga —`CameraReviewTests.Hallazgo_5…`, hilos saturados— y pasa sola); App 536 (535 pasan, 1 omitida: la placa real sin puerto); 0 advertencias |
| Instalación de Jedi, los stubs y sus dependencias (`pip install --target`) | 32 MB en disco |


## F8. Radio del montaje (20-nov, `ronda/f8`): 1000 mensajes de ESP-NOW con 20 ms y 20 % configurados salen con 20,1 ms y 17,9 %; el E01 de la estación y su receptor se hablan por SPI

Equipo de desarrollo con la otra sesión trabajando a la vez, `DOTNET_PROCESSOR_COUNT=2`, Debug, módulo `modulo-f8` (parches 0010 y 0011, layout 1.3), dos ESP32 emulados a la vez. Cada cifra sale de `RadioQemuTests` (`--logger "console;verbosity=detailed"`).

**ESP-NOW por difusión, M1 a M9 a 3 m, un mensaje cada 10 ms** (`guias\firmware\f8_espnow_emisor` y `f8_espnow_receptor`; el emisor numera cada mensaje y le pone `micros()`; el receptor mide `micros()` propio menos el del mensaje):

| Corrida | Recibidos de lo enviado | Pérdida del concentrador | Latencia entre relojes (media, mín., máx.) | Retraso de entrega del concentrador (media) |
|---|---|---|---|---|
| Referencia: pérdida 0, latencia 0 | 100 de 100 | 0 de 100 | 5,830 ms, 5,810, 5,850 | 0,379 ms |
| **Configurada: pérdida 0,2, latencia 20 ms, semilla 0xF8** | **821 de 1000** | **179 de 1000 (17,90 %)** | **25,931 ms, 25,731, 26,130** | 0,079 ms |
| Semilla 42, pérdida 0,3, latencia 5 ms (dos corridas) | 106 de 150, las dos | 44 de 150, las mismas tramas | 10,820 ms, 10,730, 12,853, las dos | 0,079 ms |

- **Tolerancias y por qué.** *Pérdida:* cada receptor pierde cada trama con probabilidad `p`; con 1000 tramas la desviación es √(p(1−p)/1000) = 1,26 puntos para p = 0,2, y se acepta **±4σ = ±5 puntos** (17,9 % está a 1,7σ; con 4σ el azar sale de la banda una vez de cada 15 800). Además, lo que el receptor no cuenta es exactamente lo que el concentrador perdió (821 recibidos = 821 entregados, 0 duplicados). *Latencia:* la diferencia entre la corrida configurada y la de referencia es **20,102 ms** y se acepta **±1,5 ms** (el tic de 1 ms del sistema operativo del ESP32, que cuantiza cuándo corre la retrollamada, y el paso de 100 µs del MNA); lo medido está 0,1 ms por encima. La mínima da 19,92 ms (25,731 − 5,810).
- **Los 5,83 ms de la referencia** son lo que el firmware gasta entre `esp_now_send` y la retrollamada con el aire sin latencia: el fork entrega al controlador cada trama con 5 ms de separación (`INTER_FRAME_TIME`), el tiempo en el aire a 1 Mbps (192 µs de preámbulo y unos 0,3 ms de trama), la entrega con el cuanto de 1 ms de la cosimulación. Por eso la prueba compara dos corridas en vez de pedir un valor absoluto.
- **A 5 ms de periodo se formaba cola** (el controlador del emulador solo entrega una trama cada 5 ms): la media subía a 12,6 ms con máxima de 15,9 ms; por eso el emisor manda cada 10 ms.
- **RSSI medio** que lee el firmware: −30,4 a −30,7 dBm a 3 m (el concentrador entrega 19,5 − (40,2 + 30·log₁₀ 3) = −35,0 dBm; el fork suma un ruido de 0 a 9 dB de su generador de semilla fija).

**ESP-NOW a una MAC (con ACK):** 60 mensajes sin pérdida: 60 recibidos, 60 `ESP_NOW_SEND_SUCCESS`, 0 fallos, 120 tramas en el aire (cada mensaje y su ACK, que viaja de vuelta por el mismo concentrador y llega 0,38 ms después de la trama), latencia entre relojes 5,822 ms. Con **todo perdido** ningún mensaje llega ni cuenta como enviado bien, y el controlador reintenta cada uno por su cuenta: 128 transmisiones para 4 mensajes (32 reintentos cada uno), un tiempo de espera de ACK por intento (40 ms de fábrica); la retrollamada de «fallo» tras agotar los reintentos **no llega** en el emulador (0 ok y 0 fallo a los 12 s: pendiente). Antes del parche 0011 el mismo envío daba 0 `SEND_SUCCESS` y 60 fallos con 1999 tramas y 20 duplicados: el controlador leía «sin ACK» al instante y reintentaba 32 veces seguidas en 12 µs cada una, porque con el mundo a un cuanto de distancia el ACK no puede llegar en microsegundos.

**El E01 de la estación con `USAR_E01 = 1` y `receptor_e01`**, dos ESP32 y dos nRF24 a 8 m (RF24 1.6.2, canal 80, 250 kbps, PA_HIGH, ACK automático): la estación imprime «E01: si» y cinco tramas de las suyas llegan a la serie del receptor con el mismo `t_ms` y los mismos campos salvo la resolución del paquete de 32 B (`T_C` ×100, `P_hPa` ×50 con +300 de desplazamiento, `lux` logarítmico): 1013,25 hPa sale 1013,26 y 1006,8 lx sale 1006,9 (media cifra del paquete más el redondeo impreso; el sumidero decodifica con las mismas funciones que `prueba_firmware.py`). Diez tramas en el aire para cinco paquetes (el paquete y su ACK), ninguna perdida; un paquete de 32 B a 250 kbps ocupa 1,316 ms y su ACK sin carga 0,292 ms, calculados de los bits.

**Wi-Fi estación:** la estación escanea y ve **una sola red**, la del montaje («RedDelMontaje»), se asocia (`WL_CONNECTED`) y recibe `192.168.4.15` de SLIRP; con otra red en `WiFi.begin` el escaneo sigue enseñando solo la del montaje y el estado queda en 6 (`WL_DISCONNECTED`).

**Pruebas sin QEMU:** 18 en `Unicomp.Core.Tests.Radio` (concentrador: latencia exacta, pérdida fija dentro de ±4σ para p = 0,05, 0,2 y 0,5 con 4000 tramas, determinismo con la semilla, modelo log-distancia; nRF24: registros de la hoja, FIFO, ACK, MAX_RT con `ARC_CNT` y `PLOS_CNT`, IRQ, sin ACK, ACK con carga, nunca un duplicado con ACK perdido en 120 semillas, tiempos en el aire de la hoja).

## API para agentes (9-dic, `main` 52b8814): `--cli project.info` en 0,22 s sin ventana; los seis escenarios, 2,9 s en paralelo

Exe AOT de 54,0 MB (44,5 MB antes de A3, que enlaza Rodaje.Core, Media, Playback y FFmpeg). Equipo con Rodaje compilando a la vez.

| Qué | Cifra |
|---|---|
| `Unicomp.exe --cli project.info` (3 corridas) | 213–218 ms, salida 0, JSON por la salida estándar; no escribe `ajustes.json`; una línea de registro por llamada |
| `--mcp`: `initialize` | 200 ms; `tools/list` da 35 herramientas; 45 MB; sin `Microsoft.UI.Xaml.dll` cargado ni ventana |
| `build\escenarios.ps1 -Paralelo 2` (6 escenarios, 191 pasos) | 6,0 s la primera corrida y 2,9 s la segunda; los seis PASAN las dos veces |
| App con `--fondo`, interruptor apagado | 0 tuberías `unicomp-agente-*`; `--conectar` responde `gate_closed` |
| App con `--fondo`, interruptor encendido | 1 tubería al segundo de arrancar; `--cli --conectar project.info` en 87 ms; añadir, `--simular`, exportar a la carpeta autorizada y deshacer lo propio, bien; token malo o ausente, `unauthorized`; el registro (7 líneas) no contiene el token |
| Pruebas | Filtro de la API: 255 del núcleo y 292 de la App. Suite completa de `main` (4753561): núcleo 3744 superadas y 7 fallidas, App 1056 y 12; de los 19 fallos, 9 son los de `pendientes.md` punto 35 y 10 se arreglaron en 8539a3f (ya pasan) |

## A4: render final con biblioteca por paquetes (10-dic)

Unida a `main` en cf8ff04. Solución completa compilada con `-warnaserror`: 0 advertencias y 0 errores. Con turno ligero, el filtro de animación sin la medición pasa 86 pruebas App y 176 Core; se omite una prueba de física por falta de Jolt.

| Medición 3840 × 2160, 64 muestras (10-dic, noche, `main` 069c3b8, turno `medir`) | Resultado |
|---|---|
| GPU | NVIDIA GeForce RTX 3050 Laptop GPU |
| Preparación | 0,239 s |
| Render, con la compilación fría de los shaders finales y 24 vistas previas leídas | 4,044 s |
| PNG | 0,130 s |
| Render + PNG con `dist/paquetes/biblioteca` | **4,173 s**: cumple el criterio < 30 s |
| Tiempo de Cycles | 38,099 s (Blender 5.1.2, GPU, 64 muestras sin denoise; 11-dic, en `main`): unas 9 veces más que Unicomp |

Se repite con `UNICOMP_MEDIR=1` y el filtro `FinalRenderMeasurement` (sin esa variable la prueba se omite); deja `TestResults/evidencias-a4/medicion.txt`.

La [comparación](evidencias-a4/comparacion.png) (Unicomp a la izquierda, Cycles a la derecha, recortada al montaje) es del 11-dic, en `main` 1882b23a: misma geometría, materiales y color; Unicomp sale un 9 % más claro (media sRGB 143 frente a 131 sobre el montaje) y Cycles añade la sombra suave del suelo; los rótulos no van a Cycles. También son históricos `medicion.txt`, `cycles.txt` y los registros sin prefijo `integracion-`; no acreditan el rendimiento con paquetes. Los dos PNG 4K se excluyen de Git. Detalles de integración y límites en [informe-a4.md](informe-a4.md).


## A4-v2: iluminación compartida y AgX de Blender 5.1 (11-dic)

Medido en `codex/ucluz`, sin abrir ventanas, con `turno.ps1 -Clase pesado`, `DOTNET_PROCESSOR_COUNT=2` y compilación de la solución con `-warnaserror` (0 advertencias, 0 errores). Las mediciones HDRI y 4K se ejecutaron por separado del filtro de regresión.

| Comprobación | Resultado |
|---|---|
| Filtro solicitado de iluminación, animación y AgX | 48 Core y 119 App superadas; la medición 4K se omite en ese filtro y pasa después por separado |
| AgX CPU frente a los 14 puntos OCIO de Blender 5.1 | Error máximo aproximado 0,0000171; tolerancia 0,001. Gris 0,18: 0,461326 frente a 0,461320 |
| Media central de previa y final, con/sin Surface, luz roja/azul, Studio y textura t0 | Diferencia máxima 0,000520825 (0,133/255); límite 4/255 |
| AgX GPU frente a CPU, usando emisión lineal | Cuatro colores dentro de 0,002 por canal; previa y final coinciden en sus medias |
| Radiance 4096 × 2048 → 512 × 256, SH y mips GGX | 0,845 s; preserva la radiancia constante. Los 64 vectores de muestreo se calculan una vez por mip |
| LUT local, float32 RGB, 57³ | 185.193 entradas; 2.222.320 bytes, incluido el encabezado; SHA-256 `2eb8fac9f7bd9ee2d3d3dd47f52ff362660f721ccdfabc7d2b464895209543b1` |

En la NVIDIA GeForce RTX 3050 Laptop GPU, 3840 × 2160 con 64 muestras: preparación **0,350 s**, render con compilación fría de shaders finales y 27 vistas progresivas **4,232 s**, PNG **0,135 s**, total **4,367 s** (< 30 s). Se inspeccionó el PNG de la estación. Los archivos locales quedan en `TestResults/evidencias-a4` y los TRX en `bin/ucluz/results`, fuera de Git.

Repetida en `main` (345bf505, AgX con el `.cube` de Blender 5.1, luces de F12 como un solo sistema; turno `medir`, 11-dic, tarde): preparación **0,451 s**, render con compilación fría y 27 vistas previas **4,014 s**, PNG **0,135 s**, total **4,149 s** (< 30 s), con `dist/paquetes/biblioteca`.

La comparación integral con Cycles se corrió después en `main` (ver la tabla de A4: 38,1 s y la comparación del 11-dic); `build/comparar-a4.py` fija ahora display sRGB, AgX sin look, exposición 0 y gamma 1. La paridad del transformado de color queda cubierta por la tabla de Blender y las pruebas GPU/CPU. La LUT no se versiona; su distribución sigue pendiente de la decisión de licencia indicada en `legal.md`.

La ampliación a la suite completa se detuvo al encontrar el hook del encargo que rechaza escrituras de refs de Git (`cuadrilla: git bloqueado en el encargo: no se escriben refs`) en las pruebas de colaboración. También hubo fallos por ausencia de `dist/biblioteca/catalogo.json`, la biblioteca antigua. No se eludió el hook. Se detuvieron el trabajador y sus procesos hijos; la suite completa quedó inconclusa y `build/escenarios.ps1` no llegó a ejecutarse. Estos límites no afectan a los resultados del filtro solicitado ni a las mediciones anteriores.
