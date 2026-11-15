# Licencias de las dependencias

Componentes de terceros que usa Unicomp, con su licencia verificada, dónde se verificó y qué implica. El código propio de Unicomp va bajo la GNU GPL **solo versión 3** (`GPL-3.0-only`, texto completo en [`LICENSE`](LICENSE)) y se entrega como ejecutable autocontenido en `dist\`. Este archivo se actualiza cada vez que se añade, quita o actualiza una dependencia; la última verificación se hizo el **6 de noviembre de 2026** leyendo el `.nuspec` de cada paquete en la caché del entorno (`.entorno\nuget\<paquete>\<versión>\*.nuspec`), no los metadatos del sitio web.

Hay dos tipos de dependencia y las obligaciones son distintas. Las de **compilar y probar** (el SDK, xUnit, CsCheck, coverlet) nunca salen del equipo: no se copian a `dist\` ni viajan con el programa. Las que **se redistribuyen** dentro de `dist\` (el runtime de .NET y el Windows App SDK) imponen obligaciones al entregar el programa y sus avisos tienen que acompañar al ejecutable.

## Se redistribuyen en `dist\`

| Componente | Versión | Licencia | Fuente verificada | Qué implica |
|---|---|---|---|---|
| Runtime de .NET y compilador Native AOT (`Microsoft.DotNet.ILCompiler`, `Microsoft.NETCore.App.Runtime.win-x64`, `Microsoft.NETCore.App.Runtime.NativeAOT.win-x64`) | ILCompiler 10.0.14; runtime de la serie 10.0 que usa el SDK 10.0.401 | MIT (`<license type="expression">MIT</license>`), © .NET Foundation and Contributors | `.entorno\nuget\microsoft.dotnet.ilcompiler\10.0.14\*.nuspec` y https://github.com/dotnet/runtime/blob/main/LICENSE.TXT | El runtime queda embebido en el ejecutable AOT: hay que incluir el aviso de copyright y el texto MIT junto al ejecutable, más los avisos de terceros del propio runtime (https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT). **La 10.0.12 tenía un aviso de seguridad (NU1903): está fijada en 10.0.14 a propósito; no bajarla.** |
| Windows App SDK (WinUI 3): `Microsoft.WindowsAppSDK.WinUI`, `.Foundation`, `.InteractiveExperiences` | 2.3.9 · 2.3.12 · 2.1.9 (paquetes de componentes, no el metapaquete) | **Términos de licencia de software de Microsoft — «Microsoft Windows App SDK»**, archivo `license.txt` del paquete; no es una licencia de código abierto | `.entorno\nuget\microsoft.windowsappsdk.winui\2.3.9\license.txt` | Son las 31 DLL nativas de `dist\Unicomp\` (`Microsoft.UI.*`, `MRM.dll`, `CoreMessagingXP.dll`…). Permiten desarrollar, probar y **distribuir** la aplicación con ellas. Al ser términos propios de Microsoft y no una licencia libre, su convivencia con la GPLv3 se apoya en la excepción de «System Libraries» de la GPLv3 §1 o en un permiso adicional: **punto pendiente para revisión legal**, anotado en [`docs/legal.md`](docs/legal.md). |
| `TerraFX.Interop.Windows` (proyección del API de Windows y Direct3D 11) | 10.0.26100.6 | MIT (`<license type="expression">MIT</license>`) | `.entorno\nuget\terrafx.interop.windows\10.0.26100.6\*.nuspec` | Aviso de copyright y texto MIT en los avisos. Es código gestionado que el AOT enlaza dentro del ejecutable. |
| Segoe Fluent Icons / Segoe MDL2 Assets (los glifos de la interfaz) y Segoe UI Variable (el texto) | las del sistema | Fuentes del sistema operativo: **no se redistribuyen** | `src\Unicomp.App\Theme\Typography.xaml` (`IconFontFamily`, `UiFontFamily`) | Se referencian por nombre y las pone Windows; Unicomp no copia ningún archivo de fuente. Por eso `IconFontFamily` declara `Segoe MDL2 Assets` de reserva: en un Windows sin la fuente nueva los glifos siguen saliendo. |

## Solo para compilar y probar (no salen del equipo)

| Componente | Versión | Licencia | Fuente verificada |
|---|---|---|---|
| SDK de .NET (zip oficial en `.entorno\dotnet`) | 10.0.401 | Términos de licencia de Microsoft para «.NET»; el código fuente es MIT | `.entorno\dotnet\LICENSE.txt` |
| xUnit | 2.9.3 | Apache-2.0 | `.entorno\nuget\xunit\2.9.3\*.nuspec` |
| xUnit runner para Visual Studio | 4.0.1 | Apache-2.0 | `.entorno\nuget\xunit.runner.visualstudio\4.0.1\*.nuspec` |
| CsCheck (pruebas basadas en propiedades) | 4.9.1 | Apache-2.0 | `.entorno\nuget\cscheck\4.9.1\*.nuspec` |
| `Microsoft.NET.Test.Sdk` | 18.10.1 | MIT | `.entorno\nuget\microsoft.net.test.sdk\18.10.1\*.nuspec` |
| `coverlet.collector` | 10.1.0 | MIT | `.entorno\nuget\coverlet.collector\10.1.0\*.nuspec` |
| Blender (genera la biblioteca de componentes) | 5.1.2 | GPL-2.0-or-later | https://www.blender.org/about/license/ — es una herramienta externa que no se distribuye ni se enlaza: **lo que produce es del autor del modelo**, la GPL de Blender no alcanza a los `.glb` exportados |

## Contenido propio con licencia aparte

| Qué | Licencia | Por qué |
|---|---|---|
| **Biblioteca de componentes 3D** (`dist\biblioteca`: 163 modelos GLB y su `catalogo.json`, generados desde `D:\cosas uni\Modelado 3D` con `build\exportar-biblioteca.py`) | **CC BY 4.0** | Son obra propia: modelos construidos función por función desde medidas de ficha técnica (generadores procedurales escritos a mano), no modelos descargados. Se licencian aparte del código para que cualquiera pueda reutilizarlos fuera de Unicomp citando la autoría, sin arrastrar la GPLv3. |
| **Guías de serie** (`guias\*.json`: LED básico, LED con pulsador, divisor con potenciómetro, ESP32 + FC-51) | **CC BY 4.0** | Textos y pasos propios, escritos para esta app; mismo criterio que la biblioteca. |
| **Icono y logotipo** (`AppLogo`) | Obra propia, no se licencia con el código | Igual que en Rodaje: un derivado publicado debe usar nombre e iconos propios. |

## Código compartido con Rodaje

Unicomp enlaza unos pocos archivos desde el submódulo `externo/rodaje` (fijado a un commit) con `<Compile Include=… Link=…>`, en vez de copiarlos (`docs/diseno.md` §3.10). Rodaje es del mismo autor y se publica bajo GPL-3.0-only **con términos adicionales de la Sección 7** (atribución en la interfaz, aviso en los canales de distribución, permiso para complementos). Como el titular de los derechos es el mismo en los dos proyectos, esos términos adicionales **no se trasladan a Unicomp**: aquí ese código se publica bajo la GPL-3.0-only simple de este repositorio. Si algún día entrara código de un tercero bajo esos términos, habría que conservarlos sobre ese material (GPLv3 §7). Detalle en [`docs/legal.md`](docs/legal.md).
