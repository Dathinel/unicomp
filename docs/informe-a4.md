# Informe de A4: Render final

10-dic-2026. Integración del squash de `codex/uca4` en el worktree `codex-a4main`, rama `codex/a4main`. Sin commits ni cambios de rama; Claude revisa y confirma.

## Entrega

- Ruta de Render final sobre `SceneRenderer.Offline.cs`, con 16, 32 o 64 muestras subpíxel deterministas. Color y promedio incremental en RGBA de 16 bits flotantes, en luz lineal y con cobertura premultiplicada. AgX y exposición se aplican después de acumular; la salida conserva el contrato BGRA premultiplicado de A3 y PNG escribe alfa directa.
- Sombras con mapa de profundidad de 1024 × 1024 ajustado a la cámara, PCF de nueve comparaciones y desplazamiento de la luz por muestra. El plano de sombra no participa como emisor de sombra y solo escribe la opacidad de la sombra recibida. El fondo puede ser transparente o mostrar el HDRI.
- Oclusión de contactos por reconstrucción de posiciones desde profundidad, ocho vecinos con orientación distinta por muestra y radio limitado en metros. No oscurece el fondo ni los rótulos sin profundidad.
- HDRI de estudio procedural, lineal y con valores superiores a uno; irradiancia difusa por nueve coeficientes SH, niveles especulares prefiltrados GGX y tabla BRDF integrada. Intensidad y rotación editables, sin descargas de imágenes.
- Vista previa independiente del instante actual, a 640 × 360 dentro de Exportar, sin archivos de salida ni cambios del editor. Miniatura progresiva y número de muestras durante la cola. Cancelación entre muestras; no se publica un cuadro parcial.
- Opciones persistidas en los trabajos y en la identidad de reanudación PNG. 4K disponible en el selector. El modo de A3 sigue disponible al dejar Render final desactivado.

## Frontera con X0

Se implementa en App por autorización expresa de Daniel para no esperar a X0. `FinalRenderSettings`, `FinalSampling`, `FinalAccumulation`, `Agx` y `HdriEnvironment`, en Core, no tienen tipos de WinUI ni de D3D11. Incluyen el muestreo, los pesos y la fórmula de acumulación, la transformación de tono con su fuente de shader, la radiancia procedural, SH, prefiltro y BRDF. No se introduce otra interfaz GPU antes de X0.

`SceneRenderer.Final.cs` contiene el borde D3D11: recursos, estados, pasadas y lectura. `Final.hlsl` no depende de WinUI. X0 podrá mover ese archivo y las pasadas junto al renderizador detrás de `IGpuDevice`/`ISurface`, reutilizando Core. Se reutiliza la entrada de subida de mallas de A3 en todas las geometrías para capturar la misma escena en la comparación externa.

## Integración con la biblioteca actual

Exportación y vista previa usan `LibrarySet.Load(AppDataPaths.LibraryLocations(request.Library))` y su catálogo, igual que main. Se elimina el cargador de la rama: `LibrarySet` ya acredita `ModelSha256`. Las pruebas usan `AnimationRenderLibrary.Directory` y `Load()` de main sobre `dist/paquetes/biblioteca`; `AnimationRenderPackageTests` cubre restauración, huellas y cambios de paquetes instalados y propios. Los registros del 23-nov se conservan como antecedentes, convertidos a UTF-8.

La identidad PNG conserva el catálogo y los archivos de paquetes de main, junto con el bloque `A4-v1` de opciones finales. Un cambio de exposición impide reanudar en la misma carpeta y conserva sus cuadros; se exporta a otra carpeta para obtener la nueva exposición. El observador de geometría se ejecuta solo en las pasadas de color finales; la captura comparativa se hace después de medir para conservar la compilación fría de shaders.

## Validación

La primera prueba se escribió antes del código del exportador y se vio fallar porque no existía la opción Render final: `evidencias-a4/rojo.log`. Las pruebas nuevas cubren secuencia subpíxel en perspectiva y ortográfica, promedio lineal y cobertura, AgX, energía HDR, SH, prefiltro, BRDF, validación de opciones, persistencia, alfa de GPU, exposición, rotación, cancelación y reutilización de recursos, sombra del plano y oclusión de contactos. También cubren la vista previa sin cambios del editor, acreditación de biblioteca y reanudación PNG con cambio de exposición.

La solución completa compila con `-warnaserror`: 0 advertencias y 0 errores (`evidencias-a4/integracion-build.log`). Con turno ligero, el filtro de animación excluyendo la medición da 86 pruebas App y 176 Core correctas; se omite la prueba de física de `SimulationTakeTests` porque no está Jolt (`evidencias-a4/integracion-pruebas.log`). La comprobación del observador verifica cero llamadas en el render habitual y una por muestra de color final, sin duplicados de la pasada de sombras.

La medición reproducible está en `FinalRenderMeasurementTests`: estación completa desde su guía, cámara encuadrada por la escena, 3840 × 2160 y 64 muestras; registra el adaptador real, compilación fría de shaders finales, cálculo y lecturas con vistas previas, y PNG por separado. No usa ventanas ni el SwapChainPanel.

**Bloqueo del 10-dic:** el turno exclusivo solicitado a las 14:03 siguió sin concederse hasta las 14:56, detrás de otros trabajos del PC. Se canceló la solicitud sin ejecutar el filtro completo ni la medición, conforme a la instrucción de parar ante un bloqueo. Los archivos `medicion.txt`, `cycles.txt`, `cycles-scene.json`, `estudio.hdr`, `progresiva.png` y `comparacion.png` siguen siendo evidencias históricas del 23-nov; no acreditan la biblioteca por paquetes. No está comprobado todavía el criterio de < 30 s con paquetes.

Para retomar, ejecutar con turno ligero `build/a4-validar-local.ps1` y con turno `medir` `build/a4-medir-local.ps1`. El segundo ejecuta el filtro completo pedido, luego la medición aislada en un proceso nuevo y Blender sin interfaz; genera una comparación de 1600 × 510 y comprueba que pesa menos de 1 MB. Después hay que completar las cifras nuevas en la sección A4 de `experimentos.md`. Los scripts usan el SDK del entorno indicado, dos procesadores, compilación sin servidor compartido y temporales y datos dentro del worktree.

## Comparación y límites

Blender 5.1 está instalado. `build/comparar-a4.py` reconstruye en Cycles las mallas, transformaciones, colores y cámara capturadas del mismo render, junto al HDRI procedural. Omite rótulos y pantallas texturizadas. Cycles usa su transporte físico y AgX oficial: la aproximación polinómica AgX de Unicomp y su BRDF no pretenden equivalencia píxel a píxel.

No se ejecuta la suite completa, la autoprueba con ventanas ni una publicación Native AOT. La interfaz se comprueba por compilación; queda el repaso con ratón para Claude/Daniel. Esta entrega cubre la fila A4 del encargo; las posibilidades de profundidad de campo y desenfoque de movimiento de la tabla de diseño no se implementan. Tampoco hay cascadas para escenas extensas, fondos sólidos/degradados configurables ni materiales metálicos y rugosidades por objeto: la rugosidad es uniforme. El mapa ajustado al encuadre y la oclusión en pantalla tienen las limitaciones de visibilidad propias de esas técnicas. No se añade trazado de rayos, refracción ni cáusticas.
