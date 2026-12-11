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
/// Los STM32 en la App (F11): el FQBN de sus tarjetas, «Compilar y cargar» con el núcleo STM32 de Arduino (el ELF en la caché, Renode
/// abierto por el anfitrión dentro de su Job Object) y depurar con arm-none-eabi-gdb contra el gdbstub de Renode: para en una línea con
/// el mundo quieto, da un paso y para por un pin. Lo que necesita arduino-cli, Renode o el gdb se omite sin ellos.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Stm32MicroTests(ITestOutputHelper output)
{
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f11.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    private static string Temp(params string[] parts) => Path.Combine([Path.GetTempPath(), "unicomp-pruebas", "stm32-app", .. parts]);

    private static bool Ready => QemuBench.Cli is not null && Unicomp.Core.Stm32.RenodeLocator.Find() is not null;

    [Fact]
    public void Las_placas_STM32_se_compilan_para_su_FQBN_y_se_emulan()
    {
        Assert.Equal(ArduinoCli.Stm32BluePill, ArduinoCli.Fqbn(s_catalog.Value.Get("Placa_Blue_Pill")));
        Assert.Equal(ArduinoCli.Stm32Nucleo, ArduinoCli.Fqbn(s_catalog.Value.Get("Placa_Nucleo_F401RE")));
        Assert.True(ArduinoCli.Emulable(ArduinoCli.Stm32BluePill) && ArduinoCli.IsStm32(ArduinoCli.Stm32Nucleo));
        Assert.True(ArduinoCli.IsStm32("STMicroelectronics:stm32:GenF1:pnum=BLUEPILL_F103C8"));
        Assert.False(ArduinoCli.Emulable("STMicroelectronics:stm32:Nucleo_64:pnum=NUCLEO_L476RG"));
        Assert.Equal(".ino.elf", ArduinoCli.ImageSuffix(ArduinoCli.Stm32BluePill));
        Assert.Equal("stm32", ArduinoCli.FamilyOf(ArduinoCli.Stm32Nucleo));
        Assert.Contains(Unicomp.App.Views.Code.Logic.CodeProject.DefaultBoards, b => b.Fqbn == ArduinoCli.Stm32BluePill);
        // El gdb vale de cualquiera de los dos núcleos (Arduino-Pico o STM32).
        Assert.EndsWith(ArmGdb.Exe, ArmGdb.Find() ?? ArmGdb.Exe, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Blink_compilado_para_la_Blue_Pill_se_carga_en_Renode_y_enciende_el_LED()
    {
        if (!Ready) return;
        string folder = Temp("parpadeo");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "parpadeo.ino"), "void setup(){pinMode(PB12,OUTPUT);}\nvoid loop(){digitalWrite(PB12,HIGH);delay(250);digitalWrite(PB12,LOW);delay(250);}\n");
        var tool = new ArduinoCli(QemuBench.Cli!, Temp("cache"));
        var build = await tool.BuildAsync(folder, ArduinoCli.Stm32BluePill);
        Assert.True(build.Ok, $"{build.Message}\n{build.Log}");
        Assert.Equal([0x7F, (byte)'E', (byte)'L', (byte)'F'], File.ReadAllBytes(build.Image!)[..4]);
        Assert.True(File.Exists(ArduinoCli.Elf(build.Image!)));
        Assert.True((await tool.BuildAsync(folder, ArduinoCli.Stm32BluePill)).Cached);

        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Blue_Pill"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(new PinRef("U1", "PB12"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("D1", "A"));
        c.Connect(new PinRef("D1", "K"), new PinRef("U1", "GND"));
        using var host = new ModuleMcuHost(() => null);
        host.Load("U1", build.Image!, Temp("micros"));
        Assert.True(host.IsStm32("U1"));
        using var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(c);
        int changes = 0;
        bool? on = null;
        while ((live.Snapshot?.Time ?? 0) < 1.2)
        {
            bool now = live.Advance(0.005).Current("D1") > 0.002;
            if (on is bool was && was != now) changes++;
            on = now;
        }
        var stm = host.Stm32("U1")!;
        output.WriteLine($"{changes} cambios; Renode arrancó en {stm.StartupTime.TotalSeconds:0.0} s");
        Assert.Null(stm.Fault);
        Assert.InRange(changes, 3, 5);
    }

    [Fact]
    public async Task Cambiar_el_sketch_de_una_Blue_Pill_vuelve_a_enlazar_el_ELF()
    {
        if (QemuBench.Cli is null) return;
        string folder = Temp("reenlazar", "cambio");
        Directory.CreateDirectory(folder);
        string ino = Path.Combine(folder, "cambio.ino");
        var tool = new ArduinoCli(QemuBench.Cli!, Temp("reenlazar", "cache")).ForDebug();
        File.WriteAllText(ino, "void setup(){pinMode(PB12,OUTPUT);}\nvoid loop(){digitalWrite(PB12,HIGH);delay(100);}\n");
        var first = await tool.BuildAsync(folder, ArduinoCli.Stm32BluePill);
        Assert.True(first.Ok, first.Log);
        byte[] before = File.ReadAllBytes(ArduinoCli.Elf(first.Image!));
        // Un cambio dentro de loop() (la vía rápida lo aceptaría): el ELF nuevo tiene que llevarlo.
        File.WriteAllText(ino, "void setup(){pinMode(PB12,OUTPUT);}\nvoid loop(){digitalWrite(PB12,LOW);delay(250);}\n");
        var second = await tool.BuildAsync(folder, ArduinoCli.Stm32BluePill);
        Assert.True(second.Ok, second.Log);
        Assert.NotEqual(before, File.ReadAllBytes(ArduinoCli.Elf(second.Image!)));
    }

    public const string Sketch = """
        // Cuenta las vueltas y enciende el LED de PB12 (y PB13) en las pares.
        int vueltas = 0;

        void setup() {
          pinMode(PB12, OUTPUT);
          pinMode(PB13, OUTPUT);
          pinMode(PA0, INPUT_PULLUP);
        }

        void loop() {
          vueltas = vueltas + 1;
          digitalWrite(PB12, vueltas % 2 == 0);
          digitalWrite(PB13, vueltas % 2 == 0);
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
    public async Task Una_Blue_Pill_para_en_una_linea_del_ino_con_el_mundo_quieto_da_un_paso_y_para_por_un_pin()
    {
        if (!Ready || ArmGdb.Find() is null) return;
        string folder = Temp("depurar", "vueltas");
        Directory.CreateDirectory(folder);
        string ino = Path.Combine(folder, "vueltas.ino");
        File.WriteAllText(ino, Sketch.ReplaceLineEndings("\n"));
        var tool = new ArduinoCli(QemuBench.Cli!, Temp("depurar", "cache")).ForDebug();
        var build = await tool.BuildAsync(folder, ArduinoCli.Stm32BluePill);
        Assert.True(build.Ok, $"{build.Message}\n{build.Log}");
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Blue_Pill"));
        c.Components.Add(new ComponentInstance("SW1", "Pulsador_6x6"));
        c.Connect(new PinRef("U1", "PA0"), new PinRef("SW1", "1"));
        c.Connect(new PinRef("SW1", "2"), new PinRef("U1", "GND"));
        using var host = new ModuleMcuHost(() => null) { DebugReference = "U1" };
        host.Load("U1", build.Image!, Temp("depurar", "micros"));
        using var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.001);
        using var pump = new WorldPump(live);
        using var session = await McuDebugSession.StartAsync(host, live, "U1", ArduinoCli.Elf(build.Image!), folder).WaitAsync(TimeSpan.FromMinutes(3));
        Assert.Same(Unicomp.Core.Cosim.McuFamily.Stm32F1, session.Family);
        var gdb = session.Debugger;
        int line = Array.FindIndex(File.ReadAllLines(ino), l => l.Trim() == "vueltas = vueltas + 1;") + 1;
        var bp = await gdb.AddBreakpointAsync("vueltas.ino", line, "vueltas % 5 == 0");
        output.WriteLine($"punto de parada {bp.Id} en {bp.Function} ({bp.File}:{bp.Line})");
        await gdb.ContinueAsync();
        await UntilStopped(gdb, TimeSpan.FromSeconds(120));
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
        while (live.Halt is not null || live.Snapshot!.Time <= t + 0.05) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), "el mundo no siguió"); await Task.Delay(20); }
        // Un punto de parada por pin en PB13 para el micro y el mundo al subir.
        int pb13 = Unicomp.Core.Cosim.McuFamily.Stm32Gpio("PB13")!.Value;
        var pin = new PinBreakpoint(pb13, Fall: false, Rise: true);
        Assert.True(session.AddPinBreakpoint(pin));
        Assert.Equal("PB13 sube", pin.Describe(session.Family));
        await UntilStopped(gdb, TimeSpan.FromSeconds(60));
        clock.Restart();
        while (live.Halt is null) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "el pin no congeló el mundo"); await Task.Delay(10); }
        Assert.True(session.RemovePinBreakpoint(pb13));
        // Pausar (F6) para el micro desde el mundo, y un punto de parada por pin de entrada (el pulsador baja PA0).
        await gdb.ContinueAsync();
        await Task.Delay(300);
        Assert.True(session.Pause());
        await UntilStopped(gdb, TimeSpan.FromSeconds(60));
        await gdb.ContinueAsync();
        await Task.Delay(300);
        var pa0 = new PinBreakpoint(0, Fall: true, Rise: false);
        Assert.True(session.AddPinBreakpoint(pa0));
        await Task.Delay(300);
        live.SetClosed("SW1", true);
        await UntilStopped(gdb, TimeSpan.FromSeconds(60));
        clock.Restart();
        while (live.Halt is null) { Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "el pin de entrada no congeló el mundo"); await Task.Delay(10); }
        await session.StopAsync();
    }
}
