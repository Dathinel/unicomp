// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Collab;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Lo que quedaba de E1 y E2 (23-nov): chinchetas del código y de la animación, el cable quitado en fantasma y el límite del historial.</summary>
public sealed class CollabPendingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1p-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 9, 0, 0, TimeSpan.Zero);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Code_pins_are_the_lines_of_the_open_threads_of_that_file_after_relocating_them()
    {
        var file = new CommentFile();
        const string entry = "codigo/U3/estacion/estacion.ino";
        file.Add(new CommentAnchor(AnchorKind.Code) { Target = entry, Detail = "2", Context = "delay(1000);" }, "x", "uno", Ana, Now);
        file.Add(new CommentAnchor(AnchorKind.Code) { Target = entry, Detail = "1", Context = "void loop() {" }, "x", "dos", Ana, Now);
        file.Add(new CommentAnchor(AnchorKind.Code) { Target = "codigo/otro.ino", Detail = "1" }, "x", "tres", Ana, Now);
        string resolved = file.Add(new CommentAnchor(AnchorKind.Code) { Target = entry, Detail = "1" }, "x", "cuatro", Ana, Now).Id;
        file.SetResolved(resolved, true, Ana, Now);
        // Dos líneas nuevas encima: los comentarios bajan con su texto.
        var pins = CommentAnchors.CodePins(file, entry, "// a\n// b\nvoid loop() {\n  delay(1000);\n}\n");
        Assert.Equal([3, 4], pins.Select(p => p.Line).Order());
        Assert.All(pins, p => Assert.Equal(Ana.Color, p.Color));
    }

    [Fact]
    public void Animation_pins_are_the_actions_with_open_threads()
    {
        var file = new CommentFile();
        file.Add(new CommentAnchor(AnchorKind.AnimationAction) { Target = "a1" }, "x", "más lento aquí", Ana, Now);
        file.Add(new CommentAnchor(AnchorKind.AnimationAction) { Target = "a1" }, "x", "y aquí", Ana, Now);
        string done = file.Add(new CommentAnchor(AnchorKind.AnimationAction) { Target = "a2" }, "x", "listo", Ana, Now).Id;
        file.SetResolved(done, true, Ana, Now);
        var pins = CommentAnchors.AnimationPins(file);
        Assert.Equal(2, Assert.Single(pins).Value);
        Assert.Equal("a1", pins.Keys.Single());
    }

    [Fact]
    public void A_removed_wire_is_drawn_as_a_ghost_from_the_version()
    {
        var old = new Assembly();
        foreach (var r in new[] { "R1", "R2" }) old.Circuit.Components.Add(new ComponentInstance(r, "Resistencia_10k"));
        old.Circuit.EnsureUids();
        var logical = old.Circuit.Connect(new PinRef("R1", "1"), new PinRef("R2", "1"));
        old.Layout3D.Wires.Add(new Layout3D.LayoutWire("c9", Terminal.Of(new PinRef("R1", "1")), Terminal.Of(new PinRef("R2", "1")), CircuitWireId: logical.Id));
        old.Layout3D.Wires.Add(new Layout3D.LayoutWire("c10", Terminal.Of(new PinRef("R1", "2")), Terminal.Of(new PinRef("R2", "2"))));
        var marks = new Dictionary<string, ChangeKind> { [logical.Id] = ChangeKind.Removed, ["c10"] = ChangeKind.Changed };
        Assert.Equal(["c9"], ProjectDiff.GhostWires(old, marks));
    }

    [Fact]
    public void The_history_keeps_the_newest_automatic_versions_and_every_named_one()
    {
        string folder = Path.Combine(_root, "p" + UnicompFolder.Extension);
        UnicompFolder.Save(folder, new Assembly(), null);
        ProjectHistory.Create(folder, [1], "Antes del ESP32-S3", "", Ana, Now);
        for (int i = 0; i < 5; i++) ProjectHistory.Create(folder, [(byte)i], $"Al guardar el informe {i}", "", Ana, Now.AddMinutes(i), ProjectHistory.Auto);
        ProjectHistory.Create(folder, [9], "Restaurada la v2", "", Ana, Now.AddMinutes(10), ProjectHistory.Restore);
        int removed = ProjectHistory.Prune(folder, keepAutomatic: 2);
        var left = ProjectHistory.List(folder);
        Assert.Equal(4, removed);
        Assert.Equal(["Antes del ESP32-S3", "Al guardar el informe 4", "Restaurada la v2"], left.Select(v => v.Name));
        Assert.Equal(3, Directory.EnumerateFiles(Path.Combine(folder, ProjectHistory.Folder), "v*.unicomp").Count());
        // Los números no se reutilizan: la siguiente sigue tras la última.
        Assert.Equal(8, ProjectHistory.Create(folder, [1], "Otra", "", Ana, Now).Number);
    }
}
