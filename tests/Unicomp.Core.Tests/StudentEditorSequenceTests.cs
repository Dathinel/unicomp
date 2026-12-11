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
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Xunit.Sdk;

namespace Unicomp.Core.Tests;

public class StudentEditorSequenceTests
{
    [Theory]
    [InlineData(17, 12)]
    [InlineData(241, 12)]
    [InlineData(2026, 12)]
    [InlineData(65537, 12)]
    [InlineData(104729, 12)]
    [InlineData(8675309, 12)]
    [InlineData(17, 15)]
    [InlineData(241, 15)]
    [InlineData(2026, 15)]
    [InlineData(65537, 15)]
    [InlineData(104729, 15)]
    [InlineData(8675309, 15)]
    public void Mixed_edits_preserve_both_views_and_exact_history(int seed, int operationKinds)
    {
        var basic = TestCatalog.Create();
        var alternate = basic.Get("resistencia_330") with { Id = "resistencia_470", Electrical = new(ElectricalModel.Resistor, 470) };
        var session = new EditorSession(new(1, [.. basic.Components, alternate]));
        session.Settle();
        using var live = session.Live;
        var random = new Random(seed);
        var initial = AssemblyJson.Write(session.Views.Assembly);
        var operations = new int[operationKinds];
        var step = 0;
        var recent = new Queue<string>();
        try
        {
            for (; step < 240; step++)
            {
                var views = session.Views;
                int operation = step < operations.Length ? step : random.Next(operations.Length);
                operations[operation]++;
                if (views.Circuit.Components.Count < 2) views.AddComponent("resistencia_330");
                var components = views.Circuit.Components;
                string reference = components[random.Next(components.Count)].Reference;
                recent.Enqueue($"{step}: operación {operation}, {reference}");
                if (recent.Count > 8) recent.Dequeue();
                session.Schematic.SelectReference(reference);
                switch (operation)
                {
                    case 0 when components.Count < 7:
                        session.BeginPlace("resistencia_330");
                        var free = AutoPlace3D.FindFree(session.Board, basic.Get("resistencia_330"), reference, views.Circuit, views.Layout, views.Catalog);
                        if (free?.Anchor is { } h)
                        {
                            session.MoveCursor(StudentTestSupport.Over(session.Board, h));
                            session.Click(StudentTestSupport.Over(session.Board, h));
                        }
                        session.Cancel();
                        break;
                    case 1:
                        session.BeginMove(reference);
                        session.MoveCursor(StudentTestSupport.Over(session.Board, new Hole(random.Next(2) == 0 ? "c" : "h", random.Next(6, 53))));
                        session.Click(StudentTestSupport.Over(session.Board, new Hole(random.Next(2) == 0 ? "c" : "h", random.Next(6, 53))));
                        session.Cancel();
                        break;
                    case 2: session.Schematic.RotateSelected(); break;
                    case 3: session.Schematic.Nudge(random.Next(-2, 3), random.Next(-2, 3)); break;
                    case 4:
                    case 5:
                        if (components.Count > 1)
                        {
                            var other = components.First(c => c.Reference != reference).Reference;
                            var a = new PinRef(reference, "2");
                            var b = new PinRef(other, "1");
                            if (!AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog).Connected(a, b))
                            {
                                if (operation == 4) views.Connect(a, b, "verde");
                                else views.Connect3D(Terminal.Of(a), Terminal.Of(b), "azul");
                            }
                        }
                        break;
                    case 6: Assert.True(views.SetValue(reference, random.Next(1, 20000))); break;
                    case 7: Assert.True(views.ReplaceDefinition(reference, alternate.Id)); break;
                    case 8 when components.Count > 2: session.Schematic.DeleteSelected(); break;
                    case 9 when components.Count < 7:
                        Assert.True(session.Schematic.Copy());
                        Assert.Single(session.Schematic.Paste());
                        break;
                    case 10: session.Undo(); break;
                    case 11: session.Redo(); break;
                    case 12:
                        session.SelectReference(reference);
                        session.Rotate();
                        break;
                    case 13: session.Schematic.FlipSelected(); break;
                    case 14 when views.Circuit.Wires.Count > 0:
                        views.Disconnect(views.Circuit.Wires[random.Next(views.Circuit.Wires.Count)].Id);
                        break;
                }
                session.ViewsChanged();
                session.Settle();
                StudentTestSupport.AssertConsistent(session.Views);
            }
            Assert.All(operations, count => Assert.True(count > 0));
            var final = AssemblyJson.Write(session.Views.Assembly);
            // Se rehace lo mismo que se deshizo: si la secuencia acabó en un «deshacer», rehacerlo todo iría más allá del estado final.
            var undone = 0;
            while (session.Views.History.CanUndo)
            {
                session.Undo();
                undone++;
                session.Settle();
                StudentTestSupport.AssertConsistent(session.Views);
            }
            Assert.Equal(initial, AssemblyJson.Write(session.Views.Assembly));
            for (; undone > 0; undone--)
            {
                session.Redo();
                session.Settle();
                StudentTestSupport.AssertConsistent(session.Views);
            }
            Assert.Equal(final, AssemblyJson.Write(session.Views.Assembly));
        }
        catch (Exception ex)
        {
            throw new XunitException($"Semilla {seed}, paso {step}, {operationKinds} operaciones ({string.Join("; ", recent)}): {ex}");
        }
    }
}
