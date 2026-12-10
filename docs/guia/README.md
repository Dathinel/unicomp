# Guía de Unicomp

Unicomp monta circuitos electrónicos en 3D sobre una protoboard, con los componentes reales de la biblioteca, cables con lógica de red, esquema bilateral, simulación en vivo, guías paso a paso, banco de medida e informe. Todo se deshace con Ctrl+Z y el archivo es un `.unicomp` autocontenido.

## El primer montaje

1. Archivo › **Nuevo** (Ctrl+N) y elige la protoboard.
2. En el **catálogo** de la izquierda busca «LED» y arrástralo al montaje; haz lo mismo con una resistencia de 220 Ω y una fuente.
3. Con la pieza seleccionada teclea el valor (por ejemplo `220`) o cambia el valor en el inspector; R la gira y arrastrarla la mueve.
4. Activa la herramienta **Cable** (W): clic en un hueco, clic en otro. El botón de color cambia el color del siguiente cable; clic derecho o Esc suelta el cable a medias.
5. Pulsa **Simular** (F5 o Espacio): el LED se enciende si el circuito cierra; los avisos de la pestaña Avisos dicen qué falta o qué sobra.
6. Archivo › **Guardar** (Ctrl+S). El autoguardado cada 2 minutos protege de un apagón; al abrir un archivo con copia más nueva se ofrece recuperarla.

## La mesa y varias protoboards

Una pieza no tiene por qué ir clavada: suéltala fuera de la protoboard y queda en la mesa (un micro ancho, un módulo con cables, un sensor en su cable). Se arrastra y se gira igual que las clavadas, y en el inspector «Girar 15°» le da el giro fino; sus cables salen de sus pines. Lo que no cabe en la placa al venir del esquema aparece también en la mesa, junto a ella.

En el inspector, sin nada seleccionado, **Añadir placa** pone otra protoboard pegada a la anterior, **Mover** la lleva con el ratón (R la gira; cerca de otra se pega lado con lado) y **Quitar** retira la que esté vacía. Los huecos de la segunda se nombran «2:j30». Cada placa tiene sus propias tiras y rieles: de una a otra solo pasa la corriente por un cable.

## Catálogo y búsqueda

Ctrl+F lleva a la búsqueda del catálogo (también entiende alias y valores como «220»). La estrella de cada pieza la marca como favorita y las últimas usadas salen arriba; doble clic en una pieza abre su ficha con pines, especificación y las guías que la usan.

## Cables y colores

Los cables van por encima de la placa con tres formas (arco, puente, recta) y doce colores; la forma y el color se eligen junto a la herramienta Cable y se pueden cambiar después en el inspector. El color nunca es la única señal: la selección lleva además etiqueta y las redes resaltadas se ven en los dos extremos.

## Esquema

Ctrl+2 pasa al esquema y Ctrl+3 lo pone al lado del montaje (Ctrl+Tab cicla). Todo es bilateral: colocar en el esquema pone la pieza en el montaje y viceversa, y los avisos marcan lo que falte por cablear en cualquiera de las dos vistas. V voltea un símbolo, los valores se editan con Intro y los cables llevan su color del montaje.

## Simulación

F5 simula en vivo: LED, relés, zumbador y motores responden, y las corrientes se pueden animar (I). Mayús+F5 pausa, F6 avanza un paso y Ctrl+F5 reinicia. El paso del integrador y la velocidad se ajustan en Preferencias › Simulación; las medidas del banco se pueden anotar (botón «Anotar medida») para el informe.

## Guías

Guía › **Guías instaladas** abre un montaje con guía: cada paso explica qué hacer, marca en magenta dónde va y se cumple solo al montarlo bien. Ctrl+→ y Ctrl+← cambian de paso y «Mostrar dónde» centra la cámara.

## Banco y medidas

Ctrl+B abre el banco: multímetro (V, A, Ω), osciloscopio y lista de materiales exportable a CSV. Con la herramienta Medir (M) se pinchan los dos puntos directamente en el montaje.

## Informe

Con el montaje terminado, Archivo › Informe (Ctrl+I) genera la entrega: fotos del montaje, esquema, materiales, medidas anotadas y notas, en un HTML listo para abrir en el navegador e imprimir a PDF.

## Mecánica y CAD

Ctrl+4 abre la pestaña Mecánica: bocetos acotados, piezas paramétricas por operaciones, ensamblajes con relaciones y planos normalizados para fabricar. La guía completa está en [cad.md](cad.md). La edición de mallas, materiales PBR, luces y Blender se explica en [mallas.md](mallas.md).

## El micro emulado

Ctrl+R compila el sketch de un ESP32 del montaje con `arduino-cli` y lo corre en un emulador en paso cerrado con el circuito; la pestaña Micro del banco (Ctrl+Mayús+M) lleva el monitor serie y el reenvío TCP del 3333. La guía completa está en [micros.md](micros.md).
## Código

Ctrl+5 abre la pestaña Código: programas cada micro del circuito en C++ de Arduino, compilas con arduino-cli y cargas en el micro emulado. La guía completa está en [codigo.md](codigo.md).

## MicroPython

El mismo ESP32 emulado corre MicroPython (firmware oficial de micropython.org, instalado desde el gestor de placas con su barra de progreso): REPL en el monitor, archivos de la flash por el REPL en crudo, F5 para ejecutar el archivo abierto y autocompletado con Jedi y los stubs. El `main.py` del canal de temperatura (`onewire` y `ds18x20`) lee el DS18B20 simulado. La guía completa está en [micropython.md](micropython.md).

## Animación

Ctrl+Mayús+T abre el panel de animación bajo el lienzo: claves de ubicación y giro con el modelo de Blender (curvas con manejadores, marcadores, cámaras ligadas a marcadores), autoclave y reproducción en el 3D. La guía completa está en [animacion.md](animacion.md).

## Cámara y audio

Las webcams del catálogo salen por `http://127.0.0.1:8090/<ref>.mjpg` para `cv2.VideoCapture`; Ctrl+Num 0 mira por la cámara; con Sonido encendido los zumbadores suenan por el altavoz (`tone(25, 440)` da 440 Hz) y el micrófono MAX4466 oye un generador, un aplauso o el micrófono del PC. La guía completa está en [camara-audio.md](camara-audio.md).

## Atajos

F1 (Ayuda › Atajos) abre la lista completa con búsqueda y reasignación; Ayuda › **Hoja de atajos** deja un HTML imprimible. La lista de fábrica está en [atajos.md](atajos.md).

## Ayuda y novedades

Ayuda › **Recorrido inicial** repite el tour de seis pasos y **Volver a mostrar las pistas** reactiva las pistas contextuales. **Informar de un fallo** abre la carpeta de informes (`%LOCALAPPDATA%\Unicomp\fallos`). Mientras no haya repositorio público, **Buscar actualizaciones** responde «No se pudo comprobar».

## Más guías

- [Animación](animacion.md): el panel de tiempo bajo el lienzo, claves y curvas con las teclas de Blender, autoclave, marcadores y cámaras por marcador, y lo que todavía no hace.
- [La pestaña Código](codigo.md): proyectos por micro, editor, compilación con Arduino, memoria y atajos.
- [Placas Uno, Nano y Mega 2560 (AVR)](avr.md): el AVR emulado ciclo a ciclo dentro de la app, compilar y cargar el HEX, depurar con avr-gdb, el conversor de nivel para módulos de 3,3 V, qué periféricos emula y su velocidad.
- [Placa Pico (RP2040)](rp2040.md): los dos Cortex-M0+ emulados dentro de la app, Arduino-Pico y MicroPython (REPL y archivos del micro por el USB), el PIO, depurar con arm-none-eabi-gdb, qué periféricos emula y su velocidad.
- [Placas STM32 (Blue Pill y Nucleo F401RE)](stm32.md): el STM32 emulado en Renode en paso cerrado con el circuito, el núcleo STM32 de Arduino, los ejemplos, depurar con el gdbstub de Renode, qué emula y su coste.
- [MicroPython](micropython.md): instalar el firmware por placa, cargar y ejecutar, el REPL en el monitor, los archivos del micro por el REPL en crudo, Jedi con los stubs y la placa real.
- [El depurador](depurador.md): puntos de parada, pasos, variables, tareas de FreeRTOS, periféricos y parada del mundo.
- [La pestaña Mecánica](mecanica.md): piezas, materiales, esfuerzos, lista de materiales, cambio en cadena y fabricación.
- [La física al simular](fisica.md): la mecánica en marcha con la simulación — cuerpos, uniones, materiales y avisos.
- [El ESP32 emulado](micros.md): el firmware real corriendo en QEMU contra el circuito, compilar con Ctrl+R, el monitor serie y el 3333 por TCP.
- [Escribir un dispositivo](dispositivos.md): el comportamiento de un componente por descriptor JSON o en WebAssembly, instalarlo como paquete y verlo en la sección Comportamiento (registros y transacciones del bus).
- [Esfuerzos por elementos finitos](esfuerzos.md): análisis de nivel 2 en 3D, condiciones de contorno, mapa de von Mises y deformada.
- [Lámina, cajas y chapa](chapa.md): cajas de láminas para el láser, bisagra viva y chapa doblada con su desarrollo.
- [Impresión 3D](impresion.md): orientación automática, mapa de voladizos, soportes estimados, imprimibilidad, holguras y 3MF con materiales.
- [Calibración de la impresora](calibracion-impresora.md): impresión y lectura de la probeta de calibración FDM para registrar holgura, apriete y voladizo real.
- [Importar y exportar](importar-exportar.md): STEP con ensamblaje, STL, 3MF, OBJ y .scad con OpenSCAD; la salida a STEP y OBJ.
- [Proyecto en carpeta y equipo](proyecto-en-carpeta.md): formato .unicompdir para Git u OneDrive, archivos por sección, identidad local y trabajo en grupo.
- [Comentarios e historial](equipo.md): el panel Equipo (Ctrl+Mayús+K): comentarios anclados a piezas, pines, cables y operaciones, versiones con nombre, comparar y restaurar.
- [Tarjetas de las placas ESP32](tarjetas-placas.md): periféricos, nombres de Arduino y tabla de pines por placa.
- [Cámara y audio virtuales](camara-audio.md): las webcams del catálogo por MJPEG local para OpenCV (ArUco incluido), «mirar por la cámara», los zumbadores por el altavoz y el micrófono analógico con su fuente de audio.
- [La radio del montaje](radio.md): el aire común de los micros y los módulos, con tiempo virtual y pérdidas por distancia; ESP-NOW entre dos ESP32, el nRF24 (E01) por SPI y el Wi-Fi en modo estación con la red del montaje.
- [La biblioteca de componentes y su licencia](biblioteca.md): catálogo de piezas 3D, regeneración con Blender y licencia CC BY 4.0 con permiso añadido para tus diseños.
- [Agentes](agentes.md): controlar Unicomp desde una IA o un script, sin ventana (--cli, --mcp) o con la app abierta (puerta con token, apagada de fábrica).
