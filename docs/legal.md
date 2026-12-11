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

Los 236 modelos de `dist\biblioteca` (17-nov: 168 de electrónica, con las piezas mecánicas de la estación que van en `sensores`, y 68 de mecánica, con las 6 carcasas de sensores) salen de `D:\cosas uni\Modelado 3D\componentes` (un `.blend` por componente) y se exportan con `build\exportar-biblioteca.py`. Verificado el 5-nov sobre los 150 de entonces; las 13 piezas de la estación meteorológica (15-nov) salen de `componentes\modelar_estacion.py` con la misma regla (comprobado que no importa mallas ni carga imágenes; las fotos y manuales de Joy-it y EBYTE solo dan medidas y orden de pines). Las 9 del 17-nov (DS18B20 en TO-92 y en sonda, SS49E y las seis carcasas de sensores) salen de `componentes\modelar_f4f5.py` con la misma regla, y `componentes\arreglos_17nov.py` deja escritos los cambios hechos sobre los `.blend` que ya existían (textos, rótulos, texturas, pines). Son **generadores procedurales escritos a mano** — cada pieza construida función por función a partir de medidas de ficha técnica, con convenciones propias de pines, anclas y huellas (`piezas-threejs` y `componentes\modelar_*.py`). No hay modelos descargados de bibliotecas de terceros, ni mallas importadas, ni texturas ajenas (`GlbReader` ni siquiera lee texturas).

Se licencian aparte bajo **CC BY 4.0 con un permiso añadido** (`build\licencias\LICENCIA-biblioteca.md`, que `exportar-biblioteca.py` copia como `dist\biblioteca\LICENCIA.md`; elegida el 17-nov con el encargo de Daniel de escoger la que mejor encaje): quien quiera los modelos fuera de Unicomp los puede usar citando la autoría, sin arrastrar la GPLv3 del programa, y **lo que un alumno produce con ellos** (montajes, renders, informes, planos, STL, STEP, objetos fabricados) es suyo sin obligación alguna, ni siquiera de cita: la atribución solo se pide al redistribuir los modelos mismos. Se descartó CC0 porque no deja constancia de la autoría al copiar la biblioteca entera, y CC BY-SA porque su «compartir igual» alcanzaría los renders e informes de los alumnos, que es justo lo que la app quiere dejar libre. Es el mismo criterio que la biblioteca de KiCad (CC BY-SA con excepción para los diseños), sin el «SA».

Lo que **sí hay que revisar pieza a pieza antes de publicar** es la serigrafía: varios modelos reproducen la cara visible de un componente real y algunos llevan texto en el cuerpo. Los nombres de pieza y los números de referencia (NE555, LM358, 7805, ESP32 DevKit, FC-51, A4988…) son designaciones técnicas, no marcas, y usarlos para identificar la pieza es uso descriptivo legítimo. Lo que no debe quedar es un **logotipo de fabricante** modelado o rotulado (Espressif, Omron, Texas Instruments…). Está en la lista de comprobación de abajo.

## Compatibilidad con la GPLv3

Todo lo que se redistribuye en `dist\` es MIT, Apache-2.0, BSL-1.0 o LGPL 2.1 con excepción, salvo el Windows App SDK:

- **MIT** (compatible con la GPLv3 sin discusión): el runtime de .NET, el compilador Native AOT y `TerraFX.Interop.Windows`.
- **Apache-2.0 y BSL-1.0** (compatibles con la GPLv3): Manifold 3.5.5 y Clipper2, en `dist\Unicomp\manifold\`.
- **Open CASCADE 8.0.1, LGPL-2.1 con la excepción OCCT 1.0**: ver la sección siguiente.
- **Windows App SDK 2.3.x** (las 31 DLL de `Microsoft.UI.*`, `MRM.dll`, `CoreMessagingXP.dll`…): se distribuye bajo **términos propios de Microsoft**, que no son una licencia libre. Distribuir un programa GPLv3 junto a binarios no libres se sostiene por la excepción de «System Libraries» de la GPLv3 §1 (componentes que vienen con el sistema operativo o con el entorno de ejecución estándar) o por un permiso adicional del titular. **Este es el punto que un abogado debería confirmar antes de publicar binarios**, igual que en Rodaje. No afecta a publicar el código fuente.
- **Blender** es GPL-2.0-or-later, pero es una herramienta externa: ni se distribuye ni se enlaza, y la licencia de Blender no alcanza a los modelos que produce.
- **OpenSCAD** (GPL-2.0-or-later, ronda C8.4) también es externo: Unicomp lo llama por su línea de órdenes si el usuario lo tiene instalado (Preferencias › Herramientas externas) y no lo distribuye. Los `.scad` que el alumno importa se guardan dentro de su `.unicomp`; su licencia es la que les dé su autor. El `openscad.exe` falso de `tests\Unicomp.FakeOpenScad` es código propio de las pruebas y no sale del equipo.
- **STEP** (ISO 10303) es una norma: leer y escribir AP203, AP214 y AP242 lo hace el XCAF de Open CASCADE, sin licencias aparte. Los STEP de fabricante que importe el alumno (un motor, un conector) traen las condiciones de su fabricante, que Unicomp no cambia.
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

El protocolo de módulos (`Rodaje.Modules.Protocol`, 8 archivos) viene de [Sala](https://github.com/Dathinel/sala), anidado en `externo/rodaje/externo/sala`, bajo MIT y del mismo titular: Copyright (c) 2026 Dathinel. MIT es compatible con GPLv3; hay que conservar su aviso de copyright y permiso, en `externo/rodaje/externo/sala/LICENSE`. Sala no es un submódulo propio de Unicomp.

Unicomp enlaza archivos desde el submódulo `externo/rodaje` con `<Compile Include=… Link=…>` en vez de copiarlos (regla de la raíz, `docs/diseno.md` §3.10 y pregunta 3 de §6, cerrada en D-009). Rodaje lleva términos adicionales de la Sección 7; como el titular es el mismo, esos términos no se trasladan a Unicomp y ese código se publica aquí bajo la GPL-3.0-only simple. Es una decisión del titular, no una laguna: si entrara código de un tercero con términos de la Sección 7, habría que conservarlos sobre ese material.

El submódulo apunta al repositorio público `https://github.com/Dathinel/rodaje` y se fija a un commit concreto; quien clone Unicomp necesita `git submodule update --init --recursive --depth 1` para compilar. La recursión trae Sala dentro de Rodaje (`externo/rodaje/externo/sala`), de donde se enlaza el protocolo de módulos.

## Datos personales y rastreo

Unicomp **no envía nada a ninguna parte**. No tiene telemetría, no hay analítica, no hay cuentas y, hasta que exista una release, el comprobador de versiones usa una fuente que siempre responde «no disponible» (no hay ni una petición de red). Todo lo que guarda vive en el equipo del usuario:

- `%LOCALAPPDATA%\Unicomp\ajustes.json` — preferencias, archivos recientes, y el nombre del alumno y la asignatura **si el usuario los escribe** para el informe.
- `%LOCALAPPDATA%\Unicomp\autoguardado\` — copias de seguridad del montaje.
- `%LOCALAPPDATA%\Unicomp\miniaturas\` — caché de imágenes del catálogo.
- `%LOCALAPPDATA%\Unicomp\fallos\` — informes de error locales, que **no se envían**: Ayuda › Informar de un fallo abre la carpeta para que el usuario decida qué compartir.

Antes de publicar hay que comprobar que ningún informe de fallo ni ninguna captura de ejemplo del repositorio lleve rutas con el nombre de usuario real.

## Micros, IDE y física (D-016): licencias verificadas el 15-nov

Revisión de la ronda F0.6, hecha sobre los archivos de licencia de cada repositorio (leídos el 15-nov-2026 y cotejados por un segundo agente: 24 de 24 coinciden). Las filas de cada pieza están en `LICENCIAS.md`. Resumen: **nada de esto cambia la licencia de Unicomp (GPL-3.0-only)**, siempre que se cumplan tres reglas.

1. QEMU vive **siempre en un proceso aparte**.
2. Lo que es pesado y tiene copyleft (la cadena de Arduino, Renode, MicroPython) se **descarga del origen oficial** en lugar de redistribuirse.
3. Lo que va en el instalador (Jolt, joltc, Wasmtime) es permisivo y solo pide sus avisos.

### QEMU de lcgamboa y el módulo `unicomp-mcu-esp32`

**Licencia.** El `LICENSE` de la rama `picsimlab-esp32` (commit `885a6e7061fb`, 14-nov) dice que el emulador «as a whole» es **GPL-2.0**. Los archivos sin cabecera son GPL-2.0-or-later; en este fork lo son, por ejemplo, `hw/misc/esp32_wifi.c` y `esp32_ledc.c`. Los periféricos de Espressif (`hw/xtensa/esp32.c`, `hw/misc/esp32_sens.c`, `hw/gpio/esp32_gpio.c`), `hw/xtensa/esp32_picsimlab.c` y los de PICSimLab (`hw/i2c/picsimlab_i2c.c`, `hw/ssi/picsimlab_spi.c`) son GPL-2.0-or-later. `hw/misc/esp32_wifi_ap.c` y `esp32_wlan_packet.c` son MIT. Partes de TCG son BSD, MIT o LGPL. Como el conjunto se distribuye bajo la GPL-2.0, `libqemu-xtensa.dll` se trata como **GPL-2.0-only**.

**Por qué no puede cargarse dentro de `Unicomp.exe`.** Una DLL cargada en el mismo proceso y llamada por retrollamadas forma con el programa una sola obra. Esa obra tendría que distribuirse a la vez bajo la GPL-2.0 de QEMU y la GPL-3.0-only de Unicomp, y son incompatibles: los términos de la GPLv3 son «restricciones adicionales» para la GPLv2. Además, `Unicomp.exe` ya carga Apache-2.0 en su proceso (Manifold, y Wasmtime en el futuro), que la GPLv2 tampoco admite; ni relicenciar Unicomp como GPL-2.0-or-later lo arreglaría. No es que QEMU «contamine» a Unicomp: es que **esa combinación no se podría distribuir**. Por eso D-016 lo pone en un proceso aparte, y no es negociable.

**Por qué el proceso aparte sí vale.** Dos programas que se comunican por tuberías, sockets o argumentos son programas separados, y distribuirlos juntos es una «agregación» que ambas GPL permiten (GPL-2 §2, último párrafo; GPL-3 §5). La FAQ de la GPL (entrada *MereAggregation*) advierte que, si la comunicación es tan íntima que se intercambian estructuras internas complejas, podría considerarse un solo programa. Para no acercarse a ese límite:

- La memoria compartida del paso cerrado lleva un **ABI propio, genérico, versionado y documentado**: eventos de pin con sello de tiempo, descriptores de PWM y transacciones de bus. Nunca estructuras internas de QEMU.
- Esa cabecera (`unicomp_mcu_abi.h`) se publica bajo **MIT**, para que la incluyan los dos lados sin mezclar licencias.
- La app funciona sin el módulo, y los otros motores (AVR, RP2040, Renode) implementan la misma interfaz `IMcuEngine`: es un protocolo general, no una pieza de QEMU.
- **Pendiente:** la entrada de la FAQ no se pudo releer el 15-nov (gnu.org devolvió 429/403 y después quedó bloqueado). Cotejarla antes de cerrar esta sección.

**El módulo propio.** `native\unicomp-mcu-esp32` es C, del titular, bajo **GPL-2.0-or-later**; enlazado con libqemu, el binario sale de hecho como GPL-2.0. Dentro de él **no puede entrar** código GPL-3.0-only (ni de Unicomp ni `Rodaje.Modules.Protocol`: el protocolo v1 se implementa en C de cero, como el ejemplo de Python de Rodaje) ni código Apache-2.0 (ESP-IDF, Wasmtime, Manifold). El fork `Dathinel/qemu-unicomp` marca cada archivo modificado con un aviso de cambio y su fecha (GPL-2 §2a), y los arreglos se ofrecen aguas arriba.

**Los parches del fork** (`native\qemu-esp32\parches`, 0001–0009) van bajo la licencia de cada archivo que tocan y se publican con la fuente del módulo (`fuentes\parches` de su carpeta y el `.paquete`). Los de la ronda del emulador (17-nov) tocan `system/runstate.c`, `accel/tcg/tcg-accel-ops-rr.c` y `tcg-accel-ops-icount.c` (MIT; 0006), `hw/gpio/esp32_gpio.c` y `hw/xtensa/esp32_picsimlab.c` (GPL-2.0-or-later; 0007 y 0009), `hw/block/m25p80.c` (GPL-2.0-or-later; 0008), `hw/misc/unimp.c` (sin cabecera: GPL-2.0-or-later por el `LICENSE` de QEMU; 0009) y los propios `system/unicomp.c` e `include/sysemu/unicomp.h` (GPL-2.0-or-later). Ninguno cambia el reparto: el conjunto sigue siendo GPL-2.0 y va en su proceso. El ABI de la región compartida pasa al layout 1.2 (registro `BUS_PINS` y llamadas de SPI y 1-Wire) y sigue en MIT (`region.h`).

**Cómo se cumple al repartirlo** (como paquete descargable, que es lo que decidió Daniel el 15-nov, o dentro del instalador; para la GPL da igual, las dos formas son agregación):

1. El `.paquete` lleva `COPYING` (GPL-2), el `LICENSE` y el `COPYING.LIB` de QEMU, `licencias/` con el aviso de cada DLL de MSYS2 que acompañe al ejecutable y un `LEEME.md` con la URL y el SHA-256 de la fuente.
2. **Fuente completa en la misma release** (GPL-2 §3, último párrafo), en `unicomp-mcu-esp32-<versión>-fuente.tar`: el árbol exacto del commit de `qemu-unicomp`, la fuente del módulo, `build_libqemu-esp32.sh` y el script propio, la lista de paquetes de MSYS2 con su versión y los `*.src.tar.zst` de cada DLL de MSYS2 que vaya junto al módulo. La excepción de bibliotecas del sistema de la GPL-2 §3 **no cubre** las que acompañan al ejecutable (medidas en F0 con `ntldd -R`: glib, libgcrypt, libgpg-error, libintl, libiconv, pcre2, libslirp, zlib, libwinpthread y libgcc_s; versiones y licencias en `LICENCIAS.md`). Es el mismo esquema que `rodaje-codificadores-gpl`.
3. `build_libqemu-esp32.sh` (líneas 16–21) desactiva todas las opciones de `configure` salvo las que nombra, pasa `--disable-slirp` y luego `--enable-slirp` (gana el último), activa gcrypt y compila con `--enable-debug --enable-debug-info`. El script propio decide si se mantiene la versión de depuración; la lista de DLL y la fuente que se adjunta corresponden al binario que realmente se entrega.
4. libgcc y libstdc++ entran bajo la excepción de runtime de GCC 3.1, que permite combinarlas con código GPL-2.
5. «QEMU» es marca de Fabrice Bellard: se usa solo de forma descriptiva («basado en QEMU») y el módulo no se llama QEMU.

**ROM del ESP32.** Ni lcgamboa ni Espressif dicen con qué licencia distribuyen `pc-bios/esp32-v3-rom.bin` y `esp32-v3-rom-app.bin` (el `pc-bios/README` del fork no las menciona). Espressif publica las mismas ROM, en ELF, bajo **Apache-2.0** en `espressif/esp-rom-elfs`; su README aclara que la fuente de la ROM no es abierta pero los ELF se pueden usar bajo Apache-2.0. En F1, el `.bin` se genera desde ese ELF (o se comprueba que coincide byte a byte) y se lleva con el aviso de Apache-2.0 y el copyright de Espressif. Es un programa aparte que QEMU carga como datos.

### Cadena de Arduino: `arduino-cli`, `arduino-language-server`, `clangd`

- **`arduino-cli` 1.6.0 — GPL-3.0.** Su README ofrece una licencia comercial para quien no quiera publicar su código; Unicomp es GPL-3.0 y no la necesita. Se usa como programa externo (línea de órdenes, o su daemon gRPC).
- **`arduino-language-server` 0.7.7 — AGPL-3.0.** Compatible con la GPLv3 (§13 de las dos). El requisito propio de la AGPL (ofrecer la fuente a quien lo usa por red) solo se activa si **se modifica**. Se usa sin modificar, como proceso local por stdio. **Regla:** el LSP nunca se expone a otros equipos, tampoco a los miembros de la sala de D-017.
- **`clangd` y `clang-format` — Apache-2.0 WITH LLVM-exception.** Compatibles con la GPLv3. Llevan el `LICENSE.TXT` de la LLVM (no hay NOTICE). La versión del binario del Arduino IDE (se anotó 14.0.0) **no se ha comprobado** con `clangd --version`; la licencia no cambia con la versión.

**Lo más barato y seguro: no redistribuirlos.** El paquete `unicomp-cadena-arduino` puede ser un **descargador** desde downloads.arduino.cc con el SHA-256 fijado, o reutilizar el Arduino IDE si ya está. Así Unicomp no distribuye y no tiene que ofrecer fuente. Si se empaquetan: binarios oficiales sin modificar, los textos de la GPLv3, la AGPLv3 y Apache-2.0 con la excepción LLVM, y la **fuente correspondiente en la misma release** (GPLv3 §6(d)): las etiquetas `v1.6.0` y `0.7.7` con `go mod vendor` y la fuente de clang que usó `arduino/clang-static-binaries`.

**El núcleo esp32 de Espressif (3.3.12) no lo redistribuye Unicomp:** lo baja `arduino-cli core install` del índice oficial a la carpeta del usuario. Contiene el núcleo arduino-esp32 (**LGPL-2.1**), las bibliotecas de ESP-IDF y los blobs de Wi-Fi (**Apache-2.0**), esptool (**GPL-2.0-or-later**) y GCC, binutils y `xtensa-esp-elf-gdb` (**GPL-3**, con sus licencias en `tools/esp-x32/<versión>/share/licenses/`, que no se abrieron en esta revisión). Todo se usa como procesos. El firmware que compila el alumno lleva el núcleo LGPL estático y responde de él quien lo reparte; por eso **no se suben a git imágenes `.bin` de ejemplo** (se generan en `.entorno\`). **ESP-IDF** (Apache-2.0), si llega «ESP-IDF en C», lo instala el usuario.

**`avr-gdb` (F9) — GPL-3.0-or-later.** El depurador del AVR emulado habla con `avr-gdb` 17.2 de la cadena avr-gcc 16.1.0 de ZakKemble (https://github.com/ZakKemble/avr-gcc-build; GCC y binutils GPL-3, AVR-LibC BSD-3-Clause). Como el `xtensa-esp-elf-gdb` del núcleo esp32, es una herramienta externa que corre en su proceso por GDB/MI; **Unicomp no la redistribuye** (está en `.entorno\avr-gcc` del desarrollo y se busca también en `UNICOMP_AVR_GDB`). El núcleo `arduino:avr` 1.8.8 no trae gdb.

**simavr (F9) — GPL-3.0-only, solo para pruebas.** Las pruebas del AVR usan `run_avr` de simavr (https://github.com/buserror/simavr, commit 13d4ed3) como oráculo: corren el mismo programa en nuestro AVR y en simavr y comparan pines y UART (`AvrSimavrTests`). Es un programa aparte que solo lanzan las pruebas, compilado en `.entorno\simavr` con su `COPYING`; Unicomp no lo enlaza, no lo incluye en el instalador ni lo redistribuye. Sin él, esas pruebas se omiten con su motivo.

**Marca:** «Arduino» es marca de Arduino. Las placas de F9 se llaman «Placa Uno R3», «Placa Nano» y «Placa Mega 2560» (compatibles), sin la marca en el catálogo. La pestaña se llama «Código» y se dice «compatible con Arduino» o «usa arduino-cli», nunca «Arduino IDE».

### Física y comportamientos: Jolt, joltc y Wasmtime (van en el instalador)

- **Jolt Physics 5.7.0 — MIT** (© 2021 Jorrit Rouwe). Sin dependencias de terceros.
- **joltc — MIT** (© Amer Koleci and Contributors). Solo lo usó el experimento de F0 (`experimentos\JoltCubo`). Desde F5, Jolt va estático dentro del envoltorio propio `unicomp_jolt.dll` (`native\unicomp_jolt`, código de Unicomp): junto a la DLL va **el aviso MIT de Jolt** (`LICENSE-jolt.txt`) y joltc no se distribuye.
- **Wasmtime v50.0.1 — Apache-2.0 WITH LLVM-exception**, sin NOTICE. Los crates que admite su `deny.toml` (MIT, Apache-2.0, BSD-3-Clause, ISC, Zlib, Unicode-3.0, MPL-2.0, CDLA-Permissive-2.0) son todos compatibles con la GPLv3. Junto a `wasmtime.dll` van su LICENSE y un `THIRD-PARTY-wasmtime.txt` generado con `cargo about` sobre `crates/c-api` en la etiqueta fijada; si entra algún crate MPL-2.0, ese archivo dice dónde está su fuente (MPL §3.2). Los `.wasm` de terceros son datos que se ejecutan aislados: su licencia la cumple quien los distribuye.

### RP2040 (F10): Arduino-Pico, pico-sdk, pqt-gcc y MicroPython para la Pico

- **El RP2040 emulado es código propio** (`src\Unicomp.Core\Rp2040`, GPLv3): el núcleo Cortex-M0+, los periféricos y una bootrom mínima escrita desde la hoja de datos del RP2040 (Raspberry Pi Ltd, citada por sección en el código). **No lleva la bootrom de Raspberry Pi** (sus funciones de coma flotante y de flash se atienden en C# con la semántica de la hoja) ni código de rp2040js (MIT), que solo corre como oráculo en las pruebas (abajo).
- **Arduino-Pico 6.4.0 (el núcleo `rp2040:rp2040` de Earle F. Philhower III) — LGPL-2.1-or-later.** Lo baja `arduino-cli core install` del índice del autor a la carpeta del usuario; **Unicomp no lo redistribuye**. Como con el núcleo esp32, el UF2 que compila el alumno lleva el núcleo LGPL enlazado estáticamente y responde de él quien lo reparte; no se suben UF2 de ejemplo a git (los ejemplos de `guias\firmware\f10_*` son fuentes).
- **pico-sdk 2.x (dentro de Arduino-Pico) — BSD-3-Clause** (© Raspberry Pi Ltd), con TinyUSB (MIT) y el `boot2` de la flash (BSD-3-Clause). Unicomp **no copia su código**: el boot2 que corre el micro emulado es el que va dentro de cada UF2 compilado. `build\perifericos-rp2040.json` (el mapa del panel Periféricos, que sí va dentro de `Unicomp.Core`) **se deriva del `RP2040.svd` del pico-sdk** (nombres, direcciones, campos y valores de reinicio de los registros): obra derivada bajo BSD-3-Clause, así que su aviso de copyright y el texto de la licencia van en los avisos de terceros del instalador (fila en `LICENCIAS.md`).
- **pqt-gcc 5.0.0 (GCC, binutils, newlib y `arm-none-eabi-gdb`) — GPL-3.0-or-later** (newlib, licencias BSD). Viene con el núcleo `rp2040:rp2040`. Depurar una Pico usa su `arm-none-eabi-gdb` como herramienta externa, por GDB/MI y en su proceso; **Unicomp no lo redistribuye** (se busca en `packages\rp2040\tools\pqt-gcc` de Arduino15 o en `UNICOMP_ARM_GDB`).
- **MicroPython 1.29.0 para `RPI_PICO` — MIT** (© Damien P. George), con pico-sdk (BSD-3-Clause), TinyUSB (MIT) y littlefs (BSD-3-Clause) dentro. El UF2 oficial se baja de micropython.org desde el gestor de placas y se comprueba contra el SHA-256 que fijó Unicomp el 22-nov (`e1160e602e277d85920adb5fe741435edccba9ba6ecadc85fdab75252eeff4e9`); **Unicomp no lo redistribuye**.
- **Marca:** «Raspberry Pi» y «Pico» son marcas de Raspberry Pi Ltd. El catálogo dice «Placa Pico» y «Placa Pico W» de forma descriptiva (como «Placa Uno R3»), sin logotipos; el modelo 3D es obra propia sin serigrafía de la marca.

### STM32 (F11): Renode, el núcleo STM32 de Arduino, CMSIS y HAL

- **Renode 1.17.0 — MIT** (© Antmicro), con su motor **tlib** (derivado de QEMU) bajo **LGPL-2.1** y sus dependencias .NET (cada una con su licencia en `licenses\` de la carpeta portable: IronPython Apache-2.0, Mono.Cecil MIT, Migrant MIT, NetMQ LGPL-3.0, GTK# LGPL-2.0, ELFSharp MIT, Sprache MIT…). Corre como **proceso aparte** que Unicomp abre (dentro de su Job Object) y con el que habla por un socket TCP local: es un programa independiente, no una biblioteca enlazada. **Unicomp no lo redistribuye por ahora**: se usa la carpeta portable de la release oficial en `.entorno\renode` (o `UNICOMP_RENODE`). **Si se empaqueta:** la carpeta portable sin modificar, su `LICENSE`, la carpeta `licenses\` entera (las de las dependencias) y, por la LGPL de tlib y de NetMQ, la fuente correspondiente (`renode_1.17.0_source.tar.xz` y la de tlib en esa etiqueta) en la misma release.
- **El puente con Renode es código propio** (`native\renode\unicomp_puente.cs`, GPLv3, con el RCC del F103, el ADC, el I²C v1 y el SPI v1 escritos desde los manuales de referencia RM0008 y RM0368). Renode lo compila al cargarlo como un script del usuario; usa la API pública de Renode (MIT). Las placas (`blue_pill.repl`, `nucleo_f401re.repl`) se derivan de `platforms\cpus\stm32f103.repl` y `stm32f4.repl` de Renode (MIT): lo dice la cabecera de cada una y el texto MIT va en los avisos de terceros (fila en `LICENCIAS.md`).
- **El núcleo STM32 de Arduino 3.1.0 (`STMicroelectronics:stm32`) — LGPL-2.1** en `cores\arduino` y en las bibliotecas Wire, SPI y Servo; los **HAL** de ST (`system\Drivers\STM32*xx_HAL_Driver`) **BSD-3-Clause**; **CMSIS** y las cabeceras de dispositivo **Apache-2.0**; HardwareTimer MIT; el USB de ST bajo la «Ultimate Liberty» (SLA0044), que solo entra si se activa el USB (no en las placas de F11). Lo baja `arduino-cli core install`; **Unicomp no lo redistribuye**. El ELF que compila el alumno lleva el núcleo LGPL enlazado estáticamente y los HAL BSD-3: responde de ellos quien lo reparte (sus avisos), como con el núcleo esp32; no se suben ELF a git (los ejemplos de `guias\firmware\f11_*` son fuentes).
- **Mapas de registros** (`build\perifericos-stm32f103.json` y `perifericos-stm32f401.json`, recursos de `Unicomp.Core`): se derivan de las **cabeceras CMSIS de dispositivo** del núcleo (`stm32f103xb.h`, `stm32f401xe.h`; **Apache-2.0**, © STMicroelectronics) con `build\generar-perifericos-stm32.py`. **No se usan los SVD** de la herramienta STM32_SVD: su licencia (SLA0048 de ST) prohíbe que el paquete o sus derivados queden sujetos a una licencia libre. Apache-2.0 es compatible con la GPLv3: su aviso y el texto van en los avisos de terceros.
- **xpack-arm-none-eabi-gcc 14.2.1 (GCC, binutils, newlib y `arm-none-eabi-gdb`) — GPL-3.0-or-later** (newlib BSD). Viene con el núcleo STM32; depurar una Blue Pill o una Nucleo usa su gdb como herramienta externa, por GDB/MI y en su proceso. **No se redistribuye.**
- **Marca:** «STM32», «Nucleo» y «ST» son marcas de STMicroelectronics; «Blue Pill» es el nombre común de una placa genérica. El catálogo dice «Placa Blue Pill» y «Placa Nucleo F401RE» de forma descriptiva, sin logotipos; los modelos 3D son obra propia sin serigrafía de marca (`build\modelar-placas-stm32.py`).

### Renode, MicroPython y simavr

- **Renode 1.17.0 — MIT** (© Antmicro), pero su motor **tlib** (derivado de QEMU) es **LGPL-2.1**. Proceso aparte, mejor **descargado** de su release oficial con SHA-256 fijado. Si se redistribuye: sus licencias y `renode_1.17.0_source.tar.xz` en la misma release.
- **MicroPython 1.29.0 — MIT** (© Damien P. George). El firmware `ESP32_GENERIC` corre dentro del micro emulado o en la placa: es un programa aparte. Lleva ESP-IDF (Apache-2.0), lwip (BSD-3) y, según la configuración, berkeley-db (**BSD-4-clause**: su aviso debe acompañar al binario). Mejor descargarlo de micropython.org; si se empaqueta, van su LICENSE y los avisos de lo compilado (comprobar en F7 qué módulos entran).
- **MicroPython en F7 (20-nov): descarga y servidor de lenguaje.** El `.bin` de `ESP32_GENERIC` se baja de `micropython.org/resources/firmware` desde el gestor de placas, con barra de progreso, y se comprueba contra el SHA-256 que fijó Unicomp (`e67ad6015a0a504c1fec9aa9bbf589d0432ed28e62546f4f8dd8a147f8bd95f6`: la página de descargas no publica ninguno, así que es el de dos descargas independientes el 15 y el 20-nov); con otro SHA no se instala. Unicomp no lo redistribuye. Qué módulos entran en ese firmware (¿berkeley-db?) sigue sin comprobarse: pendiente para cuando se empaquete.
- **`jedi-language-server` 0.47.0 — MIT**, con **Jedi 0.20.1 y parso 0.8.7 (MIT)**, pygls 2.1.1 (Apache-2.0), lsprotocol (MIT), cattrs y attrs (MIT) y **docstring-to-markdown 0.17 (LGPL-2.1-or-later)**, todo Python puro instalado sin modificar con `pip install --target` fuera del Python del sistema (descarga autorizada por Daniel el 20-nov). Proceso local por stdio, nunca por red. La LGPL de docstring-to-markdown se cumple dejándolo como paquete separado y reemplazable. Los *stubs* **micropython-esp32-stubs y micropython-stdlib-stubs 1.29.0 (MIT, © Jos Verlinde; el segundo lleva los *stubs* de typeshed, Apache-2.0)** son `.pyi` que solo se leen como datos; con ellos van sus LICENSE.md y LICENSE_typeshed si algún día se empaquetan.
- **simavr — GPL-3.0-or-later.** Solo oráculo en pruebas; no sale del equipo. La regla de código propio prohíbe copiarlo al núcleo AVR. avr8js (MIT) y Velxio (AGPL-3.0) solo se estudian.
- **rp2040js 1.4.2 — MIT** (© 2021 Uri Shaked, Wokwi). Solo oráculo en pruebas (`Rp2040OraculoRp2040jsTests`): Node lo corre como proceso con el arnés `tests\Unicomp.Core.Tests\Datos\rp2040js\oraculo.mjs` desde `.entorno\rp2040js` (instalado a mano; la prueba no baja nada y se omite si falta). No se redistribuye ni se copia código suyo al núcleo RP2040. Sin la bootrom oficial, el arnés le carga la tabla de la ROM propia con un BKPT en cada trozo y atiende sus funciones en JS: la ROM no la comprueba el oráculo.

### Tabla de riesgo

| Pieza | Uso | Riesgo | Por qué |
|---|---|---|---|
| libqemu (GPL-2) | Proceso aparte con un ABI propio en MIT | **Medio** | Legal si se respeta el proceso y el ABI sigue siendo genérico. Lo delicado es la memoria compartida (la frontera de la FAQ) y la ROM sin licencia declarada. |
| libqemu dentro de `Unicomp.exe` | — | **Prohibido** | GPL-2.0 frente a GPL-3.0-only y Apache-2.0: no se puede distribuir. |
| Módulo `unicomp-mcu-esp32` | Paquete con fuente | Bajo | Obra propia; adjuntar la fuente completa, incluidas las DLL de MSYS2. |
| arduino-cli / arduino-language-server / clangd | Procesos, descargados del origen | Bajo | Sin obligación si no se redistribuyen; la AGPL no se activa sin modificación ni acceso por red. |
| Núcleo esp32, ESP-IDF, gdb, esptool | Los baja arduino-cli | Bajo | Unicomp no los distribuye; cuidado con las imágenes `.bin` en git. |
| Jolt, joltc, Wasmtime | DLL en el instalador | Bajo | Permisivas: solo avisos (más el inventario de crates de Wasmtime). |
| Renode | Proceso, descargado | Bajo | La LGPL de tlib (y NetMQ) solo cuenta si se redistribuye: entonces su fuente en la misma release. |
| Núcleo STM32 de Arduino (LGPL-2.1, HAL BSD-3, CMSIS Apache-2.0) y xpack `arm-none-eabi-gdb` | Los baja arduino-cli; gdb como proceso | Bajo | Unicomp no los distribuye; los mapas de registros salen de CMSIS (Apache-2.0), no de los SVD de ST (SLA0048). |
| MicroPython | Firmware descargado | Bajo | MIT; avisos de terceros si se empaqueta. |
| Arduino-Pico, pqt-gcc y `arm-none-eabi-gdb` | Los baja arduino-cli; gdb como proceso | Bajo | Unicomp no los distribuye; cuidado con los UF2 en git. |
| `perifericos-rp2040.json` (del RP2040.svd) | Dentro de Unicomp.Core | Bajo | BSD-3-Clause: aviso y licencia en los avisos de terceros. |
| simavr | Solo pruebas | Nulo | No se distribuye. |

## Lista de comprobación antes de publicar

- [x] Licencia de la tabla de AgX: se toma `AgX_Base_sRGB.cube` de Blender 5.1.0 sin modificar, como archivo suelto con su aviso al lado, bajo la GPL-3.0-or-later de Blender (Daniel, 11-dic; ver «Licencias del 11-dic»).

- [ ] `LICENSE` con el texto oficial de la GPLv3 y la cabecera correcta — **hecho** (6-nov).
- [ ] `LICENCIAS.md` con cada dependencia verificada en su `.nuspec` — **hecho** (6-nov).
- [x] Revisar pieza a pieza la biblioteca 3D y quitar cualquier **logotipo de fabricante** modelado o rotulado (los números de referencia se quedan: son designaciones técnicas) — **hecho el 17-nov** sobre las 270 colecciones de los 196 `.blend` (las 164 + 60 de entonces, las 13 del 15-nov y las 9 nuevas). Cómo: el texto de **todos** los objetos de texto de Blender (rótulos), las **81 texturas** de serigrafía sacadas a PNG y miradas una a una, y hojas de contacto de las vistas `vistas\*_1.png` de cada pieza para lo modelado como geometría. Encontrado y quitado: «EBYTE» rotulado en el blindaje del `E01-ML01DP5` (blindaje liso); «SONGLE» rotulado en el relé del `Rele_1CH` (queda su designación SRD-05VDC-SL-C); «TI» en la marca impresa del `74HC14` y del `74HC86` y «IR» en la del `IRLZ44N` (queda el código de fecha); «ESPRESSIF» y el FCC ID 2AC7Z-ESPWROOM32 en la textura del blindaje del ESP-WROOM-32 de `ESP32_DevKit_30P`, `ESP32_DevKit_38P`, `Placa_GVS_30P` y `Placa_GVS_38P` (queda «ESP-WROOM-32»); el logotipo «TUF GAMING» con su hexágono en la tapa y bajo la pantalla del portátil (`Portatil_15`, antes `Laptop_TUF_A15`). Además, fuera de las descripciones: «Mean Well» (`LRS-150-12`, también de los alias), «Songle», «Ai-Thinker» (`NodeMCU_32S`), «DOIT» (`ESP32_DevKit_30P`), y el contexto personal «GRUPO 7» de la textura del `Gabinete_control` y las fotos del «lab 2». Las 13 del 15-nov no tenían más que el «EBYTE». Sin logotipos modelados como geometría. Quedan, porque son designaciones: ESP32 DevKit V1 y DevKitC, ESP-WROOM-32, ESP-32S, SN74HC14N, ULN2003APG, AM2302, SRD-05VDC-SL-C, S-60-12, LRS-150-12, FC-51, HC-SR04, GY-521, GY-VL53L0XV2, KY-003, PC817, PCA9685, TB6612FNG, SG90 y MG996R. Las fuentes (`fuente`, `massSource`) siguen citando las hojas de cada fabricante, que es bibliografía. `build\revisar-biblioteca.py` sale limpio y `build\marcas.txt` suma Songle, Mean Well, Ai-Thinker, DOIT y TowerPro.
- [ ] Decidir si la biblioteca 3D se publica dentro del repositorio o como release aparte (hoy `dist\biblioteca` no se versiona: se regenera con `build\exportar-biblioteca.py`).
- [x] Poner el aviso CC BY 4.0 **dentro** de la entrega de la biblioteca: `dist\biblioteca\LICENCIA.md` (17-nov).
- [ ] Confirmar con un abogado la convivencia de la GPLv3 con los términos del Windows App SDK antes de publicar **binarios** (publicar el código fuente no depende de esto). Daniel decidió el 11-dic el permiso adicional de la sección 7 (`LICENSE-EXCEPTION`); sigue pendiente la consulta al abogado sobre la cláusula 3.b de la licencia del Windows App SDK (términos que protejan a Microsoft «al menos tanto como este acuerdo»).
- [ ] Wasmtime trae dependencias con MPL-2.0: el `THIRD-PARTY-wasmtime.txt` sale de `cargo about` sobre el crate de la API C en la etiqueta exacta de la versión que se distribuye.
- [ ] Aviso de Open CASCADE en «Acerca de» (excepción OCCT 1.0) y el zip de la fuente de OCCT 8.0.1 adjunto a cada release (sección del kernel del CAD, arriba).
- [x] Acompañar el ejecutable de los avisos MIT del runtime de .NET y de TerraFX, y de los avisos de terceros del runtime: `build/avisos-terceros.ps1`, integrado en `Publicar`, genera `AVISOS-TERCEROS.txt` desde `build/avisos-terceros.json` y exige cobertura de cada binario (11-dic-2026). Cabecera legal en borrador para revisión de Claude.
- [ ] Comprobar que no se sube ningún `.env`, token, informe de fallo ni ruta personal (`C:\Users\…`, `D:\cosas uni\…`). En las rutas duras del repositorio: `build\exportar-biblioteca.py` apunta a `D:\cosas uni\Modelado 3D` — es la ruta de la máquina del autor y debe quedar documentada como tal o parametrizada.
- [ ] Si para entonces hay guías o materiales de clase de terceros, verificar su licencia antes de incluirlos (hoy las 4 guías son propias).
- [ ] `unicomp-mcu-esp32`: COPYING, el LICENSE y el COPYING.LIB de QEMU, `licencias/` de MSYS2, `LEEME.md` con URL y SHA-256, y `-fuente.tar` en la misma release (commit de `qemu-unicomp`, módulo, scripts y `*.src.tar.zst` de cada DLL de MSYS2 que lo acompañe).
- [ ] El ABI de memoria compartida, documentado, versionado y en MIT; ninguna estructura interna de QEMU lo cruza. Ningún código GPL-3.0-only ni Apache-2.0 dentro del módulo GPL-2.
- [ ] La ROM del ESP32 generada desde `espressif/esp-rom-elfs` (Apache-2.0), o verificada byte a byte, con su aviso.
- [ ] La cadena de Arduino, Renode y MicroPython se descargan del origen oficial con SHA-256 fijado; si alguno se empaqueta, su fuente va en la misma release. El servidor de lenguaje nunca se expone por red (AGPL §13).
- [ ] Ninguna imagen de firmware (`.bin`) en git sin los avisos de LGPL-2.1 y Apache-2.0.
- [x] Incluir el aviso MIT de Jolt y el LICENSE de Wasmtime en `AVISOS-TERCEROS.txt`, además de sus textos junto a las DLL (11-dic-2026). El envoltorio propio enlaza Jolt directamente; no se entrega joltc.
- [ ] Pendiente: generar `THIRD-PARTY-wasmtime.txt` con `cargo about` e incorporarlo a la tabla. Por decisión de este encargo, su ausencia no bloquea el generador; Wasmtime lleva entretanto `LICENSE-wasmtime.txt`.
- [ ] Completar los avisos de Jolt/Wasmtime en «Acerca de».
- [x] AgX: la entrada de `avisos-terceros.json` pasa de `agx/agx-lut.bin` (`NOASSERTION`) a `agx/AgX_Base_sRGB.cube` con su `.txt` (`GPL-3.0-or-later`) (unido el 11-dic; el publicado lleva `agx\` y `licenses\` con 11 textos).
- [ ] Revisar los términos de Windows SDK .NET: su `.nuspec` remite a https://aka.ms/WinSDKLicenseURL, además de la MIT del código CsWinRT. Ambos textos se incluyen en los avisos.
- [ ] Nombres de marca solo de forma descriptiva: QEMU, Arduino, Espressif/ESP32.
- [ ] Cotejar la entrada *MereAggregation* de la FAQ de la GPL (no se pudo leer el 15-nov) y la versión real de `clangd` del Arduino IDE.

## Licencias del 11-dic

Daniel pidió dejar cada punto en la posición más protegida (textos propuestos a partir del modelo de la FAQ de la FSF, no asesoría legal). Estado:

**Aplicado en `main`**

- `LICENSE-EXCEPTION`: permiso adicional de la sección 7 para enlazar con el Windows App SDK, el Windows SDK y su proyección para .NET, WebView2, y el runtime de Visual C++ con la UCRT. Lo citan el README, el Acerca de y `CONTRIBUTING.md`. `CONTRIBUTING.md` pide que todo aporte entre bajo GPL-3.0-only con el mismo permiso.
- Acerca de: el crédito y el enlace «Basado en el editor de video de código abierto de Dathinel / Rodaje», que exige el término 1 de la licencia de Rodaje porque Unicomp enlaza su código. Antes faltaba.
- Titular: «Copyright (C) 2026 Dathinel», el mismo del `AssemblyCopyright` y del Acerca de. Antes de este cambio ningún fuente llevaba cabecera.

**En encargos (ChatGPT), al unirlos se marca**

- `uccab`: cabecera SPDX `GPL-3.0-only` en cada fuente propio, con `build\poner-cabeceras.ps1 -Comprobar`. Quedan fuera los parches de QEMU, `build\licencias`, `externo\` y los formatos sin comentarios.
- `uclic`: la tabla de AgX deja de ser un binario convertido y pasa a ser el `AgX_Base_sRGB.cube` de Blender 5.1.0 sin modificar, como archivo suelto junto al exe y con su aviso `AgX_Base_sRGB.cube.txt` al lado. La carga acepta dos huellas: la de LF (`e707a36f…`, árbol de Blender) y la de CRLF (`02f4d185…`, copia de Windows, 2.901.408 bytes; comprobado el 11-dic que difieren solo en los finales de línea). El publicado lleva `licenses\` con `MICROSOFT-COMPONENTS.txt` y el `license.txt` y el `NOTICE.txt` de la versión exacta: Windows App SDK 2.5.1, con los paquetes WinUI 2.3.9, Foundation 2.3.12, InteractiveExperiences 2.1.9 y Base 2.0.4. **Respaldo:** si alguien objeta a la tabla de Blender, generar una tabla AgX propia a partir de la descripción publicada del método.

**Rodaje y Sala**

- Rodaje: rama local `licencia/permiso-microsoft` (7581fccb, sin empujar). Añade el término 5 a sus términos de la sección 7, con la misma lista; los términos 1 a 4 de atribución quedan igual. Incluye `LICENSE-EXCEPTION`, README, CONTRIBUTING y su `docs/legal.md`. Faltan la mención en su Acerca de y en las notas de la versión, y la carpeta de licencias de Microsoft en `distribuir.ps1`: los lleva la sesión de Rodaje. DirectML no está en la lista porque Rodaje.App no lo publica; si un módulo lo redistribuye, hay que añadirlo en los dos repositorios.
- Sala: rama local `licencia/permiso-microsoft` (f421da4, sin empujar) en `C:\Programas de uso libre\Sala`, con `LICENSE-EXCEPTION` y una línea en el README (Daniel, 11-dic). Sala sigue siendo **MIT**, que ya permite combinarla con estos componentes, así que el permiso rige cuando Sala o una parte de ella se distribuye bajo la GPLv3, como dentro de Rodaje y de Unicomp; no cambia ni restringe la MIT. `LICENCIAS.md` de Sala no se tocó porque la rama `b11/conectados` lo está editando: al unirla, añadir allí una línea que cite `LICENSE-EXCEPTION`.

**Lo que no cuadra con el código**

- **Aceptación de los términos de Microsoft:** Unicomp no tiene instalador, así que se aceptan en el primer arranque con ventana (Daniel, 11-dic). Es un diálogo con «Ver los términos» (la carpeta `licenses\`), «Acepto» y «Salir». Se guarda la versión de los términos aceptada y se vuelve a preguntar si cambia. Los modos automatizados y sin ventana no preguntan. Unido el 11-dic (`MicrosoftTerms`, versión `windowsappsdk-2.5.1`). Cargan WinUI sin preguntar: `--autoprueba`, `--medir`, la captura, el caos y `--escenario` con ventana (todos de fondo o automatizados, para las pruebas del propio proyecto). `--cli` y `--mcp` no abren ventana. Mientras no se acepta, no se guardan ajustes y la interfaz queda desactivada; «Salir» cierra sin escribir nada.
- **Alcance del permiso:** solo cubre el material del que Dathinel es titular. No cubre el módulo `unicomp-mcu-esp32` (QEMU, GPL-2.0, proceso aparte), los datos BSD o MIT (`perifericos-rp2040.json`) ni la tabla de AgX, que conservan su propia licencia. Su texto ya dice «applies only to the components listed», pero conviene que `LICENCIAS.md` lo diga también.
- **FFmpeg (punto 4):**
  - Unicomp no lo redistribuye. Lo usa solo para exportar ProRes y AV1, a través de `Rodaje.Media`: carga las DLL de forma dinámica y lanza `ffmpeg.exe` como proceso aparte.
  - El cargador rechaza las compilaciones con `--enable-gpl` o `--enable-nonfree`. La de Rodaje es `n9.0.2-17-g2a571b6068-rodaje1`, LGPL v3 (`--enable-version3`).
  - FFmpeg.AutoGen es la 9.0.1.1 (Abstractions y Bindings.DynamicallyLinked), con licencia MIT.
  - Error en la documentación: `LICENCIAS.md`, `docs/decisiones.md` y `avisos-terceros.json` dicen que se usa «el FFmpeg del Rodaje instalado», pero el código solo lo busca en `RODAJE_FFMPEG`, `RODAJE_ENTORNO` o en `ffmpeg\` junto al exe (corregido en los tres el 11-dic).
  - Riesgo menor: el filtro solo mira las opciones de `configure`. La guía debe decir que `RODAJE_FFMPEG` apunte al FFmpeg LGPL de Rodaje.
- **Código GPL en el proceso (punto 6):**
  - No hay ninguno de terceros. El cierre de NuGet y las DLL de `native\bin` son permisivos o LGPL enlazada de forma dinámica (OCCT). El único GPL-3.0 dentro del proceso es el propio, de Unicomp y Rodaje.
  - QEMU, Renode, simavr, ngspice, rp2040js, arduino-cli, clangd, gdb, OpenSCAD y Blender corren como procesos aparte y no se redistribuyen.
  - El grep no encontró código copiado, aunque no puede descartar una copia sin atribución. Antes de publicar conviene pasar un detector de similitud entre `src\Unicomp.Core\Avr` y simavr/avr8js, y revisar el `oraculo.mjs` de rp2040js.
- **Autoría (punto 6):**
  - En los 1055 commits de Unicomp el único autor humano es Dathinel. Dos commits los firma el bot de Devin y solo tocan `CLAUDE.md`. Los coautores son todos asistentes de IA (Claude, Codex, Gemini/Antigravity, Devin y, en Rodaje, Copilot y Hermes), no titulares.
  - Rodaje no tiene PR de personas ajenas. El historial completo de Sala no se pudo ver desde el clon superficial.
  - Lo generado con IA a encargo de Daniel se atribuye a Dathinel. Su protección por derechos de autor puede ser dudosa, pero ningún tercero lo puede reclamar.
  - Antes de cada publicación hay que repetir `gh pr list --state merged` filtrando por autor.
- **Módulo QEMU** (ya pendiente, no se reparte hoy): antes de distribuirlo, la fuente correspondiente en la misma release (§3a), un aviso de cambio con fecha en cada archivo modificado (GPL-2 §2a), los parches 0010–0014 descritos en este documento y la licencia de la ROM aclarada.
- `LICENCIAS.md` debería añadir OpenSCAD, ngspice (solo pruebas) y git (del usuario), y precisar que Blender también se lanza para el render con Cycles.
- **Sigue pendiente la consulta al abogado** sobre la cláusula 3.b de la licencia del Windows App SDK. Hasta entonces no se publican binarios.
- **Cláusula 3(c)(ii) de la licencia del Windows App SDK** (lectura del 11-dic sobre el `license.txt` de los paquetes que usa Unicomp: WinUI 2.3.9, Foundation 2.3.12, InteractiveExperiences 2.1.9 y Base 2.0.4, los cuatro con el mismo texto). Es una lectura, no asesoría legal.
  - **Qué dice.** Prohíbe «modificar o distribuir el código fuente de cualquier código distribuible» de modo que alguna parte quede sujeta a una licencia que exija revelarlo en código fuente o dar a otros el derecho a modificarlo. Es la cláusula contra el copyleft.
  - **Por qué no se ve un choque directo.**
    - Unicomp no tiene ni reparte el código fuente del SDK. Solo reparte los binarios que coloca el paquete NuGet, que la cláusula 3(a)(i) declara redistribuibles, también en el despliegue autocontenido.
    - `LICENSE-EXCEPTION` dice que esos componentes no quedan bajo la GPL y conservan los términos de Microsoft, y que la fuente correspondiente no tiene que incluirlos.
  - **Riesgo que queda.**
    - Se podría sostener que repartir sus DLL dentro de una obra combinada GPL las «sujeta» a la GPL. El permiso adicional existe justo para negarlo, pero esa interpretación es la que debe confirmar el abogado.
    - Quien reciba Unicomp puede quitar el permiso, como deja la sección 7. Si lo quita, esa persona ya no podría repartir el programa con el SDK; el riesgo pasa a ella.
  - **Más concretos que la 3(c)(ii)**, para la misma consulta:
    - **3(b)(ii):** los usuarios deben aceptar términos que protejan a Microsoft al menos tanto como su licencia. Eso cubre la aceptación en el primer arranque. Falta confirmar que el texto mostrado basta y que no es una «restricción adicional» de la GPL §10, que no debería serlo porque recae sobre componentes que no están bajo la GPL.
    - **3(b)(iii):** quien distribuye indemniza a Microsoft ante reclamaciones por la distribución o el uso de la aplicación. Es una obligación personal de Daniel como distribuidor.
    - **3(a)(i):** solo son redistribuibles los archivos que coloca el NuGet. Hay que comprobar que `dist\Unicomp` no lleva otros archivos del SDK.
    - **4(c):** no se pueden quitar avisos. Se cumple con `licenses\`.
  - **Conclusión provisional.** No hace falta cambiar el permiso adicional. Se añade la 3(c)(ii) a las preguntas del abogado, junto con la 3(b)(ii) y la 3(b)(iii). Sigue sin publicarse ningún binario.