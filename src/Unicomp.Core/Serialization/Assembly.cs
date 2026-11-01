using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Serialization;

/// <summary>Medida del multímetro que el alumno anota en el montaje: entre qué terminales (+ y −), qué leyó, su etiqueta y cuándo (null en archivos anteriores a C4).</summary>
public sealed record NotedMeasurement(Terminal A, Terminal B, Measurement Reading, string Note = "", DateTime? Time = null);

/// <summary>montaje.json: el Circuit y sus dos vistas, con la versión del formato y los datos del alumno (v2).</summary>
public sealed class Assembly
{
    public int Version { get; set; } = FormatVersion.Current;
    public string Student { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Notes { get; set; } = "";
    /// <summary>Ruta de la guía abierta y el paso por el que iba; la sesión los escribe al guardar.</summary>
    public string? GuidePath { get; set; }
    public int GuideStep { get; set; }
    public Circuit.Circuit Circuit { get; init; } = new();
    public Layout3D.Layout3D Layout3D { get; init; } = new();
    public Schematic.Schematic Schematic { get; init; } = new();
    // Con init, el generador deja null lo que falte en el JSON (un v1 no trae medidas): set conserva la lista vacía.
    public List<NotedMeasurement> Measurements { get; set; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Assembly))]
public sealed partial class AssemblyJsonContext : JsonSerializerContext;

public static class AssemblyJson
{
    public static string Write(Assembly assembly) => JsonSerializer.Serialize(assembly, AssemblyJsonContext.Default.Assembly);

    public static Assembly Read(string json)
    {
        var a = JsonSerializer.Deserialize(json, AssemblyJsonContext.Default.Assembly) ?? throw new JsonException("montaje.json vacío.");
        if (a.Version > FormatVersion.Current) throw new JsonException($"montaje.json versión {a.Version}; esta app lee hasta la {FormatVersion.Current}.");
        a.Version = FormatVersion.Current;
        return a;
    }
}
