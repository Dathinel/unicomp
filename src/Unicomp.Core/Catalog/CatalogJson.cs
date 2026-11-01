using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Catalog;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ComponentCatalog))]
public sealed partial class CatalogJsonContext : JsonSerializerContext;

/// <summary>Lee y escribe catalogo.json (el de dist\biblioteca lo genera build\exportar-biblioteca.py; formato en docs/biblioteca.md).</summary>
public static class CatalogJson
{
    public static string Write(ComponentCatalog catalog) => JsonSerializer.Serialize(catalog, CatalogJsonContext.Default.ComponentCatalog);

    public static ComponentCatalog Read(string json) =>
        JsonSerializer.Deserialize(json, CatalogJsonContext.Default.ComponentCatalog)
        ?? throw new JsonException("catalogo.json vacío.");

    public static ComponentCatalog ReadFile(string path) => Read(File.ReadAllText(path));
}
