// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Unicomp.Core.Collab;

public sealed record GitResult(int ExitCode, byte[] Output, string Error)
{
    public string Text => Encoding.UTF8.GetString(Output).TrimEnd();
    public void RequireSuccess()
    {
        if (ExitCode != 0) throw new IOException($"Git terminó con {ExitCode}: {Error}");
    }
}

/// <summary>Git del sistema, sin shell ni credenciales propias. Todas las opciones personales son locales al proyecto.</summary>
public sealed class ProjectGit(string folder)
{
    public const string PrivacyNotice = "El historial de Git es permanente y lo ve quien tenga acceso; usa el correo privado noreply de GitHub. Unicomp solo configura tu alias en este repositorio y no cambia tu correo.";
    public string Folder { get; } = Path.GetFullPath(folder);

    public GitResult Run(params string[] arguments)
    {
        var start = new ProcessStartInfo("git.exe") { WorkingDirectory = Folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        // La app informa del fallo de autenticación; nunca abre una consola invisible esperando entrada.
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception e) { throw new IOException("No se encontró git.exe. Instala Git para Windows; MinGit queda previsto como paquete.", e); }
        using var output = new MemoryStream();
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(output);
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
            throw new IOException("Git superó dos minutos; se detuvo la operación.");
        }
        Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
        return new(process.ExitCode, output.ToArray(), stderr.Result.Trim());
    }

    public void Configure(string alias, IReadOnlyList<string> driverCommand)
    {
        ArgumentNullException.ThrowIfNull(driverCommand);
        if (TeamIdentity.From(alias, null, null) is not { } identity) throw new ArgumentException("Hace falta un alias.", nameof(alias));
        if (driverCommand.Count == 0) throw new ArgumentException("Falta el ejecutable del controlador.", nameof(driverCommand));
        // Las comillas simples son las del shell que Git usa para los controladores (también en Windows).
        static string Quote(string text) => "'" + text.Replace("\\", "/", StringComparison.Ordinal).Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
        string command = string.Join(' ', driverCommand.Select(Quote));
        Run("config", "--local", "user.name", identity.Alias).RequireSuccess();
        Run("config", "--local", "merge.unicomp.name", "Unión de Unicomp por objetos y propiedades").RequireSuccess();
        Run("config", "--local", "merge.unicomp.driver", command + " --unir %O %A %B %P").RequireSuccess();
        Run("config", "--local", "diff.unicomp.textconv", command + " --diff").RequireSuccess();
        string path = Path.Combine(Folder, ".gitattributes");
        string attributes = File.Exists(path) ? File.ReadAllText(path) : "";
        const string rule = "*.json text eol=lf merge=unicomp diff=unicomp";
        if (!attributes.Split('\n').Contains(rule, StringComparer.Ordinal)) AtomicFile.Write(path, Encoding.UTF8.GetBytes(attributes.TrimEnd() + "\n" + rule + "\n"));
        string ignore = Path.Combine(Folder, ".gitignore");
        string ignored = File.Exists(ignore) ? File.ReadAllText(ignore) : "";
        foreach (string entry in new[] { "equipo/conflictos.json", "equipo/conflictos.json.lock", ".unicomp-cache/", GitMerge.PendingFolder + "/" })
            if (!ignored.Split('\n').Contains(entry, StringComparer.Ordinal)) ignored = ignored.TrimEnd() + "\n" + entry + "\n";
        AtomicFile.Write(ignore, Encoding.UTF8.GetBytes(ignored));
    }

    public void PrepareShare(string remote, string alias, IReadOnlyList<string> driverCommand)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(remote);
        if (remote.StartsWith('-') || remote.Any(char.IsControl)) throw new ArgumentException("Dirección de repositorio inválida.", nameof(remote));
        if (Run("rev-parse", "--show-toplevel") is { ExitCode: 0 } existing && !string.Equals(Path.GetFullPath(existing.Text), Folder, StringComparison.OrdinalIgnoreCase))
            throw new IOException("El proyecto está dentro de otro repositorio. Guárdalo en una carpeta independiente antes de compartir.");
        if (!Directory.Exists(Path.Combine(Folder, ".git")) && !File.Exists(Path.Combine(Folder, ".git"))) Run("init", "-b", "main").RequireSuccess();
        Configure(alias, driverCommand);
        var origin = Run("remote", "get-url", "origin");
        if (origin.ExitCode == 0 && origin.Text != remote) throw new IOException("Ya existe un origin distinto. Revisa el remoto antes de compartir.");
        if (origin.ExitCode != 0) Run("remote", "add", "origin", remote).RequireSuccess();
    }

    public static IReadOnlyList<string[]> SendCommands(string note) =>
        [["add", "--all"], ["commit", "-m", note], ["push", "--set-upstream", "origin", "HEAD"]];

    public void Send(string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        EnsureNoConflicts();
        Run("add", "--all").RequireSuccess();
        if (Run("diff", "--cached", "--quiet").ExitCode == 1 || Run("rev-parse", "--verify", "MERGE_HEAD").ExitCode == 0) Run("commit", "-m", note).RequireSuccess();
        Run("push", "--set-upstream", "origin", "HEAD").RequireSuccess();
    }

    public void EnsureNoConflicts()
    {
        if (File.Exists(Path.Combine(Folder, "equipo", "conflictos.json"))
            || File.Exists(Path.Combine(Folder, GitMerge.PendingFolder, "suyo.unicomp"))
            || Run("diff", "--name-only", "--diff-filter=U").Text.Length > 0 || NeedsProjectReview())
            throw new IOException("Resuelve los conflictos de Unir antes de enviar o cambiar de rama.");
    }

    public bool NeedsProjectReview()
    {
        if (File.Exists(Path.Combine(Folder, "equipo", "conflictos.json"))
            || File.Exists(Path.Combine(Folder, GitMerge.PendingFolder, "suyo.unicomp"))) return true;
        string tree;
        if (Run("rev-parse", "--verify", "MERGE_HEAD").ExitCode == 0)
        {
            var index = Run("write-tree");
            if (index.ExitCode != 0) return true;
            tree = index.Text;
        }
        else
        {
            if (Run("rev-parse", "--verify", "HEAD").ExitCode != 0) return false;
            var latest = Run("rev-list", "--first-parent", "--merges", "-1", "HEAD");
            latest.RequireSuccess();
            if (latest.Text.Length == 0) return false;
            // Un clon no hereda la configuración local; no se reproducen padres de una unión histórica sobre commits posteriores.
            if (Run("rev-parse", "HEAD").Text != latest.Text) return false;
            if (Run("config", "--local", "--get", "unicomp.reviewedMerge").Text == latest.Text) return false;
            var merged = Run("rev-parse", latest.Text + "^{tree}"); merged.RequireSuccess();
            tree = merged.Text;
        }
        return Run("config", "--local", "--get", "unicomp.reviewedTree").Text != tree;
    }

    public void CreateBranch(string name)
    {
        Run("check-ref-format", "--branch", name).RequireSuccess();
        EnsureNoConflicts();
        Run("switch", "-c", name).RequireSuccess();
    }
}

/// <summary>Entrada sin WinUI: Git invoca estos comandos antes del arranque de la aplicación.</summary>
public static class GitDriver
{
    public static int Run(string[] args, string folder, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args); ArgumentNullException.ThrowIfNull(output); ArgumentNullException.ThrowIfNull(error);
        try
        {
            if (args.Length == 2 && args[0] == "--diff")
            {
                var node = JsonNode.Parse(File.ReadAllText(args[1]));
                Describe(node, "", output);
                return 0;
            }
            if (args.Length != 5 || args[0] != "--unir") throw new ArgumentException("Uso: --unir base mío suyo ruta | --diff archivo");
            string original = File.ReadAllText(args[1]);
            var b = string.IsNullOrWhiteSpace(original) ? null : JsonNode.Parse(original);
            var m = JsonNode.Parse(File.ReadAllText(args[2]));
            var t = JsonNode.Parse(File.ReadAllText(args[3]));
            var result = Merge.Json(b, m, t, args[4]);
            if (Path.GetFileName(args[4]) == "unicomp.json" && result.Value is JsonObject index) index.Remove("huellas");
            AtomicFile.Write(Path.GetFullPath(args[2]), Encoding.UTF8.GetBytes((result.Value?.ToJsonString(Options) ?? "null") + "\n"));
            // Un archivo limpio no acredita el circuito, el CAD ni las referencias entre archivos.
            string conflicts = Path.Combine(folder, "equipo", "conflictos.json");
            AtomicFile.Exclusive(conflicts, () =>
            {
                var file = File.Exists(conflicts) ? JsonNode.Parse(File.ReadAllText(conflicts)) as JsonObject ?? throw new InvalidDataException("Conflictos ilegibles.") : new JsonObject();
                file[args[4]] = new JsonObject { ["base"] = b, ["mine"] = m, ["theirs"] = t };
                AtomicFile.Write(conflicts, Encoding.UTF8.GetBytes(file.ToJsonString(Options) + "\n"));
                return 0;
            });
            return result.CanAccept ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException)
        {
            error.WriteLine(e.Message);
            return 2;
        }
    }

    internal static JsonSerializerOptions Options { get; } = new() { WriteIndented = true };
    private static void Describe(JsonNode? node, string path, TextWriter output)
    {
        if (node is JsonObject obj)
        {
            foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
                if (key != "huellas") Describe(value, path.Length == 0 ? key : path + " › " + key, output);
        }
        else if (node is JsonArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                var item = array[i];
                string label = item is JsonObject o ? (o["reference"] ?? o["name"] ?? o["id"] ?? o["uid"])?.ToString() ?? i.ToString(System.Globalization.CultureInfo.InvariantCulture) : i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                Describe(item, path + " › " + label, output);
            }
        }
        else output.WriteLine(path + ": " + (node?.ToString() ?? "—"));
    }
}
