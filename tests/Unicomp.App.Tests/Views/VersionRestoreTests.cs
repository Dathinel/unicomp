// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Packages;
using Unicomp.App.Views.Team.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Views;

public sealed class VersionRestoreTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("circuito")]
    public async Task R2_Equipo_restaura_editor_simulacion_y_guardado_sin_ayuda_externa(string? section)
    {
        var (session, saved) = Prepared();
        using var live = session.Live;
        VersionRestore.Apply(session, saved, "restaurar versión", section, null);
        await session.Analysis;
        Assert.Equal("2.0.0", session.Definition("R1")?.Source?.Version);
        AssertCurrent(session, .005);
        using var output = new MemoryStream();
        session.PrepareSave(null)(output);
        var reopened = ProjectSnapshot.FromZip(output.ToArray());
        Assert.Equal("2.0.0", Assert.Single(reopened.Assembly.Definitions, d => d.Source is not null).Source!.Version);
        session.Undo();
        AssertCurrent(session, .015151515);
        session.Redo();
        AssertCurrent(session, .005);
    }

    [Fact]
    public void R2_Equipo_revierte_editor_simulacion_y_codigo_si_falla_la_restauracion()
    {
        var (session, saved) = Prepared();
        using var live = session.Live;
        session.Code.Import(new Dictionary<string, byte[]> { ["codigo/main.py"] = [1, 2, 3] });
        string before = AssemblyJson.Write(session.Views.Assembly);
        int callbacks = 0;
        Assert.Throws<InvalidOperationException>(() => VersionRestore.Apply(session, saved, "restaurar versión", null, () =>
        {
            if (++callbacks == 1) throw new InvalidOperationException("fallo al refrescar código");
        }));
        Assert.Equal(2, callbacks);
        Assert.Equal(before, AssemblyJson.Write(session.Views.Assembly));
        Assert.Equal("1.0.0", session.Definition("R1")?.Source?.Version);
        Assert.Equal(new byte[] { 1, 2, 3 }, session.Code.Entries["codigo/main.py"]);
        AssertCurrent(session, .015151515);
    }

    private static (EditorSession Session, ProjectSnapshot Saved) Prepared()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var resistor = catalog.Get("Resistencia_330") with
        {
            Source = new("unicomp-basicos", "1.0.0", "CC-BY-4.0", PackageOrigin.Installed, "Resistencia_330"),
        };
        var source = catalog.Get("Bateria_9V_clip");
        var session = new EditorSession(new(3, [resistor, source]));
        string r = session.Views.AddComponent(resistor.Id);
        string v = session.Views.AddComponent(source.Id);
        session.Views.SetValue(v, 5);
        session.Views.Connect(new(v, "VCC"), new(r, "1"));
        session.Views.Connect(new(r, "2"), new(v, "GND"));
        session.ViewsChanged();
        var installed = new ComponentCatalog(3, [source, resistor with
        {
            Source = resistor.Source! with { Version = "2.0.0" }, Electrical = resistor.Electrical with { Value = 1000 },
        }]);
        session.RefreshLibrary(installed);
        Assert.True(session.UpdateDefinition(r));
        var saved = new ProjectSnapshot(AssemblyJson.Read(AssemblyJson.Write(session.Views.Assembly)), new Dictionary<string, byte[]>());
        session.Undo();
        session.RefreshLibrary(installed);
        AssertCurrent(session, .015151515);
        return (session, saved);
    }

    private static void AssertCurrent(EditorSession session, double expected)
    {
        var snapshot = session.Live.Advance(.001);
        Assert.True(snapshot.Converged);
        Assert.InRange(snapshot.Current("R1"), expected - 1e-6, expected + 1e-6);
    }
}
