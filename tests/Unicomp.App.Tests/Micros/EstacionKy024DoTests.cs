// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// La autoprueba del ensamblaje (MainWindow.SelfTest.Assembly.cs) con el catálogo de la biblioteca por paquetes: la estación de la
/// guía, un KY-024 añadido al NodeMCU y 113,7 Hz de estímulo; DO baja una vez por imán en la simulación eléctrica. El pin USB que P1
/// añadió al NodeMCU con rol PowerIn lo dejaba sin 3V3 (una placa sin PowerIn se da por enchufada al PC) y DO no se movía.
/// </summary>
public sealed class EstacionKy024DoTests(ITestOutputHelper output)
{
    [Fact]
    public void DO_del_KY024_pulsa_con_el_estimulo_en_la_estacion_con_la_biblioteca_por_paquetes()
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        string library = Path.Combine(root, "dist", "biblioteca");
        Assert.True(Directory.Exists(library), "falta dist\\biblioteca (build\\app.ps1)");
        using var dir = new TempDirectory();
        var catalog = LibrarySet.Load(Rodaje.Packages.PackageLocations.Under(dir.Path, [library]),
            CatalogJson.ReadFile(Path.Combine(library, "catalogo.json"))).Catalog;
        var session = new EditorSession(catalog);
        using (var stream = File.OpenRead(Path.Combine(root, "guias", "estacion-mecanica.unicomp"))) session.Load(stream);
        var views = session.Views;
        string micro = views.AddComponent("NodeMCU_32S");
        string ky = views.AddComponent("KY-024");
        string rh = views.AddComponent("Resistencia_1M", anchor3D: new Hole("c", 2));
        void Wire(string a, string pa, string b, string pb) => views.Connect3D(Terminal.Of(new PinRef(a, pa)), Terminal.Of(new PinRef(b, pb)), "verde");
        Wire(micro, "3V3", ky, "+");
        Wire(micro, "GND", ky, "G");
        Wire(micro, "G34", ky, "AO");
        Wire(micro, "G27", ky, "DO");
        Wire(ky, "DO", rh, "1");
        Wire(rh, "2", ky, "CURSOR");
        session.ViewsChanged();
        session.TurnTo(ky, 0.5144);
        session.SetStimulus(ky, 113.7);

        using var live = new LiveSimulation(views.Catalog);
        live.Set(views.Circuit);
        live.Advance(0.05);
        var falls = new List<double>();
        bool high = false;
        double min = double.MaxValue, max = double.MinValue;
        for (int k = 1; k <= 600; k++)
        {
            var snap = live.Advance(LiveSimulation.StepSeconds);
            double v = snap.Voltage(new PinRef(ky, "DO")) ?? 0;
            (min, max) = (Math.Min(min, v), Math.Max(max, v));
            if (!high && v > 1.65) high = true;
            else if (high && v < 1.65) { high = false; falls.Add(k * LiveSimulation.StepSeconds); }
        }
        output.WriteLine($"DO de {min:0.000} a {max:0.000} V, {falls.Count} bajadas; estímulo {views.Circuit.Components.First(c => c.Reference == ky).Stimulus}");
        Assert.True(falls.Count > 1, $"DO no pulsa: de {min:0.000} a {max:0.000} V");
        Assert.Equal(113.7, (falls.Count - 1) / (falls[^1] - falls[0]), 113.7 * 0.01);
    }
}
