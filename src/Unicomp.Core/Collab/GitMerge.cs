using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Catalog;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Collab;

/// <summary>La transacción de Git conserva sus tres entradas antes de tocar el árbol y valida el proyecto completo.</summary>
public sealed class GitMerge(ProjectGit git, ComponentCatalog catalog, CommercialLibrary? commercials = null)
{
    public const string PendingFolder = ".unicomp-union";
    private string Pending => Path.Combine(git.Folder, PendingFolder);
    public bool HasPending => File.Exists(Path.Combine(Pending, "suyo.unicomp"));

    public ProjectMerge Pull()
    {
        git.EnsureNoConflicts();
        if (HasPending) throw new IOException("Ya hay una unión pendiente de revisar.");
        if (git.Run("status", "--porcelain").Text.Length != 0) throw new IOException("Guarda y confirma los cambios locales antes de traer; la unión necesita el árbol limpio.");
        git.Run("fetch", "origin").RequireSuccess();
        var branch = git.Run("symbolic-ref", "--short", "HEAD"); branch.RequireSuccess();
        string remote = "refs/remotes/origin/" + branch.Text;
        var upstream = git.Run("rev-parse", "--symbolic-full-name", "@{upstream}");
        if (upstream.ExitCode == 0) remote = upstream.Text;
        var common = git.Run("merge-base", "HEAD", remote); common.RequireSuccess();
        SaveSnapshot("base", common.Text); SaveSnapshot("mio", "HEAD"); SaveSnapshot("suyo", remote);
        var result = git.Run("merge", "--no-commit", "--no-ff", remote);
        if (result.ExitCode != 0 && git.Run("diff", "--name-only", "--diff-filter=U").Text.Length == 0)
        {
            result.RequireSuccess();
        }
        return Resume();
    }

    public ProjectMerge Resume()
    {
        if (!HasPending)
        {
            // Una unión iniciada fuera de Unicomp dejó MERGE_HEAD y los conflictos del controlador.
            var theirs = git.Run("rev-parse", "MERGE_HEAD"); theirs.RequireSuccess();
            var common = git.Run("merge-base", "HEAD", theirs.Text); common.RequireSuccess();
            SaveSnapshot("base", common.Text); SaveSnapshot("mio", "HEAD"); SaveSnapshot("suyo", theirs.Text);
        }
        ProjectSnapshot Read(string name) => ProjectSnapshot.FromZip(File.ReadAllBytes(Path.Combine(Pending, name + ".unicomp")));
        var proposal = new ProjectMerge(Read("base"), Read("mio"), Read("suyo"), catalog, commercials);
        string conflictFile = Path.Combine(git.Folder, "equipo", "conflictos.json");
        if (File.Exists(conflictFile) && JsonNode.Parse(File.ReadAllText(conflictFile)) is JsonObject conflicts)
            foreach (var (path, sides) in conflicts)
                if (path.StartsWith("equipo/", StringComparison.Ordinal) && sides is JsonObject data)
                    proposal.ExtraDocuments.Add(path, Merge.Json(data["base"], data["mine"], data["theirs"], path));
        return proposal;
    }

    private void SaveSnapshot(string name, string revision)
    {
        var archive = git.Run("archive", "--format=zip", revision); archive.RequireSuccess();
        string scratch = Path.Combine(Pending, "lectura-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        try
        {
            using var stream = new MemoryStream(archive.Output);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0) continue;
                string target = Path.GetFullPath(Path.Combine(scratch, entry.FullName));
                if (!target.StartsWith(scratch + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ruta fuera del proyecto en el historial de Git.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = entry.Open();
                using var output = File.Create(target);
                input.CopyTo(output);
            }
            using var snapshot = UnicompFolder.OpenAsZip(scratch, acceptDisk: true);
            AtomicFile.Write(Path.Combine(Pending, name + ".unicomp"), snapshot.ToArray());
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    public void Accept(ProjectMerge proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (!proposal.CanAccept || proposal.Snapshot is not { } snapshot) throw new InvalidOperationException("Quedan conflictos o comprobaciones pendientes.");
        var unmerged = git.Run("diff", "--name-only", "--diff-filter=U"); unmerged.RequireSuccess();
        foreach (string path in unmerged.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            if (!new[] { "unicomp.json", "circuito.json", "montaje3d.json", "esquema.json", "medidas.json", "mecanica.json", "animacion.json" }.Contains(path, StringComparer.Ordinal)
                && !path.StartsWith("cad/", StringComparison.Ordinal) && !path.StartsWith("codigo/", StringComparison.Ordinal)
                && !path.StartsWith(UnicompFile.MeshFolder, StringComparison.Ordinal) && !path.StartsWith(UnicompFile.AnimFolder, StringComparison.Ordinal)
                && !proposal.ExtraDocuments.ContainsKey(path))
                throw new IOException("Resuelve también el conflicto de Git en " + path + " antes de aceptar.");
        foreach (string path in proposal.ExtraDocuments.Keys) _ = TeamPath(path);
        UnicompFolder.Save(git.Folder, snapshot.Assembly, null, snapshot.Code);
        foreach (var (path, document) in proposal.ExtraDocuments)
        {
            string target = TeamPath(path);
            if (document.Value is null) { if (File.Exists(target)) File.Delete(target); }
            else AtomicFile.Write(target, Encoding.UTF8.GetBytes(document.Value.ToJsonString(GitDriver.Options) + "\n"));
        }
        git.Run("add", "--all").RequireSuccess();
        string conflicts = Path.Combine(git.Folder, "equipo", "conflictos.json");
        if (File.Exists(conflicts)) File.Delete(conflicts);
        if (Directory.Exists(Pending))
            foreach (string name in new[] { "base", "mio", "suyo" }) File.Delete(Path.Combine(Pending, name + ".unicomp"));
    }

    private string TeamPath(string path)
    {
        string target = Path.GetFullPath(Path.Combine(git.Folder, path));
        if (!target.StartsWith(Path.Combine(git.Folder, "equipo") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ruta de equipo fuera del proyecto.");
        return target;
    }
}
