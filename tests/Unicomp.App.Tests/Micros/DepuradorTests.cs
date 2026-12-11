// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Circuit;
using Unicomp.Core.Debug;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// F3 con el firmware real de la estación en QEMU y el gdb de Espressif por GDB/MI: parar en la ISR del viento enseña
/// <c>dt_previo</c> (el periodo de los pulsos del KY-024) y el mundo queda congelado en ese instante: el osciloscopio no avanza y
/// su traza acaba en el flanco de bajada de DO que disparó la ISR.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DepuradorTests(ITestOutputHelper output)
{
    private const string Micro = "M1";

    /// <summary>
    /// El mundo corre en su hilo (como el de la App) mientras gdb habla con el micro: conectar para la VM y eso necesita que el
    /// mundo suelte la corrida siguiente.
    /// </summary>
    private sealed class WorldPump : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _stop;

        public WorldPump(LiveSimulation live)
        {
            _thread = new Thread(() => { while (!_stop) { live.Advance(0.01); if (live.Halt is not null) Thread.Sleep(5); } }) { IsBackground = true };
            _thread.Start();
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join();
        }
    }

    private static async Task UntilStopped(McuDebugger gdb, TimeSpan limit, Func<string>? state = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (gdb.State != DebugState.Stopped)
        {
            Assert.True(clock.Elapsed < limit, $"gdb no paró en {limit.TotalSeconds:0} s ({gdb.State}; {state?.Invoke()})");
            await Task.Delay(50);
        }
    }

    [GdbFact]
    public async Task F3_parar_en_la_ISR_del_viento_ensena_dt_previo_y_el_osciloscopio_quieto()
    {
        var host = new ModuleMcuHost(() => QemuBench.Module) { DebugReference = Micro };
        host.Load(Micro, QemuBench.StationImage, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-depurador"), ArduinoCli.SoftApPassword(QemuBench.Sketch!));
        var live = new LiveSimulation(QemuBench.Catalog) { Micros = host };
        live.Set(QemuBench.Station());
        // 20 km/h: el KY-024 da 13,78 imanes por segundo; el periodo entre bajadas de DO es 1/13,78 s.
        const double kmh = 20;
        double hz = kmh / 1.4514158;
        live.SetStimulus("M3", hz);
        live.SetScopeNodes(live.Node(new PinRef(Micro, "G27")));
        live.Advance(0.0001);
        var micro = host.Micro(Micro)!;
        Assert.True(micro.WaitReady(), micro.Fault?.Message);
        Assert.True(micro.SupportsDebug, "el módulo no habla el layout 1.1 (hace falta el parche 0005)");
        int port = micro.GdbPort ?? throw new InvalidOperationException("sin puerto de gdb");

        var (session, process) = XtensaGdb.Start(XtensaGdb.Find()!, host.Job);
        using var gdb = new McuDebugger(session);
        using var pump = new WorldPump(live);
        try
        {
            string elf = ArduinoCli.Elf(QemuBench.StationImage);
            Assert.True(File.Exists(elf), "falta el ELF junto a la imagen de la caché");
            await gdb.ConnectAsync(elf, "127.0.0.1", port).WaitAsync(TimeSpan.FromMinutes(3));
            string ino = Path.Combine(QemuBench.Sketch!, "estacion_meteo.ino");
            int line = Array.FindIndex(File.ReadAllLines(ino), l => l.Trim() == "dt_previo = dt;") + 1;
            Assert.True(line > 0, "no está «dt_previo = dt;» en el sketch");
            // Condicional y con contador: el primer flanco tras attachInterrupt puede no ser de un imán (el pin se configura), así que
            // se saltan los tres primeros con dt_previo puesto; desde ahí dt_previo es un periodo entero.
            // Por el nombre: la imagen sale de la caché por contenido y su ELF puede traer la ruta del árbol que la compiló.
            var bp = await gdb.AddBreakpointAsync(Path.GetFileName(ino), line, "dt_previo > 0", ignoreCount: 3);
            output.WriteLine($"punto de parada {bp.Id} en {bp.Function} 0x{bp.Address:X8} ({Path.GetFileName(bp.File)}:{bp.Line})");
            await gdb.ContinueAsync();
            await UntilStopped(gdb, TimeSpan.FromMinutes(6),
                () => $"t = {live.Snapshot?.Time:0.000} s, parado {micro.Halted}, silencio {micro.Silence.TotalSeconds:0.0} s, fallo {micro.Fault?.Message}, serie {live.Serial(Micro).Length} B");
            var stop = gdb.LastStop!;
            output.WriteLine(stop.Describe());
            Assert.Equal("breakpoint-hit", stop.Reason);
            Assert.StartsWith("isrViento", stop.Function);

            ulong dtPrev = (await gdb.EvaluateNumberAsync("dt_previo"))!.Value;
            double expected = 1e6 / hz;
            output.WriteLine($"dt_previo = {dtPrev} µs (1/{hz:0.000} Hz = {expected:0} µs)");
            Assert.InRange(dtPrev, expected * 0.99, expected * 1.01);

            // El mundo, quieto en el instante de la parada.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (live.Halt is null)
            {
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30),
                    $"el mundo no se congeló: Halted {micro.Halted}, silencio {micro.Silence.TotalSeconds:0.0} s, t = {live.Snapshot?.Time}, fallo {micro.Fault?.Message}");
                await Task.Delay(20);
            }
            var halt = live.Halt!;
            var before = live.Scope.Snapshot([0], halt.SamplesAhead)[0];
            double time = live.Snapshot!.Time;
            await Task.Delay(1500);
            var after = live.Scope.Snapshot([0], live.Halt!.SamplesAhead)[0];
            Assert.Equal(before.Length, after.Length);
            Assert.Equal(time, live.Snapshot!.Time);
            Assert.Equal(halt.Seconds, time, 9);
            // La traza acaba justo antes del flanco de bajada de DO (G27) que disparó la ISR: la última muestra que se ve (el final del
            // paso del MNA anterior a la parada) está alta, y la primera que el mundo ya calculó tras la parada (la que se deja fuera), baja.
            double vdd = 3.3;
            var full = live.Scope.Snapshot([0], 0)[0];
            output.WriteLine($"parado en t = {halt.Seconds:0.000000} s; últimas muestras de G27: {string.Join(" ", before[^3..].Select(v => v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)))} V | tras la parada: {full[before.Length].ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} V");
            Assert.True(before[^1] > 0.75 * vdd, "G27 debería estar en alto justo antes de la parada");
            Assert.True(full[before.Length] < 0.25 * vdd, "el paso que contiene la parada debería acabar con G27 en bajo");

            // Al seguir, el mundo vuelve a correr.
            await gdb.RemoveBreakpointAsync(bp.Id);
            await gdb.ContinueAsync();
            clock.Restart();
            while (live.Halt is not null || live.Snapshot!.Time <= time + 0.01) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "el mundo no siguió"); await Task.Delay(50); }
        }
        finally
        {
            pump.Dispose();
            try { process.Kill(); } catch (InvalidOperationException) { }
            live.Dispose();
            host.Dispose();
        }
    }

    /// <summary>
    /// Un sketch de dentro del montaje se materializa en otra carpeta temporal en cada sesión, pero la caché por contenido sirve el
    /// ELF compilado en la primera: sus nombres de archivo son los de aquella carpeta. Los puntos de parada que pone la pestaña
    /// Código (con la ruta de ahora) tienen que ponerse y parar igual, y la parada tiene que decir un archivo de la carpeta de ahora.
    /// </summary>
    [GdbFact]
    public Task F3_un_sketch_en_otra_carpeta_que_la_compilada_pone_sus_puntos_de_parada_y_gdb_para_en_ellos() => StopInCopy(copy => copy);

    /// <summary>
    /// Lo mismo cuando la sesión no sabe dónde está la copia: la App pasó una vez el nombre lógico del sketch dentro del montaje
    /// («codigo/U1/…», relativo al directorio de trabajo) y no la carpeta de trabajo. El punto de parada se pone igual, por el nombre del archivo.
    /// </summary>
    [GdbFact]
    public Task F3_los_puntos_de_parada_se_ponen_aunque_la_carpeta_que_se_dice_no_sea_la_de_la_copia() => StopInCopy(_ => ArduinoCli.SketchFolder("codigo/U1/estacion_meteo"), checkFile: false);

    /// <summary>
    /// Con «Optimizar para depurar» (-Og): la imagen sale de la carpeta de compilación aparte de -Og (<c>build-og</c>), compilada una vez en una
    /// carpeta fija; la copia de la sesión la toma de la caché y depura igual. -Og puede mover la línea del punto de parada: se mira la función.
    /// </summary>
    [GdbFact]
    public Task F3_con_Og_un_sketch_en_otra_carpeta_tambien_para_en_su_punto_de_parada() => StopInCopy(copy => copy, optimize: true);

    private static string CopySketch(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (string f in Directory.EnumerateFiles(QemuBench.Sketch!)) File.Copy(f, Path.Combine(folder, Path.GetFileName(f)), overwrite: true);
        return folder;
    }

    private async Task StopInCopy(Func<string, string> statedFolder, bool checkFile = true, bool optimize = false)
    {
        const string Fqbn = "esp32:esp32:nodemcu-32s";
        var cli = new ArduinoCli(QemuBench.Cli!, QemuBench.StationCache);
        string image = QemuBench.StationImage;
        if (optimize)
        {
            cli = cli.ForDebug();
            var first = await cli.BuildAsync(CopySketch(Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "depurar-og", "estacion_meteo")), Fqbn);
            Assert.True(first.Ok, $"No compiló con -Og: {first.Message}\n{first.Log}");
            image = first.Image!;
        }
        string copy = CopySketch(Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "otra-sesion-" + Guid.NewGuid().ToString("N")[..8], "estacion_meteo"));
        var rebuilt = await cli.BuildAsync(copy, Fqbn);
        Assert.True(rebuilt.Cached && rebuilt.Image == image, "la copia debería salir de la caché por contenido");
        Assert.False(string.Equals(Path.GetFullPath(copy), Path.GetFullPath(ArduinoCli.ElfSource(image)!), StringComparison.OrdinalIgnoreCase));

        var host = new ModuleMcuHost(() => QemuBench.Module) { DebugReference = Micro };
        host.Load(Micro, image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-depurador-otra"), ArduinoCli.SoftApPassword(copy));
        var live = new LiveSimulation(QemuBench.Catalog) { Micros = host };
        live.Set(QemuBench.Station());
        live.SetStimulus("M3", 20 / 1.4514158);
        live.Advance(0.0001);
        using var pump = new WorldPump(live);
        McuDebugSession? session = null;
        try
        {
            session = await McuDebugSession.StartAsync(host, live, Micro, ArduinoCli.Elf(image), statedFolder(copy)).WaitAsync(TimeSpan.FromMinutes(3));
            string ino = Path.Combine(copy, "estacion_meteo.ino");
            int line = Array.FindIndex(File.ReadAllLines(ino), l => l.Trim() == "dt_previo = dt;") + 1;
            Assert.True(line > 0, "no está «dt_previo = dt;» en el sketch");
            var bp = await session.Debugger.AddBreakpointAsync(ino, line);
            output.WriteLine($"punto de parada {bp.Id} en {bp.Function} 0x{bp.Address:X8} ({bp.File}:{bp.Line})");
            await session.Debugger.ContinueAsync();
            await UntilStopped(session.Debugger, TimeSpan.FromMinutes(6), () => $"t = {live.Snapshot?.Time:0.000} s");
            var stop = session.Debugger.LastStop!;
            output.WriteLine(stop.Describe() + " " + stop.File);
            Assert.Equal("breakpoint-hit", stop.Reason);
            Assert.StartsWith("isrViento", stop.Function);
            if (!optimize) Assert.Equal(line, stop.Line);
            if (checkFile) Assert.StartsWith(Path.GetFullPath(copy), Path.GetFullPath(stop.File!), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            pump.Dispose();
            if (session is not null) await session.StopAsync();
            live.Dispose();
            host.Dispose();
        }
    }
}

/// <summary>Como <see cref="QemuFactAttribute"/>, y además con el gdb de Espressif del núcleo esp32.</summary>
[SupportedOSPlatform("windows")]
public sealed class GdbFactAttribute : FactAttribute
{
    public GdbFactAttribute() => Skip = QemuBench.Missing ?? (XtensaGdb.Find() is null ? "falta xtensa-esp-elf-gdb (viene con el núcleo esp32 de Arduino)" : null)
        ?? (WithDebugger(QemuBench.Module!) ? null : "el módulo del ESP32 no lleva el parche 0005 (depurador): build\\compilar-qemu-esp32.ps1, o UNICOMP_MODULO_ESP32 con uno que lo lleve");

    /// <summary>El módulo se compiló con el parche 0005 (lo dice su parches.txt).</summary>
    private static bool WithDebugger(string exe)
    {
        string list = Path.Combine(Path.GetDirectoryName(exe)!, "parches.txt");
        return File.Exists(list) && File.ReadAllText(list).Contains("0005-", StringComparison.Ordinal);
    }
}
