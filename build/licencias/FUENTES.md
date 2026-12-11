# Fuentes de los textos

Textos obtenidos el 11-dic-2026; se conservan completos en UTF-8 sin BOM. Las licencias y avisos que ya acompañan a las DLL se leen desde `%DIST%`; los paquetes fijados, desde `%ENTORNO%`. No se modifica ninguna de esas fuentes.

| Archivo | Fuente |
|---|---|
| `MIT-terrafx.txt` | https://raw.githubusercontent.com/terrafx/terrafx.interop.windows/main/LICENSE.md |
| `MIT-renode.txt` | https://raw.githubusercontent.com/renode/renode/v1.17.0/LICENSE |
| `BSD-3-raspberry-pi.txt` | https://raw.githubusercontent.com/raspberrypi/pico-sdk/master/LICENSE.TXT |
| `BSD-3-avr-libc.txt` | https://raw.githubusercontent.com/avrdudes/avr-libc/avr-libc-2_0_0-release/LICENSE |
| `BSD-3-avr-cabeceras.txt` | Primer comentario completo de `iom328p.h`, `iom2560.h`, `iomxx0_1.h` y `common.h` en `.entorno/avr-gcc/*/avr/include/avr/`; complementa el aviso general con los titulares del material utilizado. |
| `Apache-2.0.txt` | https://www.apache.org/licenses/LICENSE-2.0.txt |
| `BSL-1.0.txt` | https://raw.githubusercontent.com/AngusJohnson/Clipper2/46f63917/LICENSE |
| `MIT-cswinrt.txt` | https://raw.githubusercontent.com/microsoft/CsWinRT/master/LICENSE |
| `MIT-dotnet.txt` | https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/LICENSE.TXT |
| `MSVC-runtime.txt` | [Términos oficiales](https://visualstudio.microsoft.com/license-terms/vs2022-cruntime/), [DOCX original](https://visualstudio.microsoft.com/wp-content/uploads/2026/07/Visual-C-Runtime-2015-2022-License-1-2-1.docx). Extraídos todos los párrafos de `word/document.xml`, incluidas tablas, en orden. |
| `Microsoft-Windows-SDK.txt` | https://aka.ms/WinSDKLicenseURL (enlace del `.nuspec` de Microsoft.Windows.SDK.NET.Ref 10.0.26100.57), redirige a `https://download.microsoft.com/download/0/F/F/0FF2B061-47DD-4F55-89B6-FD1D8C44F14D/sdk_license.rtf`. Convertido de RTF a texto sin abrir ventana. |

La tabla `build/avisos-terceros.json` fija las versiones y las rutas de los demás textos, incluidos los NOTICE de Windows App SDK y WebView2, .NET/ILCompiler, FFmpeg.AutoGen, Sala y las licencias junto a las DLL nativas.

Los globs son relativos a `-Dist`, sin distinguir mayúsculas: `*` y `?` no atraviesan carpetas; `**` sí. Cada glob debe encontrar archivos. Solo la entrada `agx` lleva `opcional: true`, para tolerar que su LUT todavía no esté; su aviso con `NOASSERTION` se genera siempre. Los componentes embebidos apuntan a `Unicomp.exe` y siempre tienen sección. `-Tabla` permite probar una tabla aislada sin modificar la fuente real.

La cabecera es un borrador para Claude. Los avisos no sustituyen la revisión legal, las obligaciones de entrega de fuentes ni los pendientes de `docs/legal.md`.
