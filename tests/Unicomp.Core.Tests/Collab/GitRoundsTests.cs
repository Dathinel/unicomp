// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Collab;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Collab;

public sealed class GitRoundsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e3-" + Guid.NewGuid().ToString("N"));
    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        string temporary = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(_root).StartsWith(temporary, StringComparison.OrdinalIgnoreCase)) throw new IOException("El repositorio de prueba debe estar bajo TEMP.");
        // Los objetos de Git son de solo lectura en Windows.
        foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Unicomp.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException();
    }

    private static string[] Driver => [Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT")!, "dotnet.exe"),
        Path.Combine(Root(), "src", "Unicomp.Git", "bin", "Debug", "net10.0", "Unicomp.Git.dll")];

    private ProjectGit Repository()
    {
        string folder = Path.Combine(_root, "estacion.unicompdir");
        UnicompFolder.Save(folder, new Assembly { Circuit = EstacionMeteoTests.Estacion() }, null);
        var git = new ProjectGit(folder);
        git.Run("init", "-b", "main").RequireSuccess();
        git.Run("config", "--local", "user.email", "prueba@example.invalid").RequireSuccess();
        git.Run("config", "--local", "commit.gpgsign", "false").RequireSuccess();
        git.Configure("Ana", Driver);
        Commit(git, "Base de la estación");
        return git;
    }
    private static void Commit(ProjectGit git, string note) { git.Run("add", "--all").RequireSuccess(); git.Run("commit", "-m", note).RequireSuccess(); }
    private static void Change(ProjectGit git, string reference, double value)
    {
        var a = UnicompFolder.Load(git.Folder);
        int index = a.Circuit.Components.FindIndex(c => c.Reference == reference);
        a.Circuit.Components[index] = a.Circuit.Components[index] with { Value = value };
        UnicompFolder.Save(git.Folder, a, null);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Correction6_git_tree_cannot_redirect_a_reused_name(bool reuse)
    {
        var git = Repository();
        var original = new Assembly();
        original.Circuit.Components.Add(new("U1", "ESP32_DevKit_38P") { Uid = "micro" });
        if (reuse) original.Circuit.Components.Add(new("U2", "ESP32_DevKit_38P") { Uid = "other" });
        UnicompFolder.Save(git.Folder, original, null); Commit(git, "Base mínima");
        git.Run("switch", "-c", "ana").RequireSuccess();
        string renamed = reuse ? "U3" : "U2";
        original.Circuit.Components[0] = original.Circuit.Components[0] with { Reference = renamed };
        if (reuse) original.Circuit.Components[1] = original.Circuit.Components[1] with { Reference = "U1" };
        UnicompFolder.Save(git.Folder, original, null); Commit(git, "Renombrar");
        git.Run("switch", "main").RequireSuccess();
        var other = UnicompFolder.Load(git.Folder);
        other.Mechanics.Loads.Add(new MechLoad("L1", LoadKind.Mass, 1) { BodyReference = "U1" });
        UnicompFolder.Save(git.Folder, other, null); Commit(git, "Carga nueva");
        git.Run("merge", "--no-commit", "ana").RequireSuccess();
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        Assert.Equal(renamed, Assert.Single(proposal.Snapshot!.Assembly.Mechanics.Loads).BodyReference);
        Assert.True(proposal.CanAccept);
        merger.Accept(proposal);
        Assert.Equal(renamed, Assert.Single(UnicompFolder.Load(git.Folder).Mechanics.Loads).BodyReference);
    }

    [Fact]
    public void Correction5_adjacent_code_edits_never_accept_git_markers()
    {
        var git = Repository();
        string file = Path.Combine(git.Folder, "codigo", "U1", "main.ino");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "int a = 0;\nint b = 0;\n"); Commit(git, "Código base");
        git.Run("switch", "-c", "ana").RequireSuccess();
        File.WriteAllText(file, "int a = 1;\nint b = 0;\n"); Commit(git, "Primera línea");
        git.Run("switch", "main").RequireSuccess();
        File.WriteAllText(file, "int a = 0;\nint b = 2;\n"); Commit(git, "Segunda línea");
        Assert.Equal(1, git.Run("merge", "--no-commit", "ana").ExitCode);
        Assert.Contains("<<<<<<<", File.ReadAllText(file));
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        Assert.Equal("int a = 1;\nint b = 2;\n", Encoding.UTF8.GetString(proposal.Snapshot!.Code["codigo/U1/main.ino"]));
        Assert.True(proposal.CanAccept);
        merger.Accept(proposal);
        Assert.Equal("int a = 1;\nint b = 2;\n", File.ReadAllText(file));
        Assert.Empty(git.Run("diff", "--name-only", "--diff-filter=U").Text);
    }

    [Fact]
    public void Correction5_team_document_deleted_after_merge_stays_deleted()
    {
        var git = Repository();
        string path = Path.Combine(git.Folder, "equipo", "tareas.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"items":[{"id":"a","value":0},{"id":"b","value":0}]}"""); Commit(git, "Tareas base");
        git.Run("switch", "-c", "ana").RequireSuccess();
        File.WriteAllText(path, """{"items":[{"id":"a","value":1},{"id":"b","value":0}]}"""); Commit(git, "Tarea de Ana");
        git.Run("switch", "main").RequireSuccess();
        File.WriteAllText(path, """{"items":[{"id":"a","value":0},{"id":"b","value":2}]}"""); Commit(git, "Tarea de Luis");
        git.Run("merge", "--no-commit", "ana").RequireSuccess();
        git.Run("rm", "-f", "equipo/tareas.json").RequireSuccess();
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        Assert.Null(proposal.ExtraDocuments["equipo/tareas.json"].Value);
        Assert.True(proposal.CanAccept);
        merger.Accept(proposal);
        Assert.False(File.Exists(path));
        Assert.DoesNotContain("equipo/tareas.json", git.Run("ls-files").Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Real_git_merge_of_the_station_uses_driver_and_keeps_json_readable(bool conflict)
    {
        var git = Repository();
        string first = UnicompFolder.Load(git.Folder).Circuit.Components.First(c => c.Reference.StartsWith('R')).Reference;
        string second = UnicompFolder.Load(git.Folder).Circuit.Components.First(c => c.Reference.StartsWith('R') && c.Reference != first).Reference;
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, first, 12345); Commit(git, "Cambio de Ana");
        git.Run("switch", "-c", "luis", "main").RequireSuccess();
        Change(git, conflict ? first : second, 54321); Commit(git, "Cambio de Luis");
        var merged = git.Run("merge", "--no-commit", "--no-ff", "ana");
        Assert.Equal(conflict ? 1 : 0, merged.ExitCode);
        Assert.NotNull(JsonNode.Parse(File.ReadAllText(Path.Combine(git.Folder, "circuito.json"))));
        Assert.True(File.Exists(Path.Combine(git.Folder, "equipo", "conflictos.json")));
        using var readable = UnicompFolder.OpenAsZip(git.Folder, acceptDisk: true);
        Assert.NotEmpty(UnicompFile.Load(readable).Circuit.Components);
        if (conflict) Assert.Throws<IOException>(git.EnsureNoConflicts);
        else
        {
            var a = UnicompFolder.Load(git.Folder);
            Assert.Equal(12345, a.Circuit.Component(first).Value);
            Assert.Equal(54321, a.Circuit.Component(second).Value);
        }
        var diff = git.Run("diff", "--textconv", "main", "ana", "--", "circuito.json");
        diff.RequireSuccess();
        Assert.Contains(first, diff.Text);
        Assert.Contains("12345", diff.Text);
    }

    [Fact]
    public void Sharing_and_sending_use_only_a_local_file_remote_and_preserve_email()
    {
        var git = Repository();
        string bare = Path.Combine(_root, "remoto.git"); Directory.CreateDirectory(bare);
        new ProjectGit(bare).Run("init", "--bare").RequireSuccess();
        git.PrepareShare(new Uri(bare + Path.DirectorySeparatorChar).AbsoluteUri, "Ana", Driver);
        Assert.Equal("prueba@example.invalid", git.Run("config", "--local", "user.email").Text);
        git.Send("Compartir estación");
        Assert.Equal(git.Run("rev-parse", "HEAD").Text, new ProjectGit(bare).Run("rev-parse", "refs/heads/main").Text);
        Assert.Equal(["push", "--set-upstream", "origin", "HEAD"], ProjectGit.SendCommands("Cambios")[2]);
    }

    [Fact]
    public void Correction3_first_share_has_no_merge_to_review()
    {
        string folder = Path.Combine(_root, "nuevo.unicompdir");
        string bare = Path.Combine(_root, "remoto.git"); Directory.CreateDirectory(bare);
        new ProjectGit(bare).Run("init", "--bare").RequireSuccess();
        UnicompFolder.Save(folder, new Assembly(), null);
        var git = new ProjectGit(folder);
        git.PrepareShare(new Uri(bare + Path.DirectorySeparatorChar).AbsoluteUri, "Ana", Driver);
        git.Run("config", "--local", "user.email", "prueba@example.invalid").RequireSuccess();
        git.Run("config", "--local", "commit.gpgsign", "false").RequireSuccess();
        git.Send("Primer envío");
        Assert.Equal(git.Run("rev-parse", "HEAD").Text, new ProjectGit(bare).Run("rev-parse", "refs/heads/main").Text);
    }

    [Fact]
    public void A_real_git_binary_mesh_conflict_can_be_resolved_and_saved()
    {
        var git = Repository();
        const string file = "mecanica/P1.stl";
        var a = UnicompFolder.Load(git.Folder);
        a.Mechanics.Parts.Add(new MechPart("P1", "Soporte", PartKind.Imported) { MeshFile = file });
        void SaveMesh(float width)
        {
            a.Mechanics.Meshes[file] = new PartMesh([0, 0, 0, width, 0, 0, 0, 1, 0], [0, 1, 2]);
            UnicompFolder.Save(git.Folder, a, null);
        }
        SaveMesh(1); Commit(git, "Malla base");
        git.Run("switch", "-c", "ana").RequireSuccess();
        SaveMesh(2); Commit(git, "Malla de Ana");
        git.Run("switch", "main").RequireSuccess();
        SaveMesh(3); Commit(git, "Malla de Luis");
        Assert.Equal(1, git.Run("merge", "--no-commit", "ana").ExitCode);
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog, MechanicsLibraryTests.Commercials());
        var proposal = merger.Resume();
        Assert.False(proposal.CanAccept);
        proposal.ResolveAsset(Assert.Single(proposal.AssetConflicts), MergeChoice.Theirs);
        Assert.True(proposal.CanAccept, string.Join(";", proposal.Problems.Select(p => p.Message)));
        merger.Accept(proposal);
        Assert.Equal(2, UnicompFolder.Load(git.Folder).Mechanics.Meshes[file].Positions.Max());
        Assert.False(merger.HasPending);
        git.EnsureNoConflicts();
    }

    [Fact]
    public void Accept_rejects_unknown_conflicts_before_writing_the_project()
    {
        var git = Repository();
        File.WriteAllText(Path.Combine(git.Folder, "notas.txt"), "base\n"); Commit(git, "Nota base");
        git.Run("switch", "-c", "ana").RequireSuccess();
        File.WriteAllText(Path.Combine(git.Folder, "notas.txt"), "Ana\n"); Commit(git, "Nota de Ana");
        git.Run("switch", "main").RequireSuccess();
        File.WriteAllText(Path.Combine(git.Folder, "notas.txt"), "Luis\n"); Commit(git, "Nota de Luis");
        Assert.Equal(1, git.Run("merge", "--no-commit", "ana").ExitCode);
        byte[] before = File.ReadAllBytes(Path.Combine(git.Folder, "circuito.json"));
        var a = UnicompFolder.Load(git.Folder);
        var mine = AssemblyJson.Read(AssemblyJson.Write(a));
        mine.Circuit.Components[0] = mine.Circuit.Components[0] with { Value = 12345 };
        var proposal = new ProjectMerge(new(a, new Dictionary<string, byte[]>()), new(mine, new Dictionary<string, byte[]>()),
            new(a, new Dictionary<string, byte[]>()), EstacionMeteoTests.Catalog);
        Assert.True(proposal.CanAccept);
        Assert.Throws<IOException>(() => new GitMerge(git, EstacionMeteoTests.Catalog).Accept(proposal));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(git.Folder, "circuito.json")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pull_resume_and_accept_validate_both_local_branches_of_the_station(bool conflict)
    {
        var git = Repository();
        string bare = Path.Combine(_root, "remoto.git"); Directory.CreateDirectory(bare);
        var remote = new ProjectGit(bare);
        remote.Run("init", "--bare", "-b", "main").RequireSuccess();
        git.PrepareShare(new Uri(bare + Path.DirectorySeparatorChar).AbsoluteUri, "Ana", Driver);
        git.Send("Base compartida");
        string clone = Path.Combine(_root, "luis.unicompdir");
        git.Run("clone", "--", bare, clone).RequireSuccess();
        var luis = new ProjectGit(clone);
        luis.Run("config", "--local", "user.name", "Luis").RequireSuccess();
        luis.Run("config", "--local", "user.email", "prueba@example.invalid").RequireSuccess();
        luis.Run("config", "--local", "commit.gpgsign", "false").RequireSuccess();
        var resistors = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(2).ToArray();
        Change(git, resistors[0].Reference, 12345); Commit(git, "Cambio local de Ana");
        Change(luis, resistors[conflict ? 0 : 1].Reference, 54321); luis.Send("Cambio de Luis");
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Pull();
        Assert.True(merger.HasPending);
        Assert.Throws<IOException>(git.EnsureNoConflicts);
        Assert.Equal(!conflict, proposal.CanAccept);
        using var pendingDisk = UnicompFolder.OpenAsZip(git.Folder, acceptDisk: true);
        Assert.NotEmpty(pendingDisk.ToArray());
        Assert.True(merger.HasPending);
        proposal = merger.Resume();
        if (conflict)
        {
            Assert.Throws<InvalidOperationException>(() => merger.Accept(proposal));
            foreach (var item in proposal.Document.Conflicts.ToArray()) proposal.Resolve(item.Id, MergeChoice.Theirs);
        }
        Assert.True(proposal.CanAccept, string.Join(";", proposal.Problems.Select(p => p.Message)));
        merger.Accept(proposal);
        Assert.False(merger.HasPending);
        git.EnsureNoConflicts();
        var result = UnicompFolder.Load(git.Folder);
        Assert.Equal(conflict ? 54321 : 12345, result.Circuit.Component(resistors[0].Reference).Value);
        if (!conflict) Assert.Equal(54321, result.Circuit.Component(resistors[1].Reference).Value);
        Assert.Empty(git.Run("diff", "--name-only", "--diff-filter=U").Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Correction3_resume_and_accept_preserve_later_edits(bool code)
    {
        var git = Repository();
        string reference = UnicompFolder.Load(git.Folder).Circuit.Components.First(c => c.Reference.StartsWith('R')).Reference;
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, reference, 12345); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, reference, 54321); Commit(git, "Luis");
        Assert.Equal(1, git.Run("merge", "--no-commit", "ana").ExitCode);
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        foreach (var c in proposal.Document.Conflicts.ToArray()) proposal.Resolve(c.Id, MergeChoice.Mine);
        string edited = Path.Combine(git.Folder, code ? "codigo/U1/nuevo.ino" : "circuito.json");
        if (code)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(edited)!);
            File.WriteAllText(edited, "// Trabajo posterior\n");
        }
        else Change(git, reference, 98765);
        byte[] changed = File.ReadAllBytes(edited);
        Assert.Throws<IOException>(() => merger.Accept(proposal));
        Assert.Equal(changed, File.ReadAllBytes(edited));
        var updated = merger.Resume();
        Assert.Throws<IOException>(() => merger.Accept(proposal));
        foreach (var c in updated.Document.Conflicts.ToArray()) updated.Resolve(c.Id, MergeChoice.Mine);
        merger.Accept(updated);
        if (code) Assert.Equal(changed, File.ReadAllBytes(edited));
        else Assert.Equal(98765, UnicompFolder.Load(git.Folder).Circuit.Component(reference).Value);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Correction4_first_review_keeps_edits_made_after_external_merge(bool conflict, bool revert)
    {
        var git = Repository();
        var references = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(3).ToArray();
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, references[0].Reference, 12345); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, references[conflict ? 0 : 1].Reference, 54321); Commit(git, "Luis");
        Assert.Equal(conflict ? 1 : 0, git.Run("merge", "--no-commit", "ana").ExitCode);
        using (var zip = UnicompFolder.OpenAsZip(git.Folder, acceptDisk: true))
        {
            var assembly = UnicompFile.Load(zip);
            assembly.Circuit.Name = "Edición previa a la primera revisión";
            if (revert)
            {
                int index = assembly.Circuit.Components.FindIndex(c => c.Reference == references[0].Reference);
                assembly.Circuit.Components[index] = assembly.Circuit.Components[index] with { Value = references[0].Value };
            }
            UnicompFolder.Save(git.Folder, assembly, null);
        }
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        foreach (var c in proposal.Document.Conflicts.ToArray()) proposal.Resolve(c.Id, MergeChoice.Theirs);
        if (conflict && revert)
        {
            Assert.False(proposal.CanAccept);
            var later = Assert.Single(proposal.Document.Conflicts);
            Assert.Contains("/trabajo/", later.Id);
            proposal.Resolve(later.Id, MergeChoice.Mine);
        }
        Assert.True(proposal.CanAccept);
        merger.Accept(proposal);
        var saved = UnicompFolder.Load(git.Folder);
        Assert.Equal("Edición previa a la primera revisión", saved.Circuit.Name);
        Assert.Equal(revert ? references[0].Value : 12345, saved.Circuit.Component(references[0].Reference).Value);
    }

    [Fact]
    public void Correction4_resolving_an_external_file_allows_resume_and_accept()
    {
        var git = Repository();
        string note = Path.Combine(git.Folder, "notas.txt");
        File.WriteAllText(note, "Base\n"); Commit(git, "Nota base");
        string reference = UnicompFolder.Load(git.Folder).Circuit.Components.First(c => c.Reference.StartsWith('R')).Reference;
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, reference, 12345); File.WriteAllText(note, "Ana\n"); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, reference, 54321); File.WriteAllText(note, "Luis\n"); Commit(git, "Luis");
        Assert.Equal(1, git.Run("merge", "--no-commit", "ana").ExitCode);
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        foreach (var c in proposal.Document.Conflicts.ToArray()) proposal.Resolve(c.Id, MergeChoice.Theirs);
        byte[] before = File.ReadAllBytes(Path.Combine(git.Folder, "circuito.json"));
        Assert.Contains("notas.txt", Assert.Throws<IOException>(() => merger.Accept(proposal)).Message);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(git.Folder, "circuito.json")));
        File.WriteAllText(note, "Resolución de ambos\n"); git.Run("add", "notas.txt").RequireSuccess();
        proposal = merger.Resume();
        foreach (var c in proposal.Document.Conflicts.ToArray()) proposal.Resolve(c.Id, MergeChoice.Theirs);
        merger.Accept(proposal);
        git.EnsureNoConflicts();
        Assert.Equal("Resolución de ambos\n", File.ReadAllText(note));
        Assert.Equal(12345, UnicompFolder.Load(git.Folder).Circuit.Component(reference).Value);
    }

    [Fact]
    public void Correction4_clone_with_later_commits_does_not_replay_a_historical_merge()
    {
        var git = Repository();
        var references = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(2).ToArray();
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, references[0].Reference, 12345); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, references[1].Reference, 54321); Commit(git, "Luis");
        git.Run("merge", "--no-commit", "ana").RequireSuccess(); Commit(git, "Unión externa");
        using (var zip = UnicompFolder.OpenAsZip(git.Folder, acceptDisk: true))
        {
            var assembly = UnicompFile.Load(zip);
            assembly.Circuit.Name = "Trabajo posterior confirmado";
            UnicompFolder.Save(git.Folder, assembly, null);
        }
        Commit(git, "Después de la unión");
        string clone = Path.Combine(_root, "clon.unicompdir");
        git.Run("clone", "--", git.Folder, clone).RequireSuccess();
        var cloned = new ProjectGit(clone);
        Assert.False(cloned.NeedsProjectReview());
        cloned.EnsureNoConflicts();
        cloned.CreateBranch("nueva");
        Assert.Equal("Trabajo posterior confirmado", UnicompFolder.Load(clone).Circuit.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Correction3_external_clean_merge_requires_project_review(bool commit)
    {
        var git = Repository();
        var references = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(2).ToArray();
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, references[0].Reference, 12345); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, references[1].Reference, 54321); Commit(git, "Luis");
        git.Run("merge", "--no-commit", "ana").RequireSuccess();
        if (commit) Commit(git, "Unión externa");
        File.Delete(Path.Combine(git.Folder, "equipo", "conflictos.json"));
        Assert.Throws<IOException>(git.EnsureNoConflicts);
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        Assert.True(proposal.CanAccept);
        merger.Accept(proposal);
        git.EnsureNoConflicts();
        Assert.Contains(ProjectHistory.List(git.Folder), v => v.Name == "Antes de unir");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Correction3_external_short_is_blocked_until_domain_resolution(bool commit)
    {
        var git = Repository();
        var assembly = new Assembly();
        assembly.Circuit.Components.Add(new("U1", "ESP32_DevKit_38P") { Uid = "micro" });
        assembly.Circuit.Components.Add(new("R1", "Resistencia_10k", 10000) { Uid = "resistor" });
        UnicompFolder.Save(git.Folder, assembly, null); Commit(git, "Circuito base");
        git.Run("switch", "-c", "ana").RequireSuccess();
        assembly.Circuit.Wires.Add(new("ana", new("U1", "5V"), new("R1", "1")));
        UnicompFolder.Save(git.Folder, assembly, null); Commit(git, "Alimentación");
        git.Run("switch", "main").RequireSuccess();
        assembly = UnicompFolder.Load(git.Folder);
        assembly.Circuit.Wires.Add(new("luis", new("U1", "GND"), new("R1", "1")));
        UnicompFolder.Save(git.Folder, assembly, null); Commit(git, "Tierra");
        git.Run("merge", "--no-commit", "ana").RequireSuccess();
        if (commit) Commit(git, "Unión externa");
        Assert.Throws<IOException>(() => git.Send("No debe enviar"));
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        Assert.Contains(proposal.Problems, p => p.Id.StartsWith("corto:", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => merger.Accept(proposal));
        proposal.ResolveDomain("circuit", MergeChoice.Mine);
        merger.Accept(proposal);
        git.EnsureNoConflicts();
        Assert.Single(UnicompFolder.Load(git.Folder).Circuit.Wires);
    }

    [Theory]
    [InlineData("tareas.json", false)]
    [InlineData("miembros.json", false)]
    [InlineData("tareas.json", true)]
    public void Correction3_first_team_files_are_resolvable_even_without_sidecar(string name, bool removeSidecar)
    {
        var git = Repository();
        string path = Path.Combine(git.Folder, "equipo", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        git.Run("switch", "-c", "ana").RequireSuccess();
        File.WriteAllText(path, "{\"items\":[{\"id\":\"ana\"}]}"); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{\"items\":[{\"id\":\"luis\"}]}"); Commit(git, "Luis");
        Assert.Equal(1, git.Run("merge", "--no-commit", "ana").ExitCode);
        if (removeSidecar) File.Delete(Path.Combine(git.Folder, "equipo", "conflictos.json"));
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        var proposal = merger.Resume();
        Assert.True(proposal.ExtraDocuments.TryGetValue("equipo/" + name, out var document));
        foreach (var c in document.Conflicts.ToArray()) document.Resolve(c.Id, MergeChoice.Theirs);
        merger.Accept(proposal);
        Assert.Equal("ana", JsonNode.Parse(File.ReadAllText(path))!["items"]![0]!["id"]!.GetValue<string>());
        Assert.Empty(git.Run("diff", "--name-only", "--diff-filter=U").Text);
    }

    [Fact]
    public void Driver_reports_conflicts_without_inserting_markers_in_json()
    {
        Directory.CreateDirectory(_root);
        var files = new[] { "base", "mine", "theirs" }.Select(n => Path.Combine(_root, n)).ToArray();
        for (int i = 0; i < files.Length; i++) File.WriteAllText(files[i], "{\"value\":" + i + "}");
        Assert.Equal(1, GitDriver.Run(["--unir", .. files, "circuito.json"], _root, TextWriter.Null, TextWriter.Null));
        Assert.Equal(1, JsonNode.Parse(File.ReadAllText(files[1]))!["value"]!.GetValue<int>());
        Assert.DoesNotContain("<<<<<<<", File.ReadAllText(files[1]));
        Assert.NotNull(JsonNode.Parse(File.ReadAllText(Path.Combine(_root, "equipo", "conflictos.json")))!["circuito.json"]);
    }

    /// <summary>Revisión de c71c118 (2 y 6): volver a «Antes de unir» deshace la unión de Git a medias y olvida su revisión.</summary>
    [Fact]
    public void Review7_abandon_aborts_the_half_done_git_merge_and_forgets_the_review()
    {
        var git = Repository();
        var resistors = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(2).ToArray();
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, resistors[0].Reference, 4700); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, resistors[1].Reference, 2200); Commit(git, "Main");
        git.Run("merge", "--no-commit", "ana").RequireSuccess();
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        _ = merger.Resume();
        Assert.True(merger.HasPending);
        merger.Abandon();
        Assert.NotEqual(0, git.Run("rev-parse", "--verify", "MERGE_HEAD").ExitCode);
        Assert.False(merger.HasPending);
        Assert.False(git.NeedsProjectReview());
    }

    /// <summary>Segunda revisión del cierre (4): abandonar devuelve a HEAD lo que trajo la unión (también lo que no es del proyecto).</summary>
    [Fact]
    public void Review8_abandon_leaves_the_tree_clean_outside_the_project_too()
    {
        var git = Repository();
        string readme = Path.Combine(git.Folder, "LEEME.md");
        File.WriteAllText(readme, "base\n"); Commit(git, "Léeme");
        var resistors = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(2).ToArray();
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, resistors[0].Reference, 4700); File.WriteAllText(readme, "de Ana\n"); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, resistors[1].Reference, 2200); Commit(git, "Main");
        git.Run("merge", "--no-commit", "ana").RequireSuccess();
        var merger = new GitMerge(git, EstacionMeteoTests.Catalog);
        _ = merger.Resume();
        merger.Abandon();
        Assert.Equal("base\n", File.ReadAllText(readme).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal("", git.Run("status", "--porcelain", "--untracked-files=no").Text);
    }

    /// <summary>Segunda revisión del cierre (5): volver sobre una unión ya confirmada sin revisar la da por revisada (no vuelve a pedirse).</summary>
    [Fact]
    public void Review8_abandon_on_a_committed_unreviewed_merge_stops_asking()
    {
        var git = Repository();
        var resistors = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(2).ToArray();
        git.Run("switch", "-c", "ana").RequireSuccess();
        Change(git, resistors[0].Reference, 4700); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        Change(git, resistors[1].Reference, 2200); Commit(git, "Main");
        git.Run("merge", "--no-edit", "ana").RequireSuccess();
        Assert.True(git.NeedsProjectReview());
        new GitMerge(git, EstacionMeteoTests.Catalog).Abandon();
        Assert.False(git.NeedsProjectReview());
    }

    /// <summary>Tercera revisión del cierre (2): lo que la persona cambió encima de la unión (un comentario, un LEEME) queda copiado al abandonarla.</summary>
    [Fact]
    public void Review9_abandon_keeps_a_copy_of_what_was_edited_over_the_merge()
    {
        var git = Repository();
        string readme = Path.Combine(git.Folder, "LEEME.md");
        File.WriteAllText(readme, "base\n"); Commit(git, "Léeme");
        git.Run("switch", "-c", "ana").RequireSuccess();
        File.WriteAllText(readme, "de Ana\n"); Commit(git, "Ana");
        git.Run("switch", "main").RequireSuccess();
        var resistors = UnicompFolder.Load(git.Folder).Circuit.Components.Where(c => c.Reference.StartsWith('R')).Take(1).ToArray();
        Change(git, resistors[0].Reference, 2200); Commit(git, "Main");
        git.Run("merge", "--no-commit", "ana").RequireSuccess();
        File.WriteAllText(readme, "de Ana y lo mío\n");
        new GitMerge(git, EstacionMeteoTests.Catalog).Abandon();
        string kept = Assert.Single(Directory.GetFiles(Path.Combine(git.Folder, GitMerge.PendingFolder, GitMerge.AbandonedFolder), "LEEME.md", SearchOption.AllDirectories));
        Assert.Equal("de Ana y lo mío\n", File.ReadAllText(kept));
    }
}
