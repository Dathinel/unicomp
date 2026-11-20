# MicroPython en el ESP32 emulado

Unicomp programa un ESP32 también en **MicroPython**: el mismo firmware oficial de micropython.org que grabarías en la placa, corriendo en el micro emulado contra el circuito. Escribes un `main.py` en la pestaña Código (Ctrl+5), lo subes por el REPL y ves lo que imprime en el monitor serie; el mismo archivo sube a una placa real por su USB.

## Instalar el firmware

1. Proyecto › **Gestor de placas…** (o **Firmware de MicroPython…**). Arriba de la lista de plataformas de Arduino sale la fila «MicroPython 1.29.0 para ESP32_GENERIC».
2. **Instalar** baja el `.bin` (1,7 MB) de micropython.org con una barra de porcentaje dentro del diálogo (y **Cancelar**) y lo comprueba contra su SHA-256. Si el archivo no coincide, no se instala y no deja restos. Se guarda en `%LOCALAPPDATA%\Unicomp\firmware\micropython`.
3. **Usar en M1** (el micro que estás viendo) le da un programa nuevo de MicroPython dentro del montaje: una carpeta con un `main.py` de plantilla que parpadea el LED de G2. Viaja con el `.unicomp`, como los sketches de Arduino.

Micropython.org no publica una suma de comprobación: el SHA-256 de Unicomp es el que calculó al bajar la versión 1.29.0 (dos descargas, el mismo resultado). Quitar el paquete (**Quitar**) solo borra la copia de `%LOCALAPPDATA%`.

## Cargar y ejecutar

Un micro con una carpeta de `.py` (y ningún `.ino`) es un micro de **MicroPython**: la barra de la pestaña cambia sus botones.

- **Cargar MicroPython** (Ctrl+R): carga el firmware en el micro emulado, espera su REPL (la primera vez crea su sistema de archivos y tarda unos segundos), sube los `.py` del proyecto a su flash por el REPL en crudo y lo reinicia en blando para que corra `main.py`. Una sola barra de progreso con sus fases.
- **Ejecutar archivo (F5)**: manda el archivo abierto al micro por el REPL en crudo y lo corre **sin guardarlo en la flash**; lo que imprime sale en el monitor. Ctrl+C en el monitor lo interrumpe.
- **Verificar** no existe en MicroPython (no se compila): su botón es Ejecutar archivo.

## El REPL en el monitor

En el Monitor serie (pestaña inferior) el botón **REPL** cambia lo que hace la caja de enviar:

- **Intro** manda la línea al REPL (con «\r», lo que espera);
- **Tab** manda lo escrito hasta ahí con un tabulador: es el micro quien completa, y lo que completa sale en el monitor;
- **flecha arriba y abajo** recorren el historial de líneas enviadas (hasta 200);
- **Ctrl+C** interrumpe el programa y **Ctrl+D** reinicia en blando (vuelve a correr `boot.py` y `main.py`).

## Archivos del micro

Proyecto › **Archivos del micro…** (el micro debe estar en su REPL): una lista de la flash del micro con **Actualizar**, **Subir…** (un archivo del disco), **Subir el archivo abierto**, **Bajar…** y **Borrar** (las carpetas se borran con lo que tengan dentro). Doble clic entra en una carpeta. Todo va por el **REPL en crudo** (Ctrl+A, «raw paste» con su control de flujo, y en trozos de 128 bytes si el firmware no lo trae): un cliente propio del protocolo que usan `mpremote` y Thonny. Los datos suben en base64 y bajan en hexadecimal, así que valen archivos binarios.

El micro emulado guarda sus archivos en una copia propia de la flash que vive mientras el montaje está cargado: «Cargar MicroPython» parte de la flash limpia y vuelve a subir el proyecto.

## Autocompletado y errores

Al abrir un `.py` la pestaña arranca **Jedi** (`jedi-language-server`) con los *stubs* de MicroPython para el ESP32: `machine.` propone `Pin`, `ADC`, `I2C`, `p.` propone `value` e `irq`, `ds18x20.` da `DS18X20`, con su ayuda y su firma; un error de sintaxis sale subrayado al escribir, sin ejecutar nada. Los colores de los `.py` son los del léxico propio de Python.

Jedi y los *stubs* son un paquete aparte (`pip install --target`, sin tocar tu Python): Unicomp los busca en `UNICOMP_PYTHON_LSP`, `%LOCALAPPDATA%\Unicomp\python-lsp` y `.entorno\python-lsp`, y usa el Python del PATH (o `UNICOMP_PYTHON`). Sin ellos el editor funciona con los colores y las palabras del archivo, y la línea de estado de la pestaña lo dice.

## El canal de temperatura del monitor de estrés

`guias\firmware\f7_ds18x20\main.py` lee el DS18B20 con `onewire` y `ds18x20` (los módulos que trae el firmware) y escribe `T_C=…` cada segundo, igual que `f4_ds18b20` en Arduino:

1. Monta el DS18B20 con su resistencia de 4,7 kΩ de DQ a 3V3 en el G4 del ESP32 (VDD a 3V3, GND a GND).
2. Dale al micro un programa de MicroPython y pega ese `main.py` (o súbelo desde «Archivos del micro…»).
3. **Cargar MicroPython** (Ctrl+R). En el monitor sale `# con MicroPython: onewire + ds18x20` y después `T_C=25.0000`; cambia la temperatura del sensor en el inspector y la lectura sigue.

## Placa real

Con la placa enchufada y MicroPython ya grabado, el mismo `main.py` sube por su puerto COM con el mismo cliente. Unicomp **no graba** el firmware en una placa real; para eso usa `esptool` (`esptool --chip esp32 --port COMn erase_flash`, y `write_flash -z 0x1000 ESP32_GENERIC-20260824-v1.29.0.bin`). La prueba con la placa real se omite si no hay puerto (`UNICOMP_PLACA_COM=COMn` fuerza uno) y solo sube un archivo de prueba aparte, que borra.

## Lo que no se puede (y por qué)

- **Depurar por líneas:** el firmware `ESP32_GENERIC` no trae `sys.settrace` (se mide en las pruebas: `hasattr(sys, 'settrace')` da `False`), que es lo que usan Thonny y VS Code para los puntos de parada de MicroPython. F5 en un micro de MicroPython ejecuta el archivo y avisa de que no se depura; el paso a paso se hace probando líneas en el REPL.
- **Subcarpetas en el proyecto:** el proyecto del micro guarda los `.py` de su carpeta (y de `src\`); una carpeta `lib\` hay que subirla desde «Archivos del micro…».
- **Otras placas:** solo hay paquete para `ESP32_GENERIC`; la Pico y las demás llegan con sus emuladores.
