# Unicomp

App ligera para estudiantes: circuitos y montajes electrónicos en 3D con los componentes exactos de la biblioteca de `D:\cosas uni\Modelado 3D`, cables con lógica de red, esquema, simulación en vivo, avisos, guías y lista de materiales. Windows, .NET 10, WinUI 3 + D3D11 por TerraFX, Native AOT.

**Estado (31-oct):** fase 2 terminada en código y fase 3 empezada, todo en `main`, 95 pruebas y 0 advertencias, AOT y autoprueba correctos, **nada probado con el ratón**.
Revisión independiente de las fases 0-3 hecha y arreglada (`docs/revision-fases-0-3.md`); lo abierto está en `docs/pendientes.md`.

**Reglas de código:** SDK local en `.entorno` (`build\dotnet-local.cmd`; en un worktree, `UNICOMP_ENTORNO` apunta al `.entorno` de `main`), identificadores en inglés y textos en español, `-warnaserror`, JSON solo con generador de fuente, sin reflexión (Native AOT), código propio (de Rodaje solo patrones de scripts), comentarios mínimos. Cada arreglo de lógica lleva su prueba que antes fallaba. Commit por tarea en español terminado en línea en blanco y `Co-Authored-By: Claude Fable 5.1 <noreply@anthropic.com>`. Nunca `git stash`. No correr dos `dotnet test` a la vez.

**Comandos:** `Probar.bat` (o `build\probar.ps1 [-Filtro texto]`) compila y corre las pruebas; `Unicomp.bat` publica AOT si cambió `src\` y abre la app (`-SoloPublicar`, `-SinPublicar`, `-Publicar`, `-Autoprueba`); `build\exportar-biblioteca.py` regenera `dist\biblioteca` (no se versiona: tras clonar hay que correrlo).

**Siguiente paso:** Daniel prueba con el ratón `docs/pruebas-a-mano.md` (lo más dudoso: clic/arrastre con 4 px de umbral, picking en cenital, `TextBox` del valor) y responde las preguntas de `docs/pendientes.md`; después se miden fps con 20 piezas y 30 cables (criterio de la fase 2) y sigue la fase 3 (micro guionado, osciloscopio).

**Dónde está cada cosa:** índice en `docs/README.md`; plan y fases en `docs/plan.md`; decisiones en `docs/decisiones.md` (D-001 modelo bilateral, D-002 stack, D-003 alimentación de módulos, D-004 pulsador, D-005 rieles partidos); inventario y cambios en `CHANGELOG.md`; formato de la biblioteca en `docs/biblioteca.md`; experimentos en `docs/experimentos.md`.

Reglas de la raíz (`..\CLAUDE.md`): ejecutable nativo en `dist\`, entorno en `.entorno\`, `LICENCIAS.md` y `docs/legal.md` antes de publicar. Repositorio `Dathinel/unicomp`, GPLv3, **no se sube a GitHub hasta que esté terminada y casi depurada** (Daniel, 31-oct): solo `.git` local, sin remoto.
