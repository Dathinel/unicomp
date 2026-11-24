# Resultado de A3: limpieza pendiente y recuperación

Base: `c57c9b173f11e39352433e5ec93c002056bd0435`, rama `codex/uca3`. Revisión atendida: `codex-ucreva3c-20261123-184331/final.txt`. Cambios en el mismo worktree, sin commit, para revisión y confirmación de Claude.

| Hallazgo medio | Corrección | Prueba vista fallar antes |
|---|---|---|
| 1. Recuperación y persistencia de arranque en la interfaz | `OpenAsync` ejecuta la construcción y recuperación en el pool; el constructor es privado. Los tres accesos de la ventana esperan la misma apertura y liberan la cola si la ventana se cerró mientras esperaba. Retirada y descarte siguen ejecutándose con `Task.Run`; el render conserva su trabajador. | `Opening_returns_control_while_startup_retirement_is_blocked`: con la escritura retenida, la llamada no devolvía el control. Ahora devuelve una tarea incompleta y la escritura ocurre en otro hilo. |
| 2. Destino ausente borra la prueba de propiedad | La ausencia del temporal se acredita consultando su directorio padre. Si el destino no está disponible o no puede consultarse, se conservan el recibo y la instantánea. Se reintenta al abrir y antes de renderizar. | `Unavailable_destination_keeps_ownership_until_it_returns`: se perdía el recibo cuando faltaba el destino. Ahora sobrevive y, al restaurar el destino y abrir de nuevo, se limpia únicamente el temporal propio. |
| 3. Error transitorio convierte el trabajo en fallo terminal | `CleanupPending` se persiste separado del estado del trabajo y se muestra como «pendiente de limpiar». Los errores de E/S de limpieza no convierten trabajos recuperables en `Failed`. Se reintenta al reanudar o abrir; los terminados conservan `Completed` y las retiradas incompletas conservan `Discarding`. | `Transient_cleanup_failure_can_resume_without_losing_the_snapshot`, dos casos: archivo retenido y posterior reanudación en la misma sesión o después de reabrir. Antes ambos quedaban en `Failed`; ahora conservan la instantánea y se exportan una vez liberado el archivo. |

## Comportamiento y compatibilidad

El nuevo booleano es opcional, con valor predeterminado `false`; no cambian los valores numéricos del enum ni se sustituye el recibo o el diario como prueba de propiedad. Se guarda la indicación pendiente al fallar la limpieza y se borra al completarla. Durante un reintento se conserva esa indicación hasta conocer su resultado.

Una publicación confirmada con limpieza pendiente puede retirar sus temporales al abrir, conservando el diario para que la reanudación valide los hashes antes de marcar el trabajo terminado. No se vuelve a codificar el vídeo publicado. Un diario de publicación todavía necesario conserva sus archivos preparados.

El descarte persiste primero `Discarding`. Si un borrado falla, conserva la entrada pendiente y continúa con las demás retiradas; una apertura posterior termina la operación. Las instantáneas huérfanas bloqueadas también se vuelven a intentar: se elimina su diario antes que la instantánea, para conservar esta como registro del trabajo pendiente si falla aquel borrado.

La confirmación de `Completed`, la retirada del diario y la anotación de un posible error de borrado se hacen bajo el mismo cerrojo del trabajador. Así, «Descartar» no puede retirar la entrada entre esos pasos. La captura de la instantánea y sus opciones se completa antes de esperar la apertura de la cola.

Se mantienen las comprobaciones de propiedad, destino y enlaces. Un recibo inválido sigue siendo un error de datos; descartarlo no autoriza borrar la carpeta ajena que señale. No se borran resultados publicados ni archivos de usuario.

## Evidencia ejecutada

- **Antes de corregir:** 4 fallidas, 0 aprobadas y 0 omitidas. Para probar la nueva entrada se añadió primero una fachada `OpenAsync` que llamaba al constructor síncrono con `Task.FromResult`, sin corregir todavía las rutas defectuosas. Registro: `dist/a3-cleanup-red.log`; TRX: `dist/a3-cleanup/cleanup-red.trx`.
- **Primera ejecución corregida:** 8 aprobadas, 0 fallidas y 0 omitidas. Registro: `dist/a3-cleanup-green.log`; TRX: `dist/a3-cleanup/cleanup-green.trx`.
- **Build final de la solución:** 0 advertencias y 0 errores, con analizadores y `-warnaserror`. Registro: `dist/a3-cleanup-build-final.log`. La primera compilación completa también pasó; se repitió después del ajuste de confirmación y su prueba.
- **Filtro final App:** 74 aprobadas, 0 fallidas y 0 omitidas; incluye las 11 pruebas nuevas de limpieza. Registro: `dist/a3-cleanup-app.log`; TRX: `dist/a3-cleanup/cleanup-app.trx`.
- **Filtro final Core:** 27 aprobadas, 0 fallidas y 0 omitidas. Registro: `dist/a3-cleanup-core.log`; TRX: `dist/a3-cleanup/cleanup-core.trx`.
- **Total final:** 101 pruebas filtradas aprobadas, sin fallos ni omisiones. `git diff --check` termina sin incidencias.

La clase nueva cubre también trabajos ya terminados con un archivo bloqueado, descarte con destino ausente, publicación confirmada con reintento inmediato o tras reabrir, ausencia real del temporal en un destino accesible, repetición idempotente, limpieza de metadatos huérfanos bloqueados y confirmación del resultado cuando el diario no puede borrarse. Las pruebas anteriores se adaptaron a la apertura asíncrona y a la retirada que ahora conserva pendientes en lugar de propagar el error transitorio de borrado.

## Entorno y comandos

```powershell
$env:UNICOMP_ENTORNO = Join-Path $PWD '.entorno'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:TEMP = 'D:\tmp-integracion\codex-a3'
$env:TMP = $env:TEMP
$env:DOTNET_CLI_HOME = Join-Path $PWD 'dist/a3-cli'
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" build Unicomp.slnx --no-restore -m:2 -nr:false -p:UseSharedCompilation=false -p:RunAnalyzers=true -warnaserror
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" test tests/Unicomp.App.Tests/Unicomp.App.Tests.csproj --no-build --no-restore -m:2 -nr:false --filter 'FullyQualifiedName~AnimationRender|FullyQualifiedName~NoLooseColorsTest' --logger 'trx;LogFileName=cleanup-app.trx' --results-directory dist/a3-cleanup
& "$env:UNICOMP_ENTORNO/dotnet/dotnet.exe" test tests/Unicomp.Core.Tests/Unicomp.Core.Tests.csproj --no-build --no-restore -m:2 -nr:false --filter 'FullyQualifiedName~AnimationRender|FullyQualifiedName~AnimationRodaje|FullyQualifiedName~AnimationSessionTests' --logger 'trx;LogFileName=cleanup-core.trx' --results-directory dist/a3-cleanup
```

Una compilación o ejecución de pruebas a la vez. Las dos ejecuciones iniciales compilaron solo el proyecto de pruebas con sus dependencias ya disponibles (`BuildProjectReferences=false`), analizadores activos y sin restaurar paquetes.

La ausencia temporal del destino se reproduce renombrando y restaurando una carpeta; no se desconecta una unidad física. Los fallos de borrado usan bloqueos reales de archivos de Windows y la prueba de apertura retiene la persistencia con una barrera. No se abren ventanas ni se ejecutan la suite completa, autoprueba o publicación Native AOT.

## Archivos de la entrega

- `src/Unicomp.App/Services/Animation/AnimationPublication.cs`: ausencia comprobada y clasificación de errores de limpieza; limpieza de una publicación confirmada.
- `src/Unicomp.App/Services/Animation/AnimationRenderQueue.cs`: apertura asíncrona, persistencia de limpieza pendiente y reintentos.
- `src/Unicomp.App/Shell/MainWindow.AnimationRender.cs`: espera compartida de apertura y texto de limpieza pendiente.
- `tests/Unicomp.App.Tests/AnimationRenderCleanupTests.cs`: regresiones y casos adicionales de recuperación.
- `tests/Unicomp.App.Tests/AnimationRenderLifecycleTests.cs`: apertura asíncrona y contrato de retirada pendiente.
- `tests/Unicomp.App.Tests/AnimationRenderQueueTests.cs`: apertura asíncrona.
- `tests/Unicomp.App.Tests/AnimationRenderRevisionTests.cs`: apertura asíncrona.
- `docs/diseno-equipo-animacion-plataformas.md`: tabla de esta corrección en «Resultado de A3».
- `docs/informe-limpieza-a3.md`: este informe.

`build/probar.ps1` y los fuentes del submódulo permanecen intactos. La rama continúa en `codex/uca3`, HEAD `c57c9b173f11e39352433e5ec93c002056bd0435`. No se hacen commit, push, merge, rebase ni cambio de rama. Las compilaciones y pruebas lanzadas terminaron; no se dejan procesos propios en segundo plano. Pendiente de revisión y confirmación de Claude.
