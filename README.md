# Unicomp

App para estudiantes: arma circuitos y montajes electrónicos en 3D con componentes de modelo exacto, cables con lógica de conexión, avisos de errores típicos y cálculo en tiempo real. El circuito (componentes, pines, redes y cables) es la única fuente de verdad; el montaje 3D en protoboard y el esquema son dos vistas del mismo circuito, y editar en cualquiera actualiza la otra.

**Prerelease 0.1.0.** La aplicación y sus pruebas automatizadas están listas para evaluación; todavía falta completar el recorrido con el ratón de [`docs/pruebas-a-mano.md`](docs/pruebas-a-mano.md).

La suite tiene **5.127 pruebas** (3.948 de Core y 1.179 de App). El ejecutable Native AOT ocupa unos **55 MB**. En una medición 4K (3840 × 2160, 64 muestras), Unicomp renderizó y guardó el PNG en **4,1 s**, frente a **38,1 s** de Cycles; los detalles y condiciones están en [`docs/experimentos.md`](docs/experimentos.md).

## Compilar desde la fuente

Clona el repositorio con sus submódulos:

```powershell
git clone --recursive https://github.com/Dathinel/unicomp
```

Si ya tienes un clon, inicialízalos con `git submodule update --init --recursive --depth 1`. Después, `Probar.bat` prepara por sí solo el SDK y el entorno local en `.entorno\`.

Las DLL nativas no se guardan en Git. Sus scripts de compilación o descarga están en `build\compilar-occt.ps1`, `build\compilar-jolt.ps1`, `build\obtener-wasmtime.ps1` y `build\obtener-agx.ps1`. La biblioteca 3D tampoco está en Git: se incluye en `biblioteca\` del zip de la release, bajo CC BY 4.0, y se copia a `dist\biblioteca` para las pruebas que la usan.

## Cómo se compila y prueba

- `Probar.bat`: deja el SDK de .NET 10.0.403 en `.entorno\` la primera vez (copiado de Rodaje si está al lado, o descargado y verificado), compila sin advertencias y corre las pruebas.
- `build\dotnet-local.cmd <args>`: el `dotnet` del proyecto, sin tocar nada global.
- `Unicomp.bat`: publica la app con Native AOT en `dist\Unicomp` (solo si cambió `src\`) y la abre; `-SoloPublicar` para no abrirla.

Windows x64, .NET 10, Native AOT. Licencia GPL-3.0-only ([LICENSE](LICENSE)) con un permiso adicional de la sección 7 para enlazar con el Windows App SDK, el Windows SDK, WebView2 y el runtime de Visual C++ ([LICENSE-EXCEPTION](LICENSE-EXCEPTION)); esos componentes siguen bajo sus términos de Microsoft (carpeta `licenses` del publicado). Basado en el editor de video de código abierto de Dathinel / [Rodaje](https://github.com/Dathinel/rodaje). Aportes: [CONTRIBUTING.md](CONTRIBUTING.md).
