// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Guides;

/// <summary>Place, Connect y Check desde la versión 1; Measure, Set e Info desde la 2.</summary>
public enum GuideStepKind { Place, Connect, Check, Measure, Set, Info }

/// <summary>Con qué se mide un paso Measure: el multímetro entre las dos puntas o el canal 1 del osciloscopio en la punta roja.</summary>
public enum GuideInstrument { Multimeter, Scope }

/// <summary>
/// Paso de una guía. Explanation: el porqué, para el panel. Stage (v2): título de la etapa que este paso abre; los pasos siguientes son de
/// ella hasta el próximo Stage. Optional (v2): el paso cuenta como hecho aunque no se haga.
/// Place: Reference (nombre dentro de la guía y el que pone «Colocar»), DefinitionId y SuggestedHole (c10, top+5; en otra placa, 2:j30);
/// v2: Value (valor de la instancia: Ω de una resistencia), EndHole (hueco de la otra pata: fija la separación y el giro) y Table
/// ([x, z] en mm sobre la mesa, para la pieza suelta, sin hueco).
/// Connect: From y To como «R1.2» o, en v2, un hueco («g25»); Color obligatorio si viene.
/// Check: comprueba que todo lo anterior esté, no sobre nada y no haya errores.
/// Measure (v2): From (punta roja) y To (negra) como pin o hueco, Function, Instrument, Expected y Tolerance (en la unidad de Function).
/// Set (v2): Reference y uno de Stimulus (magnitud del sensor), Position (cursor 0..1), Closed (interruptor) o Signal (generador).
/// Info (v2): solo texto (soldar, precauciones); se da por hecho.
/// </summary>
public sealed record GuideStep(
    GuideStepKind Kind,
    string Text,
    string? Reference = null,
    string? DefinitionId = null,
    string? SuggestedHole = null,
    int Rotation = 0,
    string? From = null,
    string? To = null,
    string? Color = null,
    string? Explanation = null,
    string? Stage = null,
    bool Optional = false,
    double? Value = null,
    string? EndHole = null,
    double[]? Table = null,
    MeterFunction? Function = null,
    GuideInstrument? Instrument = null,
    double? Expected = null,
    double? Tolerance = null,
    double? Stimulus = null,
    double? Position = null,
    bool? Closed = null,
    SignalSpec? Signal = null)
{
    public static PinRef ParsePin(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == text.Length - 1) throw new FormatException($"Pin de guía mal escrito: «{text}» (se esperaba Referencia.Pin).");
        return new PinRef(text[..dot], text[(dot + 1)..]);
    }

    public static Hole ParseHole(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Hole.TryParse(text, out var hole) ? hole : throw new FormatException($"Hueco de guía mal escrito: «{text}» (se esperaba c10 o top+5; en otra placa, 2:j30).");
    }

    /// <summary>Extremo de un Connect o un Measure: «R1.2» es un pin y «g25» (sin punto) un hueco.</summary>
    public static bool IsHole(string text) => !text.Contains('.', StringComparison.Ordinal);

    /// <summary>El extremo como terminal; un pin queda con la referencia de la guía.</summary>
    public static Terminal ParseEnd(string text) => IsHole(text) ? Terminal.Of(ParseHole(text)) : Terminal.Of(ParsePin(text));

    /// <summary>Giro sobre la mesa y separación de patas con que «Colocar» clava la pieza en <paramref name="hole"/>: con EndHole, el primer giro en que la otra pata cae ahí a un número entero de huecos (null si ninguno); sin él, el giro del paso.</summary>
    public (float Rotation, int? Span)? Fit(BoardSet board, ComponentDefinition definition, Hole hole)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(definition);
        if (EndHole is null) return (board.TableRotation(hole, Rotation), null);
        if (!Hole.TryParse(EndHole, out var end) || !board.IsValid(end)) return null;
        foreach (float quarter in new float[] { 0, 90, 180, 270 })
        {
            float rotation = board.TableRotation(hole, quarter);
            if (AutoPlace3D.LegSpanBetween(board, definition, hole, end, rotation) is { } span) return (rotation, span);
        }
        return null;
    }

    /// <summary>Huecos de cada pata si se coloca como dice el paso; vacío si no lleva hueco, la pieza no tiene huella o no cabe.</summary>
    public IEnumerable<(string Pin, Hole Hole)> PinHoles(BoardSet board, ComponentDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(board);
        ArgumentNullException.ThrowIfNull(definition);
        if (SuggestedHole is null || !Hole.TryParse(SuggestedHole, out var hole) || !board.IsValid(hole) || definition.Footprint is null || Fit(board, definition, hole) is not { } fit) return [];
        return AutoPlace3D.PinHoles(board, AutoPlace3D.PlacementAt(board, definition, Reference ?? "?", hole, fit.Rotation), definition, fit.Span).Where(x => board.IsValid(x.Hole));
    }
}

/// <summary>guia.json: título y pasos en español.</summary>
public sealed class Guide
{
    public int Version { get; set; } = 1;
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<GuideStep> Steps { get; init; } = [];

    /// <summary>Título de la etapa del paso (el último Stage hasta él); null en una guía sin etapas.</summary>
    public string? StageOf(int step)
    {
        for (int i = Math.Min(step, Steps.Count - 1); i >= 0; i--)
            if (Steps[i].Stage is { } stage) return stage;
        return null;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Guide))]
public sealed partial class GuideJsonContext : JsonSerializerContext;

public static class GuideJson
{
    /// <summary>Versión más nueva de guia.json que lee esta app; lee también todas las anteriores.</summary>
    public const int Version = 2;

    public static string Write(Guide guide) => JsonSerializer.Serialize(guide, GuideJsonContext.Default.Guide);

    public static bool Supported(int version) => version is >= 1 and <= Version;

    public static Guide Read(string json)
    {
        var g = JsonSerializer.Deserialize(json, GuideJsonContext.Default.Guide) ?? throw new JsonException("guia.json vacío.");
        if (!Supported(g.Version)) throw new JsonException($"guia.json versión {g.Version}; esta app lee de la 1 a la {Version}.");
        if (g.Steps is null) throw new JsonException("guia.json: «steps» no puede ser null.");
        foreach (var s in g.Steps)
        {
            if (s is null) throw new JsonException($"guia.json: el paso {g.Steps.IndexOf(s!) + 1} está vacío.");
            var ok = s.Kind switch
            {
                GuideStepKind.Place => s.Reference is { Length: > 0 } && s.DefinitionId is { Length: > 0 },
                GuideStepKind.Connect => s.From is not null && s.To is not null,
                GuideStepKind.Measure => s.From is not null && s.To is not null && s.Function is not null && s.Expected is not null && s.Tolerance is not null,
                GuideStepKind.Set => s.Reference is { Length: > 0 } && (s.Stimulus is not null || s.Position is not null || s.Closed is not null || s.Signal is not null),
                _ => true,
            };
            if (!ok) throw new JsonException($"Paso de guía incompleto: «{s.Text}».");
            if (s.From is not null) GuideStep.ParseEnd(s.From);
            if (s.To is not null) GuideStep.ParseEnd(s.To);
            if (s.SuggestedHole is not null) GuideStep.ParseHole(s.SuggestedHole);
            if (s.EndHole is not null) GuideStep.ParseHole(s.EndHole);
        }
        return g;
    }

    public static Guide ReadFile(string path) => Read(File.ReadAllText(path));
}
