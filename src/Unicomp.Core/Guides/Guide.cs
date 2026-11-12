using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Guides;

public enum GuideStepKind { Place, Connect, Check }

/// <summary>Paso de una guía. Place: Reference (nombre dentro de la guía), DefinitionId y SuggestedHole (c10, top+5). Connect: From y To como "R1.2", con Color obligatorio si viene. Check: comprueba que todo lo anterior esté, no sobre nada y no haya errores. Explanation: el porqué del paso, para el panel.</summary>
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
    string? Explanation = null)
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
        var digit = text.AsSpan().IndexOfAnyInRange('0', '9');
        if (digit <= 0 || !int.TryParse(text.AsSpan(digit), out var column)) throw new FormatException($"Hueco de guía mal escrito: «{text}» (se esperaba c10 o top+5).");
        return new Hole(text[..digit], column);
    }
}

/// <summary>guia.json: título y pasos en español.</summary>
public sealed class Guide
{
    public int Version { get; set; } = 1;
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public List<GuideStep> Steps { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Guide))]
public sealed partial class GuideJsonContext : JsonSerializerContext;

public static class GuideJson
{
    /// <summary>Versión de guia.json que lee esta app.</summary>
    public const int Version = 1;

    public static string Write(Guide guide) => JsonSerializer.Serialize(guide, GuideJsonContext.Default.Guide);

    public static Guide Read(string json)
    {
        var g = JsonSerializer.Deserialize(json, GuideJsonContext.Default.Guide) ?? throw new JsonException("guia.json vacío.");
        if (g.Version != Version) throw new JsonException($"guia.json versión {g.Version}; esta app lee la {Version}.");
        if (g.Steps is null) throw new JsonException("guia.json: «steps» no puede ser null.");
        foreach (var s in g.Steps)
        {
            if (s is null) throw new JsonException($"guia.json: el paso {g.Steps.IndexOf(s!) + 1} está vacío.");
            var ok = s.Kind switch
            {
                GuideStepKind.Place => s.Reference is { Length: > 0 } && s.DefinitionId is { Length: > 0 },
                GuideStepKind.Connect => s.From is not null && s.To is not null,
                _ => true,
            };
            if (!ok) throw new JsonException($"Paso de guía incompleto: «{s.Text}».");
            if (s.From is not null) GuideStep.ParsePin(s.From);
            if (s.To is not null) GuideStep.ParsePin(s.To);
            if (s.SuggestedHole is not null) GuideStep.ParseHole(s.SuggestedHole);
        }
        return g;
    }

    public static Guide ReadFile(string path) => Read(File.ReadAllText(path));
}
