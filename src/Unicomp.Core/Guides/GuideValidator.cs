// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

/// <summary>Revisa una guía escrita a mano (Guía › Validar guía…) y señala todos los fallos con su línea: componentes que no están en el catálogo, huecos fuera de la protoboard, pines que no existen, referencias sin colocar, colores fuera de la paleta y, desde la versión 2, valores, patas, medidas y ajustes que no encajan con la pieza.</summary>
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
        if (!GuideJson.Supported(guide.Version)) errors.Add(new(versionLine, $"La guía es de la versión {guide.Version}; esta app lee de la 1 a la {GuideJson.Version}."));
        if (string.IsNullOrWhiteSpace(guide.Title)) errors.Add(new(1, "La guía no tiene título."));
        if (guide.Steps is null || guide.Steps.Count == 0)
        {
            errors.Add(new(1, "La guía no tiene pasos."));
            return errors;
        }
        bool v1 = guide.Version == 1;
        var placed = new Dictionary<string, ComponentDefinition?>(StringComparer.Ordinal);
        var connections = new Dictionary<(string, string), int>();
        bool stageChecked = true;
        string? stage = null;
        for (var i = 0; i < guide.Steps.Count; i++)
        {
            var step = guide.Steps[i];
            int line = i < lines.Count ? lines[i] : 0;
            if (step is null) { errors.Add(new(line, $"El paso {i + 1} está vacío.")); continue; }
            void Add(string message) => errors.Add(new(line, $"paso {i + 1}: {message}"));
            if (string.IsNullOrWhiteSpace(step.Text)) Add("sin texto.");
            if (v1 && (step.Kind > GuideStepKind.Check || step.Stage is not null || step.Optional || step.Value is not null || step.EndHole is not null || step.Table is not null))
                Add("usa campos de la versión 2: pon «version»: 2.");
            if (step.Stage is { } next)
            {
                if (!stageChecked) errors.Add(new(line, $"la etapa «{stage}» termina sin un paso Check."));
                (stage, stageChecked) = (next, false);
            }
            // Un extremo que nombra una pieza ya colocada con un pin suyo, o un hueco de las placas; devuelve su clave de catálogo.
            string? End(string name, string? text)
            {
                if (text is null) { Add($"falta {name}."); return null; }
                // En la versión 1 un extremo sin punto es un pin mal escrito.
                if (GuideStep.IsHole(text) && !v1)
                {
                    if (!Hole.TryParse(text, out var hole)) { Add($"Hueco de guía mal escrito: «{text}» (se esperaba c10 o top+5; en otra placa, 2:j30)."); return null; }
                    if (hole.Board >= board.Boards.Count) Add($"el hueco {text} es de la placa {hole.Board + 1} y el montaje tiene {board.Boards.Count}.");
                    else if (!board.IsValid(hole)) Add($"el hueco {text} no existe en la {BoardName(board, hole)}.");
                    return text;
                }
                PinRef pin;
                try { pin = GuideStep.ParsePin(text); }
                catch (FormatException ex) { Add(ex.Message); return null; }
                if (!placed.TryGetValue(pin.Component, out var owner)) Add($"{pin.Component} no se ha colocado en un paso anterior.");
                else if (owner is { } d && !d.Pins.Any(p => p.Matches(pin.Pin))) Add($"{d.Id} no tiene el pin {pin.Pin}.");
                // Por su nombre de catálogo: «D1.anodo» y «D1.A» son el mismo extremo.
                return $"{pin.Component}.{owner?.Pins.FirstOrDefault(p => p.Matches(pin.Pin))?.Name ?? pin.Pin}";
            }
            switch (step.Kind)
            {
                case GuideStepKind.Place:
                    ComponentDefinition? def = null;
                    if (string.IsNullOrEmpty(step.DefinitionId)) Add("falta definitionId.");
                    else if ((def = catalog.Components.FirstOrDefault(c => c.Id == step.DefinitionId)) is null) Add($"el componente «{step.DefinitionId}» no está en el catálogo.");
                    if (string.IsNullOrEmpty(step.Reference)) Add("falta reference.");
                    else if (!placed.TryAdd(step.Reference, def)) Add($"la referencia {step.Reference} ya se colocó en un paso anterior.");
                    // Suelta en la mesa gira a cualquier ángulo; clavada, a cuartos de vuelta.
                    if (step.Table is null && step.Rotation % 90 != 0) Add("rotation tiene que ser 0, 90, 180 o 270.");
                    if (step.Value is { } value && (!double.IsFinite(value) || value <= 0)) Add("value tiene que ser un número mayor que 0.");
                    if (step.Table is { } table && (table.Length != 2 || !table.All(double.IsFinite))) Add("table tiene que ser [x, z] en mm.");
                    if (step.Table is not null && step.SuggestedHole is not null) Add("lleva hueco y sitio en la mesa: elige uno.");
                    if (step.EndHole is not null && step.SuggestedHole is null) Add("endHole necesita suggestedHole (el hueco de la primera pata).");
                    if (step.SuggestedHole is { } suggested) CheckHole(suggested, def, step, board, Add);
                    break;
                case GuideStepKind.Connect:
                {
                    var ends = new List<string>(2);
                    foreach (var (name, text) in new[] { ("from", step.From), ("to", step.To) })
                        if (End(name, text) is { } key) ends.Add(key);
                    // Un solo cable daría por hechos los dos pasos.
                    if (ends.Count == 2)
                    {
                        ends.Sort(StringComparer.Ordinal);
                        if (!connections.TryAdd((ends[0], ends[1]), i + 1)) Add($"la conexión de {step.From} a {step.To} repite la del paso {connections[(ends[0], ends[1])]}.");
                    }
                    if (step.Color is { } color && !WireColors.Names.Contains(color)) Add($"el color «{color}» no está en la paleta ({string.Join(", ", WireColors.Names)}).");
                    break;
                }
                case GuideStepKind.Measure:
                    End("from", step.From);
                    End("to", step.To);
                    if (step.Function is not { } function) Add("falta function (VoltsDc, VoltsAc, Amps, Ohms, Continuity o Frequency).");
                    else if (step.Instrument == GuideInstrument.Scope && function is not (MeterFunction.VoltsDc or MeterFunction.Frequency)) Add("el osciloscopio solo mide VoltsDc (la media) o Frequency.");
                    if (step.Expected is not { } expected || !double.IsFinite(expected)) Add("falta expected.");
                    if (step.Tolerance is not { } tolerance || !(tolerance > 0)) Add("falta tolerance, mayor que 0.");
                    break;
                case GuideStepKind.Set:
                {
                    int count = (step.Stimulus is null ? 0 : 1) + (step.Position is null ? 0 : 1) + (step.Closed is null ? 0 : 1) + (step.Signal is null ? 0 : 1);
                    if (count != 1) Add("lleva uno y solo uno de stimulus, position, closed o signal.");
                    if (string.IsNullOrEmpty(step.Reference)) { Add("falta reference."); break; }
                    if (!placed.TryGetValue(step.Reference, out var target)) { Add($"{step.Reference} no se ha colocado en un paso anterior."); break; }
                    if (target is null) break;
                    if (step.Stimulus is { } stimulus)
                    {
                        if (target.Electrical.Sensor is not { } sensor) Add($"{target.Id} no es un sensor: no tiene estímulo.");
                        else if (stimulus < sensor.Quantity.Min || stimulus > sensor.Quantity.Max) Add($"el estímulo de {target.Id} va de {sensor.Quantity.Min} a {sensor.Quantity.Max} {sensor.Quantity.Unit}.");
                    }
                    if (step.Position is { } position)
                    {
                        if (!target.HasCursor) Add($"{target.Id} no tiene cursor que girar.");
                        else if (position is < 0 or > 1) Add("position va de 0 a 1.");
                    }
                    if (step.Closed is not null && target.Electrical.Model != ElectricalModel.Switch) Add($"{target.Id} no es un interruptor.");
                    if (step.Signal is not null && target.Electrical.Model != ElectricalModel.Supply) Add($"{target.Id} no es una fuente: no lleva señal.");
                    break;
                }
                case GuideStepKind.Check:
                    stageChecked = true;
                    break;
            }
        }
        int lastLine = lines.Count == guide.Steps.Count ? lines[^1] : 0;
        if (v1 && guide.Steps[^1] is { } last && last.Kind != GuideStepKind.Check) errors.Add(new(lastLine, $"paso {guide.Steps.Count}: el último paso tiene que ser Check."));
        if (!v1 && !stageChecked) errors.Add(new(lastLine, stage is null ? "la guía no tiene ningún paso Check." : $"la etapa «{stage}» termina sin un paso Check."));
        return errors;
    }

    private static string BoardName(BoardSet board, Hole hole) => board.Boards[hole.Board].Kind == BreadboardKind.Points830 ? "830" : "400";

    private static void CheckHole(string text, ComponentDefinition? def, GuideStep step, BoardSet board, Action<string> add)
    {
        Hole hole;
        try { hole = GuideStep.ParseHole(text); }
        catch (FormatException ex) { add(ex.Message); return; }
        if (hole.Board >= board.Boards.Count) { add($"el hueco {text} es de la placa {hole.Board + 1} y el montaje tiene {board.Boards.Count}."); return; }
        string boardName = BoardName(board, hole);
        if (!board.IsValid(hole)) { add($"el hueco {text} no existe en la {boardName}."); return; }
        if (def?.Footprint is null) return;
        if (step.EndHole is { } end)
        {
            if (!Hole.TryParse(end, out var endHole) || !board.IsValid(endHole)) { add($"el hueco {end} no existe en la {boardName}."); return; }
            if (!AutoPlace3D.CanSpan(def.Footprint)) { add($"{def.Id} no tiene patas que se abran: quita endHole."); return; }
            if (step.Fit(board, def, hole) is null) { add($"de {text} a {end} la otra pata de {def.Id} no cae a un número entero de huecos en línea."); return; }
        }
        var fit = step.Fit(board, def, hole)!.Value;
        var outside = AutoPlace3D.PinHoles(board, AutoPlace3D.PlacementAt(board, def, "?", hole, fit.Rotation), def, fit.Span).Where(x => !board.IsValid(x.Hole)).Select(x => x.Pin).ToList();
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
