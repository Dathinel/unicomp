# Informe de A3 — 23 de noviembre de 2026

La corrección posterior de los ocho hallazgos de la revisión sobre `879672c`, sus pruebas y comandos actuales están en [informe-revision-a3.md](informe-revision-a3.md). Las cifras y comandos que siguen son el registro de la entrega anterior; en la corrección no se modifica `build/probar.ps1`.

Worktree: `D:\Proyectos\Programas de uso libre\Unicomp\.claude\worktrees\codex-uca3`. Rama: `codex/uca3`. Implementación preparada para la revisión y confirmación de Claude, sin commits, push, merge, rebase ni cambios de rama. El submódulo Rodaje sigue en `91096d7`, sin modificaciones; ya incluye el serializador y el esquema utilizados y no necesitó cambios de código.

## Entrega

1. Render fuera de línea en ticks exactos, con cámara por marcador, dispositivo D3D11 independiente y anillo de tres texturas de lectura. La cola trabaja en un hilo de prioridad baja y conserva una instantánea del montaje por trabajo. No arranca la simulación ni los micros para reproducir una toma.
2. PNG con alfa y reanudación por cuadros comprobados mediante SHA-256; MP4 H.264 y HEVC mediante Media Foundation con transformaciones de hardware habilitadas; GIF a 15 fps y hasta 640 píxeles. La cancelación conserva el destino anterior y limpia los temporales de vídeo. PNG conserva los cuadros terminados.
3. Cola persistente con estados, errores por trabajo, pausar/reanudar, avance, fps, tiempo restante y miniatura. Recoge los trabajos añadidos durante la ejecución. Los vídeos incompletos reinician; PNG salta los cuadros válidos y repara los dañados.
4. «Editar en Rodaje»: referencia real a `Rodaje.Core`, un MP4 de alta tasa por plano, rutas relativas, marcadores y títulos editables con estilo en la pista superior. El botón del resultado usa la asociación de Windows y abre la carpeta si no existe.
5. «Más formatos con Rodaje»: reutilización de su localizador, verificador de licencia y versión, catálogo, sondas y `FfmpegPipeSink` mediante `Rodaje.Media`. ProRes 4444 recibe alfa directa; AV1 recibe la conversión de formato apropiada. No se descarga ni se redistribuye FFmpeg.
6. Exportar, Cola de render y Trayectorias conectados al panel y a la paleta. Las trayectorias de Mecánica y del archivo se calculan desde las claves actuales, incluidos los retoques.
7. Escena exportada con las poses y la visibilidad, cables crecientes, estados grabados de LED, LED de placas, calor, partes móviles, pantallas y física; bandas propias, patas dobladas, marcas de protoboard y corriente en tiempo de animación. Los rótulos y avisos exportados siguen a su pieza y desaparecen al ocultarla. Las marcas de protoboard se comparten con el lienzo.
8. Documentación actualizada en el diseño, la guía de animación y el CHANGELOG. `build/probar.ps1` admite restauración previa y SDK explícito, usa `-m:2` y desactiva la reutilización de procesos de compilación.

## Validación

La restauración se hizo exclusivamente desde `.entorno\nuget`, con auditoría de NuGet desactivada. Se usaron `UNICOMP_ENTORNO` apuntando al enlace del worktree, `DOTNET_PROCESSOR_COUNT=2`, `TEMP` y `TMP` en `D:\tmp-integracion\codex-a3`, y los archivos del CLI en `dist\a3-cli`.

Comando de comprobación final, después de restaurar:

```powershell
build\probar.ps1 -SinRestaurar -Dotnet "$env:UNICOMP_ENTORNO\dotnet\dotnet.exe" -Filtro 'AnimationRender|FullyQualifiedName~AnimationRodaje|FullyQualifiedName~AnimationSessionTests|FullyQualifiedName~NoLooseColorsTest'
```

Resultado final: compilación correcta, **0 advertencias y 0 errores**; **47 pruebas aprobadas** (27 de Core y 20 de App), **0 fallidas y 0 omitidas**. La compilación tardó 3 min 16,96 s; las pruebas de Core, 2 s, y las de App, 40 s. El script terminó con código 0; su registro está en `dist/a3-final.log`.

La cobertura incluye:

- Estación generada desde su guía: muestra de **2 segundos, 60 cuadros a 1920 × 1080 y 30 fps**, exportada a PNG, MP4 y `.rodaje`; primer y último PNG distintos, medios relativos existentes, títulos y marcadores presentes, montaje original intacto. `ffprobe` comprueba los cuadros del MP4.
- MP4 independiente de 30 cuadros con tamaño y tasa comprobados por `ffprobe`; GIF decodificable con 15 cuadros y un segundo total de retardos.
- Anillo de GPU, alfa, cancelación y reutilización del renderizador; cola reabierta, orden de trabajos, incorporación durante la marcha, PNG dañado y conservación de archivos ajenos; cancelación real de MP4 sin perder el destino anterior.
- Proyecto abierto con `ProjectSerializer`, sin errores de `ModelValidator`, y comprobación de su estructura contra el esquema v13 de Rodaje. No se lanzó el editor.
- Sonda real: **H.264 y HEVC disponibles**. ProRes y AV1 quedan desactivados porque no se encontraron las DLL de FFmpeg LGPL de Rodaje. Se comprueban su configuración, alfa y rechazo de una ruta ausente; no se acredita codificación real de esos dos formatos en esta máquina.
- LED de placa apagado/encendido en imagen y repetición idéntica; pieza oculta sin rótulo residual; comandos del panel registrados y enrutados; reglas de paleta y regresiones de `AnimationSession`.

## Pruebas vistas fallar antes de corregir

| Prueba | Fallo observado | Corrección |
|---|---|---|
| `Timeline_exposes_export_queue_and_optional_explode_paths` | No existía `anim.render` en el panel | Botones, registro y enrutamiento de las tres acciones |
| `Jobs_added_while_rendering_run_in_the_same_pass` | Ejecutaba 1 trabajo en lugar de 2 | Selección continua de trabajos y finalización bajo el mismo cerrojo |
| `Rodaje_opens_shots_titles_and_markers_with_relative_media` y exportación de la estación | Rodaje rechazaba los títulos «sin estilo» | `TextStyle` válido en cada título |
| `Offline_scene_shows_the_recorded_board_LED` | Imágenes iguales con el LED apagado y encendido | Dibujo del estado grabado; prueba encuadrada sobre el LED para distinguirlo |
| `A_hidden_component_does_not_leave_its_reference_label_in_the_export` | La pieza oculta dejaba píxeles de su rótulo | Filtrado por instancias visibles y posición según la pose |
| `ElCodigoDeLasVistasNoCreaColoresSueltos` | La expresión regular confundía `leg.Colors.FirstOrDefault` con un color suelto | Acceso a la lista con el patrón existente del lienzo, sin relajar la prueba |

Evidencias: `dist/a3-resultados/a3-rojo.trx`, `a3-escena-rojo.trx`, `a3-detalles.trx`; registros `dist/a3-filtradas.log`, `a3-detalles.log`, `a3-paleta-rojo.log` y `a3-final.log`. Los errores iniciales de compilación no se contabilizan como pruebas ejecutadas.

## Alcance y pendientes

- No se ejecutaron la suite completa, la autoprueba, publicación AOT ni programas con interfaz, por el alcance del encargo. La interfaz está compilada y sus comandos comprobados; queda el recorrido visual y la apertura por asociación para la revisión autorizada de Claude.
- La prueba de estación usa 60 cuadros; no es una medición de la guía completa de 118,5 segundos ni del presupuesto de 900 cuadros. La selección efectiva del fabricante de hardware del codificador no se midió; sí se habilitan las transformaciones de hardware y se verifica que H.264/HEVC codifican.
- Falta una instalación local compatible para probar ProRes/AV1 de extremo a extremo. La ausencia se trata como una capacidad no disponible, sin impedir las salidas de Windows, PNG o GIF.
- Continúan los límites anteriores de animación: los cables no siguen a piezas desplazadas; material, opacidad y corte de sección todavía no se pintan; sombras, acumulación y desenfoque corresponden a A4. No se presenta A3 como un render final de A4.
- Claude revisa y confirma los cambios. No se hizo ninguna operación de integración de Git.

## Archivos de la entrega

El inventario incluye la implementación parcial que ya estaba en este worktree al retomar A3 y su cierre:

- Motor: `src/Unicomp.Core/Animation/{AnimationSession,AnimationRenderPlan,AnimationRodaje,AnimationTrails}.cs` y `src/Unicomp.Core/Unicomp.Core.csproj`.
- GPU y servicios: `src/Unicomp.App/Gpu/SceneRenderer.Offline.cs`; `src/Unicomp.App/Services/Animation/{AnimationEncoderAvailability,AnimationExporter,AnimationGifWriter,AnimationMp4Writer,AnimationPngSequence,AnimationRenderQueue,AnimationRenderResult,AnimationRenderScene,AnimationRenderScene.Details,AnimationRodajeFormats}.cs`.
- Interfaz: `src/Unicomp.App/Shell/{MainWindow.AnimationRender,MainWindow.Timeline,MainWindow.xaml}.cs`; `Services/Shortcuts/ShortcutCatalog.cs`; `Views/Canvas/{Assembly3DView.xaml,Assembly3DView.Mechanics}.cs`; `Views/Canvas/Logic/BoardScene.cs`; `Views/Timeline/TimelineView.xaml` y `TimelineView.xaml.cs`; `src/Unicomp.App/Unicomp.App.csproj`.
- Pruebas: `tests/Unicomp.App.Tests/AnimationRender{Gpu,Queue,RodajeFormats,Scene,Station,Ui}Tests.cs`, `AnimationRenderTests.cs` y su `.csproj`; `tests/Unicomp.Core.Tests/Animation/{AnimationRenderTests,AnimationRodajeTests}.cs`.
- Comprobación y documentación: `build/probar.ps1`, `CHANGELOG.md`, `docs/diseno-equipo-animacion-plataformas.md`, `docs/guia/animacion.md` y este informe. Registros y productos de compilación en las carpetas ignoradas del worktree.
