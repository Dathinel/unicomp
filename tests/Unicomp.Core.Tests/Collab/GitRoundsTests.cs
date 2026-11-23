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
        Assert.Equal(conflict, File.Exists(Path.Combine(git.Folder, "equipo", "conflictos.json")));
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
        UnicompFolder.Save(git.Folder, proposal.Snapshot!.Assembly, null, proposal.Snapshot.Code);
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
}
