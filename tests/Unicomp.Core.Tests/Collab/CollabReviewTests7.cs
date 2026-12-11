// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Revisión de ChatGPT sobre E1 y E2 (23-nov), lo de Core: cada prueba vista fallar con el código de antes del arreglo.</summary>
public sealed class CollabReviewTests7 : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r7-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;
    private static readonly DateTimeOffset Now = new(2026, 11, 23, 11, 0, 0, TimeSpan.Zero);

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

    private string Saved(Assembly assembly, IReadOnlyDictionary<string, byte[]>? extra = null)
    {
        string folder = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8] + UnicompFolder.Extension);
        UnicompFolder.Save(folder, assembly, null, extra);
        return folder;
    }

    [Fact]
    public void H1_in_git_a_half_arrived_save_is_not_accepted_as_good()
    {
        string project = Saved(Named("A", 1));
        string other = Saved(Named("B", 3));
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        File.Copy(Path.Combine(other, "circuito.json"), Path.Combine(project, "circuito.json"), overwrite: true);
        Assert.ThrowsAny<IOException>(() => UnicompFolder.Load(project));
    }

    [Fact]
    public void H1_after_the_person_confirms_it_reads_what_is_on_disk()
    {
        string project = Saved(Named("A", 1));
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        string path = Path.Combine(project, "circuito.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("\"A\"", "\"A unido\"", StringComparison.Ordinal));
        var mismatch = Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Load(project));
        Assert.Equal(["circuito.json"], mismatch.Files);
        using var zip = new MemoryStream();
        UnicompFile.WriteZip(zip, UnicompFolder.Read(project, acceptDisk: true));
        zip.Position = 0;
        Assert.Equal("A unido", UnicompFile.Load(zip).Circuit.Name);
    }

    [Fact]
    public void H2_a_code_file_added_from_outside_is_read_and_survives_saving()
    {
        var code = new Dictionary<string, byte[]> { ["codigo/U1/sk/sk.ino"] = Encoding.UTF8.GetBytes("void loop() {}\n") };
        string project = Saved(Named("A", 1), code);
        File.WriteAllText(Path.Combine(project, "codigo", "U1", "sk", "pines.h"), "#define LED 2\n");
        // Octava revisión, N2: lo añadido por fuera se conserva, pero incorporarlo requiere confirmar.
        Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Read(project));
        var entries = UnicompFolder.Read(project, acceptDisk: true);
        Assert.Contains(entries, e => e.Key == "codigo/U1/sk/pines.h");
        UnicompFolder.Write(project, entries);
        Assert.True(File.Exists(Path.Combine(project, "codigo", "U1", "sk", "pines.h")));
    }

    [Fact]
    public void H2_saving_does_not_delete_a_file_it_never_wrote()
    {
        string project = Saved(Named("A", 1));
        string added = Path.Combine(project, "codigo", "U1", "sk", "nuevo.h");
        Directory.CreateDirectory(Path.GetDirectoryName(added)!);
        File.WriteAllText(added, "// de fuera\n");
        // El documento abierto antes de añadirlo no lo lleva: guardar no lo borra.
        UnicompFolder.Save(project, Named("A2", 1), null);
        Assert.True(File.Exists(added));
    }

    [Fact]
    public void H3_pruning_keeps_the_copy_made_before_restoring()
    {
        string folder = Saved(Named("A", 1));
        ProjectHistory.Create(folder, [1], "Antes de restaurar el código de la v1", "", Ana, Now, ProjectHistory.BeforeRestore);
        ProjectHistory.Create(folder, [2], "Restaurado el código de la v1", "", Ana, Now, ProjectHistory.Restore);
        ProjectHistory.Prune(folder, keepAutomatic: 0);
        Assert.Contains(ProjectHistory.List(folder), v => v.Kind == ProjectHistory.BeforeRestore);
    }

    [Fact]
    public void H10_numbers_are_not_reused_after_pruning_every_automatic_version()
    {
        string folder = Saved(Named("A", 1));
        Assert.Equal(1, ProjectHistory.Create(folder, [1], "auto", "", Ana, Now, ProjectHistory.Auto).Number);
        ProjectHistory.Prune(folder, keepAutomatic: 0);
        Assert.Equal(2, ProjectHistory.Create(folder, [2], "otra", "", Ana, Now, ProjectHistory.Auto).Number);
    }
}
