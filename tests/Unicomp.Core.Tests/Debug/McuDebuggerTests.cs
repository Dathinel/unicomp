// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;
using System.Text;
using Unicomp.Core.Debug;

namespace Unicomp.Core.Tests.Debug;

/// <summary>Las órdenes que McuDebugger manda a gdb, contra un gdb falso que contesta por guion.</summary>
public sealed class McuDebuggerTests
{
    /// <summary>Un gdb falso: guarda cada orden (sin ficha) y contesta con <c>^done</c> y lo que diga <see cref="Answer"/>.</summary>
    private sealed class FakeGdb : TextWriter
    {
        private readonly StringBuilder _line = new();
        public readonly BlockingCollection<string> Output = [];
        public readonly ConcurrentQueue<string> Commands = new();
        public Func<string, string> Answer { get; set; } = _ => "";
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value != '\n') { _line.Append(value); return; }
            string text = _line.ToString();
            _line.Clear();
            int digits = 0;
            while (digits < text.Length && char.IsAsciiDigit(text[digits])) digits++;
            string command = text[digits..];
            Commands.Enqueue(command);
            string extra = Answer(command);
            if (extra.StartsWith("error:", StringComparison.Ordinal)) Output.Add(text[..digits] + "^error,msg=\"" + extra[6..] + "\"");
            else Output.Add(text[..digits] + "^done" + (extra.Length > 0 ? "," + extra : ""));
        }

        public TextReader Reader() => new QueueReader(Output);

        private sealed class QueueReader(BlockingCollection<string> lines) : TextReader
        {
            public override string? ReadLine() => lines.TryTake(out var l, Timeout.Infinite) ? l : null;
        }
    }

    [Fact]
    public async Task Las_locales_que_son_estructuras_crean_su_objeto_en_el_hilo_y_el_marco_y_se_borran_al_refrescar()
    {
        var gdb = new FakeGdb
        {
            Answer = c => c.StartsWith("-stack-list-variables", StringComparison.Ordinal) ? "variables=[{name=\"n\",type=\"int\",value=\"3\"},{name=\"m\",type=\"marca_t\"}]"
                : c.StartsWith("-var-create", StringComparison.Ordinal) ? "name=\"var1\",numchild=\"2\",value=\"{...}\",type=\"marca_t\""
                : "",
        };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);

        var locals = await debugger.LocalsAsync(2, 1);

        Assert.Equal(["n", "m"], locals.Select(v => v.Name));
        Assert.Equal("var1", locals[1].VarObject);
        Assert.Contains("-var-create --thread 2 --frame 1 - * \"m\"", gdb.Commands);
        await debugger.ReleaseVarsAsync();
        Assert.Contains("-var-delete \"var1\"", gdb.Commands);
        gdb.Output.CompleteAdding();
    }

    [Fact]
    public async Task Los_fuentes_movidos_van_por_substitute_path_con_las_rutas_entre_comillas()
    {
        var gdb = new FakeGdb();
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        await debugger.SubstitutePathAsync(@"C:\Temp\copia de estacion", @"D:\Programas de uso libre\estacion");
        Assert.Contains("-interpreter-exec console \"set substitute-path \\\"C:/Temp/copia de estacion\\\" \\\"D:/Programas de uso libre/estacion\\\"\"", gdb.Commands);
        gdb.Output.CompleteAdding();
    }

    /// <summary>
    /// Un sketch de dentro del montaje se saca a otra carpeta temporal cada sesión y el ELF de la caché trae la de la primera: gdb no conoce
    /// la ruta de ahora («No source file named»), pero sí el archivo por su nombre.
    /// </summary>
    [Fact]
    public async Task Un_punto_de_parada_en_una_ruta_que_el_ELF_no_trae_se_pone_por_el_nombre_del_archivo()
    {
        var gdb = new FakeGdb { Answer = ElfWith("C:/Temp/Unicomp/codigo/sesion1/U1/servo_boton/servo_boton.ino") };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        var bp = await debugger.AddBreakpointAsync(@"C:\Temp\Unicomp\codigo\sesion2\U1\servo_boton\servo_boton.ino", 13, "g > 3");
        Assert.Equal(1, bp.Id);
        Assert.Contains("-break-insert -c \"g > 3\" --source \"U1/servo_boton/servo_boton.ino\" --line 13", gdb.Commands);
        gdb.Output.CompleteAdding();
    }

    [Fact]
    public async Task Un_punto_de_parada_en_un_archivo_que_no_existe_sigue_fallando()
    {
        var gdb = new FakeGdb { Answer = c => c.StartsWith("-break-insert", StringComparison.Ordinal) ? "error:No source file named otro.ino." : "" };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        await Assert.ThrowsAsync<MiException>(() => debugger.AddBreakpointAsync(@"C:\Temp\otro.ino", 3));
        gdb.Output.CompleteAdding();
    }

    /// <summary>
    /// Un gdb con esas fuentes en el ELF: <c>-break-insert --source X</c> casa X con el final del nombre de cada una (por componentes),
    /// como hace gdb; una sola da su punto, varias dan <c>addr="&lt;MULTIPLE&gt;"</c> y una tupla por ubicación, sin nombre.
    /// </summary>
    private static Func<string, string> ElfWith(params string[] sources) => c =>
    {
        if (!c.StartsWith("-break-insert", StringComparison.Ordinal)) return "";
        int from = c.IndexOf("--source \"", StringComparison.Ordinal) + "--source \"".Length;
        string query = c[from..c.IndexOf('"', from)];
        var hits = sources.Where(s => s == query || s.EndsWith("/" + query, StringComparison.OrdinalIgnoreCase)).ToList();
        string Place(string number, string file) => $"number=\"{number}\",enabled=\"y\",addr=\"0x400d1234\",func=\"f\",file=\"control.cpp\",fullname=\"{file}\",line=\"30\"";
        return hits.Count switch
        {
            0 => $"error:No source file named {query}.",
            1 => $"bkpt={{{Place("1", hits[0])},times=\"0\"}}",
            _ => "bkpt={number=\"1\",enabled=\"y\",addr=\"<MULTIPLE>\",times=\"0\"}," + string.Join(",", hits.Select((h, i) => "{" + Place($"1.{i + 1}", h) + "}")),
        };
    };

    /// <summary>
    /// Ucrev3, hallazgo 3: con dos <c>control.cpp</c> en carpetas distintas, el reintento va de la ruta más larga a la más corta y
    /// se queda con la primera que gdb conoce: <c>src/a/control.cpp</c>, no el nombre suelto (que casaría con las dos).
    /// </summary>
    [Fact]
    public async Task Un_punto_de_parada_en_una_ruta_que_el_ELF_no_trae_prueba_sufijos_de_la_ruta_antes_que_el_nombre_suelto()
    {
        var gdb = new FakeGdb { Answer = ElfWith("C:/Temp/Unicomp/sesion1/src/a/control.cpp", "C:/Temp/Unicomp/sesion1/src/b/control.cpp") };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        var bp = await debugger.AddBreakpointAsync(@"C:\Temp\Unicomp\sesion2\src\a\control.cpp", 30).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("C:/Temp/Unicomp/sesion1/src/a/control.cpp", bp.File);
        Assert.Contains("-break-insert --source \"src/a/control.cpp\" --line 30", gdb.Commands);
        Assert.DoesNotContain("-break-insert --source \"control.cpp\" --line 30", gdb.Commands);
        gdb.Output.CompleteAdding();
    }

    /// <summary>Ucrev3, hallazgo 3: si solo queda el nombre suelto y casa con varias fuentes, no se acepta a ciegas: falla diciéndolo.</summary>
    [Fact]
    public async Task Un_punto_de_parada_que_solo_casa_por_el_nombre_con_varias_fuentes_falla_y_lo_dice()
    {
        var gdb = new FakeGdb { Answer = ElfWith("C:/Temp/Unicomp/sesion1/src/a/control.cpp", "C:/Temp/Unicomp/sesion1/src/b/control.cpp") };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        var e = await Assert.ThrowsAsync<MiException>(() => debugger.AddBreakpointAsync(@"C:\Temp\Unicomp\sesion2\src\c\control.cpp", 30).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("control.cpp", e.Message, StringComparison.Ordinal);
        Assert.Contains("2 fuentes", e.Message, StringComparison.Ordinal);
        // Y no deja el punto puesto en las dos.
        Assert.Contains("-break-delete 1", gdb.Commands);
        gdb.Output.CompleteAdding();
    }

    /// <summary>
    /// Ucrev4, hallazgo 3: un único <c>control.cpp</c> en otra carpeta (el ELF no tiene el pedido) no se acepta por casar con el nombre
    /// suelto: tiene que conservar al menos la carpeta y el archivo del pedido (<c>a/control.cpp</c>).
    /// </summary>
    [Fact]
    public async Task Un_punto_de_parada_en_un_unico_homonimo_de_otra_carpeta_no_se_acepta()
    {
        var gdb = new FakeGdb { Answer = ElfWith("C:/Temp/Unicomp/sesion1/src/b/control.cpp") };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        var e = await Assert.ThrowsAsync<MiException>(() => debugger.AddBreakpointAsync(@"C:\Temp\Unicomp\sesion2\src\a\control.cpp", 30).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("a/control.cpp", e.Message, StringComparison.Ordinal);
        Assert.Empty(debugger.Breakpoints);
        gdb.Output.CompleteAdding();
    }

    /// <summary>Un gdb con inventario: <c>-break-insert</c> deja el punto 1 y <c>-break-delete</c> lo quita, o falla si se le dice.</summary>
    private static Func<string, string> WithInventory(Func<string, string> elf, HashSet<int> inventory, Func<bool> failDelete) => c =>
    {
        if (c.StartsWith("-break-delete", StringComparison.Ordinal))
        {
            if (failDelete()) return "error:Command aborted.";
            inventory.Remove(int.Parse(c["-break-delete ".Length..].Trim(), System.Globalization.CultureInfo.InvariantCulture));
            return "";
        }

        string r = elf(c);
        if (r.StartsWith("bkpt=", StringComparison.Ordinal)) inventory.Add(1);
        return r;
    };

    /// <summary>
    /// Ucrev4, hallazgo 4: el punto ambiguo que se quita deja a gdb y a la lista vacíos; si gdb no llega a quitarlo, sigue en la lista (con
    /// su id, para quitarlo desde ahí) y el error lo dice.
    /// </summary>
    [Fact]
    public async Task Un_punto_ambiguo_que_gdb_no_llega_a_quitar_queda_en_la_lista_y_el_error_lo_dice()
    {
        var inventory = new HashSet<int>();
        bool failDelete = false;
        var gdb = new FakeGdb { Answer = WithInventory(ElfWith("C:/Temp/Unicomp/sesion1/src/a/control.cpp", "C:/Temp/Unicomp/sesion1/src/b/control.cpp"), inventory, () => failDelete) };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        string requested = @"C:\Temp\Unicomp\sesion2\src\c\control.cpp";

        await Assert.ThrowsAsync<MiException>(() => debugger.AddBreakpointAsync(requested, 30).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(inventory);
        Assert.Empty(debugger.Breakpoints);

        failDelete = true;
        var e = await Assert.ThrowsAsync<MiException>(() => debugger.AddBreakpointAsync(requested, 30).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Contains("sigue activo", e.Message, StringComparison.Ordinal);
        Assert.Contains(1, inventory);
        Assert.Equal([1], debugger.Breakpoints.Select(b => b.Id));
        gdb.Output.CompleteAdding();
    }

    /// <summary>La espera larga de depurar (gdb leyendo los símbolos) ya no es un «Conectando» sin más: cuenta sus fases (diseno-progreso.md).</summary>
    [Fact]
    public async Task Connecting_reports_the_symbols_and_the_connection_as_phases()
    {
        var gdb = new FakeGdb();
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        using var progress = new Unicomp.Core.Progress.OperationProgress("Depurando", [new("depurar.simbolos", "leyendo los símbolos", 25), new("depurar.conectar", "conectando", 2)]);
        var keys = new List<string>();
        progress.Changed += () => { lock (keys) keys.Add(progress.Snapshot().PhaseKey); };
        await debugger.ConnectAsync("estacion.elf", "127.0.0.1", 1234, progress);
        lock (keys) Assert.Equal(["depurar.simbolos", "depurar.conectar"], keys.Where(k => k.Length > 0).Distinct());
        Assert.Contains("-file-exec-and-symbols \"estacion.elf\"", gdb.Commands);
        gdb.Output.CompleteAdding();
    }

    [Fact]
    public async Task Los_aciertos_de_un_punto_de_parada_son_los_que_dice_gdb_sin_contarlos_dos_veces()
    {
        var gdb = new FakeGdb { Answer = c => c.StartsWith("-break-insert", StringComparison.Ordinal) ? "bkpt={number=\"1\",enabled=\"y\",addr=\"0x400d1234\",func=\"isrViento\",times=\"0\",line=\"101\"}" : "" };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        await debugger.ConnectAsync("estacion.elf", "127.0.0.1", 1234);
        var bp = await debugger.AddBreakpointAsync("estacion_meteo.ino", 101);
        var stopped = new TaskCompletionSource();
        debugger.Changed += () => { if (debugger.State == DebugState.Stopped) stopped.TrySetResult(); };

        gdb.Output.Add("=breakpoint-modified,bkpt={number=\"1\",enabled=\"y\",times=\"1\"}");
        gdb.Output.Add("*stopped,reason=\"breakpoint-hit\",bkptno=\"1\",thread-id=\"1\",frame={addr=\"0x400d1234\",func=\"isrViento\",line=\"101\"}");
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, debugger.Breakpoints.Single(b => b.Id == bp.Id).Hits);
        gdb.Output.CompleteAdding();
    }
}
