# Pendientes

Límites conocidos y hallazgos de revisión sin arreglar. Se quitan al cerrarlos; lo cerrado va a `CHANGELOG.md`.

## Tras la revisión del 31-oct (tabla completa en `revision-fases-0-3.md`)

- Seis módulos con los headers a lo largo de z (A4988, TB6612FNG, TMC2208, Lector_microSD, DS3231, TCRT5000_x5_linea) se quedan `SIN HUELLA` con el exportador nuevo: girarlos en Blender o aceptar huellas giradas en `huella()`.
- `Breadboard.NearestHole` es fuerza bruta (830 huecos por pin) y `Fill` lo llama por cada ancla candidata; medir en la app con 20 piezas.
- Las patas (`Leg`) se clavan por la columna de la huella, no por su posición en el modelo (TO-92: 1,27 mm de desvío visual, como al abrirlas de verdad).
- `SplitRails` (D-005) no se guarda en `montaje.json` ni se elige en la app.
- Montajes guardados con la huella vieja pueden abrirse con piezas en huecos imposibles y avisar `PIN_A_MEDIAS`: sin probar.
- La App no usa `VisualVersion` ni `Measurement.SeveralBranches` de forma explícita (el texto «varias ramas» sale por `Measurement.Text`).

Preguntas para Daniel: ¿colisión de cuerpos entre piezas o solo huecos?; ¿rieles partidos elegibles por montaje (D-005)?; ¿se aprueba `Rodaje.Gpu` y cómo se distribuye?; ¿los dos equipos (RTX 3050 e Intel integrada) son criterio de la fase 2?; confirmar con el multímetro los pares internos del pulsador (D-004) y después corregir la descripción del INDICE de Blender y regenerar la biblioteca.

## Límites conocidos

- `GlbReader` ignora texturas e imágenes; `dist/Unicomp` arrastra DLL del Windows App SDK sin usar; el atlas de etiquetas tiene 256 celdas.
- La colisión entre piezas solo mira huecos de patas; la huella del exportador solo cubre patas y machos (módulos con header horizontal como el FC-51 se apoyan sin clavarse).
- Los bucks (OUT+ ajustable) no se simulan como fuente; las cadenas buck → ESP32 solo alimentan si el buck va antes en la lista (D-003); la autoprueba mide 12 V porque la biblioteca solo tiene `Fuente_12V_5A`; DHT11 y LDR no están en la biblioteca de Blender.
- «AVISO» es un rótulo del atlas, no un icono, y su texto va a la barra de estado; la corriente por cable es la del primer componente de su red (vale en serie, no en nudos); alternar el pulsador reconstruye el simulador (C y L a cero); avisos y reconstrucción van en el hilo de la UI tras cada edición eléctrica (sin medir con 20 piezas).
- La guía no exige el color del cable; el símbolo del pulsador dibuja 2 de sus 4 patas; «Abrir guía…» arranca en Documentos; `GuideProgress` se recalcula entero en cada `Refresh`.
- El baricentro del esquema solo actúa al colocar varios a la vez; `AutoLayoutSchematic` no evita cruces y mover un símbolo pierde los vértices movidos de sus cables.
- En astables con BJT Newton no converge en algunos subpasos (se acepta).
