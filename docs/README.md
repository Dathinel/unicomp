# docs/

- `plan.md`: qué es Unicomp, stack (confirmado por D-002) y fases con sus criterios de terminado.
- `diseno.md`: fase 4 (D-006), panel por panel, con las rondas 0, A, B, C y D, sus dependencias y criterios de terminado, y las preguntas abiertas para Daniel.
- `decisiones.md`: D-001 modelo bilateral, D-002 stack, D-003 alimentación de módulos, D-004 pares del pulsador, D-005 rieles partidos (provisional), D-006 acabado al nivel de Rodaje.
- `experimentos.md`: los cuatro experimentos de la fase 0, las cifras de partida de la fase 4 (§5: fps, pulsador, ediciones, arranque, peso) y el render fuera de pantalla (§6: ms por render a 64×64 y 1080p).
- `biblioteca.md`: formato de `catalogo.json` v2, `electrico.json` y cómo `CircuitAnalysis` los usa.
- `modelos.md`: los behaviors de los módulos (LED RGB, 7 segmentos, LDO, buck, lógica HC, optoacoplador, puente H, 555, op-amp), sus principios de sellado y sus simplificaciones.
- `validacion-ngspice.md`: la comparación del motor contra ngspice, con los equivalentes de fuentes B de LDO, buck y op-amp.
- `pendientes.md`: límites conocidos y hallazgos de revisión sin arreglar.
- `pruebas-a-mano.md`: lo que Daniel prueba con el ratón.
- `guia/atajos.md`: todos los atajos de teclado por grupo; lo genera `ShortcutGuide.ToMarkdown` desde el catálogo de la app (regenerar con `UNICOMP_ESCRIBIR_ATAJOS=1` y `ShortcutGuideTests`).
- `revision-fases-0-3.md`: revisión independiente del 31-oct, hallazgo por hallazgo (arreglado, refutado o pendiente).
- `historico/investigacion.md`: la investigación previa (64 KB); solo para consultar, no se carga en sesión.

Fuera de `docs/`: `externo/rodaje` es Rodaje como submódulo superficial fijado a un commit (`.gitmodules`, `shallow = true`). Tras clonar hay que hacer `git submodule update --init --depth 1`; `Probar.bat` y `Unicomp.bat` no lo necesitan. Qué se enlaza desde él y qué se escribe propio: `diseno.md` §3.10.
