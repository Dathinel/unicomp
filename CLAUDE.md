# Unicomp

App ligera para estudiantes: armar circuitos y montajes electrónicos en 3D con componentes de modelo exacto (los de la biblioteca de `D:\cosas uni\Modelado 3D`), cables con lógica de conexión, referencias y cálculos en tiempo real. Estado: **fase 1 en marcha**. Plan por fases en `docs/plan.md`; experimentos en `docs/experimentos.md`.

**D-001 (arquitectura):** una sola fuente de verdad, el `Circuit` (componentes, pines, redes y cables lógicos); `Layout3D` y `Schematic` son dos vistas de él. Editar en cualquiera actualiza el Circuit y la otra vista rellena sola lo que le falta sin mover lo ya puesto (`Sync/CircuitViews`). Desde el 3D manda lo físico (protoboard + cables); desde el esquema manda el Circuit y el 3D lo realiza. Deshacer/rehacer por instantáneas de `montaje.json`.

**Hecho en `Unicomp.Core`** (rama `core-modelo`): catálogo (`ComponentDefinition` + `catalogo.json`), `Circuit`, `Breadboard` 830/400 + `NetBuilder`, `Layout3D` + `AutoPlace3D` + `WireRoute`, `Schematic` + `AutoLayoutSchematic`, `montaje.json`. 15 pruebas: protoboard 830 completa, LED+R+fuente, ida y vuelta esquema→3D→esquema, lab ESP32 30P + LED + 330 Ω. Siguiente: MNA (`Simulation/`) y avisos (`Warnings/`).

**Reglas de código:** .NET 10 con SDK local en `.entorno` (`build\dotnet-local.cmd`), identificadores en inglés y textos en español, `-warnaserror`, JSON solo con generador de fuente, sin reflexión (Native AOT). `Probar.bat` compila y corre las pruebas.

Reglas de la raíz (`..\CLAUDE.md`): ejecutable nativo en `dist\`, entorno en `.entorno\`, código propio, `LICENCIAS.md` y `docs/legal.md` antes de publicar. Repositorio: `Dathinel/unicomp`, de uso libre (GPLv3 como las demás apps), pero **no se sube a GitHub hasta que esté terminada y casi depurada** (Daniel, 31-oct); mientras tanto solo el `.git` local.
