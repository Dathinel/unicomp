// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Debug;

/// <summary>Dónde está el programa depurado.</summary>
public enum DebugState { Disconnected, Running, Stopped, Exited }

/// <summary>Por qué paró: un punto de parada de gdb, un paso, una pausa (o un punto de parada por pin) o una señal del programa.</summary>
public sealed record DebugStop(string Reason, int? ThreadId, int? BreakpointId, ulong? Address, string? Function, string? File, int? Line, string? Signal)
{
    /// <summary>El texto de la barra: «Parado en isrViento (estacion_meteo.ino:96): punto de parada 1».</summary>
    public string Describe()
    {
        string where = Function is null ? Address is { } a ? $"0x{a:X8}" : "?" : File is { } f && Line is { } l ? $"{Function} ({Path.GetFileName(f)}:{l})" : Function;
        string why = Reason switch
        {
            "breakpoint-hit" => BreakpointId is { } b ? $"punto de parada {b}" : "punto de parada",
            "end-stepping-range" => "paso",
            "function-finished" => "salió de la función",
            "location-reached" => "hasta el cursor",
            "watchpoint-trigger" or "access-watchpoint-trigger" or "read-watchpoint-trigger" => "vigilado",
            "signal-received" => Signal is "SIGINT" or "0" ? "pausa" : $"señal {Signal}",
            _ => Reason,
        };
        return $"Parado en {where}: {why}";
    }
}

/// <summary>Un punto de parada de gdb (en el margen del editor): archivo y línea, condición, veces a saltar y aciertos.</summary>
public sealed record DebugBreakpoint(int Id, string File, int Line, string? Condition, int IgnoreCount, bool Enabled, int Hits, ulong? Address, string? Function);

/// <summary>Un hilo de gdb: con el gdbstub de QEMU, una CPU del ESP32 (PRO y APP).</summary>
public sealed record DebugThread(int Id, string Name, DebugFrame? Frame, bool Current);

/// <summary>Un marco de la pila.</summary>
public sealed record DebugFrame(int Level, ulong Address, string? Function, string? File, int? Line)
{
    public string Describe() => (Function ?? $"0x{Address:X8}") + (File is { } f && Line is { } l ? $" — {Path.GetFileName(f)}:{l}" : "");
}

/// <summary>
/// Una variable (local, global o vigilada) con su tipo y su valor; <see cref="VarObject"/> es el objeto de gdb que la sigue
/// (para desplegar estructuras y vectores) y <see cref="Children"/> cuántos hijos tiene.
/// </summary>
public sealed record DebugVariable(string Name, string? Type, string? Value, string? VarObject, int Children, string? Expression = null);

/// <summary>
/// El depurador de un micro sobre GDB/MI (diseno-micros-fisica.md §3.6): puntos de parada (condicionales, con veces a saltar),
/// pasos, ejecutar hasta el cursor, hilos (las CPU), pila, variables locales y globales, vigilados, memoria, periféricos y tareas de
/// FreeRTOS. Lo que no sabe hacer gdb por sí mismo (el punto de parada por pin, congelar el mundo) lo hace el coordinador.
/// </summary>
public sealed class McuDebugger(GdbMiSession session) : IDisposable
{
    private readonly Dictionary<int, DebugBreakpoint> _breakpoints = [];
    private readonly object _gate = new();

    public GdbMiSession Session { get; } = session ?? throw new ArgumentNullException(nameof(session));

    public DebugState State { get; private set; } = DebugState.Disconnected;

    public DebugStop? LastStop { get; private set; }

    /// <summary>Cambió el estado (sigue, paró, salió). En el hilo lector de gdb.</summary>
    public event Action? Changed;

    public IReadOnlyList<DebugBreakpoint> Breakpoints
    {
        get { lock (_gate) return [.. _breakpoints.Values.OrderBy(b => b.Id)]; }
    }

    /// <summary>
    /// Lee los símbolos del ELF y se conecta al gdbstub (el micro queda parado al conectar: QEMU para la VM). El ELF es el que deja
    /// <c>arduino-cli compile</c> junto a la imagen (con <c>-g</c>; «Depurar» además con <c>-Og</c>).
    /// </summary>
    public async Task ConnectAsync(string elf, string host, int port, Progress.IOperationReporter? progress = null, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(elf);
        Session.Stopped += OnStopped;
        Session.Running += _ => { State = DebugState.Running; Changed?.Invoke(); };
        Session.Notified += OnNotified;
        Session.Closed += () => { State = DebugState.Exited; Changed?.Invoke(); };
        foreach (string setup in (string[])["-gdb-set mi-async on", "-gdb-set confirm off", "-gdb-set pagination off", "-gdb-set print pretty off",
                     "-gdb-set print elements 64", "-gdb-set print repeats 16", "-gdb-set charset UTF-8", "-gdb-set remotetimeout 20"])
            await Session.TrySendAsync(setup, cancel: cancel).ConfigureAwait(false);
        // Lo que tarda minutos con el equipo cargado: gdb lee la información de depuración de todo el programa.
        progress?.Phase("depurar.simbolos");
        await Session.SendAsync("-file-exec-and-symbols " + MiText.Quote(GdbPath(elf)), TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
        progress?.Phase("depurar.conectar");
        await Session.SendAsync($"-target-select remote {host}:{port.ToString(CultureInfo.InvariantCulture)}", TimeSpan.FromMinutes(1), cancel).ConfigureAwait(false);
        State = DebugState.Stopped;
        LastStop ??= new DebugStop("signal-received", null, null, null, null, null, null, "SIGINT");
        Changed?.Invoke();
    }

    /// <summary>Los fuentes que el ELF dice en <paramref name="from"/> están ahora en <paramref name="to"/> (<c>set substitute-path</c>).</summary>
    public Task SubstitutePathAsync(string from, string to, CancellationToken cancel = default) =>
        Session.SendAsync("-interpreter-exec console " + MiText.Quote($"set substitute-path {MiText.Quote(GdbPath(from))} {MiText.Quote(GdbPath(to))}"), cancel: cancel);

    /// <summary>gdb en Windows lee bien las rutas con «/»; con «\» habría que doblar cada una dentro de las comillas.</summary>
    public static string GdbPath(string path) => path.Replace('\\', '/');

    /// <summary>Un punto de parada en un archivo y una línea (los de un .ino van por las directivas #line de arduino-cli).</summary>
    public async Task<DebugBreakpoint> AddBreakpointAsync(string file, int line, string? condition = null, int ignoreCount = 0, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        ArgumentOutOfRangeException.ThrowIfLessThan(line, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(ignoreCount);
        string cmd = "-break-insert";
        if (!string.IsNullOrWhiteSpace(condition)) cmd += " -c " + MiText.Quote(condition.Trim());
        if (ignoreCount > 0) cmd += " -i " + ignoreCount.ToString(CultureInfo.InvariantCulture);
        string at = $" --line {line.ToString(CultureInfo.InvariantCulture)}";
        // El ELF de la caché trae los nombres de la carpeta con la que se compiló, y un sketch de dentro del montaje se saca a otra carpeta temporal cada sesión:
        // gdb casa por el final del nombre (por componentes), así que se prueba la ruta entera y luego cada sufijo, del más largo al más corto, hasta que
        // gdb conozca uno. El primero hace que gdb lea la información de depuración del archivo entero: con el equipo cargado pasa de 30 s.
        string[] names = PathSuffixes(GdbPath(file));
        MiRecord r;
        int attempt = 0;
        while (true)
        {
            try
            {
                r = await Session.SendAsync(cmd + $" --source {MiText.Quote(names[attempt])}" + at, TimeSpan.FromMinutes(2), cancel).ConfigureAwait(false);
                break;
            }
            catch (MiException e) when (e.Message.Contains("No source file named", StringComparison.Ordinal) && attempt + 1 < names.Length)
            {
                attempt++;
            }
        }

        var placed = r.Results["bkpt"] ?? throw new MiException(cmd, "gdb no devolvió el punto de parada");
        var bp = ReadBreakpoint(placed, file, line);
        // En la lista antes de validar: si gdb no llega a quitar el que no vale, la lista sigue diciendo lo que gdb tiene.
        lock (_gate) _breakpoints[bp.Id] = bp;
        Changed?.Invoke();
        if (attempt > 0 && PlacementProblem(r.Results, placed, names[attempt], file) is { } problem)
        {
            try
            {
                await RemoveBreakpointAsync(bp.Id, cancel).ConfigureAwait(false);
            }
            catch (MiException e)
            {
                throw new MiException(cmd, $"{problem}. Además gdb no quitó el punto {bp.Id} ({e.Message}): sigue activo y en la lista de puntos; quítalo desde ahí.");
            }

            throw new MiException(cmd, problem);
        }

        return bp;
    }

    /// <summary>La ruta entera y sus sufijos por componentes, del más largo al más corto (<c>a/b/c.cpp</c>, <c>b/c.cpp</c>, <c>c.cpp</c>).</summary>
    public static string[] PathSuffixes(string path)
    {
        string[] parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return [path, .. Enumerable.Range(1, Math.Max(0, parts.Length - 1)).Select(i => string.Join('/', parts[i..]))];
    }

    /// <summary>
    /// Un punto que gdb puso por un sufijo de la ruta pedida: tiene que ser en un solo archivo y que acabe en ese sufijo (de dos
    /// componentes como mínimo si el pedido los tiene: carpeta y archivo). Con varias fuentes que casan (el nombre suelto de dos <c>control.cpp</c>) no se acepta a ciegas: se quita el punto y se dice (null si vale).
    /// </summary>
    private static string? PlacementProblem(MiValue results, MiValue placed, string sent, string requested)
    {
        var places = results.Items.Where(i => i.Name is null).Select(i => i.Value).Concat(placed["locations"]?.All() ?? []).DefaultIfEmpty(placed);
        // Como mínimo la carpeta y el archivo del pedido (la del sketch, que se llama como su .ino): el nombre suelto de un homónimo de otra carpeta no basta.
        string[] parts = GdbPath(requested).Split('/', StringSplitOptions.RemoveEmptyEntries);
        string need = sent.Contains('/', StringComparison.Ordinal) || parts.Length < 2 ? sent : string.Join('/', parts[^2..]);
        var files = places.Select(p => p.Str("fullname") ?? p.Str("file")).OfType<string>().Select(GdbPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? problem = files.Count > 1 ? string.Create(CultureInfo.InvariantCulture, $"«{sent}» casa con {files.Count} fuentes del programa ({string.Join(", ", files)}) y la ruta «{requested}» no basta para decidir cuál")
            : files.Count == 1 && !(files[0].Equals(need, StringComparison.OrdinalIgnoreCase) || files[0].EndsWith("/" + need, StringComparison.OrdinalIgnoreCase)) ? $"gdb puso el punto en «{files[0]}», que no es «{need}»: la ruta «{requested}» no está en el programa"
            : null;
        return problem;
    }

    public async Task RemoveBreakpointAsync(int id, CancellationToken cancel = default)
    {
        await Session.SendAsync("-break-delete " + id.ToString(CultureInfo.InvariantCulture), cancel: cancel).ConfigureAwait(false);
        lock (_gate) _breakpoints.Remove(id);
        Changed?.Invoke();
    }

    public async Task SetConditionAsync(int id, string? condition, CancellationToken cancel = default)
    {
        string c = string.IsNullOrWhiteSpace(condition) ? "" : " " + condition.Trim();
        await Session.SendAsync($"-break-condition {id.ToString(CultureInfo.InvariantCulture)}{c}", cancel: cancel).ConfigureAwait(false);
        Update(id, b => b with { Condition = string.IsNullOrWhiteSpace(condition) ? null : condition.Trim() });
    }

    public async Task SetIgnoreCountAsync(int id, int count, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        await Session.SendAsync($"-break-after {id.ToString(CultureInfo.InvariantCulture)} {count.ToString(CultureInfo.InvariantCulture)}", cancel: cancel).ConfigureAwait(false);
        Update(id, b => b with { IgnoreCount = count });
    }

    public async Task SetEnabledAsync(int id, bool enabled, CancellationToken cancel = default)
    {
        await Session.SendAsync((enabled ? "-break-enable " : "-break-disable ") + id.ToString(CultureInfo.InvariantCulture), cancel: cancel).ConfigureAwait(false);
        Update(id, b => b with { Enabled = enabled });
    }

    private void Update(int id, Func<DebugBreakpoint, DebugBreakpoint> change)
    {
        lock (_gate)
            if (_breakpoints.TryGetValue(id, out var b)) _breakpoints[id] = change(b);
        Changed?.Invoke();
    }

    public Task ContinueAsync(CancellationToken cancel = default) => Run("-exec-continue", cancel);

    /// <summary>Paso por encima (F10).</summary>
    public Task StepOverAsync(CancellationToken cancel = default) => Run("-exec-next", cancel);

    /// <summary>Paso por dentro (F11).</summary>
    public Task StepIntoAsync(CancellationToken cancel = default) => Run("-exec-step", cancel);

    /// <summary>Paso hacia fuera (Mayús+F11).</summary>
    public Task StepOutAsync(CancellationToken cancel = default) => Run("-exec-finish", cancel);

    /// <summary>Ejecutar hasta el cursor: un punto de parada temporal en esa línea y seguir.</summary>
    public Task RunToAsync(string file, int line, CancellationToken cancel = default) =>
        Run($"-exec-until --source {MiText.Quote(GdbPath(file))} --line {line.ToString(CultureInfo.InvariantCulture)}", cancel);

    /// <summary>Pausa desde gdb (para la VM en el acto, sin esperar a la corrida). La pausa exacta la da el coordinador.</summary>
    public Task InterruptAsync(CancellationToken cancel = default) => Session.SendAsync("-exec-interrupt", cancel: cancel);

    private async Task Run(string command, CancellationToken cancel)
    {
        if (State == DebugState.Running) return;
        State = DebugState.Running;
        Changed?.Invoke();
        try
        {
            await Session.SendAsync(command, cancel: cancel).ConfigureAwait(false);
        }
        catch
        {
            State = DebugState.Stopped;
            Changed?.Invoke();
            throw;
        }
    }

    /// <summary>Las CPU (hilos de gdb) con su marco actual.</summary>
    public async Task<IReadOnlyList<DebugThread>> ThreadsAsync(CancellationToken cancel = default)
    {
        var r = await Session.SendAsync("-thread-info", cancel: cancel).ConfigureAwait(false);
        string? current = r.Results.Str("current-thread-id");
        var list = new List<DebugThread>();
        foreach (var t in r.Results["threads"]?.All() ?? [])
        {
            int id = t.Number("id") ?? 0;
            string name = t.Str("details") ?? t.Str("target-id") ?? $"hilo {id}";
            list.Add(new DebugThread(id, name, t["frame"] is { } f ? ReadFrame(f) : null, t.Str("id") == current));
        }
        return list;
    }

    /// <summary>La pila de un hilo, del marco 0 (el más interno) hacia fuera.</summary>
    public async Task<IReadOnlyList<DebugFrame>> FramesAsync(int threadId, int max = 64, CancellationToken cancel = default)
    {
        var r = await Session.SendAsync($"-stack-list-frames --thread {threadId.ToString(CultureInfo.InvariantCulture)} 0 {(max - 1).ToString(CultureInfo.InvariantCulture)}", cancel: cancel).ConfigureAwait(false);
        return [.. (r.Results["stack"]?.All("frame") ?? []).Select(ReadFrame)];
    }

    /// <summary>Argumentos y variables locales de un marco, con tipo y valor (las estructuras, desplegables por su objeto de gdb).</summary>
    public async Task<IReadOnlyList<DebugVariable>> LocalsAsync(int threadId, int frame, CancellationToken cancel = default)
    {
        string where = $"--thread {threadId.ToString(CultureInfo.InvariantCulture)} --frame {frame.ToString(CultureInfo.InvariantCulture)}";
        var r = await Session.SendAsync($"-stack-list-variables {where} --simple-values", cancel: cancel).ConfigureAwait(false);
        var list = new List<DebugVariable>();
        foreach (var v in r.Results["variables"]?.All() ?? [])
        {
            string name = v.Str("name") ?? "?";
            if (v.Str("value") is { } value)
            {
                list.Add(new DebugVariable(name, v.Str("type"), value, null, 0));
                continue;
            }
            // Sin valor simple (estructura, vector): un objeto de gdb para desplegarla.
            list.Add(await CreateAsync(name, where, cancel).ConfigureAwait(false));
        }
        return list;
    }

    /// <summary>Una expresión vigilada (o una global): un objeto de gdb que sigue su valor entre paradas.</summary>
    public Task<DebugVariable> WatchAsync(string expression, CancellationToken cancel = default) => CreateAsync(expression, null, cancel);

    private async Task<DebugVariable> CreateAsync(string expression, string? frameArgs, CancellationToken cancel)
    {
        // «@» crea un objeto flotante (se evalúa en el marco actual en cada parada); «*» lo ata al marco de ahora.
        string cmd = frameArgs is null ? $"-var-create - @ {MiText.Quote(expression)}" : $"-var-create {frameArgs} - * {MiText.Quote(expression)}";
        var r = await Session.TrySendAsync(cmd, cancel: cancel).ConfigureAwait(false);
        if (r.IsError) return new DebugVariable(expression, null, "<" + (r.ErrorMessage ?? "error") + ">", null, 0, expression);
        if (r.Results.Str("name") is { } created) lock (_gate) _varObjects.Add(created);
        return new DebugVariable(expression, r.Results.Str("type"), r.Results.Str("value"), r.Results.Str("name"), r.Results.Number("numchild") ?? 0, expression);
    }

    /// <summary>Los hijos de un objeto de gdb (campos de una estructura, elementos de un vector).</summary>
    public async Task<IReadOnlyList<DebugVariable>> ChildrenAsync(string varObject, CancellationToken cancel = default)
    {
        var r = await Session.SendAsync($"-var-list-children --simple-values {MiText.Quote(varObject)} 0 256", cancel: cancel).ConfigureAwait(false);
        return [.. (r.Results["children"]?.All("child") ?? []).Select(c =>
            new DebugVariable(c.Str("exp") ?? "?", c.Str("type"), c.Str("value"), c.Str("name"), c.Number("numchild") ?? 0))];
    }

    /// <summary>El valor actual de un objeto de gdb (los vigilados y las globales, tras cada parada).</summary>
    public async Task<string?> ValueAsync(string varObject, CancellationToken cancel = default)
    {
        await Session.TrySendAsync($"-var-update {MiText.Quote(varObject)}", cancel: cancel).ConfigureAwait(false);
        var r = await Session.TrySendAsync($"-var-evaluate-expression {MiText.Quote(varObject)}", cancel: cancel).ConfigureAwait(false);
        return r.IsError ? "<" + r.ErrorMessage + ">" : r.Results.Str("value");
    }

    public Task DeleteVarAsync(string varObject, CancellationToken cancel = default) => Session.TrySendAsync($"-var-delete {MiText.Quote(varObject)}", cancel: cancel);

    private readonly List<string> _varObjects = [];

    /// <summary>Borra en gdb los objetos de variables creados hasta ahora (con sus hijos): los paneles los crean de nuevo en cada parada.</summary>
    public async Task ReleaseVarsAsync(CancellationToken cancel = default)
    {
        string[] old;
        lock (_gate) { old = [.. _varObjects]; _varObjects.Clear(); }
        foreach (string v in old) await DeleteVarAsync(v, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Las variables globales (y estáticas de archivo) declaradas en los archivos de una carpeta: las del sketch, no las del núcleo ni
    /// de las bibliotecas (gdb las tiene todas: <c>-symbol-info-variables</c> las da agrupadas por archivo).
    /// </summary>
    public async Task<IReadOnlyList<string>> GlobalsInAsync(string folder, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var r = await Session.TrySendAsync("-symbol-info-variables", TimeSpan.FromMinutes(1), cancel).ConfigureAwait(false);
        if (r.IsError) return [];
        string root = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var names = new List<string>();
        foreach (var file in r.Results["symbols"]?["debug"]?.All() ?? [])
        {
            string? full = file.Str("fullname") ?? file.Str("filename");
            if (full is null || !Path.GetFullPath(full.Replace('/', Path.DirectorySeparatorChar)).StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var s in file["symbols"]?.All() ?? [])
                if (s.Str("name") is { Length: > 0 } name && !names.Contains(name)) names.Add(name);
        }
        return names;
    }

    /// <summary>Evalúa una expresión de C en el marco actual; el texto de gdb o null si no se puede.</summary>
    public async Task<string?> EvaluateAsync(string expression, CancellationToken cancel = default)
    {
        var r = await Session.TrySendAsync("-data-evaluate-expression " + MiText.Quote(expression), cancel: cancel).ConfigureAwait(false);
        return r.IsError ? null : r.Results.Str("value");
    }

    /// <summary>Un entero (dirección o número) de una expresión; null si no se puede evaluar.</summary>
    public async Task<ulong?> EvaluateNumberAsync(string expression, CancellationToken cancel = default) =>
        MiValue.ParseAddress(await EvaluateAsync($"(unsigned long)({expression})", cancel).ConfigureAwait(false));

    /// <summary>Lee <paramref name="count"/> bytes de memoria (o de registros de periféricos); null si gdb no puede.</summary>
    public async Task<byte[]?> ReadMemoryAsync(ulong address, int count, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var r = await Session.TrySendAsync($"-data-read-memory-bytes 0x{address:X} {count.ToString(CultureInfo.InvariantCulture)}", cancel: cancel).ConfigureAwait(false);
        if (r.IsError) return null;
        var bytes = new byte[count];
        bool any = false;
        foreach (var block in r.Results["memory"]?.All() ?? [])
        {
            if (block.Address("begin") is not { } begin || block.Str("contents") is not { } hex) continue;
            long off = (long)(begin - address);
            for (int i = 0; i + 1 < hex.Length && off + i / 2 < count; i += 2)
            {
                if (off + i / 2 < 0) continue;
                bytes[off + i / 2] = byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                any = true;
            }
        }
        return any ? bytes : null;
    }

    /// <summary>Archivo, línea y función de una dirección de código (para los marcos de las tareas que no corren).</summary>
    public async Task<DebugFrame?> LocateAsync(ulong address, CancellationToken cancel = default)
    {
        var r = await Session.TrySendAsync($"-data-disassemble -s 0x{address:X} -e 0x{address + 1:X} -- 1", cancel: cancel).ConfigureAwait(false);
        if (r.IsError) return null;
        foreach (var line in r.Results["asm_insns"]?.All() ?? [])
        {
            string? fn = line["line_asm_insn"]?.All().FirstOrDefault()?.Str("func-name");
            return new DebugFrame(0, address, fn, line.Str("fullname") ?? line.Str("file"), line.Number("line"));
        }
        return new DebugFrame(0, address, null, null, null);
    }

    private void OnStopped(MiRecord r)
    {
        var v = r.Results;
        var f = v["frame"] is { } fr ? ReadFrame(fr) : null;
        LastStop = new DebugStop(v.Str("reason") ?? "", v.Number("thread-id"), v.Number("bkptno"), f?.Address, f?.Function, f?.File, f?.Line, v.Str("signal-name"));
        State = v.Str("reason") is "exited" or "exited-normally" or "exited-signalled" ? DebugState.Exited : DebugState.Stopped;
        Changed?.Invoke();
    }

    private void OnNotified(MiRecord r)
    {
        if (r.Class == "breakpoint-modified" && r.Results["bkpt"] is { } b && b.Number("number") is { } id)
            Update(id, old => old with { Hits = b.Number("times") ?? old.Hits, Enabled = b.Str("enabled") != "n" });
    }

    private static DebugFrame ReadFrame(MiValue f) =>
        new(f.Number("level") ?? 0, f.Address("addr") ?? 0, f.Str("func"), f.Str("fullname") ?? f.Str("file"), f.Number("line"));

    private static DebugBreakpoint ReadBreakpoint(MiValue b, string file, int line) =>
        new(b.Number("number") ?? 0, b.Str("fullname") ?? file, b.Number("line") ?? line, b.Str("cond"), b.Number("ignore") ?? 0, b.Str("enabled") != "n",
            b.Number("times") ?? 0, b.Address("addr"), b.Str("func"));

    public void Dispose() => Session.Dispose();
}
