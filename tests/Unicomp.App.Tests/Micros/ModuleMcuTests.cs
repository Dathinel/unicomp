// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Warnings;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// El cliente del módulo del ESP32 (F1.2, lado C#) contra el módulo falso, que habla el mismo protocolo de Rodaje y la misma región
/// que hablará unicomp-mcu-esp32 con QEMU: abrir, correr por cuantos, cerrar limpio, y un proceso muerto en rojo sin tumbar nada.
/// Las pruebas van en una sola clase (sin paralelismo entre ellas): una pone una variable de entorno que heredan los procesos.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ModuleMcuTests : IDisposable
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "unicomp-micros-" + Guid.NewGuid().ToString("N"));
    private readonly string _flash;

    public ModuleMcuTests()
    {
        Directory.CreateDirectory(_folder);
        _flash = Path.Combine(_folder, "flash.bin");
        using var f = File.Create(_flash);
        f.SetLength(McuOpenOptions.FlashBytes);
    }

    public void Dispose()
    {
        for (int i = 0; i < 30; i++)
        {
            try
            {
                Directory.Delete(_folder, recursive: true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    /// <summary>La carpeta de salida del módulo falso, con su <c>unicomp-mcu-esp32.exe</c>, en la misma configuración que estas pruebas.</summary>
    private static string FakeModule()
    {
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        string framework = output.Name, configuration = output.Parent!.Name;
        string root = output.Parent!.Parent!.Parent!.Parent!.FullName;
        // El módulo falso no usa Windows: su carpeta de salida no lleva el sufijo de plataforma de estas pruebas.
        string exe = Path.Combine(root, "Unicomp.FakeMcuModule", "bin", configuration, framework.Split('-')[0], McuModuleLocator.Esp32Exe);
        Assert.True(File.Exists(exe), $"Falta el módulo falso en {exe}");
        return exe;
    }

    /// <summary>El ESP32 con un LED en G2 (lo que parpadea el firmware del módulo falso).</summary>
    private static Circuit Blink()
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("U1", "ESP32_DevKit_38P"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k", 220));
        c.Components.Add(new ComponentInstance("D1", "LED_5mm_Rojo"));
        c.Connect(new PinRef("U1", "G2"), new PinRef("R1", "1"));
        c.Connect(new PinRef("R1", "2"), new PinRef("D1", "A"));
        c.Connect(new PinRef("D1", "K"), new PinRef("U1", "GND"));
        return c;
    }

    private (LiveSimulation Live, ModuleMcuHost Host) Start(string? module)
    {
        var host = new ModuleMcuHost(() => module);
        host.SetFirmware("U1", new McuOpenOptions(_flash));
        var live = new LiveSimulation(Catalog) { Micros = host };
        live.Set(Blink());
        return (live, host);
    }

    [Fact]
    public void Abre_el_modulo_corre_por_cuantos_y_cierra_limpio()
    {
        var (live, host) = Start(FakeModule());
        using (host)
        {
            var snap = live.Advance(0.38);
            var micro = host.Micro("U1")!;
            Assert.Null(micro.Fault);
            Assert.Equal("tic 1\ntic 2\ntic 3\n", live.Serial("U1"));
            Assert.True(micro.DoneRuns >= 370, $"corridas: {micro.DoneRuns}");
            // El firmware enciende G2 a los 350 ms; con el retraso de un cuanto, el LED luce desde los 351 ms.
            Assert.True(snap.Current("D1") > 0.005, $"LED: {snap.Current("D1")} A");
            Assert.NotNull(micro.ForwardedPort);
            Assert.Equal("0.1.0", micro.OpenResult!.Value.GetProperty("module").GetString());
            live.Dispose();
            Assert.True(micro.Exited.WaitOne(TimeSpan.FromSeconds(10)), "el módulo no salió tras «shutdown»");
            Assert.Equal(0, micro.ExitCode);
        }
    }

    [Fact]
    public void Matar_el_proceso_deja_el_micro_en_rojo_sin_tumbar_la_simulacion()
    {
        var (live, host) = Start(FakeModule());
        using (host)
        using (live)
        {
            live.Advance(0.05);
            var micro = host.Micro("U1")!;
            micro.Kill();
            Assert.True(micro.Exited.WaitOne(TimeSpan.FromSeconds(10)));
            var snap = live.Advance(0.1);
            var w = Assert.Single(snap.Warnings, w => w.Code == "MICRO_CERRADO");
            Assert.Equal(("U1", Severity.Error), (w.ComponentId, w.Severity));
            Assert.StartsWith("El micro U1 se cerró (código -1)", w.Message, StringComparison.Ordinal);
            Assert.Equal(0.15, snap.Time, 9);
            // Sin micro, G2 queda al aire: el LED se apaga y el resto sigue simulando.
            Assert.True(live.Advance(0.05).Current("D1") < 1e-6);
        }
    }

    [Fact]
    public void Un_modulo_que_se_cae_dice_su_codigo()
    {
        Environment.SetEnvironmentVariable("UNICOMP_FAKE_MCU_CRASH_MS", "300");
        try
        {
            var (live, host) = Start(FakeModule());
            using (host)
            using (live)
            {
                // El plazo cuenta desde que el módulo abrió (el primer tramo lo espera): con el equipo cargado arrancar tarda.
                SimulationSnapshot? snap = live.Advance(0.05);
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed < TimeSpan.FromSeconds(20) && snap?.Warnings.Any(w => w.Code == "MICRO_CERRADO") != true) snap = live.Advance(0.05);
                Assert.Contains(snap!.Warnings, w => w.Code == "MICRO_CERRADO" && w.Message.StartsWith("El micro U1 se cerró (código 3)", StringComparison.Ordinal));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("UNICOMP_FAKE_MCU_CRASH_MS", null);
        }
    }

    /// <summary>Un módulo vivo (proceso y tubería) cuyo micro no avanza: sin latido en 5 s queda en rojo y el circuito sigue, sin esperar para siempre.</summary>
    [Fact]
    public void Un_modulo_que_no_avanza_queda_en_rojo_por_no_responder_y_el_mundo_sigue()
    {
        Environment.SetEnvironmentVariable("UNICOMP_FAKE_MCU_HANG_MS", "300");
        try
        {
            var (live, host) = Start(FakeModule());
            using (host)
            using (live)
            {
                // El plazo cuenta desde que el módulo abrió (el primer tramo lo espera): con el equipo cargado arrancar tarda.
                SimulationSnapshot? snap = live.Advance(0.05);
                var clock = Stopwatch.StartNew();
                while (clock.Elapsed < TimeSpan.FromSeconds(30) && snap?.Warnings.Any(w => w.Code == "MICRO_CERRADO") != true) snap = live.Advance(0.05);
                var w = Assert.Single(snap!.Warnings, w => w.Code == "MICRO_CERRADO");
                Assert.Equal(("U1", Severity.Error), (w.ComponentId, w.Severity));
                Assert.StartsWith("El micro U1 no responde: Sin latido en 5 s", w.Message, StringComparison.Ordinal);
                // El proceso colgado se mató y el circuito sigue sin él, sin esperas.
                Assert.True(host.Micro("U1")!.Exited.WaitOne(TimeSpan.FromSeconds(10)), "el módulo colgado sigue vivo");
                clock.Restart();
                double t = snap.Time;
                Assert.Equal(t + 0.05, live.Advance(0.05).Time, 9);
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"el mundo tardó {clock.Elapsed.TotalSeconds:0.0} s sin el micro");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("UNICOMP_FAKE_MCU_HANG_MS", null);
        }
    }

    [Fact]
    public void Sin_modulo_el_micro_no_arranca_y_lo_dice()
    {
        var (live, host) = Start(module: null);
        using (host)
        using (live)
        {
            var snap = live.Advance(0.01);
            var w = Assert.Single(snap.Warnings, w => w.Code == "MICRO_SIN_ABRIR");
            Assert.Equal("Falta el módulo del ESP32: instálalo o indica su carpeta en Preferencias › Micros y física", w.Message);
        }
    }

    [Fact]
    public void Una_imagen_que_no_mide_4_MiB_no_se_abre()
    {
        File.WriteAllBytes(_flash, new byte[1024]);
        var (live, host) = Start(FakeModule());
        using (host)
        using (live)
        {
            var w = Assert.Single(live.Advance(0.01).Warnings, w => w.Code == "MICRO_SIN_ABRIR");
            Assert.StartsWith("La imagen de U1 no vale", w.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Un_micro_sin_imagen_sigue_inerte()
    {
        using var host = new ModuleMcuHost(FakeModule);
        Assert.Empty(host.Emulated(Blink(), Catalog));
        host.SetFirmware("U1", new McuOpenOptions(_flash));
        Assert.Equal(["U1"], host.Emulated(Blink(), Catalog));
        host.SetFirmware("U1", null);
        Assert.Empty(host.Emulated(Blink(), Catalog));
    }

    [Fact]
    public void El_modulo_se_busca_en_Preferencias_en_UNICOMP_ENTORNO_y_hacia_arriba()
    {
        string prefs = Path.Combine(_folder, "prefs"), entorno = Path.Combine(_folder, "entorno"), tree = Path.Combine(_folder, "arbol");
        string deep = Path.Combine(tree, "dist", "app");
        foreach (string d in new[] { prefs, Path.Combine(entorno, McuModuleLocator.EntornoSubfolder), Path.Combine(tree, ".entorno", McuModuleLocator.EntornoSubfolder), deep })
            Directory.CreateDirectory(d);
        string inTree = Path.Combine(tree, ".entorno", McuModuleLocator.EntornoSubfolder, McuModuleLocator.Esp32Exe);
        File.WriteAllText(inTree, "");
        Assert.Equal(inTree, McuModuleLocator.FindEsp32(prefs, entorno, deep));
        string inEntorno = Path.Combine(entorno, McuModuleLocator.EntornoSubfolder, McuModuleLocator.Esp32Exe);
        File.WriteAllText(inEntorno, "");
        Assert.Equal(inEntorno, McuModuleLocator.FindEsp32(prefs, entorno, deep));
        string inPrefs = Path.Combine(prefs, McuModuleLocator.Esp32Exe);
        File.WriteAllText(inPrefs, "");
        Assert.Equal(inPrefs, McuModuleLocator.FindEsp32(prefs, entorno, deep));
        Assert.Null(McuModuleLocator.FindEsp32(Path.Combine(_folder, "nada"), Path.Combine(_folder, "nada"), Path.Combine(_folder, "nada")));
    }

    [Fact]
    public void Un_resultado_de_open_con_tipos_raros_no_arranca_y_mata_el_proceso()
    {
        Environment.SetEnvironmentVariable("UNICOMP_FAKE_MCU_OPEN", """{"layoutMinor":"0","stopGranularityNs":4.5}""");
        try
        {
            var (live, host) = Start(FakeModule());
            using (host)
            using (live)
            {
                var snap = live.Advance(0.01);
                Assert.Contains(snap.Warnings, w => w.Code == "MICRO_SIN_ABRIR" && w.Message.Contains("no cuadra", StringComparison.Ordinal));
                // El módulo que contestó mal no se queda vivo hasta cerrar el montaje.
                Assert.True(host.Micro("U1")!.Exited.WaitOne(TimeSpan.FromSeconds(10)), "el módulo sigue vivo");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("UNICOMP_FAKE_MCU_OPEN", null);
        }
    }

    [Fact]
    public void Cerrar_el_anfitrion_deja_salir_a_los_micros_antes_de_cerrar_el_Job()
    {
        var (live, host) = Start(FakeModule());
        using (live)
        {
            live.Advance(0.02);
            var micro = host.Micro("U1")!;
            Assert.Null(micro.Fault);
            // Como al cerrar la ventana: el anfitrión manda «shutdown» y espera; el Job Object ya no mata un módulo a medio cerrar.
            host.Dispose();
            Assert.True(micro.Exited.WaitOne(TimeSpan.FromSeconds(1)));
            Assert.Equal(0, micro.ExitCode);
        }
    }

    [Fact]
    public void Las_copias_de_la_imagen_de_sesiones_muertas_se_borran()
    {
        string folder = Path.Combine(_folder, "copias");
        Directory.CreateDirectory(folder);
        string dead = Path.Combine(folder, "999999-M1-1.bin"), alive = Path.Combine(folder, $"{Environment.ProcessId}-M9-1.bin");
        File.WriteAllBytes(dead, [1]);
        File.WriteAllBytes(alive, [1]);
        Assert.False(ModuleMcuHost.SessionAlive("999999-M1-1.bin"));
        Assert.True(ModuleMcuHost.SessionAlive("raro.bin"));
        using var host = new ModuleMcuHost(() => null);
        host.Load("M1", _flash, folder);
        Assert.False(File.Exists(dead));
        Assert.True(File.Exists(alive));
    }

    [Fact]
    public void El_Job_Object_mata_al_cerrar()
    {
        using var job = new McuJobObject();
        Assert.True(job.IsAvailable);
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { CreateNoWindow = true, UseShellExecute = false })!;
        Assert.True(job.TryAssign(p));
        job.Dispose();
        Assert.True(p.WaitForExit(10_000));
    }
}
