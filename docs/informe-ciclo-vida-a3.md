# Resultado de A3: ciclo de vida del trabajo

Base: `4c40906748c6977b9bc5cc5b8a30cc433db95115`, rama `codex/uca3`. Revisión atendida: `codex-ucreva3b-20261123-181234/final.txt`. Cambios preparados en el mismo worktree, sin commit, para revisión y confirmación de Claude.

## Correcciones

| Hallazgo medio | Comportamiento corregido | Prueba vista fallar antes |
|---|---|---|
| 1. Recuperación PNG acepta cuadros ausentes o dañados | Un diario sin movimientos ya no acredita una secuencia completa. La cola vuelve al exportador, que valida la identidad y los SHA-256 con `MissingFrames`, conserva los cuadros válidos y repara los ausentes o dañados antes de persistir `Completed`. | `Png_publication_recovery_repairs_missing_or_damaged_frames`, dos casos: faltaba el cuadro o conservaba bytes dañados aunque la cola decía terminado. |
| 2. Interrupción anterior al diario abandona vídeos temporales | Antes de crear la carpeta y codificar se persiste un recibo de propiedad independiente, junto al diario. Al abrir la cola, una carpeta con recibo y sin publicación pendiente se elimina; una publicación pendiente conserva sus archivos para recuperarse. La cancelación cooperativa también retira carpeta y recibo. | `Startup_cleans_a_video_interrupted_before_the_publication_journal`, cuatro formatos: la carpeta permanecía. `Encoding_has_durable_staging_ownership_before_the_first_frame`: faltaba el recibo durante el primer cuadro real. |
| 3. Pausa y cierre esperan a la persistencia o retirada | El control de cancelación y cierre tiene un cerrojo que no se usa para E/S. `Jobs` expone una copia del último estado persistido. `Shutdown` espera al trabajador, los callbacks y cualquier E/S en curso antes de soltar la propiedad de la cola; el llamador no espera. | `Pause_and_close_do_not_wait_for_snapshot_or_retirement_io`, cuatro combinaciones: la llamada seguía bloqueada al cumplirse el segundo de espera, con la E/S retenida dentro del cerrojo. |
| 4. Diario irrecuperable impide retirar el trabajo | Cada fila ofrece «Descartar». Se guarda `Discarding`, se eliminan los temporales acreditados, el diario y la instantánea, y se persiste la retirada. Un diario ilegible no impide usar el recibo independiente. Al arrancar se termina una retirada interrumpida. Se rechaza descartar un trabajo que aún está renderizando. | `Discard_removes_an_unrecoverable_job_and_only_its_owned_files`, dos casos: la retirada anterior conservaba el puesto con diario truncado o archivo preparado ausente. |

Los originales **2 (publicación y estado), 5 (pausa/cierre) y 8 (capacidad de la cola)** quedan cerrados en las rutas revisadas. La regresión PNG pasa por la cola y el exportador real, conserva la fecha del cuadro intacto y las notas del usuario. Las pruebas de retirada comprueban la reapertura y admisión de otro trabajo; se mantiene también la prueba anterior de 1.000 trabajos.

## Persistencia y recuperación

Se conserva el formato de cola y sus valores numéricos; se añade `Discarding` al final. El ciclo queda representado por los registros que ya gobiernan cada operación:

1. **Pendiente:** instantánea durable y entrada en `cola.json`.
2. **En curso:** `Rendering` persistido antes de exportar. Para vídeos y Rodaje, recibo `<id>.publication.json.staging` persistido antes de crear la carpeta exclusiva junto al destino.
3. **Publicando:** diario con movimientos y SHA-256 persistido antes de mover archivos; la recuperación continúa validando y repitiendo esos movimientos. PNG acredita sus cuadros mediante su registro específico, no mediante un diario vacío.
4. **Hecho:** `Completed` se persiste tras validar o exportar; luego se retira el diario. Si el cierre ocurre entre ambos pasos, el arranque limpia los restos de ese trabajo terminado.
5. **Descartando:** intención durable antes de borrar; se elimina la entrada solo después de limpiar. La retirada masiva utiliza el mismo procedimiento.

No se duplica «Publicando» en otro enum: el diario existente ya es la autoridad de esa fase. El recibo separado cubre la ventana anterior al diario y sigue disponible si este se corrompe. La selección del trabajo y la persistencia de `Rendering` están bajo el mismo cerrojo, evitando que «Descartar» retire una instantánea que acaba de tomar el trabajador. Durante el encolado, render y retirada, la copia que consulta la interfaz solo se actualiza después de guardar correctamente. Al abrir se interpretan como pausados los trabajos que quedaron en curso, como en la versión anterior.

La limpieza comprueba el nombre exclusivo, el directorio de destino y que la carpeta no haya sido sustituida por un enlace. Para trabajos anteriores se admite un diario válido como prueba de propiedad. Los resultados publicados, los PNG válidos y los archivos ajenos se conservan. Si no queda ningún registro fiable de propiedad —por ejemplo, un temporal abandonado por una versión antigua antes de escribir su diario— no se adivina su dueño ni se barre por prefijo.

## Evidencia ejecutada

Antes de corregir los cuatro fallos: **13 fallidas, 0 aprobadas, 0 omitidas**. Registro `dist/a3-lifecycle-red.log`, TRX `dist/a3-lifecycle/lifecycle-red.trx`. Para retener la E/S de forma determinista se añadió un escritor inyectable que por defecto sigue siendo `AtomicWrite`; el punto de entrada provisional de descarte delegaba en la retirada anterior. No se cambiaron todavía las rutas defectuosas en esa ejecución.

Primera comprobación tras corregirlos: **13 aprobadas, 0 fallidas, 0 omitidas**. Registro `dist/a3-lifecycle-green.log`, TRX `dist/a3-lifecycle/lifecycle-green.trx`.

La ampliación a 19 casos dejó **18 aprobadas y 1 fallida** (`dist/a3-lifecycle/lifecycle-boundaries.trx`): un recibo inválido también impedía descartar. Se corrigió para retirar los metadatos sin borrar la carpeta que no puede acreditarse. Las tres fronteras de retirada interrumpida, el rechazo del descarte activo y la ausencia de trabajos visibles cuando falla su persistencia ya pasaron en esa ejecución.

El primer filtro ampliado de App dejó **58 aprobadas y 5 fallidas**, por una carrera de finalización: se señalaba la tarea completada antes de soltar el cerrojo de E/S y el cierre diferido podía conservar `cola.lock` durante la limpieza de la prueba. Se corrigió la transferencia al cerrojo de control para soltar primero el de E/S y después señalar el final, sin admitir una nueva pasada entre ambos pasos. Evidencia: `dist/a3-lifecycle-completion-race.log` y `dist/a3-lifecycle/lifecycle-completion-race.trx`. No se cambiaron las expectativas de las pruebas anteriores.

El build previo a esa última corrección pasó con **0 advertencias y 0 errores**, en **3 min 41,02 s** (`dist/a3-lifecycle-build-before-completion.log`). El **build final de `Unicomp.slnx`** también terminó con **0 advertencias y 0 errores**, en **3 min 04,88 s**, con analizadores activados y `-warnaserror` (`dist/a3-lifecycle-build.log`).

**90 pruebas filtradas aprobadas, 0 fallidas y 0 omitidas**:

| Proyecto y filtro | Aprobadas | Fallidas | Omitidas | Evidencia |
|---|---:|---:|---:|---|
| App: animación y paleta | 63 | 0 | 0 | `dist/a3-lifecycle-app.log`, `dist/a3-lifecycle/lifecycle-app.trx` |
| Core: render, Rodaje y sesión de animación | 27 | 0 | 0 | `dist/a3-lifecycle-core.log`, `dist/a3-lifecycle/lifecycle-core.trx` |

Las 63 de App incluyen **19 casos nuevos** del ciclo de vida, además de las regresiones anteriores: 1.000 trabajos retirados, recuperación de Rodaje en cuatro fronteras, conservación de resultados previos, cancelación real de MP4/GIF y exportación de la estación a PNG/MP4/Rodaje. Pasan las pruebas que detectaron la carrera de finalización. No se amplió a la suite completa.

Comprobación final: `git diff --check` sin errores de formato; siete archivos de entrega, `build/probar.ps1` y fuentes de Rodaje intactos. La rama sigue en `codex/uca3`, HEAD `4c40906748c6977b9bc5cc5b8a30cc433db95115`, sin commits, push, merge, rebase ni cambio de rama. Las compilaciones y ejecuciones lanzadas terminaron; no se dejan procesos propios en segundo plano.

## Entorno y alcance

```powershell
$env:UNICOMP_ENTORNO = Join-Path $PWD '.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:TEMP = 'D:\tmp-integracion\codex-a3'
$env:TMP = $env:TEMP
$env:DOTNET_CLI_HOME = Join-Path $PWD 'dist/a3-cli'
$env:MSBUILDDISABLENODEREUSE = '1'
```

Sin restauración ni descargas, una compilación o ejecución de pruebas a la vez, `-m:2`, `-nr:false`, `UseSharedCompilation=false`. Las regresiones intermedias usan `BuildProjectReferences=false` después de compilar sus dependencias en la primera ejecución. Los analizadores permanecen activados.

Comandos finales, desde la raíz del worktree y con el entorno anterior:

```powershell
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" build Unicomp.slnx --no-restore -m:2 -nr:false -p:UseSharedCompilation=false -p:RunAnalyzers=true -warnaserror
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" test tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj --no-build --no-restore -m:2 -nr:false --filter 'FullyQualifiedName~AnimationRender|FullyQualifiedName~NoLooseColorsTest' --logger 'trx;LogFileName=lifecycle-app.trx' --results-directory dist/a3-lifecycle
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore -m:2 -nr:false --filter 'FullyQualifiedName~AnimationRender|FullyQualifiedName~AnimationRodaje|FullyQualifiedName~AnimationSessionTests' --logger 'trx;LogFileName=lifecycle-core.trx' --results-directory dist/a3-lifecycle
```

La recuperación se prueba con estados de disco que representan interrupciones y con errores/barreras de E/S; no se simula un corte eléctrico físico. GIF y PNG recorren exportaciones reales sin ventanas. Los casos de temporales MP4, GIF, ProRes y AV1 prueban la limpieza de sus estados de disco, no la codificación real de los cuatro formatos. No se ejecutan la suite completa, publicación Native AOT ni pruebas manuales de WinUI. `build/probar.ps1` permanece intacto. No se abre ninguna aplicación con interfaz.

## Archivos de la entrega

- `src/Unicomp.App/Services/Animation/AnimationPublication.cs`: recibo de propiedad, limpieza, descarte y rechazo de recuperación vacía como prueba de completitud.
- `src/Unicomp.App/Services/Animation/AnimationExporter.cs`: registra antes de codificar y conserva la validación PNG.
- `src/Unicomp.App/Services/Animation/AnimationRenderQueue.cs`: control separado de E/S, vista persistida, retirada recuperable y limpieza al abrir.
- `src/Unicomp.App/Shell/MainWindow.AnimationRender.cs`: «Descartar» por trabajo y estado de retirada pendiente.
- `tests/Unicomp.App.Tests/AnimationRenderLifecycleTests.cs`: regresiones y fronteras del ciclo de vida.
- `docs/diseno-equipo-animacion-plataformas.md`: resultado actualizado de A3.
- `docs/informe-ciclo-vida-a3.md`: este informe.
