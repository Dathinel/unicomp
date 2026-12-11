// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Sexta revisión de Devin (23-nov): abrir con las huellas de unicomp.json en vez de marca y sello. Vistas fallar antes del arreglo.</summary>
public sealed class CollabReviewTests6 : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r6-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static Assembly Named(string name, int boards)
    {
        var a = new Assembly { Notes = name };
        a.Circuit.Name = name;
        for (int i = 1; i < boards; i++) a.Layout3D.Boards.Add(a.Layout3D.Boards[0] with { });
        return a;
    }

    /// <summary>Los archivos que dejaría un guardado de <paramref name="assembly"/> (sin escribirlos).</summary>
    private string Snapshot(Assembly assembly)
    {
        string folder = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8] + UnicompFolder.Extension);
        UnicompFolder.Save(folder, assembly, null);
        return folder;
    }

    [Fact]
    public void A_section_newer_than_its_index_is_never_read_as_a_mix()
    {
        string project = Snapshot(Named("A", 1));
        string other = Snapshot(Named("B", 3));
        // Llegó por OneDrive el circuito de B y aún no su índice ni su montaje 3D: no hay un guardado entero que leer.
        File.Copy(Path.Combine(other, "circuito.json"), Path.Combine(project, "circuito.json"), overwrite: true);
        var error = Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Load(project));
        Assert.Equal(["circuito.json"], error.Files);
    }

    [Fact]
    public async Task A_save_that_finishes_while_reading_is_read_whole()
    {
        string project = Snapshot(Named("A", 1));
        string other = Snapshot(Named("B", 3));
        foreach (var name in new[] { "circuito.json", "montaje3d.json" })
            File.Copy(Path.Combine(other, name), Path.Combine(project, name), overwrite: true);
        // El índice de B (con sus huellas), el último, llega un poco después.
        var finish = Task.Run(async () =>
        {
            await Task.Delay(400);
            File.Copy(Path.Combine(other, "unicomp.json"), Path.Combine(project, "unicomp.json"), overwrite: true);
        });
        var read = UnicompFolder.Load(project);
        await finish;
        Assert.Equal(("B", "B", 3), (read.Circuit.Name, read.Notes, read.Layout3D.Boards.Count));
    }

    [Fact]
    public void Saving_removes_the_mark_and_seal_of_the_previous_design()
    {
        string project = Snapshot(Named("A", 1));
        File.WriteAllText(Path.Combine(project, ".unicomp-guardando"), "2026-11-23T08:00:00Z");
        File.WriteAllText(Path.Combine(project, ".unicomp-sello"), "3 ABC");
        UnicompFolder.Save(project, Named("A2", 1), null);
        Assert.False(File.Exists(Path.Combine(project, ".unicomp-guardando")));
        Assert.False(File.Exists(Path.Combine(project, ".unicomp-sello")));
        Assert.Equal("A2", UnicompFolder.Load(project).Circuit.Name);
    }

    /// <summary>Desde la revisión de ChatGPT (hallazgo 1), solo si la persona lo confirma: sin confirmar, se pregunta.</summary>
    [Fact]
    public void A_git_merge_that_edits_a_section_by_hand_still_opens()
    {
        string project = Snapshot(Named("A", 1));
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        string path = Path.Combine(project, "circuito.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"A\"", "\"A unido\"", StringComparison.Ordinal));
        Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Load(project));
        using var zip = new MemoryStream();
        UnicompFile.WriteZip(zip, UnicompFolder.Read(project, acceptDisk: true));
        zip.Position = 0;
        Assert.Equal("A unido", UnicompFile.Load(zip).Circuit.Name);
    }
}
