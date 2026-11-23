# Corrección de la revisión de A3 — 23 de noviembre de 2026

Base: `879672ceac668f827f0d87f1e509ae5e508fa1be`, rama `codex/uca3`. Cambios preparados en el mismo worktree para revisión y confirmación de Claude. No se modificó `build/probar.ps1` ni el submódulo Rodaje.

## Entrega

1. **Fallos aislados por trabajo.** La cola registra como `Failed` los errores de datos, JSON y CAD y sigue con el siguiente trabajo. Una nueva reanudación no vuelve a intentar automáticamente una instantánea dañada. Los fallos de publicación que conservan un diario sí se pueden reconciliar.
2. **Publicación recuperable.** Vídeos, GIF y proyectos Rodaje se preparan en una carpeta exclusiva junto al destino. Antes de publicar se vacían los archivos al disco y se guarda un diario con las rutas y huellas SHA-256. La recuperación valida la estructura, la salida del trabajo y la propiedad de la carpeta temporal, comprueba y completa cada movimiento, confirma el diario y persiste `Completed` antes de retirarlo. Rodaje incluye `video/` y el `.rodaje` en la misma operación recuperable. PNG mantiene su registro por cuadros y añade la confirmación de finalización. Esto cubre cierres entre movimientos y entre publicación y estado; no se afirma una transacción física entre archivos ante un fallo del dispositivo de almacenamiento.
3. **Recursos D3D11.** El constructor libera las trayectorias ya subidas si falla otra. La carga de assets libera las mallas parciales si falla cuerpo o rotor. `SceneRenderer.Upload` también libera el búfer de vértices si falla el de índices.
4. **Encolado asíncrono.** La interfaz captura la instantánea con `UnicompFile.Prepare`; la compresión, copia y persistencia se ejecutan en `EnqueueAsync`. El aviso de trabajo guardado llega al terminar esa tarea.
5. **Pausa y cierre.** `CancelAsync` evita ejecutar la limpieza de FFmpeg desde el clic. `Dispose` solicita cancelación y devuelve el control; `Shutdown` conserva el bloqueo y libera los recursos después del trabajador y sus callbacks. El token llega a la preparación de escenas, la espera del análisis y la regeneración CAD. Una llamada nativa que no coopere no puede interrumpirse desde C#, pero ya no retiene el cierre de la ventana.
6. **Temporales propios.** Cada exportación de vídeo usa una carpeta aleatoria reservada mediante `CreateNew`. Las escrituras atómicas PNG/JSON usan temporales aleatorios creados exclusivamente y solo los eliminan si los adquirieron. Los bloqueos de salida también usan creación exclusiva, conservando cualquier archivo que ya ocupe su nombre.
7. **Avisos estables.** La escena espera el análisis de la sesión aislada y fija los iconos estáticos antes de dibujar. Cada cuadro incorpora además los avisos de la toma grabada, usando una sobrecarga compartida de `EditorSession.WarningIcons` que recibe la lista concreta. El análisis asíncrono posterior no cambia los iconos estáticos del render.
8. **Retirada del historial.** El diálogo permite retirar terminados y fallidos. Primero se persiste la retirada, luego se eliminan sus instantáneas; al abrir se limpian las instantáneas con identificador de trabajo que quedaron huérfanas por una interrupción. Los resultados exportados permanecen. Los fallidos con publicación pendiente se conservan para recuperarlos.

La tabla por hallazgo también está en «Resultado de A3» de `docs/diseno-equipo-animacion-plataformas.md`.

## Pruebas vistas fallar

La primera ejecución válida terminó con **10 casos fallidos, 0 aprobados y 0 omitidos**, antes de aplicar las correcciones a sus rutas. Registro: `dist/a3-revision-red.log`; resultados: `dist/a3-revision/revision-red.trx`. Un error inicial del analizador en el propio test se corrigió antes de esa ejecución y no se cuenta como prueba fallida.

| Hallazgo | Prueba inicial | Fallo observado |
|---|---|---|
| 1 | `Damaged_job_is_failed_and_does_not_block_next_job`, dos casos | Escapan `InvalidDataException` y `JsonException` |
| 2 | `Published_job_is_reconciled_without_exporting_again` | Intenta exportar otra vez; queda `Failed` en vez de `Completed` |
| 3 | `Partial_scene_construction_has_an_exception_cleanup_boundary` | No existe protección de excepciones en la escena |
| 4 | `Ui_captures_then_enqueues_the_prepared_snapshot_asynchronously` | La interfaz llama a `Save` sin preparar ni encolar asíncronamente |
| 5 | `Pause_does_not_wait_for_cancellation_callbacks` y `Close_does_not_wait_for_an_uncooperative_renderer` | Pausa y cierre siguen bloqueados mientras las barreras retienen callback/trabajador |
| 6 | `Atomic_write_preserves_an_unrelated_tmp_file` | Desaparece el archivo ajeno `.tmp` |
| 7 | `Offline_scene_waits_for_analysis_and_freezes_warning_icons` | No espera el análisis y consulta avisos vivos en el dibujo |
| 8 | `Queue_exposes_retirement_of_terminal_jobs_in_the_dialog` | No existe retirada de trabajos en cola ni diálogo |

Las comprobaciones iniciales de 3, 4, 7 y 8 son estructurales sobre los fuentes. Se complementaron con pruebas ejecutables de subida GPU parcial, escritor de instantánea bloqueado, análisis retenido y ciclo de 1.000 trabajos. La recuperación de Rodaje se ejercita con estados de disco que representan cuatro interrupciones; no mata un proceso de escritorio ni abre Rodaje. La cancelación de MP4/GIF sí recorre el exportador real.

Durante la validación se corrigieron dos supuestos de las pruebas nuevas: se eligió `Servo_SG90`, que sí tiene la parte móvil necesaria para llegar a la tercera subida, y se aceptó `TaskCanceledException` como subclase de `OperationCanceledException`. Se añadió el caso `KernelException` y una comprobación de cancelación de `PartSession.Regenerate`. Dos pruebas adicionales de diario vacío y carpeta ajena se vieron fallar antes de endurecer la recuperación (`dist/a3-revision/journal-red.trx`, 2 fallidas). Esa comprobación intermedia usó `RunAnalyzers=false` para ejecutar los dos casos; el build final vuelve a activar los analizadores y `-warnaserror`.

`Recorded_warning_icons_remain_visible_with_frozen_static_analysis` se vio fallar con imágenes idénticas al activar y desactivar un aviso grabado (`dist/a3-revision/warnings-red.trx`). Se corrigió la congelación para mantener separados los iconos estáticos y los avisos de cada cuadro de la toma. La prueba exige una imagen diferente con el aviso y repetición idéntica del mismo cuadro.

## Validación final

Build final de `Unicomp.slnx` correcto con analizadores activados y `-warnaserror`: **0 advertencias, 0 errores**, en **5 min 59,73 s**. Registro: `dist/a3-revision-build.log`.

**71 pruebas filtradas aprobadas, 0 fallidas y 0 omitidas**:

| Proyecto | Aprobadas | Fallidas | Omitidas | Evidencia |
|---|---:|---:|---:|---|
| App: render, revisión de A3 y paleta | 44 | 0 | 0 | `dist/a3-revision-app.log`, `dist/a3-revision/revision-app.trx` |
| Core: render, Rodaje y sesión de animación | 27 | 0 | 0 | `dist/a3-revision-core.log`, `dist/a3-revision/revision-core.trx` |

Las 44 de App incluyen los tres errores por trabajo (datos, JSON y CAD), cuatro estados de interrupción de Rodaje, publicación ya terminada, validación del diario, liberación de búferes D3D11, instantánea fuera del hilo llamador, pausa/cierre, avisos grabados repetibles, 1.000 trabajos retirados y exportaciones reales PNG/MP4/Rodaje y cancelación de MP4/GIF. La comprobación de `PartSession` confirma también el rechazo de una regeneración ya cancelada.

Se conserva `codex/uca3` en `879672c`, con los cambios sin commit. `git diff --check` no informa errores. `build/probar.ps1` y el submódulo Rodaje no tienen cambios de fuentes.

Entorno utilizado:

```powershell
$env:UNICOMP_ENTORNO = Join-Path $PWD '.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:TEMP = 'D:\tmp-integracion\codex-a3'
$env:TMP = $env:TEMP
$env:DOTNET_CLI_HOME = Join-Path $PWD 'dist/a3-cli'
$env:MSBUILDDISABLENODEREUSE = '1'
```

Sin restauración ni descargas. Una sola compilación o ejecución de pruebas a la vez, `-m:2`, `-nr:false` y `UseSharedCompilation=false`.

Comandos finales desde la raíz del worktree:

```powershell
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" build Unicomp.slnx --no-restore -m:2 -nr:false -p:UseSharedCompilation=false -p:RunAnalyzers=true -warnaserror
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" test tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj --no-build --no-restore -m:2 -nr:false --filter 'FullyQualifiedName~AnimationRender|FullyQualifiedName~NoLooseColorsTest' --logger 'trx;LogFileName=revision-app.trx' --results-directory dist/a3-revision
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore -m:2 -nr:false --filter 'FullyQualifiedName~AnimationRender|FullyQualifiedName~AnimationRodaje|FullyQualifiedName~AnimationSessionTests' --logger 'trx;LogFileName=revision-core.trx' --results-directory dist/a3-revision
```

## Límites

No se ejecutan la suite completa, publicación Native AOT, pruebas con ventanas ni apertura por asociación. La prueba de pausa usa un callback bloqueado equivalente al contrato de cancelación; no acredita una codificación ProRes/AV1 real. La recuperación se prueba frente a estados interrumpidos de archivos, no frente a un corte eléctrico. Claude revisa y confirma; no se hacen operaciones de integración de Git.

## Archivos modificados

- `src/Unicomp.App/Services/Animation/AnimationRenderQueue.cs`: aislamiento de fallos, persistencia, recuperación, cancelación, encolado y retirada.
- `src/Unicomp.App/Services/Animation/AnimationPublication.cs`: diario y reconciliación; archivo nuevo.
- `src/Unicomp.App/Services/Animation/AnimationExporter.cs`: preparación de salidas y publicación a través del diario.
- `src/Unicomp.App/Services/Animation/AnimationPngSequence.cs`: temporales y bloqueos exclusivos.
- `src/Unicomp.App/Services/Animation/AnimationRenderScene.cs` y `AnimationRenderScene.Details.cs`: vida de recursos, cancelación y avisos fijos.
- `src/Unicomp.App/Gpu/SceneRenderer.cs`: liberación de una subida de búferes incompleta.
- `src/Unicomp.App/Shell/MainWindow.AnimationRender.cs`: encolado asíncrono y botón de retirada.
- `src/Unicomp.Core/Cad/Part/PartSession.cs`: propagación del token de cancelación.
- `src/Unicomp.Core/Editor/EditorSession.cs`: conversión compartida de una lista concreta de avisos a iconos.
- `tests/Unicomp.App.Tests/AnimationRenderRevisionTests.cs`: regresiones de esta revisión; archivo nuevo.
- `tests/Unicomp.App.Tests/AnimationRenderStationTests.cs`: cancelación real de GIF/MP4 con archivos ajenos.
- `docs/diseno-equipo-animacion-plataformas.md`, `docs/informe-a3.md` y este informe: tabla, referencia y evidencias.

Los registros y productos de compilación quedan en rutas ignoradas del worktree; las pruebas usan el TEMP indicado en el encargo.
