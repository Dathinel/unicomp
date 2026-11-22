using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Collab;

/// <summary>A qué se ancla un comentario (diseno-equipo-animacion-plataformas.md §8.2), siempre por identificador y nunca por la posición en pantalla.</summary>
public enum AnchorKind { Project, Component, Pin, Wire, Point, MechPart, Feature, GuideStep, Code, AnimationAction }

/// <summary>
/// El ancla: <see cref="Target"/> es el Uid del componente, el id del cable, de la pieza mecánica o de la definición del CAD,
/// la ruta del archivo de código o el id de la acción de animación; <see cref="Detail"/> el pin, la operación, el paso o la línea;
/// <see cref="Point"/> el punto 3D libre y <see cref="Context"/> el texto de la línea de código, que la reubica si el archivo cambia.
/// </summary>
public sealed record CommentAnchor(AnchorKind Kind)
{
    public string? Target { get; init; }
    public string? Detail { get; init; }
    public Vector3? Point { get; init; }
    public string? Context { get; init; }

    public static CommentAnchor Project { get; } = new(AnchorKind.Project);

    /// <summary>Si se ve en esa vista del filtro «en esta vista» del panel («montaje», «esquema», «mecanica», «codigo»).</summary>
    public bool ShownIn(string view) => Kind switch
    {
        AnchorKind.Component or AnchorKind.Pin or AnchorKind.Wire => view is "montaje" or "esquema",
        AnchorKind.Point or AnchorKind.AnimationAction => view is "montaje" or "mecanica",
        AnchorKind.MechPart or AnchorKind.Feature => view == "mecanica",
        AnchorKind.Code => view == "codigo",
        _ => true,
    };
}

/// <summary>Un mensaje del hilo, firmado con el alias y el color de quien lo escribió (§8.8: nunca correo ni cuenta).</summary>
public sealed record CommentMessage(string Id, string Author, string Color, DateTimeOffset Time, string Text);

/// <summary>Un hilo: el ancla, lo último que se supo de ella (para cuando se pierde) y los mensajes en orden.</summary>
public sealed class CommentThread
{
    public string Id { get; set; } = "";
    public CommentAnchor Anchor { get; set; } = CommentAnchor.Project;
    /// <summary>Lo último que se supo del ancla («R3 (10k)»): lo que el panel enseña si el objeto se borra.</summary>
    public string Label { get; set; } = "";
    /// <summary>La pestaña donde se escribió («montaje»…), para «Ir».</summary>
    public string? View { get; set; }
    public List<CommentMessage> Messages { get; set; } = [];
    public bool Resolved { get; set; }
    public string? ResolvedBy { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

/// <summary><c>equipo/comentarios.json</c> de la carpeta del proyecto.</summary>
public sealed partial class CommentFile
{
    public const int MaxText = 4000;
    public int Version { get; set; } = 1;
    public List<CommentThread> Threads { get; set; } = [];

    /// <summary>Hilo nuevo con su primer mensaje.</summary>
    public CommentThread Add(CommentAnchor anchor, string label, string text, TeamIdentity who, DateTimeOffset now, string? view = null)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var thread = new CommentThread { Id = Guid.NewGuid().ToString("N"), Anchor = anchor, Label = label, View = view };
        thread.Messages.Add(Message(text, who, now));
        Threads.Add(thread);
        return thread;
    }

    public CommentMessage Reply(string threadId, string text, TeamIdentity who, DateTimeOffset now)
    {
        var message = Message(text, who, now);
        Thread(threadId).Messages.Add(message);
        return message;
    }

    /// <summary>Resolver (se oculta del panel y queda con quién y cuándo) o reabrir.</summary>
    public void SetResolved(string threadId, bool resolved, TeamIdentity who, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(who);
        var thread = Thread(threadId);
        thread.Resolved = resolved;
        thread.ResolvedBy = resolved ? who.Alias : null;
        thread.ResolvedAt = resolved ? now : null;
    }

    public CommentThread Thread(string id) => Threads.Find(t => t.Id == id) ?? throw new KeyNotFoundException($"No hay un hilo «{id}».");

    /// <summary>Los alias que han escrito en el proyecto: entre ellos se puede mencionar (E4 añadirá <c>equipo/miembros.json</c>).</summary>
    public IReadOnlyList<string> Members() => Threads.SelectMany(t => t.Messages).Select(m => m.Author).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCulture).ToList();

    /// <summary>Los hilos abiertos que mencionan a <paramref name="alias"/> con <c>@Alias</c>: el contador del panel (sin correo).</summary>
    public IReadOnlyList<CommentThread> Mentioning(string alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        // El alias puede llevar espacios: «@Ana María» menciona a «Ana María», no a «Ana».
        var mention = new Regex("(^|[^\\w@])@" + Regex.Escape(alias) + "(?![\\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return Threads.Where(t => !t.Resolved && t.Messages.Any(m => m.Author != alias && mention.IsMatch(m.Text))).ToList();
    }

    private static CommentMessage Message(string text, TeamIdentity who, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(who);
        string clean = (text ?? "").Trim();
        if (clean.Length == 0) throw new ArgumentException("El comentario está vacío.", nameof(text));
        if (clean.Length > MaxText) throw new ArgumentException($"El comentario pasa de {MaxText} caracteres.", nameof(text));
        return new CommentMessage(Guid.NewGuid().ToString("N"), who.Alias, who.Color, now, clean);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CommentFile))]
[JsonSerializable(typeof(VersionIndex))]
internal sealed partial class CollabJsonContext : JsonSerializerContext;

/// <summary>
/// Los comentarios viven en la carpeta del proyecto (<c>equipo/comentarios.json</c>), fuera de montaje.json: no pasan por deshacer,
/// restaurar una versión no los pisa y exportar a fabricación o al informe no los lleva (§8.8). Cada cambio lee el archivo, lo
/// cambia y lo escribe entero de una vez, para que en una carpeta compartida no se pise lo que otro escribió antes.
/// </summary>
public static class ProjectComments
{
    public const string FileName = "equipo/comentarios.json";

    public static CommentFile Load(string projectFolder)
    {
        string path = PathOf(projectFolder);
        if (!File.Exists(path)) return new CommentFile();
        try
        {
            var file = JsonSerializer.Deserialize(File.ReadAllBytes(path), CollabJsonContext.Default.CommentFile) ?? new CommentFile();
            if (file.Threads is null || file.Threads.Any(t => t?.Messages is not { Count: > 0 } || t.Anchor is null || t.Id is null
                || t.Messages.Any(m => m?.Author is null || m.Color is null || m.Text is null)))
                throw new InvalidDataException($"{FileName}: hay un hilo incompleto.");
            return file;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{FileName}: {e.Message}", e);
        }
    }

    public static void Save(string projectFolder, CommentFile file) =>
        AtomicFile.Write(PathOf(projectFolder), Encoding.UTF8.GetBytes(JsonSerializer.Serialize(file, CollabJsonContext.Default.CommentFile) + "\n"));

    /// <summary>Lee, cambia y escribe; devuelve lo que devuelva <paramref name="change"/>.</summary>
    public static T Change<T>(string projectFolder, Func<CommentFile, T> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var file = Load(projectFolder);
        T result = change(file);
        Save(projectFolder, file);
        return result;
    }

    private static string PathOf(string projectFolder) => Path.Combine(projectFolder, "equipo", "comentarios.json");
}

/// <summary>Qué es hoy el objeto de un ancla, o que ya no está (§8.2, «ancla perdida»).</summary>
public static class CommentAnchors
{
    /// <summary>
    /// Cómo se llama hoy lo anclado («R3 (10k)», «Caja › Redondeo 1»), o null si ya no existe en el montaje. <paramref name="code"/>
    /// son los archivos de código del proyecto (<c>codigo/…</c>) para las anclas de código.
    /// </summary>
    public static string? Describe(CommentAnchor anchor, Assembly assembly, IReadOnlyDictionary<string, byte[]>? code = null)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(assembly);
        var circuit = assembly.Circuit;
        switch (anchor.Kind)
        {
            case AnchorKind.Project:
                return "Proyecto";
            case AnchorKind.Component:
                return circuit.ByUid(anchor.Target ?? "") is { } c ? ComponentLabel(c) : null;
            case AnchorKind.Pin:
                return circuit.ByUid(anchor.Target ?? "") is { } p ? $"{p.Reference}.{anchor.Detail}" : null;
            case AnchorKind.Wire:
                if (circuit.Wires.Find(w => w.Id == anchor.Target) is { } wire) return $"cable {wire.A} → {wire.B}";
                return assembly.Layout3D.Wires.Find(w => w.Id == anchor.Target) is { } physical ? $"cable {physical.A} → {physical.B}" : null;
            case AnchorKind.Point:
                return anchor.Point is { } point ? $"punto ({point.X * 1000:0.#}; {point.Y * 1000:0.#}; {point.Z * 1000:0.#}) mm" : null;
            case AnchorKind.MechPart:
                return assembly.Mechanics.Parts.Find(m => m.Id == anchor.Target) is { } part ? part.Name : null;
            case AnchorKind.Feature:
                if (assembly.Mechanics.FindDefinition(anchor.Target) is not { } definition) return null;
                if (anchor.Detail is null) return definition.Name;
                return definition.Features.Find(f => f.Id == anchor.Detail) is { } feature ? $"{definition.Name} › {(feature.Name.Length > 0 ? feature.Name : feature.Id)}" : null;
            case AnchorKind.GuideStep:
                return $"paso {anchor.Detail} de la guía";
            case AnchorKind.Code:
                if (anchor.Target is null || code is null || !code.TryGetValue(anchor.Target, out var data)) return null;
                return CodeLine(anchor, Encoding.UTF8.GetString(data)) is { } line ? $"{Path.GetFileName(anchor.Target)}, línea {line}" : null;
            case AnchorKind.AnimationAction:
                return assembly.Animation?.Actions.Find(a => a.Id == anchor.Target) is { } action ? $"animación de {circuit.ByUid(action.Target)?.Reference ?? action.Target}" : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// La línea (desde 1) del ancla de código: la guardada si su texto sigue ahí; si no, la que tenga el texto de contexto más
    /// cerca de la guardada (como Google Docs al editar alrededor); null si el texto ya no está.
    /// </summary>
    public static int? CodeLine(CommentAnchor anchor, string text)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int saved = int.TryParse(anchor.Detail, out int n) ? n : 1;
        if (string.IsNullOrWhiteSpace(anchor.Context)) return saved >= 1 && saved <= lines.Length ? saved : null;
        string context = anchor.Context.Trim();
        int? best = null;
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Trim() == context && (best is null || Math.Abs(i + 1 - saved) < Math.Abs(best.Value - saved))) best = i + 1;
        return best;
    }

    /// <summary>Pone al día la etiqueta de las anclas vivas; devuelve los hilos sin ancla (los que guardan lo último que se supo).</summary>
    public static IReadOnlyList<CommentThread> Refresh(CommentFile file, Assembly assembly, IReadOnlyDictionary<string, byte[]>? code, out bool changed)
    {
        ArgumentNullException.ThrowIfNull(file);
        changed = false;
        var lost = new List<CommentThread>();
        foreach (var thread in file.Threads)
        {
            if (Describe(thread.Anchor, assembly, code) is not { } label) lost.Add(thread);
            else if (label != thread.Label)
            {
                thread.Label = label;
                changed = true;
            }
        }
        return lost;
    }

    /// <summary>
    /// El ancla de lo que hay elegido, en este orden: la operación del CAD, la pieza mecánica, el pin, el cable, el componente; sin
    /// nada, el proyecto. Devuelve también su etiqueta de hoy.
    /// </summary>
    public static (CommentAnchor Anchor, string Label) ForSelection(Assembly assembly, string? reference, PinRef? pin = null, string? wire = null, string? mechPart = null, (string Definition, string? Feature)? feature = null)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        CommentAnchor anchor = CommentAnchor.Project;
        if (feature is { } f && assembly.Mechanics.FindDefinition(f.Definition) is not null) anchor = new(AnchorKind.Feature) { Target = f.Definition, Detail = f.Feature };
        else if (mechPart is not null && assembly.Mechanics.Parts.Any(m => m.Id == mechPart)) anchor = new(AnchorKind.MechPart) { Target = mechPart };
        else if (pin is { } p && Find(assembly, p.Component) is { } owner) anchor = new(AnchorKind.Pin) { Target = owner.Uid, Detail = p.Pin };
        else if (wire is not null && (assembly.Circuit.Wires.Any(w => w.Id == wire) || assembly.Layout3D.Wires.Any(w => w.Id == wire))) anchor = new(AnchorKind.Wire) { Target = wire };
        else if (reference is not null && Find(assembly, reference) is { } component) anchor = new(AnchorKind.Component) { Target = component.Uid };
        return (anchor, Describe(anchor, assembly) ?? "Proyecto");
    }

    /// <summary>La referencia de hoy del componente de un ancla (para elegirlo con «Ir»), o null.</summary>
    public static string? ReferenceOf(CommentAnchor anchor, Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(assembly);
        return anchor.Kind is AnchorKind.Component or AnchorKind.Pin ? assembly.Circuit.ByUid(anchor.Target ?? "")?.Reference : null;
    }

    internal static string ComponentLabel(ComponentInstance c) => c.Value is { } v ? $"{c.Reference} ({UnitValue.Format(v)})" : $"{c.Reference} ({c.DefinitionId})";

    private static ComponentInstance? Find(Assembly assembly, string reference) => assembly.Circuit.Components.Find(c => c.Reference == reference);
}

/// <summary>Escribe un archivo entero de una vez (temporal y cambio de nombre): quien lo lea a la vez ve el viejo o el nuevo, nunca medio.</summary>
internal static class AtomicFile
{
    public static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".unicomp-tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }
}
