# docs/

Qué es y hacia dónde va:

- `plan.md`: qué es Unicomp, stack (confirmado por D-002), fases con sus criterios de terminado, estado de la fase 4 y lo que queda para «Después».
- `decisiones.md`: D-001 modelo bilateral, D-002 stack, D-003 alimentación de módulos, D-004 pares del pulsador, D-005 rieles partidos, D-006 acabado al nivel de Rodaje, D-007 visión (Proteus/Multisim en 3D; ngspice y MATLAB después), D-008 simulación en caliente, D-009 preguntas cerradas con la opción recomendada.
- `diseno.md`: fase 4 (D-006) panel por panel, con las rondas 0, A, B, B′, C y D, sus dependencias y criterios de terminado; §3.10 es la tabla de qué se enlaza desde Rodaje y qué se escribe propio.

Estado y trabajo abierto:

- `pendientes.md`: por arreglar (con prioridad), comportamientos diferidos, límites conocidos y la única lista de preguntas para Daniel.
- `pruebas-a-mano.md`: el recorrido que Daniel hace con el ratón, por los tres momentos del estudiante, con las capturas de la autoprueba que acompañan a cada punto.
- `../CHANGELOG.md`: lo que cambió, una entrada por tarea con su evidencia.

Referencia:

- `biblioteca.md`: formato de `catalogo.json` v2, `electrico.json` y cómo `CircuitAnalysis` los usa.
- `modelos.md`: los behaviors de los módulos (LED RGB, 7 segmentos, LDO, buck, lógica HC, optoacoplador, puente H, 555, op-amp), sus principios de sellado y sus simplificaciones.
- `validacion-ngspice.md`: la comparación del motor contra ngspice, con los equivalentes de fuentes B de LDO, buck y op-amp.
- `experimentos.md`: los cuatro experimentos de la fase 0 y las cifras de la fase 4: partida (§5: fps, pulsador, ediciones, arranque, peso), render fuera de pantalla (§6), miniaturas (§7), portada de arranque con el presupuesto (§8) y recorte del arranque (§9).
- `legal.md`: licencia del código y de la biblioteca, código compartido con Rodaje, datos personales y la lista de comprobación antes de publicar (`../LICENCIAS.md` lleva las dependencias).
- `guia/README.md`: la guía de usuario que abre Ayuda › Guía de usuario.
- `guia/atajos.md`: todos los atajos de teclado por grupo; lo genera `ShortcutGuide.ToMarkdown` desde el catálogo de la app (regenerar con `UNICOMP_ESCRIBIR_ATAJOS=1` y `ShortcutGuideTests`).

Histórico (no se actualiza):

- `revision-fases-0-3.md`: revisión independiente del 31-oct, hallazgo por hallazgo (arreglado, refutado o pendiente).
- `revision-raton-1-nov.md`: el primer repaso con ratón, que dio origen a la fase 4.
- `historico/investigacion.md`: la investigación previa (64 KB); solo para consultar, no se carga en sesión.

Fuera de `docs/`: `externo/rodaje` es Rodaje como submódulo superficial fijado a un commit (`.gitmodules`, `shallow = true`). Tras clonar hay que hacer `git submodule update --init --recursive --depth 1`: la recursión trae Sala dentro de Rodaje (`externo/rodaje/externo/sala`), de donde se enlaza el protocolo de módulos. La App y sus pruebas necesitan esos archivos para `Probar.bat` y `Unicomp.bat`.
