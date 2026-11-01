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

## 2. WinUI 3 + TerraFX + AOT con un cubo (31-oct): funciona, 4,4 MB de exe

`src/Unicomp.App` (rama `app-cubo`): WinUI 3 sin empaquetar (Windows App SDK por componentes, los mismos paquetes y versiones que Rodaje), `PublishAot=true`, un `SwapChainPanel` con Direct3D 11 por TerraFX (dispositivo, cadena de composición flip model con `ISwapChainPanelNative` por tabla virtual, `D3DCompile` en ejecución) y un cubo con luz que se orbita con el ratón; la cámara (`OrbitCamera`) vive en `Unicomp.Core/Geometry` con pruebas de matrices.

| Cifra | Valor |
|---|---|
| `Unicomp.exe` (código nativo, sin `Unicomp.dll`) | **4,4 MB** |
| Carpeta `dist\Unicomp` completa (Windows App SDK autocontenido) | 61,4 MB en 236 archivos |
| Advertencias de recorte y AOT | 0 (`CsWinRTAotWarningLevel` 2, `-warnaserror`) |
| Publicación (`Unicomp.bat -SoloPublicar`) | unos minutos, con el enlazador de VS Build Tools |

- El exe propio pesa poco: lo gordo es el runtime de WinUI (`Microsoft.ui.xaml.dll` 15 MB, `Controls` 7 MB) y trae cosas que no se usan (`WebView2Loader`, `WinUIEdit`, `PushNotifications`); recortarlas es trabajo para la distribución, no para el experimento.
- Solo se pinta cuando cambia la cámara o el tamaño (bandera en `CompositionTarget.Rendering`); el cubo quieto no gasta GPU.
- Sin probar con ratón todavía (no había nadie en el PC): lo que hay que mirar es que el cubo se vea iluminado, que arrastrar con el izquierdo orbite, la rueda acerque y el derecho o el central desplacen, y que el tema siga al del sistema.

Decisión: el stack queda confirmado (WinUI 3 + TerraFX + Native AOT). El código GPU es propio y mínimo; cuando Daniel apruebe `Rodaje.Gpu`, se cambia por el paquete.
## 3. MNA de divisor y LED: pendiente
## 4. Dependencia de FFmpeg en el código GPU de Rodaje (31-oct): extracto viable con un corte

- `Rodaje.Media/Gpu/GpuDevice.cs` (518 líneas): solo ~10 líneas tocan FFmpeg (el contexto D3D11VA para decodificar por hardware, `_hardwareDevice`, creado si `videoSupport`). El resto es D3D11 puro por TerraFX. Sacarlo a `Rodaje.Gpu` exige mover esa parte a una extensión en `Rodaje.Media` (`GpuDevice.CreateHardwareContext`), cambio pequeño.
- `CompositionSwapChain.cs` (308 líneas), `ShaderCompiler.cs` (60), `ShaderCache.cs` (160): sin FFmpeg.
- `TitleRasterizer` (4 archivos, ~1.960 líneas): 1 mención de FFmpeg en `.Text.cs`; depende de `Rodaje.Render` entero (fuentes, estilos). Para Unicomp basta un rasterizador de etiquetas mucho más simple: no se extrae.

Decisión: el paquete compartido sería `Rodaje.Gpu` con `GpuDevice` (sin la parte D3D11VA), `CompositionSwapChain`, `ShaderCompiler` y `ShaderCache`, ~1.000 líneas, y Rodaje lo consume. Queda para cuando Daniel apruebe el plan (regla de código compartido).
