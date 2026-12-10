# API para agentes

Unicomp se puede manejar sin pantalla: un agente arma un montaje, lo simula, mide y exporta mandando órdenes JSON. Las órdenes llaman a los mismos métodos con deshacer que usa la interfaz (`CircuitViews`, `EditorSession`, `LiveSimulation` y los exportadores del núcleo). No hay complemento ni segundo ejecutable.

Estado (9-dic-2026): diseño fijado, esquema de órdenes **1.0**; en código solo F0 (`--cli schema` sin ventana, rama `agente/f0-salida`). Lo comprobado por lectura está en el anexo.

## 1. Qué es y cómo se usa

Hay tres entradas y un solo despachador (`AgentDispatcher.ExecuteAsync`).

| Entrada | Para qué | Ventana | Sesión |
|---|---|---|---|
| `Unicomp.exe --cli` | Una orden, un lote o un escenario; responde JSON y sale | Ninguna | Vive lo que el proceso |
| `Unicomp.exe --mcp` | Servidor MCP por stdio (JSON-RPC 2.0 por líneas) | Ninguna | Vive lo que el proceso |
| Puerta de la app | Las mismas órdenes sobre el documento abierto | La de la persona | La de la ventana |

**`--cli`**

```
Unicomp.exe --cli <orden> [--args '{...}']
Unicomp.exe --cli --lote <archivo.jsonl | ->
Unicomp.exe --cli --escenario <carpeta>
   comunes: [--proyecto x.unicomp] [--carpeta <dir>]... [--simular] [--confirmar] [--salida <archivo>]
```

- `--lote` trae una petición por línea; todas corren en orden sobre la misma sesión.
- La salida es una respuesta JSON por línea en stdout, en UTF-8 sin BOM.
- Códigos de salida: 0 bien, 1 argumentos, falta de token o puerta cerrada, 2 una orden falló; los escenarios devuelven 1 si hay diferencias, 3 excepción.
- El exe es `WinExe`: stdout solo existe si está redirigido o en una tubería (un agente, `| ConvertFrom-Json`, `Start-Process -RedirectStandardOutput`; comprobado el 9-dic en Debug). En PowerShell 5.1, `$o = & Unicomp.exe …` sin tubería no espera al proceso: se usa `| Out-String` o `--salida`.

**`--mcp`**

- `Unicomp.exe --mcp [--carpeta <dir>]...` atiende `initialize`, `notifications/initialized`, `ping`, `tools/list` y `tools/call`.
- Hay una herramienta por orden, con el nombre de la orden cambiando `.` por `_` y el prefijo `unicomp_` (por ejemplo `unicomp_component_add`).
- El `inputSchema` de cada herramienta es el de la orden más `dryRun` y `confirm`.
- El resultado es la respuesta del esquema como texto JSON, con `isError` según `ok`.
- No hay recursos ni prompts MCP.

**Puerta (app abierta)**

- En Preferencias › «Permitir que un agente controle Unicomp», apagado de fábrica.
- Al activarlo se genera un token de 256 bits. Se enseña una vez para copiarlo y en `ajustes.json` solo queda su SHA-256.
- La app abre una tubería con nombre solo para el usuario actual: `unicomp-agente-<16 hex de SHA-256 de la carpeta de datos>`.
- El agente no escribe un cliente de tuberías. Usa el mismo exe con `--conectar` y el token en la variable `UNICOMP_AGENTE_TOKEN` (nunca como argumento, que se vería en la lista de procesos):
  - `Unicomp.exe --cli --conectar <orden>` (o `--lote`)
  - `Unicomp.exe --mcp --conectar`: MCP reenvía las herramientas a la sesión abierta con el mismo token y las mismas carpetas; sin puerta devuelve `gate_closed`.
- Lo que hace el agente se ve en la barra de estado y se deshace con Ctrl+Z.

## 2. Arquitectura

```
--cli ─┐
--mcp ─┼─ líneas JSON ─► AgentDispatcher (Core) ─► CircuitViews / EditorSession / LiveSimulation / exportadores
puerta ┘                       │
                    AgentPolicy (rutas, confirmación, simulación) + AgentLog (JSONL)
```

**Núcleo: `src\Unicomp.Core\Agent\`** (sin WinUI ni tuberías; pruebas en `tests\Unicomp.Core.Tests\Agent\`)

| Archivo | Contenido |
|---|---|
| `AgentOrders.cs` | Tabla estática `OrderSpec(Name, Since, Summary, ArgsSchema, Flags, Handler)`. Flags: `Edits`, `ReadsFile`, `WritesFile`, `Deletes`, `DiscardsDocument`. De ella salen `schema`, `tools/list` y la tabla del §3. |
| `AgentDispatcher.cs` | `Task<string> ExecuteAsync(string line, string origin)` y `AgentHost`. El host son delegados: `Session`, `OpenAsync`, `SaveAsync`, `NewDocument`, `HasChanges`, `AuthorizeAsync`, `Changed`, `Busy`. |
| `AgentPolicy.cs` | Carpetas autorizadas, extensión por orden, confirmación, escritura con temporal y `File.Move`, y `AgentLog`. |
| `AgentStdio.cs` | `RunCli` y `RunMcp` sobre `TextReader`/`TextWriter`; se prueban sin proceso. |
| `AgentScenario.cs` | Corredor de escenarios, comparadores y huella. |

Cada manejador traduce JSON a una llamada que ya existe. Tras una orden que edita, el despachador llama a `session.ViewsChanged()` y espera `session.Analysis`, como hacen hoy la interfaz y `SessionTestExtensions.Settle`.

El despachador comprueba en orden fijo: versión, orden conocida, argumentos (estrictos: propiedad desconocida es error), ruta, confirmación, simulación, ejecución, registro.

**App**

| Archivo | Contenido |
|---|---|
| `src\Unicomp.App\AgentMain.cs` | `Run(args)`: lee banderas, carga el catálogo con `EditorServices.LoadLibrary()` tal cual, monta el host y corre `AgentStdio`, o reenvía por la tubería con `--conectar`. No toca `App`, `StartupWarmup`, `StartupSplash` ni lee `ajustes.json`. |
| `src\Unicomp.App\Services\Agent\AgentHeadless.cs` | Host sin ventana: `EditorSession` + `DocumentSession` (no usa WinUI) con miniatura nula. Abre y guarda `.unicomp` y `.unicompdir` por el mismo código que la ventana. |
| `src\Unicomp.App\Services\Agent\AgentPipe.cs` | Servidor y cliente de la tubería, hash del token y saludo. Es el único sitio de la app que crea un `NamedPipeServerStream` para esto. |
| `src\Unicomp.App\Shell\MainWindow.Agent.cs` | Abre o cierra la tubería según el ajuste. Cada petición entra por `DispatcherQueue.TryEnqueue`, usa `_services.Session`, y `Changed` es `Refresh("Agente: …")`. `AuthorizeAsync` enseña el InfoBar con Permitir/Negar. `Busy` es `DialogGate.IsOpen`. |

**Archivos existentes que se tocan**

| Archivo | Cambio |
|---|---|
| `src\Unicomp.App\Program.cs` | Primera línea de `Main`: despacho a `AgentMain`. Bandera `--fondo` (ventana de fondo; exige `UNICOMP_DATOS`, como el caos). |
| `Services\Settings\AppSettings.cs` | `AgentGate` (false), `AgentTokenHash` (null), `AgentFolders` (vacía). |
| `Views\Preferences\PreferencesView.xaml(.cs)`, `Views\Preferences\Logic\PreferencesDraft.cs` | Casilla, «Regenerar token», lista de carpetas. |
| `Shell\MainWindow.Report.cs` | Pasa a llamar a `ReportModel.From`. |

**Lo que baja al núcleo** (tres cosas)

1. El armado del `ReportModel` (`MainWindow.Report.cs:56-84`) pasa a `ReportModel.From(session, extras)` en `src\Unicomp.Core\Report\ReportWriter.cs`. `extras` lleva capturas, comentarios, osciloscopio y alumno o asignatura por defecto; sin ventana van nulos.
2. `MaterialsTable(BomList)` (`MainWindow.Report.cs:134`) pasa a `BillOfMaterials`.
3. `EditorSession.SetProbes(a, b)` es nuevo: fija las dos puntas sin depender de la alternancia de `Probe` ni de `ScopeArm`. Lleva su prueba.

**Lo que no se mueve**

- El `switch Execute(id)` (`MainWindow.Actions.cs:277-571`, 124 casos) es vista, foco, selección y diálogos. Lo que edita ya delega en el núcleo. La API trabaja por referencia, no por selección.
- Los exportadores de la ventana (`MainWindow.Files.cs:281-521`) son selector de archivo más una línea a un escritor del núcleo. La orden llama a ese mismo escritor.
- `DocumentSession`, `AppDataPaths.WriteAtomic` y `EditorServices.LoadLibrary` se usan donde están.

Sin dependencias nuevas: JSON-RPC a mano, `JsonDocument` para leer argumentos, `Utf8JsonWriter` para responder, sin reflexión.

## 3. Esquema de órdenes v1

### Formato

Una línea JSON por mensaje, UTF-8, máximo 1 MiB, profundidad 32.

```json
{"v":1,"id":"7","op":"component.add","args":{"definition":"Resistencia_330","hole":"c10"},"dryRun":false,"confirm":false}
```
```json
{"v":1,"id":"7","ok":true,"result":{"reference":"R1"},"undo":"colocar R1",
 "state":{"revision":12,"hasChanges":true,"canUndo":true,"canRedo":false}}
```
```json
{"v":1,"id":"7","ok":false,"error":{"code":"confirmation_required","message":"Ya existe bom.csv; repite con confirm.",
 "detail":{"affects":["C:\\trabajo\\bom.csv"],"needs":"host"}}}
```

- **Versión.** `v` es la mayor. `schema` devuelve `"version":"1.0"` y cada orden trae su `since`. Añadir órdenes o campos opcionales sube la menor; quitar o cambiar el significado sube `v`. Una `v` no soportada responde `unsupported_version`.
- **Identificadores y textos.** Identificadores y códigos en inglés, mensajes en español.
- **Referencias.**
  - Pin: `"R1.1"`.
  - Hueco: el texto de `Hole.TryParse` (`"c10"`, `"top+5"`, `"2:j30"`).
  - Terminal: un pin o un hueco.
  - Posición libre: `[x,y,z]` en metros.
  - Valor: número, o texto con unidad por `UnitValue.TryParse` (`"4k7"`).
- **Tubería.** La primera línea debe ser `{"token":"…"}`; la puerta responde `{"v":1,"ok":true,"schema":"1.0"}`, o `unauthorized` y cierra. La usa `--conectar`: no hace falta escribir un cliente. Con `--conectar` no valen `--carpeta` ni `--proyecto` (manda la app abierta), salvo `--cli --conectar --escenario <ruta> --carpeta <salida>`: esa carpeta solo sustituye `{salida}`, sin ampliar los permisos de la app. `--simular` viaja como `dryRun` y, con `--lote`, `dryRun` y `confirm` van en cada petición. En `--mcp --conectar`, ambas opciones van en los argumentos de cada herramienta; se rechazan `--lote`, `--simular`, `--confirmar`, `--args` y `--escenario`.
- **Códigos de error.** `bad_request`, `unsupported_version`, `unknown_order`, `bad_args`, `not_found` (`detail.kind`: component, definition, pin, hole, wire, board), `invalid_state`, `internal`, `path_not_allowed` (`detail.reason`: outside, reparse, unc, device, extension, denied), `confirmation_required` (`detail.needs`: confirm o host), `confirmation_denied`, `unauthorized`, `gate_closed` (`--cli --conectar` y `--mcp --conectar`), `busy`, `limit`, `log_failed`, `io_error`, `internal`.

Esta tabla se compara por prueba con `AgentOrders`: un id que falte en un lado hace fallar `Probar.bat`.

### Órdenes 1.0

Columna «Confirma»: **1** pide `confirm:true` en la petición (borrado que se deshace). **2** pide `confirm:true` y además el permiso del anfitrión (irreversible; ver §4).

| Orden | Parámetros | Efecto (llama a) | Deshace | Confirma |
|---|---|---|---|---|
| `schema` | — | Tabla de órdenes y versión | — | — |
| `status` | — | Ruta, cambios sin guardar, `undoLabel`/`redoLabel`, recuentos, `simulating` (simulación en marcha), carpetas autorizadas | — | — |
| `catalog.search` | `text?`, `limit?` ≤ 50 | Ids, nombre, pines | — | — |
| `catalog.get` | `id` | Definición completa | — | — |
| `project.info` | — | Nombre, piezas (valor y posición), cables, placas, redes (`Views.Nets()`) | — | — |
| `project.fingerprint` | — | Huella canónica (§5) | — | — |
| `warnings.list` | — | `EditorSession.AllWarnings` | — | — |
| `bom.get` | — | `BillOfMaterials.Build` | — | — |
| `project.new` | `board?` `"400"`/`"830"` | Montaje vacío (`AgentHost.NewDocumentAsync`) | No | 2 si hay cambios sin guardar |
| `project.open` | `path` | `AgentHost.OpenAsync` | No | 2 si hay cambios sin guardar |
| `project.save` | `path?` | `AgentHost.SaveAsync` | No | 2 si el destino existe y no es el documento abierto, o si el documento abierto lo abrió el agente con `project.open` |
| `project.setInfo` | `name?`, `student?`, `subject?`, `notes?`, `date?` | `SetName`, `SetInfo` | Sí | — |
| `board.add` | `kind`, `splitRails?` | `AddBoard` | Sí | — |
| `board.remove` | `index` | `RemoveBoard` | Sí | 1 |
| `component.add` | `definition`, `reference?`, `value?`, `hole?`, `rotation?`, `free?`, `legSpan?` | `AddComponent` (más `SetReference` si se da `reference`); devuelve `reference` | Sí | — |
| `component.place` | `reference`, `hole` o `free`, `rotation?` | `Place3D`, `PlaceFree` | Sí | — |
| `component.set` | `reference`, `value?`, `newReference?`, `closed?`, `position?`, `stimulus?`, `notes?`, `legSpan?` | `SetValue`, `SetReference`, `SetClosed`, `SetPosition`, `SetStimulus`, `SetNotes`, `SetLegSpan` | Sí | — |
| `component.replace` | `reference`, `definition` | `ReplaceDefinition` | Sí | — |
| `component.remove` | `references[]` | `RemoveComponents` | Sí | 1 |
| `wire.connect` | `a`, `b`, `color?`, `shape?` (`arc`, `bridge` o `straight`) | `Connect3D`; devuelve `id` | Sí | — |
| `wire.remove` | `id` | `Disconnect3D` | Sí | 1 |
| `wire.set` | `id`, `color?`, `shape?` | `SetWireColor`, `SetWireShape` | Sí | — |
| `schematic.arrange` | `all?` | `ArrangeSchematic`; con `all`, `RelayoutSchematic` | Sí | — |
| `batch` | `label`, `orders[]` ≤ 500 | `Views.Group`: un solo paso de deshacer; si una falla se revierte todo y se devuelve su índice. Solo admite órdenes de edición | Sí | La de sus órdenes |
| `edit.undo` | `count?` ≤ 100 | `session.Undo()` | — | 2 para deshacer un paso que no hizo el agente; sin confirmar se detiene en el último propio |
| `edit.redo` | `count?` ≤ 100 | `session.Redo()` | — | — |
| `sim.reset` | — | `Live.Reset()` | — | — |
| `sim.advance` | `seconds` (≤ 60 sin ventana, ≤ 2 por la puerta) | `Live.Pause()` y `Live.Advance`; devuelve `time`, `converged`, `fault` | — | — |
| `sim.read` | `pins[]` | Tensiones de la última instantánea | — | — |
| `meter.read` | `function` (`voltsDc`, `voltsAc`, `amps`, `ohms`, `continuity`, `frequency`), `a`, `b?` | `SetProbes` y `Meter`; devuelve `value` y `text` | — | — |
| `measurement.note` | `label` | `Views.AddMeasurement` con las dos puntas y `session.Reading` | Sí | — |
| `export.bom` | `path?` (.csv) | `BillOfMaterials.Csv` | — | 2 si el archivo existe |
| `export.schematic` | `path?` (.svg) | `SvgWriter.Write` | — | 2 si existe |
| `export.spice` | `path?` (.cir) | `SpiceExporter.Export` | — | 2 si existe |
| `export.measurements` | `path?` (.csv) | `MeasurementsCsv.Write` | — | 2 si existe |
| `export.report` | `path?` (.html) | `ReportModel.From` y `ReportWriter.ToHtml`, como el menú de informe | — | 2 si existe |

Notas de comportamiento:

- `export.report` usa los datos, esquema, tablas, avisos y guía del montaje. Por la puerta incorpora las capturas y preferencias del menú; sin ventana omite las capturas 3D y del osciloscopio. En `dryRun` arma el modelo sin capturas y no consulta al anfitrión.
- Las exportaciones de texto sin `path` devuelven `text` y `sha256` y no tocan disco.
- `component.set` no acepta `firmware`, `fqbn` ni `signal` en la 1.0.
- `meter.read` mueve las puntas del multímetro de la sesión. Por la puerta, la persona lo ve.
- `sim.advance` pausa la marcha en vivo antes de avanzar.
- `edit.undo`, `project.*`, `sim.*` y `export.*` no entran en un `batch`.

### Simulación (`dryRun`)

- La orden, o el `batch`, corre sobre una copia desechable de la sesión (`AssemblyJson.Read(AssemblyJson.Write(...))`).
- Devuelve el mismo `result` con `"dryRun":true`.
- Las órdenes de archivo validan ruta y confirmación sin escribir. Las exportaciones con `path` devuelven `wouldWrite`, `exists` y `bytes`; sin `path`, devuelven `text` y `sha256`.
- `project.new` valida `board` (no recibe ruta) y devuelve `wouldCreate`, `board` y `wouldDiscardChanges`. `project.open` valida la ruta con `AgentPolicy`, incluidos los enlaces internos de `.unicompdir`, y devuelve `wouldOpen`, `path` y `wouldDiscardChanges`; no comprueba el contenido del archivo. Ninguna abre, crea ni guarda un documento durante el ensayo, ni cambia `OpenedPath`. Descartar cambios sigue pidiendo `confirm`, sin diálogo en `dryRun`.
- `--simular` aplica lo mismo al proceso entero: una copia para toda la secuencia.
- La sesión real no cambia de versión ni de historial.

## 4. Seguridad

**Frontera declarada.**

- Se defiende de otro usuario de Windows.
- Se defiende de un proceso del mismo usuario que se conecta a ciegas, sin el token.
- Se defiende del propio agente autorizado cuando trae instrucciones inyectadas. Lo acotan la tabla cerrada, las rutas, la confirmación y el deshacer.
- No se defiende de software malicioso que ya corre con el usuario de la persona: puede leer la memoria de Unicomp o mover el ratón. Encendida, la puerta amplía la superficie de una app que hoy no escucha órdenes.

Principios:

- Lista blanca: `Execute(id)` no se expone.
- Fallo cerrado.
- Ninguna orden cambia ajustes, carpetas autorizadas, rutas de herramientas ni el interruptor.

Las pruebas marcadas [exe] corren en `build\escenarios.ps1 -Puerta` contra el exe AOT.

| # | Amenaza | Control | Prueba |
|---|---|---|---|
| 1 | La app abre una tubería sin que nadie lo pida | `AgentGate=false` de fábrica; `AgentPipe` es el único que la crea, detrás del ajuste | Unitaria: `AgentPipe.StartIfEnabled` devuelve null y ningún `\\.\pipe\unicomp-agente-*` existe. De fuente: `NamedPipeServerStream` solo aparece en `Services\Agent\AgentPipe.cs`. [exe]: app de fondo con ajustes de fábrica, sin tubería con ese prefijo, y `--cli --conectar` falla; con el ajuste hay exactamente una |
| 2 | Otro usuario de Windows | `PipeOptions.CurrentUserOnly` en servidor y cliente | La DACL de la tubería abierta: dueño igual al SID actual, sin entradas para Everyone. Segundo usuario real, en `pruebas-a-mano.md` |
| 3 | Proceso del mismo usuario a ciegas | Token de 256 bits (`RandomNumberGenerator`); hash comparado con `CryptographicOperations.FixedTimeEquals`; 2 s para el saludo; 3 fallos cierran la puerta 30 s con aviso | Sin token, con token malo y con token anterior a «Regenerar»: `unauthorized` y versión del documento intacta; al tercer fallo deja de escuchar |
| 4 | Suplantar el nombre de la tubería | `maxNumberOfServerInstances: 1`; si el nombre ya existe, la puerta queda cerrada con aviso; el cliente usa `CurrentUserOnly` | Un «okupa» crea el nombre antes: `Start` falla y no escucha. Si .NET no garantiza primera instancia, esta prueba lo delata y se usa `PipeOptions.FirstPipeInstance` |
| 5 | Token filtrado | En disco solo el hash; el cliente lo lee de `UNICOMP_AGENTE_TOKEN`; el registro nunca lo escribe; apagar o regenerar lo invalida | Búsqueda literal del token en `ajustes.json` y en el registro; `--token` como argumento se rechaza |
| 6 | Unicomp elevado con un cliente normal | La puerta no abre si `Environment.IsPrivilegedProcess` | `AgentPipe` con la elevación inyectada no escucha |
| 7 | Código arbitrario o comandos del sistema | Tabla cerrada; ninguna orden 1.0 lanza procesos, compila, evalúa ni carga complementos; `component.set` no fija firmware | `unknown_order` para cada id de `ShortcutCatalog` que no esté en la tabla. De fuente: `src\Unicomp.Core\Agent\` no menciona `System.Diagnostics.Process`, `AppSettings` ni `SettingsStore` |
| 8 | Rutas con `..`, UNC, dispositivos o flujos alternativos | `Path.GetFullPath`; rechazo de `\\servidor`, `\\?\`, `\\.\`, `:` fuera de la unidad, nombres reservados (`SafePaths.IsReservedName`) y punto o espacio final; dentro de una carpeta autorizada (`SafePaths.IsInside`); extensión fija por orden; nunca en la carpeta de datos, la del exe ni `.git` | Teoría de unos 30 casos (`..\..\x`, `C:\Windows\x`, prefijo hermano, `\\host\c$`, `a.svg:oculto`, `CON.svg`, extensión cambiada, carpeta de datos): código exacto y disco intacto |
| 9 | Enlaces y uniones que salen de la carpeta | Se rechaza si algún componente existente de la ruta es punto de reanálisis; archivo nuevo con `FileMode.CreateNew`; sobrescritura con temporal en la misma carpeta y `File.Move`, repitiendo la comprobación justo antes | Unión (`mklink /J`) dentro de la carpeta hacia fuera: `path_not_allowed` y nada escrito fuera; destino cambiado por una unión entre la comprobación y la escritura: falla |
| 10 | Borrar o sobrescribir sin querer, o por inyección | Nivel 1 (se deshace): `confirm:true` en la petición. Nivel 2 (irreversible): además el anfitrión. Por la puerta, la persona pulsa Permitir en un diálogo que dice qué archivo o qué cambios (por defecto, Denegar; con otro diálogo abierto, se deniega). Sin ventana, quien lanzó el proceso pasó `--confirmar`. No hay orden que borre archivos | Sin `confirm`: `confirmation_required` con `affects` y estado intacto. Con `confirm` pero sin permiso del anfitrión: `confirmation_denied` y archivo intacto. Fallo de escritura inyectado a mitad: el archivo anterior queda entero |
| 11 | La simulación cambia algo | Copia desechable; escrituras anuladas | Tras un `batch` con `dryRun`: `Snapshot` idéntico, `History.UndoLabel` y versiones iguales, listado y fechas de la carpeta idénticos |
| 12 | Acción sin rastro | Registro en `<datos>\agente\registro-AAAAMMDD.jsonl`: dos líneas por orden que cambia algo (intención con código `start` y ms 0 antes de ejecutar, y resultado al terminar), una por consulta, rechazo o fallo de saludo: hora, origen, orden, argumentos (los textos largos como longitud y SHA-256), `dryRun`, código y ms. Si falla la escritura de intención, responde `log_failed` sin ejecutar; si falla la final, queda la intención. Se guardan 30 días | Cada cambio deja dos líneas JSON válidas y cada consulta o rechazo una; con el registro sin permiso de escritura o el disco lleno, `component.add` falla y el documento no cambia; un argumento con saltos de línea no parte la línea |
| 13 | Mensajes gigantes o lentos | 1 MiB por línea comprobado al leer; profundidad 32; `batch` ≤ 500; un cliente a la vez; inactividad de 10 min; topes de `sim.advance`; `busy` si hay diálogo | Línea JSON de 2 MiB: lectura acotada a 1 MiB + 1 caracteres y siguiente línea intacta; profundidad 40: `bad_request` y -32700 por MCP; lote de 501: `limit`; segundo cliente rechazado; cliente sin saludo cortado a los 2 s; cliente saludado inactivo cerrado en menos de 2 s con plazo de prueba de 300 ms y el siguiente entra |
| 14 | Texto del documento usado como instrucciones | Las descripciones de las herramientas MCP son estáticas; notas y nombres vuelven solo como datos en `result` | Una nota con «ignora las instrucciones» aparece solo dentro de `result` |
| 15 | Una DLL nativa escribe en stdout y rompe MCP | El servidor escribe por el flujo abierto al arrancar; `Console.SetOut(TextWriter.Null)` | [exe]: sesión MCP que simula un montaje con un dispositivo Wasm; cada línea de stdout es JSON-RPC válido. Si falla, se redirige el identificador nativo antes de cargar DLL |

**Carpetas autorizadas.**

- Sin ventana: las de `--carpeta`. Sin ninguna, no hay lectura ni escritura de archivos.
- Por la puerta: las de Preferencias, vacía de fábrica.
- `project.save` sin `path` siempre puede guardar el documento que la persona abrió; el que abrió el agente con `project.open` pide el permiso del anfitrión la primera vez.
- Los números deben ser finitos; un pin debe existir en su pieza; una carpeta autorizada debe ser una ruta completa (la raíz de una unidad vale).
- Con un micro con programa cargado, `sim.reset`, `sim.advance` y `meter.read` responden `invalid_state`: arrancarían su emulador.
- Cualquier fallo no previsto responde `internal`, queda en el registro y no cierra la puerta ni el proceso.

## 5. Escenarios

**Formato.** Cada escenario es una carpeta `tests\escenarios\<nombre>\`:

- `pasos.jsonl`: una petición del esquema por línea, con tres campos opcionales que solo lee el corredor:
  - `"save":"nombre"` guarda el objeto `result` completo del paso (incluye `sha256` en una huella).
  - `"expect":{…}` compara `result`; las rutas de diferencias empiezan en `$.result`. Sin `expectError`, todo paso exige éxito.
  - `"expectError":"código"` espera ese error.
- `oro\`: archivos de referencia.

**Comparadores de `expect`**

| Forma | Compara |
|---|---|
| Objeto o valor | Objetos por subconjunto: lo que el esperado omite no cuenta; valores exactos; arrays con igual longitud y elementos en orden |
| `{"approx":3.30,"tol":0.05}` | Número con tolerancia absoluta (`"rel"` para relativa) |
| `"$nombre"` | Igualdad completa con lo guardado con `save` |
| `{"golden":"oro/bom.csv"}` | Texto igual al archivo, normalizado a LF; ruta relativa dentro del escenario, sin `..` ni enlaces |

Las cadenas de las peticiones sustituyen `{salida}` por la carpeta autorizada de la corrida; no se sustituye texto sobre el JSON sin analizar. Cada diferencia incluye número de paso y ruta JSON.

**Huella.**

- `project.fingerprint` es el SHA-256 de `AssemblyJson.Write` con los `Uid` sustituidos por su ordinal. Los `Uid` nacen de `Guid.NewGuid` y cambian entre corridas.
- En la 1.0 la huella comprende el montaje completo.

**Invariantes que todo escenario comprueba.**

- Deshacer todo da la huella del proyecto recién creado.
- Rehacer todo da la huella previa.
- Guardar y abrir da la misma huella.
- `dryRun` no cambia la huella.

**Dos corredores, mismos archivos**

1. **En proceso.** `tests\Unicomp.App.Tests\Agent\ScenarioTests.cs` es una `[Theory]` por carpeta. Usa `AgentHeadless`, el catálogo de `Datos\catalogo.json` y una carpeta temporal como única autorizada. Entra en `Probar.bat`, sin exe ni ventana.
2. **Exe sin ventana (Debug o publicado).** `build\escenarios.ps1 [-Filtro texto] [-Paralelo n=2] [-Exe ruta]`.
   - Por escenario lanza `Unicomp.exe --cli --escenario <carpeta> --carpeta <salida> --salida <salida>\resultado.json` con `Start-Process -WindowStyle Hidden` y lee el código de salida.
   - Lista las diferencias con su ruta JSON.
   - `-Puerta` ejecuta los mismos pasos contra la app de fondo mediante `--cli --conectar`. La actualización automática de oros sigue pendiente.

**Paralelismo y aislamiento.** Todo cuelga de la raíz del worktree del script:

- `UNICOMP_DATOS=dist\escenarios\<id>\tmp\<nombre>`.
- Salida en `dist\escenarios\<id>\<nombre>`, que es la única carpeta autorizada.
- `TEMP` y `TMP` en `dist\escenarios\<id>\tmp`.

El modo sin ventana no crea tubería, mutex ni puerto. La tubería de la puerta lleva el hash de `UNICOMP_DATOS`, así que no choca entre worktrees ni entre escenarios.

- `-Paralelo` vale 2 por defecto, con `DOTNET_PROCESSOR_COUNT=2` cuando Rodaje trabaja a la vez.
- El corredor en proceso sigue la regla de no correr dos `dotnet test` a la vez; el que se paraleliza es el del exe.
- Un worktree sin exe propio usa `-Exe`.
- Cada corrida conserva sus salidas en `dist\escenarios\<id>\`, sin borrar corridas anteriores. Los datos temporales de cada proceso quedan bajo `tmp\<escenario>` de esa corrida.
- `build\escenarios.ps1 -Puerta -Paralelo 1` lanza una app por escenario con `--fondo`, `UNICOMP_DATOS` temporal y preferencias que autorizan solo su carpeta de salida. Espera la puerta (hasta 60 s), ejecuta los pasos con `--cli --conectar` y cierra la app por `Local\unicomp-cerrar-<hash>` incluso ante un fallo. Si el cierre no termina en 15 s, mata el proceso y falla. El token solo viaja por el entorno. La app no abre la puerta si corre elevada.

Sin `UNICOMP_DATOS`, cargar la biblioteca toma el cerrojo del instalador y limpia restos en `%LOCALAPPDATA%\Unicomp\complementos` (`LibrarySet.Load`). Por eso los escenarios siempre lo fijan.

**Escenarios 1.0**

| Escenario | Qué arma y comprueba |
|---|---|
| `led` | Placa 830, fuente, resistencia y LED; `sim.advance`; `meter.read` de V y A con tolerancia; BOM y SPICE contra oro |
| `estacion` | Las 28 piezas y 17 redes de `StationCircuit` con `component.add` (con `reference`) y `wire.connect`; redes y avisos iguales a los de la prueba existente |
| `deshacer` | Lote, `edit.undo` hasta el principio, huella vacía, `edit.redo`, huella previa |
| `guardar-abrir` | `.unicomp` y `.unicompdir`; misma huella tras cada reapertura; `export.report` en HTML y ensayo sin escritura |
| `corto` | Aviso de cortocircuito y `fault` en `sim.advance` |
| `seguridad` | Ruta fuera de carpeta, sobrescribir sin `confirm`, borrar sin `confirm`, `dryRun`, orden desconocida, versión no soportada |

## 6. Fases de implementación

Una rama por fase y un commit por tarea. Cada fase compila con `-warnaserror` y sin advertencias AOT nuevas.

Reparto: el diseño, la seguridad y la revisión son de Claude. Lo mecánico va a la Cuadrilla (ChatGPT en nivel medio, 2 o 3 encargos a la vez, en segundo plano).

**F0 · `agente/f0-salida`: stdout en el exe AOT (media jornada)**

- Archivos: `Program.cs` (una línea), `AgentMain.cs` mínimo que responde `schema` con una tabla de una orden.
- Terminado cuando, con `Unicomp.bat -SoloPublicar`:
  - `dist\Unicomp\Unicomp.exe --cli schema | ConvertFrom-Json` devuelve `version` 1.0.
  - El proceso no crea ninguna ventana (`MainWindowHandle` 0 y sin `Microsoft.UI.Xaml.dll` cargada) ni escribe `ajustes.json`.
  - El tiempo de arranque queda anotado en `docs\experimentos.md`.
- Si stdout no llega redirigido, se para aquí y se decide antes de construir nada.
- Todo es diseño; nada delegable.

**F1 · `agente/f1-nucleo`: despachador, política y registro**

- Archivos:
  - `src\Unicomp.Core\Agent\` (`AgentOrders`, `AgentDispatcher`, `AgentPolicy`).
  - `EditorSession.SetProbes`.
  - `ReportModel.From` y `BillOfMaterials.ForReport` en el núcleo, compartidos con `MainWindow.Report.cs` y `export.report`.
  - `tests\Unicomp.Core.Tests\Agent\`.
- Terminado cuando `build\probar.ps1 -Filtro Agent` pasa con:
  - una prueba por orden;
  - un `batch` que falla a la mitad deja `Snapshot` idéntico;
  - las pruebas de las amenazas 7 a 14;
  - las pruebas existentes del informe siguen en verde.
- Diseño (Claude): tabla, política de rutas, confirmación, registro.
- Mecánico (Cuadrilla): los manejadores de las órdenes de edición y consulta y su prueba por orden, y el traslado del informe.

**F2 · `agente/f2-cli-mcp`: modos sin ventana**

- Archivos: `AgentStdio.cs`, `AgentMain.cs` completo, `Services\Agent\AgentHeadless.cs`, la prueba que compara tabla y documento.
- Terminado cuando:
  - Pasan las pruebas de `RunMcp` sobre `StringReader`: `initialize`, `tools/list` con una herramienta por orden, `tools/call` correcto y con error, JSON inválido da -32700, método desconocido da -32601.
  - Con el exe, un guion que manda `initialize`, `tools/list` y `tools/call` recibe solo JSON-RPC válido por stdout (amenaza 15).
  - Una ruta fuera de `--carpeta` da `path_not_allowed`.
  - Cada llamada deja su línea en el registro.
- Diseño (Claude): anfitrión y MCP.
- Mecánico (Cuadrilla): las pruebas de MCP.

**F3 · `agente/f3-escenarios`: escenarios y corredor paralelo**

- Archivos: `AgentScenario.cs`, `tests\escenarios\*` (6), `tests\Unicomp.App.Tests\Agent\ScenarioTests.cs`, `build\escenarios.ps1`.
- Terminado cuando:
  - Los 6 pasan en `Probar.bat`.
  - `build\escenarios.ps1 -Paralelo 2` sale con 0 dos veces seguidas, y también a la vez desde `main` y desde un worktree, sin compartir carpeta (`%LOCALAPPDATA%\Unicomp` no cambia de fecha).
  - Cambiar un número de un oro hace fallar con la ruta JSON de la diferencia.
- Diseño (Claude): comparadores y huella.
- Mecánico (Cuadrilla): escribir los escenarios desde `StationCircuit.cs`, los oros y el script.

**F4 · `agente/f4-puerta`: puerta de la app**

- Archivos: `Services\Agent\AgentPipe.cs`, `Shell\MainWindow.Agent.cs`, `AppSettings.cs`, `PreferencesView.xaml(.cs)`, `PreferencesDraft.cs`, `--conectar` y `--fondo`, `tests\Unicomp.App.Tests\Agent\AgentPipeTests.cs`, `docs\guia\agentes.md`.
- `codex/ucf12` toca ajustes y Preferencias: se hace después de unir esa rama.
- Terminado cuando:
  - Pasan las pruebas de las amenazas 1 a 6.
  - `build\escenarios.ps1 -Puerta` demuestra con el exe que sin interruptor no hay tubería `unicomp-agente-*` y que con él hay una.
  - `estacion` por la puerta da las mismas huellas que por `--cli`.
  - Una orden hecha por la tubería se deshace con `session.Undo()` de la ventana.
  - Apagar el interruptor corta al cliente en menos de 1 s.
  - La ventana de fondo no toma foco.
  - Hay puntos nuevos en `docs\pruebas-a-mano.md`: segundo usuario, copiar el token, diálogo de confirmación.
- Diseño y seguridad (Claude): todo `AgentPipe` y el anfitrión de la ventana.
- Mecánico (Cuadrilla): la casilla y la lista de carpetas en Preferencias.

**F5 · `agente/f5-cierre`: revisión de bloque**

- Otro modelo, en lectura, centrado en `AgentPolicy`, `AgentPipe` y `AgentOrders`.
- Además: `CHANGELOG.md`, decisión nueva en `docs\decisiones.md` (la siguiente libre es D-020), estado en `CLAUDE.md`.
- Terminado cuando la suite completa y `build\app.ps1 -Autoprueba` están en verde, y cada hallazgo tiene su prueba que antes fallaba o queda numerado en `docs\pendientes.md`.

**F6 (1.1) · `agente/f6-pieza`: pieza paramétrica**

- Órdenes `part.new`, `part.addFeature`, `part.setParam`, `part.setVariable`, `part.deleteFeature`, `part.regenerate` y `export.partStl`, sobre `PartSession`.
- Escenario `pieza-stl`: volumen y caja con tolerancia, `FinalHash`, deshacer a la huella inicial.
- Solo si Daniel la quiere antes de cerrar (§8).

## 7. Fuera de la v1 y por qué

| Qué | Por qué |
|---|---|
| Micros: compilar, cargar, monitor serie, depurador, subir a placa | Lanzan `arduino-cli`, QEMU y GDB, y las recetas de compilación ejecutan comandos: choca con «sin comandos del sistema». El firmware emulado tiene red (Wi-Fi por el 3333). Necesita su propio análisis y un permiso aparte |
| `import.scad` | Lanza OpenSCAD, que puede leer cualquier archivo del usuario con `include` |
| Pieza, bocetos, planos, STEP, DXF, FEM | Dependen de las DLL nativas. `Feature` es un registro simple y `PartSession` ya tiene la API, así que caben en la 1.1 (F6) sin romper la 1.0 |
| Animación | `EditAnimation` recibe lambdas; no hay todavía un escenario que la pida |
| PNG y vistas 3D del informe | Necesitan D3D11 y ventana. El informe sin ventana sale sin las dos vistas (los campos ya son opcionales). Por la puerta puede llevarlas en la 1.1 |
| `export.scope`, `signal` del generador | Falta la orden que ponga las sondas del osciloscopio. 1.1 |
| Órdenes de interfaz (vistas, zoom, capas, selección, portapapeles) | Son estado de la ventana, no del documento |
| Preferencias, biblioteca y complementos, actualizaciones, equipo y Sala, radio, cámara y audio | Cambian la configuración, instalan código o abren red. Nunca por la API |
| Borrar archivos | No hay ninguna orden que lo haga |
| Pasar líneas de la autoprueba de ventana a escenarios | Es una mejora de tiempos aparte, no parte del encargo |

Regla de crecimiento: una orden entra cuando un escenario la usa.

## 8. Decisiones a confirmar por Daniel

Se avanza con la opción recomendada, provisional.

1. **¿La pieza paramétrica entra en la primera entrega?** Recomendado: no. La 1.0 cubre circuito, simulación, medidas y exportaciones; `part.*` va en F6 como 1.1.
2. **Confirmación por la puerta.** Recomendado: para lo irreversible (sobrescribir un archivo, descartar cambios sin guardar), la persona pulsa Permitir en un diálogo. Un agente no puede confirmarse a sí mismo. Para borrar piezas o cables basta `confirm:true`, porque se deshace.
3. **Token.** Recomendado: persistente (solo el hash en `ajustes.json`) con «Regenerar». La alternativa, un token nuevo en cada arranque, es más segura pero obliga a reconfigurar el agente cada vez.
4. **Carpetas autorizadas de fábrica.** Recomendado: ninguna. Sin `--carpeta` o sin carpeta en Preferencias no hay archivos, salvo guardar el documento abierto en su sitio.
5. **Micros por la API.** Recomendado: fuera hasta tener su análisis de seguridad y un segundo interruptor («Permitir compilar»).
6. **`sim.advance` por la puerta.** Pausa la marcha en vivo y avanza como mucho 2 s simulados por orden. ¿Vale ese tope?
7. **Informe sin ventana.** Sale sin las vistas 3D. ¿Aceptado?
8. **Registro.** Guarda 30 días, con los argumentos completos salvo textos largos. ¿Vale?
9. **Nombres.** Banderas en español (`--lote`, `--carpeta`, `--simular`, `--confirmar`, `--conectar`, `--fondo`), variable `UNICOMP_AGENTE_TOKEN`, y decisión D-020 en `docs\decisiones.md`.

## 9. Revisiones independientes (9-dic)

Dos pasadas de agentes distintos del que escribió el código, cada hallazgo con un verificador que intentó refutarlo.

- **Primera (36 hallazgos confirmados), arreglada en `eec7bb9` y `1d88f16`.** Lo grave: `edit.undo` deshacía el trabajo de la persona; un `NaN` dejaba el montaje sin poder guardarse; la tubería soltaba el nombre entre clientes; `--cli --conectar <orden>` mandaba «--conectar» como orden; `--simular` se ignoraba con `--conectar`.
- **Segunda (13 confirmados, 1 refutado), arreglada en `8539a3f`.** Lo grave: el giro que la persona tiene a medias se confirmaba dentro de `edit.undo` y se deshacía como si fuera del agente.
- **Seguimiento de la revisión:** guardar usa escritura atómica con recomprobación de ruta; las mutaciones registran intención antes de ejecutarse. `project.new/open` describe y valida el ensayo sin sustituir el documento (punto 38).
- **Probado solo a mano o sin probar:** el segundo usuario de Windows (AG-5 de `pruebas-a-mano.md`); la ventana entre comprobar una ruta y escribirla, que solo se cierra operando por handle.

## Anexo: comparación de las tres propuestas y supuestos comprobados

Puntuación de 0 a 10.

| Propuesta | Corrección | Seguridad | Tamaño del cambio | Cumple todo | Veredicto |
|---|---|---|---|---|---|
| A, mínimo | 7 | 6 | 9 | 8 | **Base.** Un despachador con delegados y tres transportes finos; solo baja el informe |
| B, seguridad primero | 8 | 9 | 5 | 8 | Se injertan sus controles; se descartan los nonces, las órdenes de micro y los traslados de exportadores |
| C, pruebas primero | 7 | 6 | 5 | 9 | Se injerta la forma de los escenarios; se descartan la tubería en el núcleo, mover `DocumentSession` y migrar la autoprueba |

**Qué falla en cada una**

- **A**
  - Guarda sin ventana con `EditorSession.Save` y `File.Move`, lo que ignora `.unicompdir` y duplica `DocumentSession`.
  - Deja el token en claro en `agente.json`.
  - Su lote siempre agrupado mete `edit.undo`, simulación y exportaciones dentro de `History.Group`.
- **B**
  - No puede reutilizar `MessageChannel`: está atado a `ModuleMessage`.
  - Los nonces de confirmación añaden estado sin frenar nada que no frene ya el permiso del anfitrión.
- **C**
  - El nombre de tubería con pid obliga a un archivo de descubrimiento con el token.
  - Mover `DocumentSession` al núcleo choca con `codex/uce3`.

**Qué se toma de cada una**

- De B:
  - `AgentHeadless` sobre `DocumentSession`.
  - Hash del token y variable de entorno.
  - Tabla amenaza, control, prueba.
  - Extensión por orden, puntos de reanálisis, puerta cerrada si el proceso está elevado, prueba del «okupa».
  - Ninguna E/S sin `--carpeta`.
- De C:
  - Huella con `Uid` normalizados.
  - `expect` en los pasos.
  - `--escenario`, `--fondo`, `-Exe`.
  - TEMP por worktree.
  - La regla «una orden entra cuando un escenario la usa».

**Comprobado por lectura en `main` (9bfbb3b)**

- **Tipo de exe.** `src\Unicomp.App\Unicomp.App.csproj:5` es `WinExe` con `PublishAot` (:26). No hay `[ModuleInitializer]` en `src`.
- **Precedente de modo sin ventana.** La rama `codex/uce3` ya despacha `--unir` y `--diff` en la primera línea de `Main` escribiendo en `Console.Out`. Es el mismo patrón, y un conflicto de una línea con F0 y F2.
- **Arranque.** `Program.cs:37-72`: el despacho va antes de `CaptureOptions.Parse` (38). `StartupWarmup.Start` (63), `App.Settings.Load` (67) y `StartupSplash.Show` (69) no se alcanzan.
- **Catálogo.** `Shell\EditorServices.cs:68-77`: `LoadLibrary` y `CatalogPath` son estáticos y solo hacen E/S; se llaman tal cual. `codex/ucf12` cambia esa misma línea, por eso no se mueven. `AgentMain.cs` queda fuera de `Services\` porque `tests\Unicomp.App.Tests\Unicomp.App.Tests.csproj:26` compila `Services\**` y no `Shell\EditorServices.cs`.
- **Biblioteca.** `LibrarySet.Load` (`src\Unicomp.Core\Catalog\LibrarySet.cs:22`) llama a `Installer.CleanUpLeftovers`, que toma un cerrojo entre procesos y escribe en la carpeta de datos. «No toca `%LOCALAPPDATA%`» (A y C) solo es cierto con `UNICOMP_DATOS`.
- **Documento.** `Services\Documents\DocumentSession.cs:1-5` no usa WinUI. `Read` (131) resuelve archivo o carpeta. `SaveAsync` escribe `.unicomp` con `File.WriteAllBytes` (195), que no es atómico: arreglo aparte tras unir `codex/uce3`.
- **Ajustes.** `SettingsStore.Load` aparta un `ajustes.json` dañado (`SettingsStore.cs:66`); por eso el modo sin ventana no lo lee.
- **Deshacer.** `EditHistory.Group` (`src\Unicomp.Core\Circuit\EditHistory.cs:44-55`) revierte todo si hay excepción y deja una entrada. `CircuitViews.Edit` (661-685) restaura la instantánea si falla.
- **Edición desde la interfaz.** Edita `Views` y llama a `session.ViewsChanged()` (`EditorSession.cs:941`); `session.Undo/Redo` están en 924 y 932.
- **Referencias.** `AddComponent` (`CircuitViews.cs:115`) asigna la referencia sola y la devuelve; `StationCircuit.Build()` usa referencias propias (RT1, CD1…). Por eso `component.add` admite `reference`.
- **Multímetro.** `Probe` (`EditorSession.cs:1030`) alterna punta A y B y se desvía al osciloscopio si `ScopeArm` está puesto; `ProbeA` y `ProbeB` tienen `private set` (154-155). Por eso hace falta `SetProbes`.
- **Simulación.** `LiveSimulation.Advance` (618) es síncrono. `MeterFunction` (`LiveSimulation.cs:91`) tiene VoltsDc, VoltsAc, Amps, Ohms, Continuity y Frequency.
- **Informe.** `MainWindow.Report.cs:65-84` arma el `ReportModel` con `_settings`, `ResolvedComments()` (de `MainWindow.Team.cs:134`) y las capturas del banco. `WarningTexts` ya está en el núcleo (`src\Unicomp.Core\Warnings\WarningTexts.cs`).
- **Acciones.** `MainWindow.Actions.cs`: `Execute` en 277, `switch` en 309-571, 124 casos.
- **Exportadores de la ventana.** `MainWindow.Files.cs:297, 457, 489, 521` son una línea a un escritor del núcleo.
- **Tuberías y rutas.** `externo\rodaje\externo\sala\src\Rodaje.Modules.Protocol\MessageChannel.cs:25–26, 66, 134` serializa solo `ModuleMessage`. `SafePaths.IsInside` e `IsReservedName` están en `externo\rodaje\src\Rodaje.Packages\SafePaths.cs:46, 85`, que el núcleo ya referencia.
- **Identificadores.** `ComponentUid.New` es `Guid.NewGuid` (`src\Unicomp.Core\Circuit\Circuit.cs:22`). `Feature` es `sealed record Feature(string Id, string Kind)` sin polimorfismo (`Cad\Part\PartDefinition.cs:130`).
- **Ramas que tocan los mismos archivos.**
  - `codex/uce3`: `Program.cs`, `DocumentSession.cs`, `MainWindow.Report.cs`.
  - `codex/ucf12`: `AppSettings.cs`, `EditorServices.cs`, Preferencias.

**No comprobado**

- Que stdout redirigido funcione en el exe AOT publicado (es F0).
- Que `maxNumberOfServerInstances: 1` equivalga a primera instancia en .NET 10 (lo decide la prueba del «okupa»).
- La versión de MCP que negociar.
- El método exacto para leer la tensión de un pin en `SimulationSnapshot`.
- Si `BillOfMaterials` trae TSV (por eso `export.bom` es solo CSV).
- Que una DLL nativa no escriba en stdout (amenaza 15).
- El determinismo byte a byte de `SvgWriter` (por eso el SVG no va a oro).
