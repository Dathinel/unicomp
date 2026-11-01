# Pendientes

Límites conocidos y hallazgos de revisión sin arreglar. Se quitan al cerrarlos; lo cerrado va a `CHANGELOG.md`.

## Hallazgos de la revisión del 31-oct (detalle y líneas en `revision-codex.md` y `revision-agy.md`)

Lógica (Codex §1): picking roto en cenital ortográfica (`OrbitCamera` usa `Position` como origen del rayo); huella exportada del ESP32 con las filas al revés (`huella()` de `exportar-biblioteca.py`); girar una pieza puede declarar huecos que las patas no alcanzan al cruzar el canal (`AutoPlace3D`); el clic de la App entra en `Move` y no alterna el pulsador; reanudar la simulación espera todo el tiempo ya simulado (reloj de `LiveSimulation`); el `Circuit` mutable se comparte con el hilo antes de construir el simulador; una edición solo visual reconstruye la simulación; deshacer deja `_selectedReference` inválida en `SchematicView` (`KeyNotFoundException` al girar); abrir un montaje con otra protoboard no cambia `Board`; el multímetro da una corriente arbitraria entre ramas paralelas; `CircuitAnalysis.Warnings` pone `Seated=true` y `DipCrossesChannel=true` a todo (nunca salen `PIN_A_MEDIAS` ni `DIP_CANAL`).

Estructura (Codex §2): el estado de edición del esquema vive en `SchematicView` (App), no en Core; la BOM formatea valores con `SymbolShapes.ValueText` (un potenciómetro como `Module` pierde su valor).

Preguntas para Daniel: ¿colisión de cuerpos entre piezas o solo huecos?; ¿rieles de la 830 partidos por la mitad?; ¿se aprueba `Rodaje.Gpu` y cómo se distribuye?; ¿los dos equipos (RTX 3050 e Intel integrada) son criterio de la fase 2?; confirmar con el multímetro los pares internos del pulsador (D-004) y después corregir la descripción del INDICE de Blender y regenerar la biblioteca.

## Límites conocidos

- `GlbReader` ignora texturas e imágenes; `dist/Unicomp` arrastra DLL del Windows App SDK sin usar; el atlas de etiquetas tiene 256 celdas.
- Arrastrar desde encima de una pieza clavada la mueve en vez de orbitar; la colisión entre piezas solo mira huecos de patas; la huella del exportador solo cubre patas y machos (módulos con header horizontal como el FC-51 se apoyan sin clavarse).
- Los bucks (OUT+ ajustable) no se simulan como fuente; las cadenas buck → ESP32 solo alimentan si el buck va antes en la lista (D-003); la autoprueba mide 12 V porque la biblioteca solo tiene `Fuente_12V_5A`; DHT11 y LDR no están en la biblioteca de Blender.
- «AVISO» es un rótulo del atlas, no un icono, y su texto va a la barra de estado; la corriente por cable es la del primer componente de su red (vale en serie, no en nudos); alternar el pulsador reconstruye el simulador (C y L a cero); avisos y reconstrucción van en el hilo de la UI tras cada edición (sin medir con 20 piezas).
- La guía no exige el color del cable; el símbolo del pulsador dibuja 2 de sus 4 patas; «Abrir guía…» arranca en Documentos; `GuideProgress` se recalcula entero en cada `Refresh`.
- El baricentro del esquema solo actúa al colocar varios a la vez; `AutoLayoutSchematic` no evita cruces y mover un símbolo pierde los vértices movidos de sus cables; cada riel de la 830 es una sola red.
- En astables con BJT Newton no converge en algunos subpasos (se acepta).
