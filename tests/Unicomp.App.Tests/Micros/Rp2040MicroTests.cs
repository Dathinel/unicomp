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
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Debug;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// La Pico en la App (F10): el FQBN de su tarjeta, «Compilar y cargar» con Arduino-Pico (el UF2 en la caché, el RP2040 abierto en el
/// proceso), MicroPython con los archivos del micro por el REPL del monitor (y la flash que se conserva al rearmar) y depurar con
/// arm-none-eabi-gdb. Lo que necesita arduino-cli, el UF2 de MicroPython o el gdb se omite sin ellos.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Rp2040MicroTests(ITestOutputHelper output)
{
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f10.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    private static string Temp(params string[] parts) => Path.Combine([Path.GetTempPath(), "unicomp-pruebas", "rp2040-app", .. parts]);

    [Fact]
    public void La_Pico_se_compila_para_su_FQBN_y_se_emula()
    {
        Assert.Equal("rp2040:rp2040:rpipico", ArduinoCli.Fqbn(s_catalog.Value.Get("Placa_Pico")));
        Assert.Equal("rp2040:rp2040:rpipicow", ArduinoCli.Fqbn(s_catalog.Value.Get("Placa_Pico_W")));
        Assert.True(ArduinoCli.Emulable("rp2040:rp2040:rpipico") && ArduinoCli.IsRp2040("rp2040:rp2040:rpipico"));
        Assert.False(ArduinoCli.Emulable("rp2040:rp2040:adafruit_feather_rp2350"));
        Assert.Equal(".ino.uf2", ArduinoCli.ImageSuffix("rp2040:rp2040:rpipico"));
        Assert.Equal("rp2040", ArduinoCli.FamilyOf("rp2040:rp2040:rpipico"));
        Assert.Same(FirmwareCatalog.RpiPico, MicroBench.Package(s_catalog.Value.Get("Placa_Pico")));
        Assert.Same(FirmwareCatalog.RpiPicoW, MicroBench.Package(s_catalog.Value.Get("Placa_Pico_W")));
        Assert.Contains(FirmwareCatalog.RpiPico, FirmwareCatalog.All);
    }

    [Fact]
    public async Task Blink_compilado_para_la_Pico_se_carga_y_enciende_el_LED()
    {
        if (QemuBench.Cli is not { } cli) return;
        string folder = Temp("parpadeo");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "parpadeo.ino"), "void setup(){pinMode(15,OUTPUT);}\nvoid loop(){digitalWrite(15,HIGH);delay(250);digitalWrite(15,LOW);delay(250);}\n");
        var tool = new ArduinoCli(cli, Temp("cache"));
        var build = await tool.BuildAsync(folder, "rp2040:rp2040:rpipico");
        Assert.True(build.Ok, $"{build.Message}\n{build.Log}");
        Assert.True(Unicomp.Core.Rp2040.Rp2040Image.IsUf2(File.ReadAllBytes(build.Image!)));
        Assert.True(File.Exists(ArduinoCli.Elf(build.Image!)));
        Assert.True((await tool.BuildAsync(folder, "rp2040:rp2040:rpipico")).Cached);

        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(new PinRef("U1", "GP15"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("D1", "A"));
        c.Connect(new PinRef("D1", "K"), new PinRef("U1", "GND"));
        using var host = new ModuleMcuHost(() => null);
        host.Load("U1", build.Image!, Temp("micros"));
        Assert.True(host.IsRp2040("U1"));
        using var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(c);
        Assert.True(live.Advance(0.1).Current("D1") > 0.002);
        Assert.True(live.Advance(0.25).Current("D1") < 0.001);
        Assert.NotNull(host.Rp2040("U1"));
        Assert.Null(host.Rp2040("U1")!.Fault);
        Assert.Null(host.Micro("U1"));
    }

    [Fact]
    public void MicroPython_en_la_Pico_sube_lista_y_baja_archivos_y_los_conserva_al_rearmar()
    {
        var store = new FirmwareStore(Temp("firmware"), FirmwareStore.DevelopmentFolder());
        if (!store.IsInstalled(FirmwareCatalog.RpiPico)) return;
        string flash = store.BuildFlashImage(FirmwareCatalog.RpiPico, Temp("micropython"));
        Assert.Equal(2 * 1024 * 1024, new FileInfo(flash).Length);
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        using var host = new ModuleMcuHost(() => null);
        host.Load("U1", flash, Temp("micros-py"));
        using var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.3);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using (var link = new SimulationReplLink(live, "U1"))
        {
            var repl = new RawRepl(link);
            repl.Enter();
            var files = new ReplFiles(repl);
            files.Put("/main.py", "print('hola desde la Pico')\n");
            Assert.Contains(files.List("/"), f => f.Name == "main.py");
            Assert.Equal("print('hola desde la Pico')\n", files.GetText("/main.py"));
            repl.Leave();
        }
        output.WriteLine($"archivos en {clock.Elapsed.TotalSeconds:0.0} s de pared");
        // Rearmar: el micro de antes guarda su flash y el nuevo la lee (el main.py sigue y corre al arrancar).
        live.Reset();
        live.Advance(1.0);
        output.WriteLine(live.Serial("U1"));
        using (var link = new SimulationReplLink(live, "U1"))
        {
            var repl = new RawRepl(link);
            repl.Enter();
            Assert.Contains(new ReplFiles(repl).List("/"), f => f.Name == "main.py");
            repl.Leave();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("dist/biblioteca/catalogo.json")]
    [InlineData("dist/paquetes/biblioteca/unicomp-micros/catalogo.json")]
    public void MicroPython_en_la_Pico_W_ejecuta_main_y_enciende_el_LED_del_montaje(string? catalogPath)
    {
        var store = new FirmwareStore(Temp("firmware"), FirmwareStore.DevelopmentFolder());
        if (!store.IsInstalled(FirmwareCatalog.RpiPicoW)) return;
        var catalog = catalogPath is null ? s_catalog.Value
            : CatalogJson.ReadFile(Path.Combine(Theme.NoLooseColorsTest.RepositoryRoot(), catalogPath));
        string folder = Temp("pico-w", Guid.NewGuid().ToString("N"));
        string flash = store.BuildFlashImage(FirmwareCatalog.RpiPicoW, folder);
        var circuit = new Circuit();
        circuit.Components.Add(new ComponentInstance("U1", "Placa_Pico_W"));
        using var host = new ModuleMcuHost(() => null);
        host.Load("U1", flash, Path.Combine(folder, "micros"));
        using var live = new LiveSimulation(catalog) { Micros = host };
        live.Set(circuit);
        live.Advance(0.3);
        using var link = new SimulationReplLink(live, "U1");
        var repl = new RawRepl(link);
        repl.Enter();
        new ReplFiles(repl).Put("/main.py", """
            from machine import Pin
            import network
            Pin('LED', Pin.OUT).on()
            w = network.WLAN(network.STA_IF)
            w.active(True)
            print('scan', w.scan())
            """);
        repl.Leave();
        repl.SoftReset();
        double start = live.Snapshot!.Time;
        while (!live.Serial("U1").Contains("scan []", StringComparison.Ordinal) && live.Snapshot!.Time - start < 10)
            live.Advance(0.02);
        output.WriteLine(live.Serial("U1"));
        output.WriteLine($"WL_GPIO0: {host.Rp2040("U1")!.Chip.Cyw43!.Gpio(0)}; LED declarado: {catalog.Get("Placa_Pico_W").Electrical.Mcu!.BuiltinLed}");
        Assert.Null(host.Rp2040("U1")!.Fault);
        Assert.Contains("scan []", live.Serial("U1"), StringComparison.Ordinal);
        Assert.True(host.Rp2040("U1")!.Chip.Cyw43!.Gpio(0));
        Assert.Contains("U1", live.Snapshot!.BoardLeds);
    }

    public const string Sketch = """
        // Cuenta las vueltas y enciende el LED de GP15 (y GP16) en las pares.
        int vueltas = 0;

        void setup() {
          pinMode(15, OUTPUT);
          pinMode(16, OUTPUT);
        }

        void loop() {
          vueltas = vueltas + 1;
          digitalWrite(15, vueltas % 2 == 0);
          digitalWrite(16, vueltas % 2 == 0);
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
            Assert.True(clock.Elapsed < limit, $"arm-none-eabi-gdb no paró en {limit.TotalSeconds:0} s ({gdb.State})");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Una_Pico_para_en_una_linea_del_ino_ensena_la_variable_da_un_paso_y_sigue()
    {
        if (QemuBench.Cli is not { } cli || ArmGdb.Find() is null) return;
        string folder = Temp("depurar", "vueltas");
        Directory.CreateDirectory(folder);
        string ino = Path.Combine(folder, "vueltas.ino");
        File.WriteAllText(ino, Sketch.ReplaceLineEndings("\n"));
        var tool = new ArduinoCli(cli, Temp("depurar", "cache")).ForDebug();
        var build = await tool.BuildAsync(folder, "rp2040:rp2040:rpipico");
        Assert.True(build.Ok, $"{build.Message}\n{build.Log}");
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        using var host = new ModuleMcuHost(() => null) { DebugReference = "U1" };
        host.Load("U1", build.Image!, Temp("depurar", "micros"));
        using var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.001);
        using var pump = new WorldPump(live);
        using var session = await McuDebugSession.StartAsync(host, live, "U1", ArduinoCli.Elf(build.Image!), folder).WaitAsync(TimeSpan.FromMinutes(2));
        Assert.Same(Unicomp.Core.Cosim.McuFamily.Rp2040, session.Family);
        var gdb = session.Debugger;
        int line = Array.FindIndex(File.ReadAllLines(ino), l => l.Trim() == "vueltas = vueltas + 1;") + 1;
        var bp = await gdb.AddBreakpointAsync("vueltas.ino", line, "vueltas % 5 == 0");
        output.WriteLine($"punto de parada {bp.Id} en {bp.Function} ({bp.File}:{bp.Line})");
        await gdb.ContinueAsync();
        await UntilStopped(gdb, TimeSpan.FromSeconds(90));
        var stop = gdb.LastStop!;
        output.WriteLine(stop.Describe());
        Assert.Equal("breakpoint-hit", stop.Reason);
        Assert.Equal(line, stop.Line);
        ulong v = (await gdb.EvaluateNumberAsync("vueltas"))!.Value;
        Assert.Equal(0ul, v % 5);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (live.Halt is null) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "el mundo no se congeló"); await Task.Delay(10); }
        double t = live.Snapshot!.Time;
        await Task.Delay(300);
        Assert.Equal(t, live.Snapshot!.Time);
        // Con -Og el compilador mezcla la suma con el digitalWrite de la línea siguiente (en línea): el guardado de «vueltas» puede caer en
        // el segundo paso, como en la placa real.
        ulong? now = v;
        for (int i = 0; i < 3 && now == v; i++)
        {
            await gdb.StepOverAsync();
            await UntilStopped(gdb, TimeSpan.FromSeconds(30));
            Assert.Equal("end-stepping-range", gdb.LastStop!.Reason);
            Assert.InRange(gdb.LastStop!.Line ?? 0, line + 1, line + 3);
            now = await gdb.EvaluateNumberAsync("vueltas");
        }
        Assert.Equal(v + 1, now);
        await gdb.RemoveBreakpointAsync(bp.Id);
        await gdb.ContinueAsync();
        clock.Restart();
        while (live.Halt is not null || live.Snapshot!.Time <= t + 0.05) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "el mundo no siguió"); await Task.Delay(20); }
        // Un punto de parada por pin en GP16 para el micro y el mundo al subir.
        var pin = new PinBreakpoint(16, Fall: false, Rise: true);
        Assert.True(session.AddPinBreakpoint(pin));
        Assert.Equal("GP16 sube", pin.Describe(session.Family));
        await UntilStopped(gdb, TimeSpan.FromSeconds(30));
        clock.Restart();
        while (live.Halt is null) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "el pin no congeló el mundo"); await Task.Delay(10); }
        Assert.True(session.RemovePinBreakpoint(16));
        await session.StopAsync();
    }
}
