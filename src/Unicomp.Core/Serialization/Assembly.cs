using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Serialization;

/// <summary>montaje.json: el Circuit y sus dos vistas, con la versión del formato.</summary>
public sealed class Assembly
{
    public int Version { get; set; } = FormatVersion.Current;
    public Circuit.Circuit Circuit { get; init; } = new();
    public Layout3D.Layout3D Layout3D { get; init; } = new();
    public Schematic.Schematic Schematic { get; init; } = new();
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
        return a;
    }
}
