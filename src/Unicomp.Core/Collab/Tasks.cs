// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Report;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Collab;

public sealed record TeamMember(TeamIdentity Identity, IReadOnlyList<string> Parts);
public sealed class MemberFile
{
    public List<TeamMember> Members { get; set; } = [];

    public void Set(TeamIdentity identity, IEnumerable<string> parts)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(parts);
        if (TeamIdentity.From(identity.Alias, identity.Color, identity.Initials) is not { } clean)
            throw new ArgumentException("Hace falta un alias válido.", nameof(identity));
        var member = new TeamMember(clean, parts.Select(p => p.Trim()).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        int index = Members.FindIndex(m => string.Equals(m.Identity.Alias, clean.Alias, StringComparison.OrdinalIgnoreCase));
        if (index < 0) Members.Add(member); else Members[index] = member;
    }
}

public enum TeamTaskState { Todo, InProgress, InReview, Done }
public sealed class TeamTask
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Assignee { get; set; } = "";
    public string Part { get; set; } = "";
    public TeamTaskState State { get; set; }
    public DateOnly? Due { get; set; }
    public CommentAnchor Anchor { get; set; } = CommentAnchor.Project;
}

public sealed record TeamProgress(string Name, int Done, int Total)
{
    public double Fraction => Total == 0 ? 0 : (double)Done / Total;
    public override string ToString() => $"{Name}: {Done}/{Total} hechas";
}

public sealed class TaskFile
{
    public List<TeamTask> Tasks { get; set; } = [];

    public TeamTask Add(string title, string assignee, string part, CommentAnchor anchor, DateOnly? due = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(anchor);
        if (title.Trim().Length > 200) throw new ArgumentException("El título admite hasta 200 caracteres.", nameof(title));
        var task = new TeamTask { Id = Guid.NewGuid().ToString("N"), Title = title.Trim(), Assignee = assignee.Trim(), Part = part.Trim(), Anchor = anchor, Due = due };
        Tasks.Add(task);
        return task;
    }

    public void SetState(string id, TeamTaskState state)
    {
        if (!Enum.IsDefined(state)) throw new ArgumentOutOfRangeException(nameof(state));
        (Tasks.Find(t => t.Id == id) ?? throw new KeyNotFoundException("La tarea ya no existe.")).State = state;
    }

    public IReadOnlyList<TeamProgress> ByPart() => Progress(t => t.Part);
    public IReadOnlyList<TeamProgress> ByPerson() => Progress(t => t.Assignee);
    private List<TeamProgress> Progress(Func<TeamTask, string> key) => Tasks.GroupBy(key, StringComparer.OrdinalIgnoreCase)
        .Select(g => new TeamProgress(g.Key.Length == 0 ? "Sin asignar" : g.Key, g.Count(t => t.State == TeamTaskState.Done), g.Count())).ToList();
}

/// <summary>Metadatos del grupo: fuera del montaje, con el mismo cerrojo y escritura atómica de los comentarios.</summary>
public static class ProjectTeam
{
    public const string AuthorshipNote = "Este resumen mide cambios, no esfuerzo: quien pensó la solución puede tener pocas ediciones.";
    private static string PathOf(string folder, string name) => Path.Combine(folder, "equipo", name + ".json");
    public static MemberFile Members(string folder) => Read(PathOf(folder, "miembros"), TeamJsonContext.Default.MemberFile) ?? new();
    public static TaskFile Tasks(string folder) => Read(PathOf(folder, "tareas"), TeamJsonContext.Default.TaskFile) ?? new();

    private static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => File.Exists(path)
        ? JsonSerializer.Deserialize(AtomicFile.Read(path), type) ?? throw new InvalidDataException($"{path}: archivo vacío.") : default;

    public static void ChangeMembers(string folder, Action<MemberFile> change) => Change(folder, "miembros", () => Members(folder), change, TeamJsonContext.Default.MemberFile);
    public static void ChangeTasks(string folder, Action<TaskFile> change) => Change(folder, "tareas", () => Tasks(folder), change, TeamJsonContext.Default.TaskFile);
    private static void Change<T>(string folder, string name, Func<T> read, Action<T> change, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(change);
        string path = PathOf(folder, name);
        AtomicFile.Exclusive(path, () =>
        {
            var file = read();
            change(file);
            AtomicFile.Write(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(file, type) + "\n"));
            return 0;
        });
    }

    public static ReportTable Authorship(string folder)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var member in Members(folder).Members)
            foreach (string part in member.Parts) rows.Add([part, member.Identity.Alias, "Declarado", ""]);
        var totals = new Dictionary<(string Author, string Section), int>();
        var previous = new ProjectSnapshot(new Assembly(), new Dictionary<string, byte[]>());
        foreach (var version in ProjectHistory.List(folder).OrderBy(v => v.Number))
        {
            var current = ProjectSnapshot.FromZip(ProjectHistory.Read(folder, version.Number));
            // Cada objeto cuenta una vez por sección y versión, aunque cambien varias propiedades.
            foreach (var group in ProjectDiff.Compare(previous, current).Where(c => c.Kind != ChangeKind.Removed).GroupBy(c => c.Section))
            {
                var key = (version.Author, group.Key);
                totals[key] = totals.GetValueOrDefault(key) + group.Select(c => c.Anchor?.Target ?? c.Text).Distinct(StringComparer.Ordinal).Count();
            }
            previous = current;
        }
        foreach (var ((author, section), count) in totals.OrderBy(p => p.Key.Author, StringComparer.Ordinal).ThenBy(p => p.Key.Section, StringComparer.Ordinal))
            rows.Add([section, author, "Historial disponible", count.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        return new ReportTable(["Parte / sección", "Responsable", "Fuente", "Objetos creados o cambiados"], rows);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(MemberFile))]
[JsonSerializable(typeof(TaskFile))]
internal sealed partial class TeamJsonContext : JsonSerializerContext;
