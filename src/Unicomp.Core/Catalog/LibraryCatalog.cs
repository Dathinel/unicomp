using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Catalog;

/// <summary>El catalogo.json de dist\biblioteca que genera build\exportar-biblioteca.py (formato en docs/biblioteca.md).</summary>
public sealed record LibraryCatalog([property: JsonPropertyName("componentes")] IReadOnlyList<LibraryComponent> Components)
{
    public static LibraryCatalog Read(string path) =>
        JsonSerializer.Deserialize(File.ReadAllBytes(path), LibraryJsonContext.Default.LibraryCatalog)
        ?? throw new JsonException("catalogo.json vacío.");
}

/// <summary><see cref="File"/> es la ruta del GLB relativa a la carpeta del catálogo.</summary>
public sealed record LibraryComponent(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("nombre")] string Name,
    [property: JsonPropertyName("categoria")] string Category,
    [property: JsonPropertyName("archivo")] string File,
    [property: JsonPropertyName("bytes")] long Bytes);

[JsonSerializable(typeof(LibraryCatalog))]
internal sealed partial class LibraryJsonContext : JsonSerializerContext;
