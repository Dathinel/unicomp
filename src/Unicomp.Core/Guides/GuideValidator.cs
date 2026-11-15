using System.Text;
using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Guides;

/// <summary>Un fallo de una guía: en qué línea del JSON está (0 si es de toda la guía) y por qué.</summary>
public sealed record GuideError(int Line, string Message)
{
    public override string ToString() => Line > 0 ? $"Línea {Line}: {Message}" : Message;
}

/// <summary>Revisa una guía escrita a mano (Guía › Validar guía…) y señala todos los fallos con su línea: componentes que no están en el catálogo, huecos fuera de la protoboard, pines que no existen, referencias sin colocar y colores fuera de la paleta.</summary>
public static class GuideValidator
{
    public static List<GuideError> Validate(string json, ComponentCatalog catalog, BreadboardKind boardKind = BreadboardKind.Points830) =>
        Validate(json, catalog, new Breadboard(boardKind));

    /// <summary>Contra las placas de un montaje: un hueco «2:j30» vale si el montaje tiene segunda placa.</summary>
    public static List<GuideError> Validate(string json, ComponentCatalog catalog, BoardSet board)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(board);
        var errors = new List<GuideError>();
        Guide? guide;
        try
        {
            guide = JsonSerializer.Deserialize(json, GuideJsonContext.Default.Guide);
        }
        catch (JsonException ex)
        {
            errors.Add(new((int)(ex.LineNumber ?? 0) + 1, "JSON mal formado" + (ex.Path is { } path ? $" en {path}" : "") + "."));
            return errors;
        }
        if (guide is null) return [new(1, "La guía está vacía.")];
        var lines = StepLines(json, out int versionLine);
        if (guide.Version != GuideJson.Version) errors.Add(new(versionLine, $"La guía es de la versión {guide.Version}; esta app lee la {GuideJson.Version}."));
        if (string.IsNullOrWhiteSpace(guide.Title)) errors.Add(new(1, "La guía no tiene título."));
        if (guide.Steps is null || guide.Steps.Count == 0)
        {
            errors.Add(new(1, "La guía no tiene pasos."));
            return errors;
        }
        var placed = new Dictionary<string, ComponentDefinition?>(StringComparer.Ordinal);
        var connections = new Dictionary<(string, string), int>();
        for (var i = 0; i < guide.Steps.Count; i++)
        {
            var step = guide.Steps[i];
            int line = i < lines.Count ? lines[i] : 0;
            if (step is null) { errors.Add(new(line, $"El paso {i + 1} está vacío.")); continue; }
            void Add(string message) => errors.Add(new(line, $"paso {i + 1}: {message}"));
            if (string.IsNullOrWhiteSpace(step.Text)) Add("sin texto.");
            switch (step.Kind)
            {
                case GuideStepKind.Place:
                    ComponentDefinition? def = null;
                    if (string.IsNullOrEmpty(step.DefinitionId)) Add("falta definitionId.");
                    else if ((def = catalog.Components.FirstOrDefault(c => c.Id == step.DefinitionId)) is null) Add($"el componente «{step.DefinitionId}» no está en el catálogo.");
                    if (string.IsNullOrEmpty(step.Reference)) Add("falta reference.");
                    else if (!placed.TryAdd(step.Reference, def)) Add($"la referencia {step.Reference} ya se colocó en un paso anterior.");
                    if (step.Rotation % 90 != 0) Add("rotation tiene que ser 0, 90, 180 o 270.");
                    if (step.SuggestedHole is { } text) CheckHole(text, def, step.Rotation, board, Add);
                    break;
                case GuideStepKind.Connect:
                    var ends = new List<string>(2);
                    foreach (var (name, pinText) in new[] { ("from", step.From), ("to", step.To) })
                    {
                        if (pinText is null) { Add($"falta {name}."); continue; }
                        PinRef pin;
                        try { pin = GuideStep.ParsePin(pinText); }
                        catch (FormatException ex) { Add(ex.Message); continue; }
                        if (!placed.TryGetValue(pin.Component, out var owner)) Add($"{pin.Component} no se ha colocado en un paso anterior.");
                        else if (owner is { } d && !d.Pins.Any(p => p.Matches(pin.Pin))) Add($"{d.Id} no tiene el pin {pin.Pin}.");
                        // Por su nombre de catálogo: «D1.anodo» y «D1.A» son el mismo extremo.
                        ends.Add($"{pin.Component}.{owner?.Pins.FirstOrDefault(p => p.Matches(pin.Pin))?.Name ?? pin.Pin}");
                    }
                    // Un solo cable daría por hechos los dos pasos.
                    if (ends.Count == 2)
                    {
                        ends.Sort(StringComparer.Ordinal);
                        if (!connections.TryAdd((ends[0], ends[1]), i + 1)) Add($"la conexión de {step.From} a {step.To} repite la del paso {connections[(ends[0], ends[1])]}.");
                    }
                    if (step.Color is { } color && !WireColors.Names.Contains(color)) Add($"el color «{color}» no está en la paleta ({string.Join(", ", WireColors.Names)}).");
                    break;
            }
        }
        if (guide.Steps[^1] is { } last && last.Kind != GuideStepKind.Check) errors.Add(new(lines.Count == guide.Steps.Count ? lines[^1] : 0, $"paso {guide.Steps.Count}: el último paso tiene que ser Check."));
        return errors;
    }

    private static void CheckHole(string text, ComponentDefinition? def, int rotation, BoardSet board, Action<string> add)
    {
        Hole hole;
        try { hole = GuideStep.ParseHole(text); }
        catch (FormatException ex) { add(ex.Message); return; }
        if (hole.Board >= board.Boards.Count) { add($"el hueco {text} es de la placa {hole.Board + 1} y el montaje tiene {board.Boards.Count}."); return; }
        string boardName = board.Boards[hole.Board].Kind == BreadboardKind.Points830 ? "830" : "400";
        if (!board.IsValid(hole)) { add($"el hueco {text} no existe en la {boardName}."); return; }
        if (def?.Footprint is null) return;
        var outside = AutoPlace3D.PinHoles(board, AutoPlace3D.PlacementAt(board, def, "?", hole, board.TableRotation(hole, rotation)), def).Where(x => !board.IsValid(x.Hole)).Select(x => x.Pin).ToList();
        if (outside.Count > 0) add($"desde {text} la pata {string.Join(", ", outside)} de {def.Id} queda fuera de la {boardName}.");
    }

    /// <summary>Línea en la que empieza cada elemento de «steps», para señalar el fallo donde el profesor lo escribió, y la de «version» (1 si no viene).</summary>
    private static List<int> StepLines(string json, out int versionLine)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes);
        var lines = new List<int>();
        bool inSteps = false;
        versionLine = 1;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1)
            {
                inSteps = reader.ValueTextEquals("steps");
                if (reader.ValueTextEquals("version")) versionLine = 1 + bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n');
            }
            else if (inSteps && (reader.TokenType == JsonTokenType.StartObject || reader.TokenType == JsonTokenType.Null) && reader.CurrentDepth == 2) lines.Add(1 + bytes.AsSpan(0, (int)reader.TokenStartIndex).Count((byte)'\n'));
        }
        return lines;
    }
}
