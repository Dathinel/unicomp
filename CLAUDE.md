# Unicomp

App ligera para estudiantes: armar circuitos y montajes electrónicos en 3D con componentes de modelo exacto (los de la biblioteca de `D:\cosas uni\Modelado 3D`), cables con lógica de conexión, referencias y cálculos en tiempo real. Estado: **fase 1 cerrada en código, fase 2 empezada** (visor que carga la biblioteca). Plan en `docs/plan.md`, decisiones en `docs/decisiones.md` (D-001 modelo bilateral, D-002 stack), experimentos en `docs/experimentos.md`, formato de la biblioteca en `docs/biblioteca.md`.

**Hecho (31-oct, todo en `main`):**
- `Unicomp.Core`: catálogo (`ComponentDefinition` con geometría, valor, límites, papel de cada pin y huella: un solo formato, `docs/biblioteca.md`), `Sync/CircuitAnalysis` (del `Circuit` a `WarningRules` y a `Simulator`), `Circuit` + `EditHistory`, `Breadboard` 830/400 + `NetBuilder`, `Layout3D` + `AutoPlace3D` + `WireRoute`, `Schematic` + `AutoLayoutSchematic`, `Sync/CircuitViews` (D-001), `montaje.json`, `Simulation/` (MNA propio: R/C/L, fuentes, diodo/LED, BJT, MOSFET, relé, motor, sondas), `Warnings/WarningRules` (9 avisos en español), `Geometry/GlbReader` + `TriangleMesh` + `OrbitCamera`.
- `build/exportar-biblioteca.py`: 131 componentes a `dist/biblioteca/<categoria>/<Id>.glb` + `catalogo.json` (16,5 MB, 9 s), fundiendo el modelo eléctrico a mano de `build/electrico.json` (78 con modelo, 53 «sin modelo eléctrico», solo se dibujan). `dist/` no se versiona: tras clonar hay que correrlo.
- `Unicomp.App` (WinUI 3 + D3D11 por TerraFX, Native AOT): lista el catálogo a la izquierda, al hacer clic carga el GLB y lo dibuja (color base por material, sin texturas) con cámara orbital. Publicado: exe 5,5 MB, carpeta 62,5 MB, 0 advertencias.
- 48 pruebas, 0 advertencias con `-warnaserror`.

**Cómo se compila y prueba:** `Probar.bat` (o `build\probar.ps1`) compila la solución y corre las pruebas; `Unicomp.bat` publica AOT si cambió `src\` y abre la app (`-SoloPublicar`, `-SinPublicar`, `-Publicar`). SDK local en `.entorno` (`build\preparar-entorno.ps1` lo copia de Rodaje si tiene la misma versión).

**Siguiente paso:** Daniel prueba con el ratón lo de `docs/pruebas-a-mano.md` (la app no se ha abierto nunca). Después: protoboard en el visor con colocación y cables (la huella del catálogo ya sale del exportador), avisos en vivo desde `CircuitAnalysis`.

**Pendientes conocidos:** `GlbReader` ignora texturas e imágenes; rotación en `Place3D` no gira la huella; cada riel de la 830 es una sola red; `AutoLayoutSchematic` no evita cruces; en astables con BJT Newton no converge en algunos subpasos (se acepta); `dist/Unicomp` arrastra DLL del Windows App SDK sin usar; `Rodaje.Gpu` compartido espera la aprobación de Daniel.

**Reglas de código:** .NET 10 con SDK local en `.entorno` (`build\dotnet-local.cmd`), identificadores en inglés y textos en español, `-warnaserror`, JSON solo con generador de fuente, sin reflexión (Native AOT), código propio (de Rodaje solo patrones de scripts). Commit por tarea en español terminado en `Co-Authored-By: Claude Fable 5.1 <noreply@anthropic.com>`. Nunca `git stash`.

Reglas de la raíz (`..\CLAUDE.md`): ejecutable nativo en `dist\`, entorno en `.entorno\`, código propio, `LICENCIAS.md` y `docs/legal.md` antes de publicar. Repositorio: `Dathinel/unicomp`, de uso libre (GPLv3 como las demás apps), pero **no se sube a GitHub hasta que esté terminada y casi depurada** (Daniel, 31-oct); mientras tanto solo el `.git` local, sin remoto.
