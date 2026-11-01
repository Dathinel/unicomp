using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Catalog;

/// <summary>El catalogo.json de dist\biblioteca que genera build\exportar-biblioteca.py (formato en docs/biblioteca.md).</summary>
public sealed record LibraryCatalog([property: JsonPropertyName("componentes")] IReadOnlyList<LibraryComponent> Components)
{
    public static LibraryCatalog Read(string path) =>
        JsonSerializer.Deserialize(File.ReadAllBytes(path), LibraryJsonContext.Default.LibraryCatalog)
        ?? throw new JsonException("catalogo.json vacío.");

    /// <summary>Definiciones para el Circuit: pines y caja del catálogo, huella inferida de los pines que apuntan hacia abajo.</summary>
    // shortcut: valor eléctrico, límites y símbolo quedan vacíos hasta que el exportador los emita (siguiente paso del CLAUDE.md).
    public ComponentCatalog ToComponentCatalog() => new(1, Components.Select(c => c.ToDefinition()).ToList());
}

/// <summary><see cref="File"/> es la ruta del GLB relativa a la carpeta del catálogo; medidas y mínimo en mm y marco de Blender.</summary>
public sealed record LibraryComponent(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("nombre")] string Name,
    [property: JsonPropertyName("categoria")] string Category,
    [property: JsonPropertyName("archivo")] string File,
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("pines")] IReadOnlyList<LibraryPin>? Pins = null,
    [property: JsonPropertyName("medidas_mm")] IReadOnlyList<float>? SizeMm = null,
    [property: JsonPropertyName("min_mm")] IReadOnlyList<float>? MinMm = null)
{
    public ComponentDefinition ToDefinition()
    {
        var pins = (Pins ?? []).Where(p => !p.Internal).Select(p => new PinDefinition(p.Name, Kind(p.Kind), V(p.Position), V(p.Direction),
            p.Alias is null ? null : [p.Alias])).ToList();
        Aabb? bounds = null;
        if (SizeMm is { Count: 3 } s && MinMm is { Count: 3 } m)
        {
            // Blender (x, y, z) -> glTF (x, z, -y).
            bounds = new Aabb(new Vector3(m[0], m[2], -(m[1] + s[1])) * 0.001f, new Vector3(m[0] + s[0], m[2] + s[2], -m[1]) * 0.001f);
        }
        return new ComponentDefinition(Id, Name, Category, Prefix(), pins, new ElectricalSpec(ElectricalModel.None),
            new SymbolDefinition(SymbolKind.Module, pins.Select(p => p.Name).ToList()), Footprint(pins), bounds);
    }

    /// <summary>Patas y pines macho que apuntan hacia abajo se clavan en la protoboard: columnas por x y filas por z (el canal cuenta dos pasos).</summary>
    private static Footprint? Footprint(List<PinDefinition> pins)
    {
        var legs = pins.Where(p => p.Kind is PinKind.Leg or PinKind.Male && p.Direction.Y < -0.9f).ToList();
        if (legs.Count == 0) return null;
        var first = legs[0];
        var fps = new List<FootprintPin>();
        foreach (var p in legs)
        {
            int col = (int)MathF.Round((p.Position.X - first.Position.X) / Breadboard.Pitch);
            int dz = (int)MathF.Round((first.Position.Z - p.Position.Z) / Breadboard.Pitch);
            int row = Math.Abs(dz) <= 4 ? dz : Math.Sign(dz) * (Math.Abs(dz) - 2);
            fps.Add(new FootprintPin(p.Name, col, row));
        }
        return new Footprint(Breadboard.Pitch, fps);
    }

    private string Prefix() =>
        Id.StartsWith("Resistencia", StringComparison.Ordinal) ? "R"
        : Id.StartsWith("LED", StringComparison.Ordinal) ? "LED"
        : Id.StartsWith("Condensador", StringComparison.Ordinal) ? "C"
        : Id.StartsWith("Protoboard", StringComparison.Ordinal) ? "PB"
        : Category switch { "micros" => "U", "sensores" => "S", "actuadores" => "M", "drivers" => "D", "alimentacion" => "V", "modulos" => "MOD", _ => "X" };

    private static PinKind Kind(string? kind) => kind switch
    {
        "pata" => PinKind.Leg, "macho" => PinKind.Male, "hembra" => PinKind.Female, "borne" => PinKind.Terminal,
        "jst" => PinKind.Jst, "cable" => PinKind.Wire, _ => PinKind.Pad,
    };

    private static Vector3 V(IReadOnlyList<float>? v) => v is { Count: 3 } ? new(v[0], v[1], v[2]) : Vector3.Zero;
}

public sealed record LibraryPin(
    [property: JsonPropertyName("nombre")] string Name,
    [property: JsonPropertyName("tipo")] string? Kind,
    [property: JsonPropertyName("pos")] IReadOnlyList<float>? Position,
    [property: JsonPropertyName("dir")] IReadOnlyList<float>? Direction,
    [property: JsonPropertyName("alias")] string? Alias = null,
    [property: JsonPropertyName("interno")] bool Internal = false);

[JsonSerializable(typeof(LibraryCatalog))]
internal sealed partial class LibraryJsonContext : JsonSerializerContext;
