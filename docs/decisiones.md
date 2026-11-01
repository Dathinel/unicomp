# Decisiones

Una por número; no se borran, se marcan superadas.

## D-001 (31-oct): modelo bilateral con el `Circuit` como única fuente de verdad

- **Qué:** el `Circuit` (componentes con sus pines, redes y cables lógicos pin→pin) es el único dato de verdad. El 3D (`Layout3D`: posición y rotación en la protoboard, ruta de cada cable) y el esquema (`Schematic`: posición de cada símbolo y segmentos de cada cable) son dos vistas del mismo `Circuit`.
- **Cómo:** editar en cualquiera de las dos pasa por `Sync/CircuitViews`, que actualiza el `Circuit` y hace que la otra vista rellene sola lo que le falte (`AutoPlace3D`, `AutoLayoutSchematic`) sin mover lo que ya tenía. Desde el 3D manda lo físico: un cable lógico sin unión física (protoboard + cables) se quita. Desde el esquema manda el `Circuit` y el 3D lo realiza.
- **Por qué:** es lo que pidió Daniel (hacer un esquema y pasarlo a 3D, o montar en 3D y sacar el esquema) sin dos modelos que se desincronicen. Deshacer/rehacer sale gratis por instantáneas de `montaje.json`.
- **Coste:** cada edición nueva tiene que entrar por `CircuitViews`; una vista nunca escribe en la otra.

## D-002 (31-oct): stack confirmado por los experimentos de la fase 0

- **Interfaz y 3D:** WinUI 3 sin empaquetar + Direct3D 11 por TerraFX.Interop.Windows en un `SwapChainPanel`, Native AOT. Exe propio de ~4 MB; la carpeta pesa lo que el Windows App SDK (~60 MB). 0 advertencias de recorte ni de AOT con `CsWinRTAotWarningLevel` 2.
- **Modelos:** GLB exportado desde Blender por colección (`build/exportar-biblioteca.py`) con pines, anclas y pivotes en `extras`, y un lector GLB propio (`Geometry/GlbReader`, ~200 líneas, JSON con generador de fuente). Sin SharpGLTF ni reflexión.
- **Cálculo:** análisis nodal modificado propio (`Simulation/`): Newton-Raphson, LU densa con pivoteo, Euler hacia atrás o trapezoidal, modelos R/C/L, fuentes, diodo/LED, BJT, MOSFET nivel 1, relé, motor DC. Sin ngspice ni SpiceSharp.
- **Descartado:** Veldrid, Silk.NET, Stride, Evergine, Godot/Unity, WebView2 + three.js (razones en `plan.md`).
- **Pendiente de Daniel:** sacar `GpuDevice`/`CompositionSwapChain`/`ShaderCompiler` a un paquete `Rodaje.Gpu` compartido con Rodaje (regla de código compartido de la raíz). Mientras tanto la App lleva su copia mínima propia.

## D-003 (31-oct, provisional): rieles de la 830 continuos por defecto

- **Qué:** cada riel de alimentación es una sola red de punta a punta. `Breadboard.SplitRails` (init, por defecto `false`) parte los cuatro rieles por la mitad (entre los huecos 25 y 26 de la 830) en dos redes cada uno, como traen algunas protoboards.
- **Por qué:** la pregunta la trajo la revisión independiente (agy, 31-oct); la protoboard de la biblioteca es continua y es lo que ven los estudiantes de Daniel. Queda modelado para no tener que tocar `NetOf` cuando aparezca una partida.
- **Pendiente de Daniel:** si hace falta elegirlo por montaje (guardarlo en `montaje.json` y un conmutador en la app) o basta con el valor fijo. Hasta entonces no se guarda ni se elige.
