// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

internal static class StudentTestSupport
{
    public static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Unicomp.slnx"))) directory = directory.Parent;
            return directory?.FullName ?? throw new DirectoryNotFoundException("No está la raíz de Unicomp.");
        }
    }

    public static ComponentCatalog ExportedCatalog() => CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    public static Ray Over(BoardSet board, Hole hole) => new((board.Position(hole) + new Vector3(0, 0.1f, 0)).ToNumerics(), new System.Numerics.Vector3(0, -1, 0));

    public static void ApplyStep(EditorSession session, GuideStep step, Dictionary<string, string> mapping)
    {
        if (step.Kind == GuideStepKind.Place)
        {
            Hole? hole = step.SuggestedHole is { } h ? GuideStep.ParseHole(h) : null;
            var def = session.Views.Catalog.Get(step.DefinitionId!);
            var fit = hole is { } at ? step.Fit(session.Board, def, at) : null;
            Vector3? table = step.Table is [var x, var z] ? AutoPlace3D.OnTable(def, "?", (float)(x / 1000), (float)(z / 1000), step.Rotation).Position : null;
            var reference = session.Views.AddComponent(step.DefinitionId!, anchor3D: hole, value: step.Value, rotation3D: fit?.Rotation ?? step.Rotation, free3D: table, legSpan: fit?.Span);
            // Con la referencia de la guía si está libre, como la pone la app (EditorSession.AddGuided): el esquema de las pruebas es el que ve el alumno.
            if (step.Reference is { } name && name != reference && session.Views.Circuit.Components.TrueForAll(c => c.Reference != name) && session.Views.SetReference(reference, name)) reference = name;
            mapping.Add(step.Reference!, reference);
        }
        else if (step.Kind == GuideStepKind.Connect)
        {
            Terminal Map(string text)
            {
                var end = GuideStep.ParseEnd(text);
                return end.Pin is { } pin ? Terminal.Of(pin with { Component = mapping[pin.Component] }) : end;
            }
            var (a, b) = (Map(step.From!), Map(step.To!));
            if (a.Pin is { } pa && b.Pin is { } pb) session.Views.Connect(pa, pb, step.Color);
            else session.Views.Connect3D(a, b, step.Color);
        }
        session.ViewsChanged();
        session.Settle();
    }

    public static EditorSession CompleteGuide(string file)
    {
        var guide = GuideJson.ReadFile(Path.Combine(Root, "guias", file));
        var session = new EditorSession(ExportedCatalog());
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in guide.Steps) ApplyStep(session, step, mapping);
        return session;
    }

    public static void AssertConsistent(CircuitViews views)
    {
        var references = views.Circuit.Components.Select(c => c.Reference).ToArray();
        Assert.Equal(references.Length, references.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(references.Order(), views.Layout.Placements.Select(p => p.Reference).Order());
        // Cada pieza tiene exactamente sus símbolos: uno, o uno por canal (U1:A y U1:B); ni repetidos ni de más.
        var units = views.Circuit.Components.SelectMany(c => Enumerable.Range(0, Unicomp.Core.Schematic.SymbolShapes.Units(views.Catalog.Get(c.DefinitionId))).Select(u => (c.Reference, Unit: u)));
        Assert.Equal(units.Order(), views.Schematic.Symbols.Select(s => (s.Reference, s.Unit)).Order());
        var ids = views.Circuit.Wires.Select(w => w.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        // Cada cable lógico está en el esquema una vez: trazado, pendiente o como símbolo de masa o alimentación en sus pines.
        var ported = new Unicomp.Core.Schematic.SchematicNets(views.Circuit, views.Catalog);
        Assert.Equal(ids.Order(), views.Schematic.Wires.Select(w => w.WireId).Concat(views.PendingConnections().Select(w => w.Id)).Concat(views.Circuit.Wires.Where(ported.IsPort).Select(w => w.Id)).Order());
        Assert.Equal(views.Layout.Wires.Count, views.Layout.Wires.Select(w => w.Id).Distinct(StringComparer.Ordinal).Count());
        var ends = views.Layout.Wires.Select(w => string.CompareOrdinal(w.A.ToString(), w.B.ToString()) <= 0 ? (w.A, w.B) : (w.B, w.A)).ToArray();
        Assert.Equal(ends.Length, ends.Distinct().Count());
        var linked = views.Layout.Wires.Where(w => w.CircuitWireId is not null).Select(w => w.CircuitWireId!).ToArray();
        Assert.Equal(linked.Length, linked.Distinct(StringComparer.Ordinal).Count());
        Assert.All(linked, id => Assert.Contains(id, ids));
        void CheckPin(PinRef pin)
        {
            Assert.Contains(pin.Component, references);
            Assert.Contains(views.Catalog.Get(views.Circuit.Component(pin.Component).DefinitionId).Pins, p => p.Matches(pin.Pin));
        }
        var physical = AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog);
        foreach (var wire in views.Circuit.Wires)
        {
            CheckPin(wire.A);
            CheckPin(wire.B);
            Assert.True(physical.Connected(wire.A, wire.B), $"{wire.Id}: {wire.A} → {wire.B} no existe en 3D.");
        }
        var logical = CircuitAnalysis.Nodes(views.Circuit, views.Catalog);
        foreach (var net in physical.Build())
            Assert.Single(net.Pins.Select(logical.Node).Distinct());
        foreach (var wire in views.Layout.Wires)
        {
            if (wire.A.Pin is { } a) CheckPin(a);
            if (wire.B.Pin is { } b) CheckPin(b);
        }
        if (views.Layout.NewBoard() is not { } board) return;
        var holes = views.Layout.Placements.SelectMany(p => AutoPlace3D.PinHoles(board, p, views.Circuit, views.Catalog)).Select(p => p.Hole).ToArray();
        Assert.All(holes, h => Assert.True(board.IsValid(h), $"Pata fuera de placa: {h}."));
        Assert.Equal(holes.Length, holes.Distinct().Count());
    }
}
