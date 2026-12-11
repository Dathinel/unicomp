// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using Unicomp.Core.Catalog;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Collab;

/// <summary>La transacción de Git conserva sus tres entradas antes de tocar el árbol y valida el proyecto completo.</summary>
public sealed class GitMerge(ProjectGit git, ComponentCatalog catalog, CommercialLibrary? commercials = null)
{
    public const string PendingFolder = ".unicomp-union";
    private string Pending => Path.Combine(git.Folder, PendingFolder);
    private string WorktreeState => Path.Combine(Pending, "arbol.json");
    private ProjectMerge? _review;
    private string? _reviewState;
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
        BeforeMerge();
        var result = git.Run("merge", "--no-commit", "--no-ff", remote);
        if (result.ExitCode != 0 && git.Run("diff", "--name-only", "--diff-filter=U").Text.Length == 0)
        {
            result.RequireSuccess();
        }
        AtomicFile.Write(WorktreeState, Encoding.UTF8.GetBytes(CaptureWorktree()));
        return Resume();
    }

    public ProjectMerge Resume()
    {
        if (!HasPending)
        {
            string state = CaptureWorktree();
            string mine = "HEAD";
            var theirs = git.Run("rev-parse", "--verify", "MERGE_HEAD");
            if (theirs.ExitCode != 0)
            {
                var latest = git.Run("rev-list", "--first-parent", "--merges", "-1", "HEAD"); latest.RequireSuccess();
                if (latest.Text.Length == 0) throw new IOException("No hay una unión de Git que revisar.");
                // No reconstruir padres viejos sobre commits posteriores; las ediciones del árbol sí entran en la propuesta.
                if (git.Run("rev-parse", "HEAD").Text != latest.Text)
                    throw new IOException("La unión es histórica y tiene commits posteriores; no necesita esta revisión.");
                mine = latest.Text + "^1";
                theirs = git.Run("rev-parse", latest.Text + "^2"); theirs.RequireSuccess();
            }
            var common = git.Run("merge-base", mine, theirs.Text); common.RequireSuccess();
            SaveSnapshot("base", common.Text); SaveSnapshot("mio", mine); SaveSnapshot("suyo", theirs.Text);
            BeforeMerge();
            AtomicFile.Write(WorktreeState, Encoding.UTF8.GetBytes(state));
        }
        string stateNow = CaptureWorktree();
        var previous = JsonNode.Parse(File.ReadAllText(WorktreeState))!;
        var current = JsonNode.Parse(stateNow)!;
        if (!JsonNode.DeepEquals(previous["HEAD"], current["HEAD"]) || !JsonNode.DeepEquals(previous["MERGE_HEAD"], current["MERGE_HEAD"]))
            throw new IOException("Cambió la unión de Git durante la revisión. Abre de nuevo el proyecto antes de revisar.");
        ProjectSnapshot Read(string name) => ProjectSnapshot.FromZip(File.ReadAllBytes(Path.Combine(Pending, name + ".unicomp")));
        using var disk = UnicompFolder.OpenAsZip(git.Folder, acceptDisk: true);
        var unmerged = git.Run("diff", "--name-only", "--diff-filter=U", "-z"); unmerged.RequireSuccess();
        var conflictsInGit = Encoding.UTF8.GetString(unmerged.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        var proposal = new ProjectMerge(Read("base"), Read("mio"), Read("suyo"), catalog, commercials, ProjectSnapshot.FromZip(disk.ToArray()), conflictsInGit);
        JsonNode? WorkingTeam(string path) => File.Exists(TeamPath(path)) ? JsonNode.Parse(File.ReadAllText(TeamPath(path))) : null;
        string conflictFile = Path.Combine(git.Folder, "equipo", "conflictos.json");
        if (File.Exists(conflictFile) && JsonNode.Parse(File.ReadAllText(conflictFile)) is JsonObject conflicts)
            foreach (var (path, sides) in conflicts)
                if (path.StartsWith("equipo/", StringComparison.Ordinal) && sides is JsonObject data)
                    proposal.ExtraDocuments.Add(path, Merge.Json(data["base"], data["mine"], data["theirs"], path, WorkingTeam(path)));
        foreach (string path in conflictsInGit)
            if (path.StartsWith("equipo/", StringComparison.Ordinal))
            {
                JsonNode? Side(int stage)
                {
                    var side = git.Run("show", $":{stage}:{path}");
                    return side.ExitCode == 0 ? JsonNode.Parse(side.Text) : null;
                }
                proposal.ExtraDocuments[path] = Merge.Json(Side(1), Side(2), Side(3), path, WorkingTeam(path));
            }
        if (CaptureWorktree() != stateNow) throw new IOException("El proyecto cambió mientras se leía. Vuelve a revisar la unión.");
        AtomicFile.Write(WorktreeState, Encoding.UTF8.GetBytes(stateNow));
        _reviewState = stateNow;
        return _review = proposal;
    }

    private static bool ProjectPath(string path) =>
        new[] { "unicomp.json", "circuito.json", "montaje3d.json", "esquema.json", "medidas.json", "mecanica.json", "animacion.json" }.Contains(path, StringComparer.Ordinal)
        || path.StartsWith("cad/", StringComparison.Ordinal) || path.StartsWith("codigo/", StringComparison.Ordinal)
        || path.StartsWith(UnicompFile.MeshFolder, StringComparison.Ordinal) || path.StartsWith(UnicompFile.AnimFolder, StringComparison.Ordinal);

    private string CaptureWorktree()
    {
        var files = git.Run("ls-files", "--cached", "--others", "--exclude-standard", "-z"); files.RequireSuccess();
        var state = new JsonObject { ["HEAD"] = git.Run("rev-parse", "HEAD").Text,
            ["MERGE_HEAD"] = git.Run("rev-parse", "--verify", "MERGE_HEAD").Text };
        foreach (string path in Encoding.UTF8.GetString(files.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (!ProjectPath(path) && !path.StartsWith("equipo/", StringComparison.Ordinal) || path == "equipo/conflictos.json") continue;
            string file = Path.Combine(git.Folder, path);
            state["file:" + path] = File.Exists(file) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))) : null;
        }
        return state.ToJsonString();
    }

    private void EnsureUnchanged()
    {
        if (!File.Exists(WorktreeState) || File.ReadAllText(WorktreeState) != _reviewState || _reviewState != CaptureWorktree())
            throw new IOException("El proyecto cambió después de iniciar la revisión. Vuelve a revisar la unión para calcularla sobre esos cambios y elegir de nuevo.");
    }

    private void BeforeMerge()
    {
        var version = ProjectHistory.Create(git.Folder, File.ReadAllBytes(Path.Combine(Pending, "mio.unicomp")), "Antes de unir", "",
            TeamIdentity.From(git.Run("config", "user.name").Text, null, null) ?? TeamIdentity.From("Equipo", null, null)!,
            DateTimeOffset.Now, ProjectHistory.BeforeRestore);
        AtomicFile.Write(Path.Combine(Pending, BeforeMergeFile), Encoding.UTF8.GetBytes(version.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    public const string BeforeMergeFile = "antes-de-unir.txt";

    /// <summary>El número de la copia «Antes de unir» de la unión de Git pendiente en esa carpeta, o null si no hay ninguna.</summary>
    public static int? PendingBeforeMerge(string folder)
    {
        string file = Path.Combine(folder, PendingFolder, BeforeMergeFile);
        return File.Exists(file) && File.Exists(Path.Combine(folder, PendingFolder, "suyo.unicomp")) && int.TryParse(File.ReadAllText(file), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int number) ? number : null;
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
        foreach (string path in Names(git.Run("diff", "--name-only", "--diff-filter=U", "-z")))
            if (!ProjectPath(path)
                && !proposal.ExtraDocuments.ContainsKey(path))
                throw new IOException("Resuelve también el conflicto de Git en " + path + " antes de aceptar.");
        foreach (string path in proposal.ExtraDocuments.Keys) _ = TeamPath(path);
        if (!ReferenceEquals(proposal, _review)) throw new IOException("Vuelve a revisar la unión antes de aceptar esta propuesta.");
        EnsureUnchanged();
        using (var backup = UnicompFolder.OpenAsZip(git.Folder, acceptDisk: true))
        {
            using (var archive = new ZipArchive(backup, ZipArchiveMode.Update, leaveOpen: true))
                foreach (string path in proposal.ExtraDocuments.Keys)
                    if (File.Exists(TeamPath(path)))
                    {
                        using var entry = archive.CreateEntry(path).Open();
                        using var input = File.OpenRead(TeamPath(path));
                        input.CopyTo(entry);
                    }
            ProjectHistory.Create(git.Folder, backup.ToArray(), "Antes de aceptar la unión", "", TeamIdentity.From(git.Run("config", "user.name").Text, null, null)
                ?? TeamIdentity.From("Equipo", null, null)!, DateTimeOffset.Now, ProjectHistory.BeforeRestore);
        }
        UnicompFolder.Save(git.Folder, snapshot.Assembly, null, snapshot.Code);
        foreach (var (path, document) in proposal.ExtraDocuments)
        {
            string target = TeamPath(path);
            if (document.Value is null) { if (File.Exists(target)) File.Delete(target); }
            else AtomicFile.Write(target, Encoding.UTF8.GetBytes(document.Value.ToJsonString(GitDriver.Options) + "\n"));
        }
        git.Run("add", "--all").RequireSuccess();
        var tree = git.Run("write-tree"); tree.RequireSuccess();
        git.Run("config", "--local", "unicomp.reviewedTree", tree.Text).RequireSuccess();
        var latest = git.Run("rev-list", "--first-parent", "--merges", "-1", "HEAD"); latest.RequireSuccess();
        git.Run("config", "--local", "unicomp.reviewedMerge", latest.Text).RequireSuccess();
        string conflicts = Path.Combine(git.Folder, "equipo", "conflictos.json");
        if (File.Exists(conflicts)) File.Delete(conflicts);
        if (Directory.Exists(Pending))
        {
            foreach (string name in new[] { "base", "mio", "suyo" }) File.Delete(Path.Combine(Pending, name + ".unicomp"));
            File.Delete(WorktreeState);
            File.Delete(Path.Combine(Pending, BeforeMergeFile));
        }
    }

    /// <summary>
    /// Volver a «Antes de unir»: deshace la unión de Git a medias (<c>merge --abort</c>) o da por revisada una ya confirmada, y olvida la revisión pendiente y los
    /// conflictos del equipo, para que una revisión posterior no se calcule sobre la copia restaurada.
    /// </summary>
    public void Abandon()
    {
        if (git.Run("rev-parse", "--verify", "MERGE_HEAD").ExitCode == 0)
        {
            // Lo que la unión trajo y la revisión reescribió se añade, para que «merge --abort» lo devuelva a HEAD sin negarse; lo
            // demás que tuviera la persona sin confirmar (no lo tocó la unión) se queda como estaba. Lo de la carpeta ya está en Historial.
            var touched = Names(git.Run("diff", "--name-only", "-z")).Intersect(Names(git.Run("diff", "--cached", "--name-only", "-z")), StringComparer.Ordinal).ToArray();
            // Nada se pierde: lo que la persona cambió encima de la unión queda copiado en la carpeta de la unión (fuera de Git).
            string kept = Path.Combine(Pending, AbandonedFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture));
            foreach (string path in touched)
                if (File.Exists(Path.Combine(git.Folder, path)))
                {
                    string copy = Path.GetFullPath(Path.Combine(kept, path));
                    if (!copy.StartsWith(Path.GetFullPath(kept) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(Path.Combine(git.Folder, path), copy, overwrite: true);
                }
            if (touched.Length > 0) git.Run(["--literal-pathspecs", "add", "--", .. touched]).RequireSuccess();
            git.Run("merge", "--abort").RequireSuccess();
        }
        else if (git.Run("rev-list", "--first-parent", "--merges", "-1", "HEAD") is { ExitCode: 0, Text.Length: > 0 } merged
            && git.Run("rev-parse", "HEAD").Text == merged.Text)
        {
            // Una unión ya confirmada sin revisar: se da por revisada (la copia «Antes de unir» queda como cambio sobre ella).
            git.Run("config", "--local", "unicomp.reviewedMerge", merged.Text).RequireSuccess();
            var tree = git.Run("rev-parse", merged.Text + "^{tree}"); tree.RequireSuccess();
            git.Run("config", "--local", "unicomp.reviewedTree", tree.Text).RequireSuccess();
        }
        string conflicts = Path.Combine(git.Folder, "equipo", "conflictos.json");
        if (File.Exists(conflicts)) File.Delete(conflicts);
        if (Directory.Exists(Pending))
        {
            foreach (string name in new[] { "base", "mio", "suyo" }) File.Delete(Path.Combine(Pending, name + ".unicomp"));
            File.Delete(WorktreeState);
            File.Delete(Path.Combine(Pending, BeforeMergeFile));
        }
    }

    /// <summary>Dentro de la carpeta de la unión: lo cambiado encima de una unión abandonada.</summary>
    public const string AbandonedFolder = "antes-de-abandonar";

    private static string[] Names(GitResult result)
    {
        result.RequireSuccess();
        return Encoding.UTF8.GetString(result.Output).Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private string TeamPath(string path)
    {
        string target = Path.GetFullPath(Path.Combine(git.Folder, path));
        if (!target.StartsWith(Path.Combine(git.Folder, "equipo") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ruta de equipo fuera del proyecto.");
        return target;
    }
}
