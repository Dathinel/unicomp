# Fondo legal de Unicomp

Qué licencia tiene el programa, qué obligaciones traen sus dependencias y qué hay que comprobar antes de publicarlo o de entregar un ejecutable a alguien. No es asesoría legal: resume las licencias y las guías públicas de cada proyecto, citando dónde se verificó cada una. Las licencias de las dependencias están en [`LICENCIAS.md`](../LICENCIAS.md).

El repositorio **todavía no está en GitHub** (decisión de Daniel del 31-oct: no se sube hasta que esté terminada y casi depurada). Irá a `Dathinel/unicomp`.

## Licencia del código propio

El código de Unicomp se publica bajo la GNU General Public License **solo versión 3** (`GPL-3.0-only`), con el texto oficial completo en [`LICENSE`](../LICENSE) y la cabecera `Copyright (C) 2026 Dathinel`.

A diferencia de Rodaje, Unicomp **no lleva términos adicionales de la Sección 7** (ni atribución obligatoria en la interfaz, ni permiso explícito para complementos). Es la GPLv3 simple: cualquiera puede usar, estudiar, modificar, redistribuir y vender el programa, con el código fuente y bajo la misma licencia. La razón es que Unicomp no tiene todavía ecosistema de complementos ni marca que proteger; si algún día lo tiene, añadir términos de la Sección 7 es una decisión posterior del titular y se anota aquí.

El nombre «Unicomp», el icono y el logotipo no se licencian con el código: un derivado publicado debe usar nombre e iconos propios.

Que Unicomp sea GPLv3 no permite copiar código GPL ajeno. De los proyectos abiertos se estudia el diseño, nunca se toma su código.

## Sala limpia

Unicomp se inspira en Proteus, Multisim, Fritzing y Tinkercad Circuits (D-007) **solo a nivel de producto y experiencia de uso**: qué paneles hay, qué pasos hace un estudiante, qué avisos tienen sentido. No se descompiló ningún binario, no se extrajo ningún recurso (modelos, iconos, símbolos, texturas) y no se copió, tradujo ni adaptó código de ninguno. El motor de cálculo es un análisis nodal modificado propio (`src\Unicomp.Core\Simulation\`, D-002): sin ngspice, sin SpiceSharp, sin SharpGLTF.

## La biblioteca de componentes 3D es obra propia

Los 163 modelos de `dist\biblioteca` salen de `D:\cosas uni\Modelado 3D\componentes` (un `.blend` por componente) y se exportan con `build\exportar-biblioteca.py`. Verificado el 5-nov sobre los 150 de entonces; las 13 piezas de la estación meteorológica (15-nov) salen de `componentes\modelar_estacion.py` con la misma regla (comprobado que no importa mallas ni carga imágenes; las fotos y manuales de Joy-it y EBYTE solo dan medidas y orden de pines). Son **generadores procedurales escritos a mano** — cada pieza construida función por función a partir de medidas de ficha técnica, con convenciones propias de pines, anclas y huellas (`piezas-threejs` y `componentes\modelar_*.py`). No hay modelos descargados de bibliotecas de terceros, ni mallas importadas, ni texturas ajenas (`GlbReader` ni siquiera lee texturas).

Se licencian aparte bajo **CC BY 4.0** (`LICENCIAS.md`): quien quiera los modelos fuera de Unicomp los puede usar citando la autoría, sin arrastrar la GPLv3 del programa.

Lo que **sí hay que revisar pieza a pieza antes de publicar** es la serigrafía: varios modelos reproducen la cara visible de un componente real y algunos llevan texto en el cuerpo. Los nombres de pieza y los números de referencia (NE555, LM358, 7805, ESP32 DevKit, FC-51, A4988…) son designaciones técnicas, no marcas, y usarlos para identificar la pieza es uso descriptivo legítimo. Lo que no debe quedar es un **logotipo de fabricante** modelado o rotulado (Espressif, Omron, Texas Instruments…). Está en la lista de comprobación de abajo.

## Compatibilidad con la GPLv3

Todo lo que se redistribuye en `dist\` es MIT, Apache-2.0, BSL-1.0 o LGPL 2.1 con excepción, salvo el Windows App SDK:

- **MIT** (compatible con la GPLv3 sin discusión): el runtime de .NET, el compilador Native AOT y `TerraFX.Interop.Windows`.
- **Apache-2.0 y BSL-1.0** (compatibles con la GPLv3): Manifold 3.5.5 y Clipper2, en `dist\Unicomp\manifold\`.
- **Open CASCADE 8.0.1, LGPL-2.1 con la excepción OCCT 1.0**: ver la sección siguiente.
- **Windows App SDK 2.3.x** (las 31 DLL de `Microsoft.UI.*`, `MRM.dll`, `CoreMessagingXP.dll`…): se distribuye bajo **términos propios de Microsoft**, que no son una licencia libre. Distribuir un programa GPLv3 junto a binarios no libres se sostiene por la excepción de «System Libraries» de la GPLv3 §1 (componentes que vienen con el sistema operativo o con el entorno de ejecución estándar) o por un permiso adicional del titular. **Este es el punto que un abogado debería confirmar antes de publicar binarios**, igual que en Rodaje. No afecta a publicar el código fuente.
- **Blender** es GPL-2.0-or-later, pero es una herramienta externa: ni se distribuye ni se enlaza, y la licencia de Blender no alcanza a los modelos que produce.
- Las dependencias de prueba (xUnit, CsCheck, coverlet) son Apache-2.0 o MIT y **no salen del equipo**.

## El kernel del CAD: Open CASCADE (LGPL 2.1 con excepción)

El CAD (D-014, `docs/diseno-cad.md` §2.3) usa Open CASCADE Technology 8.0.1, compilado desde la etiqueta oficial `V8_0_1` de `github.com/Open-Cascade-SAS/OCCT` por `build\compilar-occt.ps1` (zip con SHA-256 fijado). Su licencia es la **GNU LGPL 2.1** más la **excepción OCCT 1.0** (`LICENSE_LGPL_21.txt` y `OCCT_LGPL_EXCEPTION.txt` en la raíz de la fuente, leídos el 15-nov). La LGPL 2.1 permite que la use un programa GPLv3: su §3 deja pasar el código a la GPL y un «work that uses the Library» enlazado dinámicamente puede llevar la licencia que quiera su autor.

Cómo la cumple Unicomp:

1. **Enlace dinámico y reemplazable.** Las 27 DLL de OCCT van sin modificar en `dist\Unicomp\occt\`, separadas del exe, y `unicomp_occt.dll` las carga por su nombre. Quien quiera puede compilar otra OCCT 8.0.x compatible y sustituirlas (LGPL §6 b). Unicomp no parchea OCCT: si algún día hiciera falta, el parche iría en el repositorio y en la fuente publicada.
2. **Material de cabeceras.** `unicomp_occt.dll` es código propio (GPL-3.0-only) que incluye plantillas e inlines de las cabeceras de OCCT. La excepción OCCT 1.0 permite distribuir ese código objeto con la licencia que se elija, a condición de un **aviso destacado** en la documentación de que el programa usa Open CASCADE Technology.
3. **Aviso.** `LICENCIAS.md`, este archivo y la ventana «Acerca de» (pendiente: ronda C9) dicen que Unicomp usa Open CASCADE Technology 8.0.1 bajo la LGPL 2.1 con la excepción OCCT. Junto al exe van los dos textos, `dist\Unicomp\occt\LICENSE_LGPL_21.txt` y `OCCT_LGPL_EXCEPTION.txt`, más `dist\Unicomp\manifold\LICENSE-manifold.txt`: `build\compilar-occt.ps1` los deja en `native\bin` con las DLL y la publicación los copia.
4. **Fuente disponible.** Cada release adjunta el zip exacto de la fuente de OCCT que se compiló (el mismo SHA-256 del script), `build\compilar-occt.ps1` y `native\unicomp_occt`, igual que hace Rodaje con `rodaje-codificadores-gpl`. Como el código de Unicomp también es libre, la fuente completa queda disponible de todas formas; el zip de OCCT se adjunta para no depender de que GitHub lo siga sirviendo (LGPL §6: ofrecer la fuente durante al menos tres años).

Manifold (Apache-2.0) y Clipper2 (BSL-1.0) solo piden conservar sus avisos y la licencia junto a los binarios. No hay archivo `NOTICE` en Manifold 3.5.5.

## Código compartido con Rodaje

Unicomp enlaza archivos desde el submódulo `externo/rodaje` con `<Compile Include=… Link=…>` en vez de copiarlos (regla de la raíz, `docs/diseno.md` §3.10 y pregunta 3 de §6, cerrada en D-009). Rodaje lleva términos adicionales de la Sección 7; como el titular es el mismo, esos términos no se trasladan a Unicomp y ese código se publica aquí bajo la GPL-3.0-only simple. Es una decisión del titular, no una laguna: si entrara código de un tercero con términos de la Sección 7, habría que conservarlos sobre ese material.

El submódulo apunta al repositorio público `https://github.com/Dathinel/rodaje` y se fija a un commit concreto; quien clone Unicomp necesita `git submodule update --init --depth 1` para compilar.

## Datos personales y rastreo

Unicomp **no envía nada a ninguna parte**. No tiene telemetría, no hay analítica, no hay cuentas y, hasta que exista una release, el comprobador de versiones usa una fuente que siempre responde «no disponible» (no hay ni una petición de red). Todo lo que guarda vive en el equipo del usuario:

- `%LOCALAPPDATA%\Unicomp\ajustes.json` — preferencias, archivos recientes, y el nombre del alumno y la asignatura **si el usuario los escribe** para el informe.
- `%LOCALAPPDATA%\Unicomp\autoguardado\` — copias de seguridad del montaje.
- `%LOCALAPPDATA%\Unicomp\miniaturas\` — caché de imágenes del catálogo.
- `%LOCALAPPDATA%\Unicomp\fallos\` — informes de error locales, que **no se envían**: Ayuda › Informar de un fallo abre la carpeta para que el usuario decida qué compartir.

Antes de publicar hay que comprobar que ningún informe de fallo ni ninguna captura de ejemplo del repositorio lleve rutas con el nombre de usuario real.

## Lista de comprobación antes de publicar

- [ ] `LICENSE` con el texto oficial de la GPLv3 y la cabecera correcta — **hecho** (6-nov).
- [ ] `LICENCIAS.md` con cada dependencia verificada en su `.nuspec` — **hecho** (6-nov).
- [ ] Revisar pieza a pieza la biblioteca 3D y quitar cualquier **logotipo de fabricante** modelado o rotulado (los números de referencia se quedan: son designaciones técnicas). Las 13 piezas del 15-nov no pasaron la revisión del 5-nov; de ellas, el `E01-ML01DP5` lleva rotulado «EBYTE», que es nombre de fabricante.
- [ ] Decidir si la biblioteca 3D se publica dentro del repositorio o como release aparte (hoy `dist\biblioteca` no se versiona: se regenera con `build\exportar-biblioteca.py`).
- [ ] Poner el aviso CC BY 4.0 **dentro** de la entrega de la biblioteca (un `LICENSE` junto a los GLB), no solo en `LICENCIAS.md`.
- [ ] Confirmar con un abogado la convivencia de la GPLv3 con los términos del Windows App SDK antes de publicar **binarios** (publicar el código fuente no depende de esto).
- [ ] Aviso de Open CASCADE en «Acerca de» (excepción OCCT 1.0) y el zip de la fuente de OCCT 8.0.1 adjunto a cada release (sección del kernel del CAD, arriba).
- [ ] Acompañar el ejecutable de los avisos MIT del runtime de .NET y de TerraFX, y de los avisos de terceros del runtime.
- [ ] Comprobar que no se sube ningún `.env`, token, informe de fallo ni ruta personal (`C:\Users\…`, `D:\cosas uni\…`). En las rutas duras del repositorio: `build\exportar-biblioteca.py` apunta a `D:\cosas uni\Modelado 3D` — es la ruta de la máquina del autor y debe quedar documentada como tal o parametrizada.
- [ ] Si para entonces hay guías o materiales de clase de terceros, verificar su licencia antes de incluirlos (hoy las 4 guías son propias).
