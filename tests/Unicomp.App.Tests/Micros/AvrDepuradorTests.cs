// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Debug;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// Depurar un Uno (F9) con avr-gdb contra el gdbstub del AVR, por la misma sesión que el botón Depurar: punto de parada en una línea del
/// .ino, el mundo congelado, una variable leída, pasos, y seguir. Omitida sin arduino-cli o sin avr-gdb.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AvrDepuradorTests(ITestOutputHelper output)
{
    public const string Sketch = """
        // Cuenta las vueltas y enciende el LED (y D8) en las pares.
        int vueltas = 0;

        void setup() {
          pinMode(13, OUTPUT);
          pinMode(8, OUTPUT);
        }

        void loop() {
          vueltas = vueltas + 1;
          digitalWrite(13, vueltas % 2 == 0);
          digitalWrite(8, vueltas % 2 == 0);
          delay(10);
        }
        """;

    private sealed class WorldPump : IDisposable
    {
        private readonly Thread _thread;
        private volatile bool _stop;

        public WorldPump(LiveSimulation live)
        {
            _thread = new Thread(() => { while (!_stop) { live.Advance(0.005); if (live.Halt is not null) Thread.Sleep(5); } }) { IsBackground = true };
            _thread.Start();
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join();
        }
    }

    private static async Task UntilStopped(McuDebugger gdb, TimeSpan limit)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (gdb.State != DebugState.Stopped)
        {
            Assert.True(clock.Elapsed < limit, $"avr-gdb no paró en {limit.TotalSeconds:0} s ({gdb.State})");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Un_Uno_para_en_una_linea_del_ino_ensena_la_variable_da_pasos_y_sigue()
    {
        if (QemuBench.Cli is not { } cli || AvrGdb.Find() is null) return;
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr-depurar", "vueltas");
        Directory.CreateDirectory(folder);
        string ino = Path.Combine(folder, "vueltas.ino");
        File.WriteAllText(ino, Sketch.ReplaceLineEndings("\n"));
        var tool = new ArduinoCli(cli, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr-depurar", "cache")).ForDebug();
        var build = await tool.BuildAsync(folder, "arduino:avr:uno");
        Assert.True(build.Ok, $"{build.Message}\n{build.Log}");

        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f9.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        var catalog = QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        using var host = new ModuleMcuHost(() => null) { DebugReference = "U1" };
        host.Load("U1", build.Image!, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr-depurar", "micros"));
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(c);
        live.Advance(0.001);
        using var pump = new WorldPump(live);
        using var session = await McuDebugSession.StartAsync(host, live, "U1", ArduinoCli.Elf(build.Image!), folder).WaitAsync(TimeSpan.FromMinutes(2));
        var gdb = session.Debugger;
        int line = Array.FindIndex(File.ReadAllLines(ino), l => l.Trim() == "vueltas = vueltas + 1;") + 1;
        // Con condición: el micro corrió desde el arranque hasta que gdb conectó, así que se para en la próxima vuelta múltiplo de 5.
        var bp = await gdb.AddBreakpointAsync("vueltas.ino", line, "vueltas % 5 == 0");
        output.WriteLine($"punto de parada {bp.Id} en {bp.Function} ({bp.File}:{bp.Line})");
        await gdb.ContinueAsync();
        await UntilStopped(gdb, TimeSpan.FromSeconds(60));
        var stop = gdb.LastStop!;
        output.WriteLine(stop.Describe());
        Assert.Equal("breakpoint-hit", stop.Reason);
        Assert.Equal(line, stop.Line);
        ulong v = (await gdb.EvaluateNumberAsync("vueltas"))!.Value;
        Assert.Equal(0ul, v % 5);
        // El mundo, quieto mientras está parado.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (live.Halt is null) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "el mundo no se congeló"); await Task.Delay(10); }
        double t = live.Snapshot!.Time;
        await Task.Delay(300);
        Assert.Equal(t, live.Snapshot!.Time);
        // Un paso por encima: una línea más abajo del loop (con -Og el compilador puede juntar la 10 con la 9), con vueltas una más.
        await gdb.StepOverAsync();
        await UntilStopped(gdb, TimeSpan.FromSeconds(30));
        Assert.Equal("end-stepping-range", gdb.LastStop!.Reason);
        Assert.InRange(gdb.LastStop!.Line ?? 0, line + 1, line + 2);
        Assert.Equal(v + 1, await gdb.EvaluateNumberAsync("vueltas"));
        // Seguir sin el punto de parada: el mundo vuelve a correr.
        await gdb.RemoveBreakpointAsync(bp.Id);
        await gdb.ContinueAsync();
        clock.Restart();
        while (live.Halt is not null || live.Snapshot!.Time <= t + 0.05) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "el mundo no siguió"); await Task.Delay(20); }
        // Revisión 3, 5: un punto de parada por pin en D8 (G8 sería la flash del ESP32 y se rechazaba) para el micro y el mundo al subir.
        Assert.Same(Unicomp.Core.Cosim.McuFamily.Avr, session.Family);
        var pin = new PinBreakpoint(8, Fall: false, Rise: true);
        Assert.True(session.AddPinBreakpoint(pin));
        Assert.Equal("D8 sube", pin.Describe(session.Family));
        await UntilStopped(gdb, TimeSpan.FromSeconds(30));
        clock.Restart();
        while (live.Halt is null) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "el pin no congeló el mundo"); await Task.Delay(10); }
        Assert.True(session.RemovePinBreakpoint(8));
        await session.StopAsync();
    }
}
