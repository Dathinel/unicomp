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
