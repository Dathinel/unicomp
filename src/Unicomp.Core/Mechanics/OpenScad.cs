// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Mechanics;

public enum ScadValueKind { Number, Text, Bool, Vector }

/// <summary>
/// Una variable del Customizer de OpenSCAD: su nombre, su valor como texto de OpenSCAD (<c>120</c>, <c>"chasis"</c>, <c>true</c>,
/// <c>[260, 260]</c>), la descripción del comentario de encima, la pestaña (<c>/* [Selección] */</c>) y las opciones del comentario de
/// la misma línea: un rango <c>// [10:200]</c> (Min, Max y paso) o una lista <c>// [chasis, cuna]</c>.
/// </summary>
public sealed record ScadParameter(string Name, string Value, ScadValueKind Kind)
{
    public string Description { get; init; } = "";
    public string Group { get; init; } = "";
    public double? Min { get; init; }
    public double? Max { get; init; }
    public double? Step { get; init; }
    public IReadOnlyList<string> Options { get; init; } = [];
}

/// <summary>
/// Las variables de nivel superior de un .scad como las enseña el Customizer de OpenSCAD (diseno-cad.md §7.1): solo las del archivo
/// principal, antes del primer <c>module</c> o <c>function</c>, con un valor literal (número, texto, booleano o vector de números); las
/// de la pestaña <c>[Hidden]</c> y las especiales (<c>$fn</c>) no salen.
/// </summary>
public static partial class ScadCustomizer
{
    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.+?)\s*;\s*(?://(.*))?$")]
    private static partial Regex Assignment();

    [GeneratedRegex(@"^/\*\s*\[([^\]]*)\]\s*\*/$")]
    private static partial Regex GroupMark();

    [GeneratedRegex(@"^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$")]
    private static partial Regex NumberLiteral();

    [GeneratedRegex(@"^""([^""\\]|\\.)*""$")]
    private static partial Regex StringLiteral();

    public static List<ScadParameter> Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var result = new List<ScadParameter>();
        string group = "", description = "";
        int depth = 0;
        bool inComment = false;
        foreach (string raw in source.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            string line = raw.Trim();
            if (inComment)
            {
                if (line.Contains("*/", StringComparison.Ordinal)) inComment = false;
                continue;
            }
            if (GroupMark().Match(line) is { Success: true } g)
            {
                group = g.Groups[1].Value.Trim();
                description = "";
                continue;
            }
            if (line.StartsWith("/*", StringComparison.Ordinal))
            {
                inComment = !line.Contains("*/", StringComparison.Ordinal);
                continue;
            }
            if (line.StartsWith("//", StringComparison.Ordinal))
            {
                description = line.TrimStart('/').Trim();
                continue;
            }
            if (line.Length == 0)
            {
                description = "";
                continue;
            }
            if (depth == 0 && Regex.IsMatch(line, @"^(module|function)\b", RegexOptions.None, TimeSpan.FromSeconds(1))) break;
            if (depth == 0 && Assignment().Match(line) is { Success: true } m && !group.Equals("Hidden", StringComparison.OrdinalIgnoreCase)
                && Kind(m.Groups[2].Value) is { } kind)
            {
                var p = new ScadParameter(m.Groups[1].Value, m.Groups[2].Value.Trim(), kind) { Description = description, Group = group };
                result.RemoveAll(x => x.Name == p.Name);
                result.Add(WithOptions(p, m.Groups[3].Value.Trim()));
            }
            description = "";
            depth += Braces(line);
            if (depth < 0) depth = 0;
        }
        return result;
    }

    // Llaves fuera de los textos y comentarios de línea.
    private static int Braces(string line)
    {
        int d = 0;
        bool text = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"' && (i == 0 || line[i - 1] != '\\')) text = !text;
            else if (!text && c == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
            else if (!text && c == '{') d++;
            else if (!text && c == '}') d--;
        }
        return d;
    }

    /// <summary>El tipo de un literal de OpenSCAD, o null si es una expresión (<c>rem_d + 2*tol</c>), que el Customizer no enseña.</summary>
    public static ScadValueKind? Kind(string literal)
    {
        string v = (literal ?? "").Trim();
        if (NumberLiteral().IsMatch(v)) return ScadValueKind.Number;
        if (StringLiteral().IsMatch(v)) return ScadValueKind.Text;
        if (v is "true" or "false") return ScadValueKind.Bool;
        if (v.Length >= 2 && v[0] == '[' && v[^1] == ']' && v[1..^1].Split(',').All(x => NumberLiteral().IsMatch(x.Trim())) && v[1..^1].Trim().Length > 0) return ScadValueKind.Vector;
        return null;
    }

    private static ScadParameter WithOptions(ScadParameter p, string comment)
    {
        if (comment.Length < 2 || comment[0] != '[' || comment[^1] != ']') return p.Description.Length == 0 && comment.Length > 0 ? p with { Description = comment } : p;
        string inner = comment[1..^1];
        var range = inner.Split(':');
        if (p.Kind == ScadValueKind.Number && range.Length is 1 or 2 or 3 && range.All(r => double.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
        {
            var n = range.Select(r => double.Parse(r, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            return n.Length switch
            {
                1 => p with { Min = 0, Max = n[0] },
                2 => p with { Min = n[0], Max = n[1] },
                _ => p with { Min = n[0], Step = n[1], Max = n[2] },
            };
        }
        // Lista: «[a, b, c]» o con etiquetas «[10:Pequeño, 20:Grande]» (se queda el valor).
        var options = inner.Split(',').Select(o => o.Trim()).Where(o => o.Length > 0).Select(o => o.Contains(':', StringComparison.Ordinal) ? o[..o.IndexOf(':', StringComparison.Ordinal)].Trim() : o).ToList();
        return p with { Options = options };
    }

    /// <summary>
    /// Pasa lo que escribió el alumno a un literal de OpenSCAD del tipo de la variable (un número con coma decimal vale; un texto va entre
    /// comillas), o devuelve el motivo por el que no vale («ancho tiene que ser un número entre 10 y 200»).
    /// </summary>
    public static (string? Literal, string? Error) Literal(ScadParameter parameter, string input)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        string v = (input ?? "").Trim();
        switch (parameter.Kind)
        {
            case ScadValueKind.Number:
                if (!double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d))
                    return (null, $"«{parameter.Name}» tiene que ser un número.");
                if (parameter.Min is { } min && d < min || parameter.Max is { } max && d > max)
                    return (null, string.Create(SpanishNumbers.Culture, $"«{parameter.Name}» tiene que estar entre {parameter.Min} y {parameter.Max}."));
                if (parameter.Options.Count > 0 && !parameter.Options.Any(o => double.TryParse(o, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) && x == d))
                    return (null, $"«{parameter.Name}» es una de: {string.Join(", ", parameter.Options)}.");
                return (d.ToString("R", CultureInfo.InvariantCulture), null);
            case ScadValueKind.Bool:
                return v.ToLowerInvariant() switch
                {
                    "true" or "sí" or "si" or "1" => ("true", null),
                    "false" or "no" or "0" => ("false", null),
                    _ => (null, $"«{parameter.Name}» es sí o no."),
                };
            case ScadValueKind.Vector:
                return Kind(v) == ScadValueKind.Vector ? (v, null) : (null, $"«{parameter.Name}» es una lista de números: [260, 260].");
            default:
                string text = v.Length >= 2 && v[0] == '"' && v[^1] == '"' ? v[1..^1] : v;
                if (parameter.Options.Count > 0 && !parameter.Options.Any(o => o.Trim('"') == text))
                    return (null, $"«{parameter.Name}» es una de: {string.Join(", ", parameter.Options.Select(o => o.Trim('"')))}.");
                return ("\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"", null);
        }
    }

    /// <summary>El valor para enseñar en el inspector: un texto sin comillas.</summary>
    public static string Display(string literal) =>
        literal.Length >= 2 && literal[0] == '"' && literal[^1] == '"' ? literal[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal) : literal;
}

/// <summary>
/// OpenSCAD como herramienta externa (diseno-cad.md §7.1, C8.4): nunca se distribuye; si está instalado (o se indica en Preferencias ›
/// Herramientas externas) genera la malla del .scad con las variables del alumno pasadas como <c>-D</c>.
/// </summary>
public static partial class OpenScad
{
    public const string Executable = "openscad.exe";

    public static string? Find(string? preferred = null, string? programFiles = null, string? path = null)
    {
        programFiles ??= Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        path ??= Environment.GetEnvironmentVariable("PATH") ?? "";
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            string p = preferred.Trim().Trim('"');
            candidates.Add(Directory.Exists(p) ? System.IO.Path.Combine(p, Executable) : p);
        }
        if (programFiles.Length > 0)
        {
            candidates.Add(System.IO.Path.Combine(programFiles, "OpenSCAD", Executable));
            candidates.Add(System.IO.Path.Combine(programFiles, "OpenSCAD (Nightly)", Executable));
        }
        candidates.AddRange(path.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => System.IO.Path.Combine(d.Trim('"'), Executable)));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Lo que dice la interfaz cuando falta OpenSCAD.</summary>
    public const string Missing = "OpenSCAD no está instalado: descárguelo de openscad.org (es libre) o indique dónde está en Preferencias › Herramientas externas. Mientras tanto se usa la última malla guardada.";

    /// <summary>
    /// Escribe los archivos (ruta relativa → contenido) en una carpeta temporal, corre OpenSCAD sobre <paramref name="main"/> con
    /// <paramref name="values"/> y lee la malla. Los avisos de OpenSCAD («WARNING: …») vuelven en Warnings; un error lanza
    /// <see cref="InvalidDataException"/> con lo que dijo.
    /// </summary>
    public static async Task<(PartMesh Mesh, IReadOnlyList<string> Warnings)> RenderAsync(string executable, IReadOnlyDictionary<string, byte[]> files, string main,
        IReadOnlyDictionary<string, string> values, TimeSpan? timeout = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(executable);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(values);
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "unicomp-openscad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            foreach (var (name, data) in files)
            {
                string target = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, name));
                if (!target.StartsWith(folder + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"«{name}» sale de la carpeta del .scad.");
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                await File.WriteAllBytesAsync(target, data, cancel).ConfigureAwait(false);
            }
            string output = System.IO.Path.Combine(folder, "salida.stl");
            var info = new ProcessStartInfo(executable)
            {
                WorkingDirectory = System.IO.Path.GetDirectoryName(System.IO.Path.Combine(folder, main))!,
                RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
            };
            info.ArgumentList.Add("-o");
            info.ArgumentList.Add(output);
            foreach (var (name, value) in values.OrderBy(v => v.Key, StringComparer.Ordinal))
            {
                if (!IsName(name) || ScadCustomizer.Kind(value) is null) throw new ArgumentException($"«{name} = {value}» no es una asignación válida.", nameof(values));
                info.ArgumentList.Add("-D");
                info.ArgumentList.Add($"{name}={value}");
            }
            info.ArgumentList.Add(System.IO.Path.Combine(folder, main));
            using var process = System.Diagnostics.Process.Start(info) ?? throw new InvalidDataException("No se pudo arrancar OpenSCAD.");
            var stdout = process.StandardOutput.ReadToEndAsync(cancel);
            var stderr = process.StandardError.ReadToEndAsync(cancel);
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            {
                limit.CancelAfter(timeout ?? TimeSpan.FromMinutes(10));
                try
                {
                    await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(entireProcessTree: true);
                    if (cancel.IsCancellationRequested) throw;
                    throw new InvalidDataException("OpenSCAD tardó más de lo permitido y se paró.");
                }
            }
            string log = (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false));
            var lines = log.Replace("\r", "", StringComparison.Ordinal).Split('\n');
            var warnings = lines.Where(l => l.StartsWith("WARNING", StringComparison.Ordinal)).ToList();
            if (process.ExitCode != 0 || !File.Exists(output))
            {
                string error = lines.FirstOrDefault(l => l.StartsWith("ERROR", StringComparison.Ordinal)) ?? lines.LastOrDefault(l => l.Trim().Length > 0) ?? $"salió con {process.ExitCode}";
                throw new InvalidDataException("OpenSCAD no pudo generar la pieza: " + error.Trim());
            }
            var mesh = PartMesh.FromStl(await File.ReadAllBytesAsync(output, cancel).ConfigureAwait(false));
            if (mesh.TriangleCount == 0) throw new InvalidDataException("OpenSCAD no dejó ninguna forma (¿la selección no dibuja nada?).");
            return (mesh, warnings);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [GeneratedRegex(@"^[A-Za-z_$][A-Za-z0-9_]*$")]
    private static partial Regex NameRegex();

    private static bool IsName(string name) => NameRegex().IsMatch(name);

    [GeneratedRegex(@"^\s*(?:include|use)\s*<([^>]+)>|\bimport\s*\(\s*(?:file\s*=\s*)?""([^""]+)""", RegexOptions.Multiline)]
    private static partial Regex References();

    /// <summary>
    /// El .scad y lo que usa de su carpeta (<c>include</c>, <c>use</c>, <c>import</c>), en rutas relativas a la carpeta común; lo que no
    /// está al lado (una biblioteca instalada como BOSL2) lo busca OpenSCAD en su sitio. Devuelve los archivos y la ruta del principal.
    /// </summary>
    public static (Dictionary<string, byte[]> Files, string Main) Collect(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string full = System.IO.Path.GetFullPath(path);
        var found = new List<string>();
        var queue = new Queue<string>([full]);
        while (queue.Count > 0 && found.Count < 200)
        {
            string file = queue.Dequeue();
            if (found.Contains(file, StringComparer.OrdinalIgnoreCase) || !File.Exists(file)) continue;
            found.Add(file);
            if (!file.EndsWith(".scad", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (Match m in References().Matches(File.ReadAllText(file)))
            {
                string reference = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (System.IO.Path.IsPathRooted(reference)) continue;
                queue.Enqueue(System.IO.Path.GetFullPath(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, reference)));
            }
        }
        string root = System.IO.Path.GetDirectoryName(full)!;
        while (found.Any(f => !f.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) && System.IO.Path.GetDirectoryName(root) is { } up) root = up;
        string Rel(string f) => System.IO.Path.GetRelativePath(root, f).Replace('\\', '/');
        return (found.ToDictionary(Rel, File.ReadAllBytes, StringComparer.Ordinal), Rel(full));
    }

    /// <summary>
    /// Añade al montaje la pieza Imported de un .scad (PLA impreso, como las de STL) con su malla y sus fuentes en el .unicomp, y la
    /// devuelve.
    /// </summary>
    public static MechPart Add(MechanicsModel model, string name, PartMesh mesh, Dictionary<string, byte[]> files, string main, IReadOnlyDictionary<string, string> values, string origin, string group = "")
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(files);
        var part = MechanicsImport.Add(model, MechanicsImport.Checked(name, mesh), group);
        string folder = $"{UnicompFile.ScadFolder}{part.Id}/";
        for (int k = 2; model.Files.Keys.Any(f => f.StartsWith(folder, StringComparison.Ordinal)); k++) folder = $"{UnicompFile.ScadFolder}{part.Id}-{k.ToString(CultureInfo.InvariantCulture)}/";
        foreach (var (rel, data) in files) model.Files[folder + rel] = data;
        var scad = new ScadSource(folder + main) { Files = [.. files.Keys.Select(f => folder + f)], Values = new Dictionary<string, string>(values, StringComparer.Ordinal), Origin = origin };
        int at = model.Parts.FindIndex(p => p.Id == part.Id);
        model.Parts[at] = part with { Scad = scad };
        return model.Parts[at];
    }

    /// <summary>Las fuentes de la pieza (ruta relativa a su carpeta → contenido) y su principal, sacadas del montaje.</summary>
    public static (Dictionary<string, byte[]> Files, string Main) Sources(MechanicsModel model, ScadSource scad)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(scad);
        string folder = CommonFolder(scad);
        var files = scad.Files.Where(model.Files.ContainsKey).ToDictionary(f => f[folder.Length..], f => model.Files[f], StringComparer.Ordinal);
        return (files, scad.Main[folder.Length..]);
    }

    private static string CommonFolder(ScadSource scad)
    {
        // mecanica/scad/<id>/…: la carpeta de la pieza es la tercera parte de la ruta.
        var parts = scad.Main.Split('/');
        return string.Join('/', parts.Take(3)) + "/";
    }

    /// <summary>
    /// Cambia la malla de la pieza por la nueva (un archivo nuevo: el deshacer conserva la anterior) y guarda los valores.
    /// </summary>
    public static MechPart Replace(MechanicsModel model, string partId, PartMesh mesh, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(model);
        int at = model.Parts.FindIndex(p => p.Id == partId);
        if (at < 0 || model.Parts[at].Scad is not { } scad) throw new ArgumentException($"{partId} no es una pieza de OpenSCAD.", nameof(partId));
        int n = 2;
        string file;
        do file = $"{UnicompFile.MeshFolder}{partId}-{n++.ToString(CultureInfo.InvariantCulture)}.stl";
        while (model.Meshes.ContainsKey(file));
        var checkedMesh = MechanicsImport.Checked(model.Parts[at].Name, mesh).Mesh;
        model.Meshes[file] = checkedMesh;
        return model.Parts[at] = model.Parts[at] with { MeshFile = file, Scad = scad with { Values = new Dictionary<string, string>(values, StringComparer.Ordinal) } };
    }
}
