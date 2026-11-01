# Unicomp

App ligera para estudiantes: arma circuitos y montajes electrónicos en 3D con componentes de modelo exacto, cables con lógica de conexión, avisos de errores típicos y cálculo en tiempo real. El circuito (componentes, pines, redes y cables) es la única fuente de verdad; el montaje 3D en protoboard y el esquema son dos vistas del mismo circuito, y editar en cualquiera actualiza la otra.

Estado: cimientos (0.1.0). Plan por fases en `docs/plan.md`, experimentos en `docs/experimentos.md`.

## Cómo se compila y prueba

- `Probar.bat`: deja el SDK de .NET 10.0.401 en `.entorno\` la primera vez (copiado de Rodaje si está al lado, o descargado y verificado), compila sin advertencias y corre las pruebas.
- `build\dotnet-local.cmd <args>`: el `dotnet` del proyecto, sin tocar nada global.
- `Unicomp.bat`: publica la app con Native AOT en `dist\Unicomp` (solo si cambió `src\`) y la abre; `-SoloPublicar` para no abrirla.

Windows x64, .NET 10, Native AOT. Licencia GPLv3.
