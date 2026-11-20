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
        var gdb = new FakeGdb
        {
            Answer = c => !c.StartsWith("-break-insert", StringComparison.Ordinal) ? ""
                : c.Contains("--source \"C:/Temp/Unicomp/codigo/sesion2/servo_boton.ino\"", StringComparison.Ordinal) ? "error:No source file named C:/Temp/Unicomp/codigo/sesion2/servo_boton.ino."
                : "bkpt={number=\"1\",enabled=\"y\",addr=\"0x400d1234\",func=\"loop\",times=\"0\",line=\"13\"}",
        };
        using var session = new GdbMiSession(gdb.Reader(), gdb);
        using var debugger = new McuDebugger(session);
        var bp = await debugger.AddBreakpointAsync(@"C:\Temp\Unicomp\codigo\sesion2\servo_boton.ino", 13, "g > 3");
        Assert.Equal(1, bp.Id);
        Assert.Contains("-break-insert -c \"g > 3\" --source \"servo_boton.ino\" --line 13", gdb.Commands);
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
