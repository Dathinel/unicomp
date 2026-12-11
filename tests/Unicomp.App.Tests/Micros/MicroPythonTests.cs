// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using System.Text;
using Unicomp.App.Services.Micros;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>Lo que necesitan las pruebas de MicroPython en el ESP32 emulado: el módulo de QEMU y el firmware de micropython.org.</summary>
[SupportedOSPlatform("windows")]
internal static class MicroPythonBench
{
    public static readonly FirmwarePackage Package = FirmwareCatalog.Esp32Generic;

    public static FirmwareStore Store => new(Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "firmware"), FirmwareStore.DevelopmentFolder());

    public static string? Missing =>
        QemuBench.Module is null ? "falta el módulo del ESP32 (build\\compilar-qemu-esp32.ps1 lo deja en .entorno\\qemu-esp32\\modulo)"
        : !Store.IsInstalled(Package) ? $"falta {Package.FileName} (de micropython.org, en .entorno\\micropython o instalado desde el gestor de placas)"
        : null;

    public static string Program(string name) => Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias", "firmware", name, "main.py");
}

/// <summary>Prueba con MicroPython en el ESP32 emulado: omitida si falta el módulo o el firmware.</summary>
[SupportedOSPlatform("windows")]
public sealed class MicroPythonFactAttribute : FactAttribute
{
    public MicroPythonFactAttribute() => Skip = MicroPythonBench.Missing;
}

/// <summary>
/// F7: MicroPython 1.29.0 (<c>ESP32_GENERIC</c>) corriendo en el ESP32 emulado, el REPL en crudo con la UART del micro, los archivos de
/// su flash y el canal de temperatura del monitor de estrés (onewire y ds18x20) contra el DS18B20 del banco.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MicroPythonTests(ITestOutputHelper output)
{
    private const string Micro = "M1";

    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return QemuBench.Catalog with { Components = [.. QemuBench.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    private static (LiveSimulation Live, ModuleMcuHost Host) Start(Action<Circuit> build)
    {
        var circuit = new Circuit();
        circuit.Components.Add(new ComponentInstance(Micro, "NodeMCU_32S"));
        build(circuit);
        string image = MicroPythonBench.Store.BuildFlashImage(MicroPythonBench.Package, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "firmware-img"));
        var host = new ModuleMcuHost(() => QemuBench.Module);
        host.Load(Micro, image, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-f7"), null);
        var live = new LiveSimulation(s_catalog.Value) { Micros = host };
        live.Set(circuit);
        return (live, host);
    }

    private static PinRef Pin(string text)
    {
        int dot = text.IndexOf('.', StringComparison.Ordinal);
        return new PinRef(text[..dot], text[(dot + 1)..]);
    }

    private static void Ds18b20OnG4(Circuit c)
    {
        c.Components.Add(new ComponentInstance("U1", "DS18B20"));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_4k7", 4700));
        c.Connect(Pin("U1.VDD"), Pin($"{Micro}.3V3"));
        c.Connect(Pin("U1.GND"), Pin($"{Micro}.GND"));
        c.Connect(Pin("U1.DQ"), Pin($"{Micro}.G4"));
        c.Connect(Pin("R1.1"), Pin($"{Micro}.G4"));
        c.Connect(Pin("R1.2"), Pin($"{Micro}.3V3"));
    }

    private static void Until(LiveSimulation live, Func<bool> done, double maxSeconds, string what)
    {
        double start = live.Snapshot?.Time ?? 0;
        while (!done())
        {
            var snap = live.Advance(0.1);
            Assert.True(snap.Time - start < maxSeconds, $"En {maxSeconds} s simulados no {what}.\nSerie:\n{live.Serial(Micro)}");
        }
    }

    private static string Printable(string text) => text.Replace("\r", "", StringComparison.Ordinal);

    [MicroPythonFact]
    public void MicroPython_arranca_y_su_REPL_contesta_con_el_REPL_en_crudo()
    {
        var (live, host) = Start(_ => { });
        using (host)
        using (live)
        using (var link = new SimulationReplLink(live, Micro))
        {
            var wall = System.Diagnostics.Stopwatch.StartNew();
            Until(live, () => live.Serial(Micro).Contains(">>> ", StringComparison.Ordinal), 90, "llegó el indicador «>>> »");
            output.WriteLine($"MEDIDA arranque hasta el primer REPL (crea su sistema de archivos): {live.Snapshot!.Time:0.00} s simulados en {wall.Elapsed.TotalSeconds:0.0} s de reloj");
            output.WriteLine(Printable(live.Serial(Micro)));
            Assert.Contains("MicroPython v1.29.0", live.Serial(Micro), StringComparison.Ordinal);
            var repl = new RawRepl(link) { Timeout = 30 };
            double t0 = live.Snapshot!.Time;
            repl.Enter();
            var sum = repl.Execute("print(1 + 1)");
            output.WriteLine($"MEDIDA entrar en el REPL en crudo y print(1 + 1): {live.Snapshot!.Time - t0:0.00} s simulados");
            Assert.Equal("2\r\n", sum.Output);
            Assert.True(sum.Ok);
            Assert.Equal("160000000\r\n", repl.Execute("import machine; print(machine.freq())").Output);
            var bad = repl.Execute("print(undefined_name)");
            Assert.False(bad.Ok);
            Assert.Contains("NameError", bad.Error, StringComparison.Ordinal);
            // Una salida con tildes vuelve como UTF-8.
            Assert.Equal("temperatura: 23,5 °C\r\n", repl.Execute("print('temperatura: 23,5 \\u00b0C')").Output);
            // El puerto no trae sys.settrace: la depuración por líneas con puntos de parada no es posible (diseno-micros-fisica.md, F7).
            Assert.Equal("False\r\n", repl.Execute("import sys; print(hasattr(sys, 'settrace'))").Output);
        }
    }

    [MicroPythonFact]
    public void Los_archivos_del_micro_se_suben_bajan_listan_y_borran_por_el_REPL_en_crudo()
    {
        var (live, host) = Start(_ => { });
        using (host)
        using (live)
        using (var link = new SimulationReplLink(live, Micro))
        {
            Until(live, () => live.Serial(Micro).Contains(">>> ", StringComparison.Ordinal), 90, "llegó el indicador «>>> »");
            var repl = new RawRepl(link) { Timeout = 30 };
            repl.Enter();
            var files = new ReplFiles(repl);
            string text = string.Concat(Enumerable.Range(0, 120).Select(i => $"# línea {i}: ñandú °C\n")) + "print('listo')\n";
            byte[] binary = [.. Enumerable.Range(0, 700).Select(i => (byte)(i * 7))];
            var progress = new List<double>();
            double tPut = live.Snapshot!.Time;
            files.Put("/hola.py", text, progress.Add);
            output.WriteLine($"MEDIDA subir {Encoding.UTF8.GetByteCount(text)} bytes por el REPL en crudo: {live.Snapshot.Time - tPut:0.00} s simulados");
            files.Put("/datos.bin", binary);
            // Revisión ucrev4: sustituir un archivo que ya existe (por el temporal y os.rename) y subir a una carpeta que aún no existe.
            files.Put("/datos.bin", binary.Reverse().ToArray());
            files.Put("/datos.bin", binary);
            files.Put("/lib/util.py", "VALOR = 42\n");
            Assert.True(progress.Count >= 2 && progress[^1] == 1);
            Assert.Equal(progress.Order(), progress);

            var root = files.List("/");
            output.WriteLine(string.Join(", ", root.Select(f => $"{f.Name}{(f.IsDirectory ? "/" : "")}:{f.Size}")));
            Assert.Equal(Encoding.UTF8.GetByteCount(text), root.Single(f => f.Name == "hola.py").Size);
            Assert.Equal(binary.Length, root.Single(f => f.Name == "datos.bin").Size);
            Assert.True(root.Single(f => f.Name == "lib").IsDirectory);
            Assert.DoesNotContain(root, f => f.Name.EndsWith(".part", StringComparison.Ordinal));
            double tGet = live.Snapshot.Time;
            Assert.Equal(text, files.GetText("/hola.py"));
            output.WriteLine($"MEDIDA bajar {Encoding.UTF8.GetByteCount(text)} bytes: {live.Snapshot.Time - tGet:0.00} s simulados");
            Assert.Equal(binary, files.Get("/datos.bin"));
            Assert.Equal("42\r\n", repl.Execute("import sys; sys.path.append('/lib'); import util; print(util.VALOR)").Output);

            // Ejecutar un archivo sin guardarlo en la flash (F5): su salida vuelve por el REPL.
            var run = files.RunProgram("print('desde F5', 6 * 7)", null);
            Assert.Equal("desde F5 42\r\n", run.Output);
            Assert.DoesNotContain(files.List("/"), f => f.Name == "f5.py");

            files.Delete("/hola.py");
            files.DeleteTree("/lib");
            var after = files.List("/").Select(f => f.Name).ToList();
            Assert.DoesNotContain("hola.py", after);
            Assert.DoesNotContain("lib", after);
            Assert.Contains("datos.bin", after);
            var missing = Assert.Throws<ReplException>(() => files.Delete("/no-existe.py"));
            Assert.Contains("ENOENT", missing.Message, StringComparison.Ordinal);
        }
    }

    [MicroPythonFact]
    public void Tras_lanzar_un_programa_con_F5_el_REPL_normal_vuelve_a_contestar()
    {
        var (live, host) = Start(_ => { });
        using (host)
        using (live)
        using (var link = new SimulationReplLink(live, Micro))
        {
            Until(live, () => live.Serial(Micro).Contains(">>> ", StringComparison.Ordinal), 90, "llegó el indicador «>>> »");
            var repl = new RawRepl(link) { Timeout = 30 };
            repl.Enter();
            // Un programa que no acaba solo, como el main.py de plantilla: F5 vuelve en cuanto el micro lo acepta.
            repl.Launch("import time\nwhile True:\n    time.sleep_ms(100)\n");
            for (int i = 0; i < 10; i++) live.Advance(0.1);
            int mark = live.Serial(Micro).Length;
            live.SendSerial(Micro, [RawRepl.CtrlC]);
            for (int i = 0; i < 5; i++) live.Advance(0.1);
            live.SendSerial(Micro, "print(6 * 7)\r"u8.ToArray());
            try
            {
                Until(live, () => live.Serial(Micro)[mark..].Contains("42\r\n>>> ", StringComparison.Ordinal), 30, "contestó el REPL normal a print(6 * 7)");
            }
            finally
            {
                output.WriteLine(Printable(live.Serial(Micro)[mark..]));
            }
        }
    }

    [MicroPythonFact]
    public void Entrar_en_el_REPL_en_crudo_justo_tras_un_reinicio_en_blando_con_main_py_en_bucle()
    {
        // Revisión ucrev4 (visto en la autoprueba): Ctrl+R sube main.py y reinicia en blando; un Ctrl+C que llega mientras el micro
        // reinicia se pierde y main.py se queda en su bucle. Enter repite el Ctrl+C hasta entrar.
        var (live, host) = Start(_ => { });
        using (host)
        using (live)
        using (var link = new SimulationReplLink(live, Micro))
        {
            Until(live, () => live.Serial(Micro).Contains(">>> ", StringComparison.Ordinal), 90, "llegó el indicador «>>> »");
            var repl = new RawRepl(link) { Timeout = 30 };
            repl.Enter();
            new ReplFiles(repl).Put("/main.py", MicroPythonProject.Template);
            repl.Leave();
            repl.SoftReset();
            var again = new RawRepl(link) { Timeout = 30 };
            try
            {
                again.Enter();
            }
            finally
            {
                output.WriteLine(Printable(live.Serial(Micro)[^Math.Min(600, live.Serial(Micro).Length)..]));
            }

            Assert.Equal("2\r\n", again.Execute("print(1 + 1)").Output);
            new ReplFiles(again).Delete("/main.py");
        }
    }

    [MicroPythonFact]
    public void El_canal_de_temperatura_en_MicroPython_con_onewire_y_ds18x20_lee_el_DS18B20_simulado()
    {
        var (live, host) = Start(Ds18b20OnG4);
        using (host)
        using (live)
        using (var link = new SimulationReplLink(live, Micro))
        {
            Until(live, () => live.Serial(Micro).Contains(">>> ", StringComparison.Ordinal), 90, "llegó el indicador «>>> »");
            var repl = new RawRepl(link) { Timeout = 30 };
            repl.Enter();
            // El mismo archivo de guias\firmware\f7_ds18x20\main.py, subido a la flash por el REPL en crudo.
            string program = File.ReadAllText(MicroPythonBench.Program("f7_ds18x20"));
            var files = new ReplFiles(repl);
            files.Put("/main.py", program);
            Assert.Equal(program, files.GetText("/main.py"));
            repl.Leave();
            int before = live.Serial(Micro).Length;
            double tReset = live.Snapshot!.Time;
            repl.SoftReset();

            int Count() => live.Serial(Micro)[before..].Split('\n').Count(l => l.StartsWith("T_C=", StringComparison.Ordinal));
            double Read() => double.Parse(live.Serial(Micro)[before..].Split('\n').Select(l => l.TrimEnd('\r')).Last(l => l.StartsWith("T_C=", StringComparison.Ordinal))[4..],
                System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                Until(live, () => Count() >= 1, 60, "llegó una lectura «T_C=»");
            }
            finally
            {
                output.WriteLine(Printable(live.Serial(Micro)[before..]));
                foreach (var d in live.Inspect("U1")) output.WriteLine($"{d.Info.Id}: {d.TransactionCount} transacciones, fallo {d.Fault}");
            }

            output.WriteLine($"MEDIDA del reinicio en blando a la primera lectura T_C=: {live.Snapshot!.Time - tReset:0.00} s simulados");
            Assert.Contains("# con MicroPython: onewire + ds18x20", live.Serial(Micro), StringComparison.Ordinal);
            Assert.Equal(25, Read(), 6);
            live.SetQuantity("U1", "T", 23.5);
            int seen = Count();
            Until(live, () => Count() >= seen + 2, 60, "llegaron dos lecturas más");
            Assert.Equal(23.5, Read(), 6);
            live.SetQuantity("U1", "T", -10.125);
            seen = Count();
            Until(live, () => Count() >= seen + 2, 60, "llegaron dos lecturas más");
            Assert.Equal(-10.125, Read(), 6);
            Assert.Null(live.Inspect("U1").Single().Fault);
            Assert.DoesNotContain("Traceback", live.Serial(Micro), StringComparison.Ordinal);
        }
    }
}
