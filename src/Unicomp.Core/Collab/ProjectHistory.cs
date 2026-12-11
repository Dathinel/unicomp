// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Collab;

/// <summary>Una versión guardada: número, nombre, autor (alias y color), fecha, nota y de dónde salió.</summary>
public sealed record ProjectVersion(int Number, string Name, string Author, string Color, DateTimeOffset Time)
{
    public string Note { get; init; } = "";
    /// <summary>«manual» (la pidió el alumno), «auto» (al exportar o entregar) o «restaurar» (la que deja un restaurar).</summary>
    public string Kind { get; init; } = ProjectHistory.Manual;
    /// <summary>El .unicomp de la versión dentro de <c>.unicomp-historial/</c>.</summary>
    public string File { get; init; } = "";
}

/// <summary><c>.unicomp-historial/versiones.json</c>.</summary>
public sealed class VersionIndex
{
    public int Version { get; set; } = 1;
    /// <summary>El número más alto que se ha dado: no se reutiliza aunque la poda borre esa versión.</summary>
    public int Last { get; set; }
    public List<ProjectVersion> Versions { get; set; } = [];
}

/// <summary>
/// Historial local del proyecto en carpeta (§8.3, ronda E2): cada versión es el <c>.unicomp</c> entero en
/// <c>.unicomp-historial/</c>, sin red. La carpeta empieza por punto: guardar el proyecto no la toca ni la lee, y no viaja al
/// zip de entregar. Las versiones nunca se borran ni se reescriben; restaurar crea otra.
/// </summary>
public static class ProjectHistory
{
    public const string Folder = ".unicomp-historial";
    public const string Manual = "manual";
    public const string Auto = "auto";
    public const string Restore = "restaurar";
    /// <summary>La copia que se hace antes de restaurar: la poda no la toca nunca (es la única forma de volver al código de antes).</summary>
    public const string BeforeRestore = "antes-de-restaurar";
    private const string IndexName = "versiones.json";

    public static IReadOnlyList<ProjectVersion> List(string projectFolder) => Load(projectFolder).Versions;

    /// <summary>Guarda <paramref name="zip"/> (el proyecto como .unicomp) como versión nueva y la devuelve.</summary>
    public static ProjectVersion Create(string projectFolder, byte[] zip, string name, string note, TeamIdentity who, DateTimeOffset now, string kind = Manual)
    {
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentNullException.ThrowIfNull(who);
        string clean = (name ?? "").Trim();
        if (clean.Length == 0) throw new ArgumentException("La versión necesita un nombre.", nameof(name));
        // Dos instancias que guardan versión a la vez: la segunda espera y numera tras la primera.
        return AtomicFile.Exclusive(Path.Combine(projectFolder, Folder, IndexName), () => CreateLocked(projectFolder, zip, clean, note, who, now, kind));
    }

    private static ProjectVersion CreateLocked(string projectFolder, byte[] zip, string clean, string note, TeamIdentity who, DateTimeOffset now, string kind)
    {
        var index = Load(projectFolder);
        // Un número nunca se reutiliza: tampoco el de un archivo huérfano (índice sin escribir o perdido), que no se pisa.
        int number = 1 + Math.Max(Math.Max(index.Last, index.Versions.Count == 0 ? 0 : index.Versions.Max(v => v.Number)), Orphans(projectFolder));
        string file = "v" + number.ToString("0000", CultureInfo.InvariantCulture) + ".unicomp";
        string path = Path.Combine(projectFolder, Folder, file);
        AtomicFile.Write(path, zip);
        var version = new ProjectVersion(number, clean, who.Alias, who.Color, now) { Note = (note ?? "").Trim(), Kind = kind, File = file };
        index.Versions.Add(version);
        index.Last = number;
        AtomicFile.Write(Path.Combine(projectFolder, Folder, IndexName), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(index, CollabJsonContext.Default.VersionIndex) + "\n"));
        return version;
    }

    /// <summary>
    /// El límite del historial (Preferencias › Equipo): deja las <paramref name="keepAutomatic"/> versiones automáticas más nuevas
    /// (al exportar, al entregar el informe, al restaurar) y todas las que el alumno guardó con nombre; borra las demás y su archivo.
    /// Devuelve cuántas borró. Los números no se reutilizan.
    /// </summary>
    public static int Prune(string projectFolder, int keepAutomatic)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(keepAutomatic);
        return AtomicFile.Exclusive(Path.Combine(projectFolder, Folder, IndexName), () =>
        {
            var index = Load(projectFolder);
            var drop = index.Versions.Where(v => v.Kind is not Manual and not BeforeRestore).OrderByDescending(v => v.Number).Skip(keepAutomatic).ToList();
            if (drop.Count == 0) return 0;
            index.Last = Math.Max(index.Last, index.Versions.Max(v => v.Number));
            index.Versions.RemoveAll(drop.Contains);
            // Primero el índice (sin ellas) y después los archivos: si algo se corta, queda un archivo huérfano, nunca una entrada sin archivo.
            AtomicFile.Write(Path.Combine(projectFolder, Folder, IndexName), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(index, CollabJsonContext.Default.VersionIndex) + "\n"));
            foreach (var version in drop)
            {
                if (Path.GetFileName(version.File) != version.File) continue;
                try
                {
                    File.Delete(Path.Combine(projectFolder, Folder, version.File));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Otro lo tiene abierto (comparando): se borra en la próxima poda o queda huérfano, sin estorbar.
                }
            }
            return drop.Count;
        });
    }

    /// <summary>El .unicomp de esa versión.</summary>
    public static byte[] Read(string projectFolder, int number)
    {
        var version = Load(projectFolder).Versions.Find(v => v.Number == number) ?? throw new KeyNotFoundException($"No hay versión {number}.");
        if (Path.GetFileName(version.File) != version.File || !version.File.EndsWith(".unicomp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{IndexName}: «{version.File}» no vale como archivo de versión.");
        return System.IO.File.ReadAllBytes(Path.Combine(projectFolder, Folder, version.File));
    }

    private static int Orphans(string projectFolder)
    {
        string folder = Path.Combine(projectFolder, Folder);
        if (!Directory.Exists(folder)) return 0;
        return Directory.EnumerateFiles(folder, "v*.unicomp").Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f)[1..], NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0).DefaultIfEmpty(0).Max();
    }

    private static VersionIndex Load(string projectFolder)
    {
        string path = Path.Combine(projectFolder, Folder, IndexName);
        if (!System.IO.File.Exists(path)) return new VersionIndex();
        try
        {
            var index = JsonSerializer.Deserialize(AtomicFile.Read(path), CollabJsonContext.Default.VersionIndex) ?? new VersionIndex();
            if (index.Version > 1) throw new InvalidDataException($"{IndexName} es de una versión más nueva de Unicomp ({index.Version}): actualiza la app para leerlo.");
            if (index.Versions is null || index.Versions.Any(v => v?.Name is null || v.Author is null || v.Color is null || v.File is null))
                throw new InvalidDataException($"{IndexName}: hay una versión incompleta.");
            // La nota y el tipo son opcionales en el archivo: sin ellos, vacía y manual.
            for (int i = 0; i < index.Versions.Count; i++)
                if (index.Versions[i].Note is null || index.Versions[i].Kind is null) index.Versions[i] = index.Versions[i] with { Note = index.Versions[i].Note ?? "", Kind = index.Versions[i].Kind ?? Manual };
            return index;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{IndexName}: {e.Message}", e);
        }
    }
}

/// <summary>Un montaje y sus archivos de código, tal como los compara <see cref="ProjectDiff"/>.</summary>
public sealed record ProjectSnapshot(Assembly Assembly, IReadOnlyDictionary<string, byte[]> Code)
{
    internal JsonObject? ReferenceDocument { get; init; }
    /// <summary>Desde un .unicomp (una versión del historial).</summary>
    public static ProjectSnapshot FromZip(byte[] zip)
    {
        ArgumentNullException.ThrowIfNull(zip);
        using var stream = new MemoryStream(zip);
        var assembly = UnicompFile.Load(stream);
        stream.Position = 0;
        var code = UnicompFile.ReadEntries(stream, Unicomp.Core.Code.CodeWorkspace.Folder);
        stream.Position = 0;
        var root = (JsonObject)JsonNode.Parse(UnicompFile.ReadAll(stream).Single(e => e.Key == "montaje.json").Value)!;
        bool identified = root["version"]?.GetValue<int>() == FormatVersion.Current
            && root["circuit"]?["components"] is JsonArray components
            && components.All(c => c?["uid"] is JsonValue);
        return new ProjectSnapshot(assembly, code) { ReferenceDocument = identified ? root : null };
    }
}
