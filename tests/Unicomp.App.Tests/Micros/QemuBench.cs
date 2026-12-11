// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// Lo que necesitan las pruebas con el ESP32 emulado de verdad (QEMU): el módulo <c>unicomp-mcu-esp32</c> en el <c>.entorno</c>
/// (<c>build\compilar-qemu-esp32.ps1</c>), el <c>arduino-cli</c> del Arduino IDE y el sketch de la estación
/// (<c>UNICOMP_ESTACION_FIRMWARE</c>, o <c>.entorno\estacion\estacion_meteo</c>). Si falta algo, las pruebas salen omitidas, como las de ngspice.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class QemuBench
{
    public static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    public static string? Sketch => McuModuleLocator.StationSketch();

    public static string? Module => McuModuleLocator.FindEsp32(null);

    public static string? Cli => ArduinoCli.Find();

    /// <summary>Por qué no se pueden correr (null si se puede).</summary>
    public static string? Missing =>
        Module is null ? "falta el módulo del ESP32 (build\\compilar-qemu-esp32.ps1 lo deja en .entorno\\qemu-esp32\\modulo)"
        : Cli is null ? "falta arduino-cli (el del Arduino IDE)"
        : Sketch is not { } sketch || !File.Exists(Path.Combine(sketch, "estacion_meteo.ino")) ? "falta el sketch de la estación (UNICOMP_ESTACION_FIRMWARE o .entorno\\estacion\\estacion_meteo)"
        : null;

    private static readonly Lazy<FirmwareBuild> s_station = new(() =>
        // Caché propia: las pruebas que compilan otra copia de estacion_meteo en la caché común publican su imagen y borran las «viejas» del
        // mismo nombre, y esta desaparecía a mitad de la suite («Could not find file …estacion_meteo-….bin»).
        new ArduinoCli(Cli!, StationCache).BuildAsync(Sketch!, "esp32:esp32:nodemcu-32s").GetAwaiter().GetResult());

    /// <summary>La caché de la imagen de la estación (las pruebas que sacan copias suyas por contenido la usan también).</summary>
    public static string StationCache => Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "arduino-estacion");

    /// <summary>La imagen de la estación compilada (una vez por corrida de pruebas; la caché la guarda entre corridas).</summary>
    public static string StationImage
    {
        get
        {
            var build = s_station.Value;
            Assert.True(build.Ok, $"No compiló la estación: {build.Message}\n{build.Log}");
            return build.Image!;
        }
    }

    /// <summary>La estación tal como la arma su guía (guias\estacion-meteorologica.json), con el NodeMCU-32S como M1.</summary>
    public static Circuit Station()
    {
        var session = new EditorSession(Catalog);
        var guide = GuideJson.ReadFile(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "guias", "estacion-meteorologica.json"));
        GuideReplay.Run(session, guide);
        return session.Views.Circuit.Copy();
    }

    /// <summary>Avanza hasta que el firmware haya impreso <paramref name="frames"/> tramas (o falla pasados <paramref name="maxSeconds"/> simulados).</summary>
    public static SimulationSnapshot UntilFrames(LiveSimulation live, string micro, int frames, double maxSeconds = 8)
    {
        double start = live.Snapshot?.Time ?? 0;
        while (true)
        {
            var snap = live.Advance(0.1);
            if (SerialFrames.Parse(live.Serial(micro)).Frames.Count >= frames) return snap;
            Assert.True(snap.Time - start < maxSeconds,
                $"En {maxSeconds} s simulados no llegaron {frames} tramas. Avisos: {string.Join(" | ", snap.Warnings.Select(w => w.Message))}\nSerie:\n{live.Serial(micro)}");
        }
    }
}

/// <summary>Prueba con el ESP32 emulado de verdad: omitida si falta el módulo, arduino-cli o el sketch de la estación.</summary>
[SupportedOSPlatform("windows")]
public sealed class QemuFactAttribute : FactAttribute
{
    public QemuFactAttribute() => Skip = QemuBench.Missing;
}
