// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Unicomp.Core.Code;

/// <summary>
/// Una biblioteca o plataforma con su versión: la que usó una compilación (con <see cref="Location"/> «user», «platform»… y su
/// carpeta) o la fijada en <c>sketch.yaml</c>. <see cref="IndexUrl"/>: el índice de placas de una plataforma de terceros.
/// </summary>
public sealed record PackageVersion(string Name, string Version, string? Location = null, string? Folder = null, string? IndexUrl = null)
{
    /// <summary>Como lo escribe <c>sketch.yaml</c>: «RF24 (1.6.2)».</summary>
    public string Pinned => Version.Length > 0 ? $"{Name} ({Version})" : Name;

    /// <summary>Lee «RF24 (1.6.2)» o «esp32:esp32 (3.3.12)»; sin paréntesis, sin versión.</summary>
    public static PackageVersion ParsePinned(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string t = text.Trim();
        int open = t.LastIndexOf('(');
        return open > 0 && t.EndsWith(')') ? new PackageVersion(t[..open].Trim(), t[(open + 1)..^1].Trim()) : new PackageVersion(t, "");
    }
}

/// <summary>Una plataforma de placas (<c>core list/search</c>): instalada, la última y las que hay en el índice.</summary>
public sealed record PlatformInfo(string Id, string Name, string Maintainer, string? Installed, string? Latest, IReadOnlyList<string> Versions, IReadOnlyList<string> Boards)
{
    public bool UpdateAvailable => Installed is not null && Latest is not null && ArduinoPackages.CompareVersions(Latest, Installed) > 0;
}

/// <summary>Una biblioteca (<c>lib search/list</c>): lo que la describe, la última versión, las publicadas y la instalada.</summary>
public sealed record LibraryInfo(string Name, string Author, string Sentence, string Paragraph, string Category, string? Website, string? Latest,
    IReadOnlyList<string> Versions, string? Installed = null, string? Location = null, string? Folder = null, IReadOnlyList<string>? Architectures = null)
{
    public bool UpdateAvailable => Installed is not null && Latest is not null && ArduinoPackages.CompareVersions(Latest, Installed) > 0;
}

/// <summary>Un puerto donde hay (o puede haber) una placa real: COM3, con su placa si arduino-cli la reconoce por VID/PID.</summary>
public sealed record BoardPort(string Address, string Label, string Protocol, string? BoardName, string? Fqbn, string? Vid, string? Pid, string? Serial)
{
    /// <summary>
    /// El puente USB-serie por su VID: el CP2102 de Silicon Labs (NodeMCU-32S, DevKit V1), el CH340 de WCH o el FTDI. Las placas
    /// ESP32 con puente no se reconocen solas (el VID es del puente, no de la placa).
    /// </summary>
    public string? Bridge => Vid?.ToUpperInvariant() switch
    {
        "0X10C4" => "CP210x (Silicon Labs)",
        "0X1A86" => "CH340/CH9102 (WCH)",
        "0X0403" => "FTDI",
        "0X303A" => "USB nativo de Espressif",
        _ => null,
    };

    public string Describe() => string.Join(" · ", new[] { Label, BoardName ?? Bridge }.Where(s => !string.IsNullOrEmpty(s)));
}

/// <summary>Lee la salida JSON de <c>arduino-cli core list/search</c> y <c>lib list/search/examples</c> (ronda F2.5).</summary>
public static class ArduinoPackages
{
    /// <summary><c>core list</c> o <c>core search</c>: <c>{"platforms":[…]}</c> con sus <c>releases</c> por versión.</summary>
    public static IReadOnlyList<PlatformInfo> ParsePlatforms(string json)
    {
        var list = new List<PlatformInfo>();
        if (!TryParse(json, out var doc)) return list;
        using (doc)
        {
            if (!doc!.RootElement.TryGetProperty("platforms", out var platforms) || platforms.ValueKind != JsonValueKind.Array) return list;
            foreach (var p in platforms.EnumerateArray())
            {
                if (Text(p, "id") is not { Length: > 0 } id) continue;
                string? installed = Text(p, "installed_version") is { Length: > 0 } i ? i : null;
                string? latest = Text(p, "latest_version") is { Length: > 0 } l ? l : null;
                var versions = new List<string>();
                string name = id;
                IReadOnlyList<string> boards = [];
                if (p.TryGetProperty("releases", out var releases) && releases.ValueKind == JsonValueKind.Object)
                {
                    foreach (var r in releases.EnumerateObject()) versions.Add(r.Name);
                    string? pick = installed ?? latest ?? versions.LastOrDefault();
                    if (pick is not null && releases.TryGetProperty(pick, out var rel))
                    {
                        name = Text(rel, "name") ?? id;
                        if (rel.TryGetProperty("boards", out var bs) && bs.ValueKind == JsonValueKind.Array)
                            boards = [.. bs.EnumerateArray().Select(b => Text(b, "name")).OfType<string>()];
                    }
                }

                versions.Sort(CompareVersions);
                list.Add(new PlatformInfo(id, name, Text(p, "maintainer") ?? "", installed, latest ?? versions.LastOrDefault(), versions, boards));
            }
        }

        return list;
    }

    /// <summary><c>lib search</c>: <c>{"libraries":[{name, latest:{…}, available_versions:[…]}]}</c>.</summary>
    public static IReadOnlyList<LibraryInfo> ParseLibrarySearch(string json)
    {
        var list = new List<LibraryInfo>();
        if (!TryParse(json, out var doc)) return list;
        using (doc)
        {
            if (!doc!.RootElement.TryGetProperty("libraries", out var libs) || libs.ValueKind != JsonValueKind.Array) return list;
            foreach (var l in libs.EnumerateArray())
            {
                if (Text(l, "name") is not { Length: > 0 } name) continue;
                var latest = l.TryGetProperty("latest", out var lt) && lt.ValueKind == JsonValueKind.Object ? lt : default;
                var versions = l.TryGetProperty("available_versions", out var av) && av.ValueKind == JsonValueKind.Array
                    ? av.EnumerateArray().Select(v => v.GetString()).OfType<string>().ToList() : [];
                if (versions.Count == 0 && l.TryGetProperty("releases", out var rel) && rel.ValueKind == JsonValueKind.Object) versions.AddRange(rel.EnumerateObject().Select(r => r.Name));
                versions.Sort(CompareVersions);
                list.Add(Describe(name, latest, versions) with { Latest = Text(latest, "version") ?? versions.LastOrDefault() });
            }
        }

        return list;
    }

    /// <summary><c>lib list</c>: <c>{"installed_libraries":[{library:{…}, release:{…}}]}</c>.</summary>
    public static IReadOnlyList<LibraryInfo> ParseInstalledLibraries(string json)
    {
        var list = new List<LibraryInfo>();
        if (!TryParse(json, out var doc)) return list;
        using (doc)
        {
            if (!doc!.RootElement.TryGetProperty("installed_libraries", out var libs) || libs.ValueKind != JsonValueKind.Array) return list;
            foreach (var entry in libs.EnumerateArray())
            {
                var lib = entry.TryGetProperty("library", out var x) ? x : default;
                if (Text(lib, "name") is not { Length: > 0 } name) continue;
                var release = entry.TryGetProperty("release", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
                string? installed = Text(lib, "version");
                list.Add(Describe(name, lib, []) with
                {
                    Installed = installed,
                    Latest = Text(release, "version") ?? installed,
                    Location = Text(lib, "location"),
                    Folder = Text(lib, "install_dir"),
                });
            }
        }

        return list;
    }

    private static LibraryInfo Describe(string name, JsonElement e, IReadOnlyList<string> versions) => new(
        name, Text(e, "author") ?? "", Text(e, "sentence") ?? "", Text(e, "paragraph") ?? "", Text(e, "category") ?? "", Text(e, "website"), null, versions,
        Architectures: e.ValueKind == JsonValueKind.Object && e.TryGetProperty("architectures", out var a) && a.ValueKind == JsonValueKind.Array
            ? [.. a.EnumerateArray().Select(v => v.GetString()).OfType<string>()] : null);

    /// <summary><c>lib examples</c>: las carpetas de ejemplo de cada biblioteca (nombre de la biblioteca → carpetas).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ParseExamples(string json)
    {
        var map = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (!TryParse(json, out var doc)) return map;
        using (doc)
        {
            if (!doc!.RootElement.TryGetProperty("examples", out var ex) || ex.ValueKind != JsonValueKind.Array) return map;
            foreach (var e in ex.EnumerateArray())
            {
                var lib = e.TryGetProperty("library", out var l) ? l : default;
                if (Text(lib, "name") is not { Length: > 0 } name) continue;
                map[name] = e.TryGetProperty("examples", out var list) && list.ValueKind == JsonValueKind.Array
                    ? [.. list.EnumerateArray().Select(v => v.GetString()).OfType<string>()] : [];
            }
        }

        return map;
    }

    /// <summary>
    /// <c>board list</c>: los puertos con placa (<c>{"detected_ports":[{port:{address,label,protocol,properties}, matching_boards:[…]}]}</c>).
    /// Los serie primero; con placa reconocida, su nombre y FQBN.
    /// </summary>
    public static IReadOnlyList<BoardPort> ParsePorts(string json)
    {
        var list = new List<BoardPort>();
        if (!TryParse(json, out var doc)) return list;
        using (doc)
        {
            if (!doc!.RootElement.TryGetProperty("detected_ports", out var ports) || ports.ValueKind != JsonValueKind.Array) return list;
            foreach (var d in ports.EnumerateArray())
            {
                var port = d.TryGetProperty("port", out var p) ? p : default;
                if (Text(port, "address") is not { Length: > 0 } address) continue;
                var props = port.ValueKind == JsonValueKind.Object && port.TryGetProperty("properties", out var pr) ? pr : default;
                var board = d.TryGetProperty("matching_boards", out var mb) && mb.ValueKind == JsonValueKind.Array && mb.GetArrayLength() > 0 ? mb[0] : default;
                list.Add(new BoardPort(address, Text(port, "label") ?? address, Text(port, "protocol") ?? "serial", Text(board, "name"), Text(board, "fqbn"),
                    Text(props, "vid"), Text(props, "pid"), Text(props, "serialNumber")));
            }
        }

        return [.. list.OrderBy(p => p.Protocol == "serial" ? 0 : 1).ThenBy(p => p.Address, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Compara versiones semánticas («1.6.10» &gt; «1.6.2»; «2.0.0-rc1» &lt; «2.0.0»); lo que no es número, como texto.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        if (a == b) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        static (string Core, string? Pre) Split(string v)
        {
            int dash = v.IndexOf('-', StringComparison.Ordinal);
            return dash < 0 ? (v, null) : (v[..dash], v[(dash + 1)..]);
        }

        var (ca, pa) = Split(a.Trim().TrimStart('v'));
        var (cb, pb) = Split(b.Trim().TrimStart('v'));
        string[] xa = ca.Split('.'), xb = cb.Split('.');
        for (int i = 0; i < Math.Max(xa.Length, xb.Length); i++)
        {
            string sa = i < xa.Length ? xa[i] : "0", sb = i < xb.Length ? xb[i] : "0";
            int c = int.TryParse(sa, NumberStyles.None, CultureInfo.InvariantCulture, out int na) && int.TryParse(sb, NumberStyles.None, CultureInfo.InvariantCulture, out int nb)
                ? na.CompareTo(nb) : string.CompareOrdinal(sa, sb);
            if (c != 0) return c;
        }

        return (pa, pb) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            _ => string.CompareOrdinal(pa, pb),
        };
    }

    private static bool TryParse(string json, out JsonDocument? doc)
    {
        doc = null;
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string? Text(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>Un perfil de <c>sketch.yaml</c>: la placa, las plataformas y las bibliotecas con versión fija.</summary>
public sealed record SketchProfile(string Name, string? Fqbn, IReadOnlyList<PackageVersion> Platforms, IReadOnlyList<PackageVersion> Libraries, string? Notes = null);

/// <summary>
/// El <c>sketch.yaml</c> del proyecto (formato de <c>arduino-cli</c>; ronda F2.5): la placa y el puerto de serie
/// (<c>default_fqbn</c>, <c>default_port</c>) y los perfiles con versiones fijadas, para que otro alumno compile igual. Se lee
/// el subconjunto que escribe <c>arduino-cli compile --dump-profile</c>; al guardar se reescribe entero (sin comentarios).
/// </summary>
public sealed record SketchYaml(string? DefaultFqbn, string? DefaultPort, string? DefaultProfile, IReadOnlyList<SketchProfile> Profiles)
{
    public const string FileName = "sketch.yaml";

    public static readonly SketchYaml Empty = new(null, null, null, []);

    public SketchProfile? Profile(string? name) => Profiles.FirstOrDefault(p => p.Name == (name ?? DefaultProfile)) ?? (name is null && Profiles.Count > 0 ? Profiles[0] : null);

    /// <summary>Lee el archivo; si no hay, <see cref="Empty"/>.</summary>
    public static SketchYaml Load(string sketchFolder)
    {
        string file = Path.Combine(sketchFolder, FileName);
        if (!File.Exists(file)) file = Path.ChangeExtension(file, ".yml");
        return File.Exists(file) ? Parse(File.ReadAllText(file)) : Empty;
    }

    public void Save(string sketchFolder) => File.WriteAllText(Path.Combine(sketchFolder, FileName), ToYaml());

    public static SketchYaml Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string? fqbn = null, port = null, profile = null;
        var profiles = new List<SketchProfile>();
        string? name = null, pFqbn = null, notes = null;
        List<PackageVersion> platforms = [], libraries = [];
        string? list = null; // "platforms" o "libraries" dentro de un perfil
        bool inProfiles = false;
        int profileIndent = -1;

        void Flush()
        {
            if (name is not null) profiles.Add(new SketchProfile(name, pFqbn, platforms, libraries, notes));
            name = pFqbn = notes = null;
            platforms = [];
            libraries = [];
            list = null;
        }

        foreach (string raw in text.Replace("\r", "", StringComparison.Ordinal).Split('\n'))
        {
            string noComment = StripComment(raw);
            if (noComment.Trim().Length == 0) continue;
            int indent = noComment.Length - noComment.TrimStart().Length;
            string line = noComment.Trim();
            if (indent == 0)
            {
                Flush();
                inProfiles = false;
                var (k, v) = KeyValue(line);
                switch (k)
                {
                    case "default_fqbn": fqbn = v; break;
                    case "default_port": port = v; break;
                    case "default_profile": profile = v; break;
                    case "profiles": inProfiles = true; break;
                }

                continue;
            }

            if (!inProfiles) continue;
            if (!line.StartsWith('-') && line.EndsWith(':') && (profileIndent < 0 || indent <= profileIndent))
            {
                Flush();
                name = Unquote(line[..^1]);
                profileIndent = indent;
                continue;
            }

            if (name is null) continue;
            if (line.StartsWith('-'))
            {
                string item = line[1..].Trim();
                var (k, v) = KeyValue(item);
                if (list == "platforms")
                {
                    if (k == "platform") platforms.Add(PackageVersion.ParsePinned(v ?? ""));
                    else if (k is null) platforms.Add(PackageVersion.ParsePinned(Unquote(item)));
                }
                else if (list == "libraries") libraries.Add(PackageVersion.ParsePinned(Unquote(item)));
                continue;
            }

            var (key, value) = KeyValue(line);
            switch (key)
            {
                case "fqbn": pFqbn = value; break;
                case "notes": notes = value; break;
                case "platforms" or "libraries": list = key; break;
                case "platform_index_url" when list == "platforms" && platforms.Count > 0:
                    platforms[^1] = platforms[^1] with { IndexUrl = value };
                    break;
            }
        }

        Flush();
        return new SketchYaml(fqbn, port, profile, profiles);
    }

    private static string StripComment(string line)
    {
        bool single = false, dbl = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '\'' && !dbl) single = !single;
            else if (c == '"' && !single) dbl = !dbl;
            else if (c == '#' && !single && !dbl && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return line[..i];
        }

        return line;
    }

    private static (string? Key, string? Value) KeyValue(string line)
    {
        int colon = line.IndexOf(": ", StringComparison.Ordinal);
        if (colon < 0 && line.EndsWith(':')) return (line[..^1].Trim(), null);
        if (colon < 0) return (null, null);
        string v = Unquote(line[(colon + 1)..].Trim());
        return (line[..colon].Trim(), v.Length == 0 ? null : v);
    }

    private static string Unquote(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\''))) return s[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return s;
    }

    public string ToYaml()
    {
        var b = new StringBuilder();
        if (DefaultFqbn is { Length: > 0 }) b.Append("default_fqbn: ").Append(DefaultFqbn).Append('\n');
        if (DefaultPort is { Length: > 0 }) b.Append("default_port: ").Append(DefaultPort).Append('\n');
        if (DefaultProfile is { Length: > 0 }) b.Append("default_profile: ").Append(DefaultProfile).Append('\n');
        if (Profiles.Count > 0)
        {
            b.Append("profiles:\n");
            foreach (var p in Profiles)
            {
                b.Append("  ").Append(p.Name).Append(":\n");
                if (p.Notes is { Length: > 0 }) b.Append("    notes: ").Append(p.Notes).Append('\n');
                if (p.Fqbn is { Length: > 0 }) b.Append("    fqbn: ").Append(p.Fqbn).Append('\n');
                if (p.Platforms.Count > 0)
                {
                    b.Append("    platforms:\n");
                    foreach (var pl in p.Platforms)
                    {
                        b.Append("      - platform: ").Append(pl.Pinned).Append('\n');
                        if (pl.IndexUrl is { Length: > 0 }) b.Append("        platform_index_url: ").Append(pl.IndexUrl).Append('\n');
                    }
                }

                if (p.Libraries.Count > 0)
                {
                    b.Append("    libraries:\n");
                    foreach (var l in p.Libraries) b.Append("      - ").Append(l.Pinned).Append('\n');
                }
            }
        }

        return b.ToString();
    }

    /// <summary>
    /// El perfil de lo que de verdad usó una compilación: la plataforma con su versión e índice y las bibliotecas que no vienen con
    /// la plataforma (las del bloc del usuario o las de serie del IDE), como <c>--dump-profile</c>.
    /// </summary>
    public static SketchProfile FromBuild(string name, string fqbn, CompileReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        IReadOnlyList<PackageVersion> platforms = report.Platform is { } p
            ? [new PackageVersion(p.Name, p.Version, IndexUrl: p.IndexUrl is { Length: > 0 } u && !u.Contains("downloads.arduino.cc/packages/package_index", StringComparison.Ordinal) ? u : null)] : [];
        var libs = report.Libraries.Where(l => l.Location is not ("platform" or "ref-platform") && l.Version.Length > 0)
            .DistinctBy(l => l.Name).Select(l => new PackageVersion(l.Name, l.Version)).ToList();
        return new SketchProfile(name, fqbn, platforms, libs);
    }

    /// <summary>Este archivo con ese perfil (sustituye al del mismo nombre) y la placa por omisión si no la tenía.</summary>
    public SketchYaml WithProfile(SketchProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var list = Profiles.Where(p => p.Name != profile.Name).Append(profile).ToList();
        return this with { Profiles = list, DefaultFqbn = DefaultFqbn ?? profile.Fqbn };
    }

    /// <summary>
    /// Lo que difiere entre lo fijado en el perfil y lo que se usó al compilar: «RF24: el proyecto fija 1.6.2 y está instalada la
    /// 1.7.0». Vacío si todo coincide o no hay perfil.
    /// </summary>
    public static IReadOnlyList<string> Mismatches(SketchProfile? pinned, CompileReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var list = new List<string>();
        if (pinned is null) return list;
        foreach (var p in pinned.Platforms)
        {
            if (report.Platform is { } used && used.Name == p.Name && p.Version.Length > 0 && used.Version != p.Version)
                list.Add($"{p.Name}: el proyecto fija {p.Version} y se compiló con {used.Version}");
        }

        foreach (var l in pinned.Libraries)
        {
            var used = report.Libraries.FirstOrDefault(u => string.Equals(u.Name, l.Name, StringComparison.OrdinalIgnoreCase));
            if (used is null) continue;
            if (l.Version.Length > 0 && used.Version != l.Version) list.Add($"{l.Name}: el proyecto fija {l.Version} y está instalada la {used.Version}");
        }

        return list;
    }
}
