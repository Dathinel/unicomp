# Unicomp

App para estudiantes: arma circuitos y montajes electrónicos en 3D con componentes de modelo exacto, cables con lógica de conexión, avisos de errores típicos y cálculo en tiempo real. El circuito (componentes, pines, redes y cables) es la única fuente de verdad; el montaje 3D en protoboard y el esquema son dos vistas del mismo circuito, y editar en cualquiera actualiza la otra.

Estado (11-nov-2026): fases 0 a 3 hechas y fase 4 (acabado al nivel de Rodaje: catálogo con miniaturas, inspector, guía paso a paso, avisos explicados, banco con multímetro y osciloscopio, informe HTML) con todas sus rondas en `main`: 792 pruebas, 0 advertencias, exe AOT de 14,2 MB. Falta el recorrido con el ratón (`docs/pruebas-a-mano.md`). Plan en `docs/plan.md`, pendientes en `docs/pendientes.md`, índice en `docs/README.md`.

## Cómo se compila y prueba

- `Probar.bat`: deja el SDK de .NET 10.0.401 en `.entorno\` la primera vez (copiado de Rodaje si está al lado, o descargado y verificado), compila sin advertencias y corre las pruebas.
- `build\dotnet-local.cmd <args>`: el `dotnet` del proyecto, sin tocar nada global.
- `Unicomp.bat`: publica la app con Native AOT en `dist\Unicomp` (solo si cambió `src\`) y la abre; `-SoloPublicar` para no abrirla.

Windows x64, .NET 10, Native AOT. Licencia GPLv3.
