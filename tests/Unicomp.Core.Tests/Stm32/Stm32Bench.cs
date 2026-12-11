// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;
using Unicomp.Core.Stm32;

namespace Unicomp.Core.Tests.Stm32;

/// <summary>
/// Lo que necesitan las pruebas de los STM32 (F11): el arduino-cli del Arduino IDE con el núcleo STMicroelectronics:stm32, Renode
/// (<see cref="RenodeLocator"/>) y el catálogo con la Blue Pill y la Nucleo F401RE (Datos\catalogo-f11.json).
/// </summary>
internal static class Stm32Bench
{
    public const string BluePill = "STMicroelectronics:stm32:GenF1:pnum=BLUEPILL_F103C8";
    public const string Nucleo = "STMicroelectronics:stm32:Nucleo_64:pnum=NUCLEO_F401RE";

    public static bool Core => Avr.AvrBench.Cli is not null && Directory.Exists(Path.Combine(
        Environment.GetEnvironmentVariable("UNICOMP_ARDUINO15") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arduino15"),
        "packages", "STMicroelectronics", "hardware", "stm32"));

    public static readonly Lazy<ComponentCatalog> Catalog = new(() =>
    {
        var basic = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f11.json"));
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return basic with { Components = [.. basic.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components] };
    });

    /// <summary>Compila el sketch y devuelve su ELF; se compila una vez por huella (con -Og y -g si <paramref name="debug"/>).</summary>
    public static string Elf(string name, string source, string fqbn = BluePill, bool debug = false)
    {
        string print = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fqbn + "|" + debug + "|" + source)))[..16];
        string root = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "stm32", $"{name}-{print}");
        string elf = Path.Combine(root, "out", name + ".ino.elf");
        if (File.Exists(elf)) return elf;
        string sketch = Path.Combine(root, name);
        Directory.CreateDirectory(sketch);
        File.WriteAllText(Path.Combine(sketch, name + ".ino"), source);
        var psi = new ProcessStartInfo(Avr.AvrBench.Cli!)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.Environment["ARDUINO_BUILD_CACHE_PATH"] = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "stm32", "cache");
        var args = new List<string> { "compile", "--jobs", "2", "--fqbn", fqbn, "--build-path", Path.Combine(root, "build"), "--output-dir", Path.Combine(root, "out") };
        if (debug) args.Add("--optimize-for-debug");
        args.Add(sketch);
        foreach (string a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stderr = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0 && File.Exists(elf), $"No compiló {name}: {stdout} {stderr.Result}");
        return elf;
    }

    /// <summary>Un ejemplo de guias\firmware (f11_*), compilado.</summary>
    public static string Example(string name, string fqbn = BluePill)
    {
        string dir = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(dir, "guias", "firmware"))) dir = Path.GetDirectoryName(dir)!;
        return Elf(name, File.ReadAllText(Path.Combine(dir, "guias", "firmware", name, name + ".ino")), fqbn);
    }
}

/// <summary>Abre los STM32 de un montaje en Renode, cada referencia con su ELF.</summary>
internal sealed class Stm32Host : IMcuHost, IDisposable
{
    private readonly Dictionary<string, string> _elfs = new(StringComparer.Ordinal);

    public List<RenodeMcu> Opened { get; } = [];

    public bool Debug { get; init; }

    public Stm32Host With(string reference, string elf)
    {
        _elfs[reference] = elf;
        return this;
    }

    public IReadOnlySet<string> Emulated(Circuit.Circuit circuit, ComponentCatalog catalog) =>
        circuit.Components.Where(c => _elfs.ContainsKey(c.Reference) && catalog.Find(c.DefinitionId) is { } d && McuFamily.IsStm32(d)).Select(c => c.Reference).ToHashSet();

    public IMcuEngine Open(string reference, ComponentDefinition board)
    {
        var engine = new RenodeMcu(reference, new RenodeMcuOptions(_elfs[reference], McuFamily.Of(board)!) { Debug = Debug });
        Opened.Add(engine);
        return engine;
    }

    public void Dispose()
    {
        foreach (var e in Opened) e.Dispose();
    }
}

/// <summary>Prueba con un sketch compilado por el núcleo STM32 de Arduino y corrido en Renode: omitida si falta alguno.</summary>
public sealed class Stm32FactAttribute : FactAttribute
{
    public Stm32FactAttribute()
    {
        if (!Stm32Bench.Core) Skip = "falta arduino-cli (el del Arduino IDE) con el núcleo STMicroelectronics:stm32";
        else if (RenodeLocator.Find() is null) Skip = "falta Renode (.entorno\renode o UNICOMP_RENODE)";
    }
}
