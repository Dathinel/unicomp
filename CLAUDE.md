# Unicomp

App para estudiantes: circuitos y montajes electrónicos en 3D con los componentes exactos de la biblioteca de `D:\cosas uni\Modelado 3D`, cables con lógica de red, esquema, simulación en vivo, avisos, guías y lista de materiales. Windows, .NET 10, WinUI 3 + D3D11 por TerraFX, Native AOT.

**Estado (1-nov):** fase 4 (acabado al nivel de Rodaje, D-006) con las rondas 0 y A unidas en `main` y verificadas (283 pruebas, 0 advertencias, AOT 11,4 MB / `dist\` 68,5 MB, autoprueba con capturas); el repaso con ratón del 1-nov (`docs/revision-raton-1-nov.md`) quedó arreglado. Lo abierto está en `docs/pendientes.md`.

**Reglas de código:** SDK local en `.entorno` (`build\dotnet-local.cmd`; en un worktree, `UNICOMP_ENTORNO` apunta al `.entorno` de `main`), identificadores en inglés y textos en español, `-warnaserror`, JSON solo con generador de fuente, sin reflexión (Native AOT), código propio (nada se copia a mano de Rodaje: desde la fase 4 lo compartido se enlaza desde el submódulo `externo/rodaje` con `Compile/Page Include … Link` y lo que no sea autónomo se escribe propio con el mismo patrón; provisional hasta la pregunta 3 de `diseno.md` §6), comentarios mínimos. Cada arreglo de lógica lleva su prueba que antes fallaba. Commit por tarea en español terminado en línea en blanco y `Co-Authored-By: Claude Fable 5.1 <noreply@anthropic.com>`. Nunca `git stash`. No correr dos `dotnet test` a la vez. Un worktree con el submódulo inicializado no se quita con `git worktree remove`: se borra la carpeta a mano (sin cambios pendientes) y `git worktree prune`. La autoprueba y `-Medir` usan `UNICOMP_DATOS=dist\autoprueba-datos`, nunca los ajustes reales.

**Comandos:** `Probar.bat` (o `build\probar.ps1 [-Filtro texto]`) compila y corre las pruebas; `Unicomp.bat` publica AOT si cambió `src\` y abre la app (`-SoloPublicar`, `-SinPublicar`, `-Publicar`, `-Autoprueba`); `build\exportar-biblioteca.py` regenera `dist\biblioteca` (no se versiona: tras clonar hay que correrlo); tras clonar también `git submodule update --init --depth 1`, que trae `externo/rodaje` (Rodaje fijado a un commit; `Probar.bat` y `Unicomp.bat` no lo necesitan).

**Siguiente paso:** revisión de bloque de las rondas 0 y A con la Cuadrilla (lectura) y ronda B de `docs/diseno.md` §5 (B1 catálogo → B7 temas); antes de C1, `NearestHole` en O(1) (`docs/pendientes.md`). Preguntas para Daniel en `diseno.md` §6.

**Dónde está cada cosa:** índice en `docs/README.md`; plan en `docs/plan.md`; decisiones D-001..D-006 en `docs/decisiones.md`; diseño de la fase 4 en `docs/diseno.md`; cambios en `CHANGELOG.md`; biblioteca en `docs/biblioteca.md`; cifras en `docs/experimentos.md`.

Reglas de la raíz (`..\CLAUDE.md`): ejecutable nativo en `dist\`, entorno en `.entorno\`, `LICENCIAS.md` y `docs/legal.md` antes de publicar. Repositorio `Dathinel/unicomp`, GPLv3, **no se sube a GitHub hasta que esté terminada y casi depurada** (Daniel, 31-oct): solo `.git` local, sin remoto.
