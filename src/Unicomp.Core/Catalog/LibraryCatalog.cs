using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Catalog;

/// <summary>El catalogo.json de dist\biblioteca que genera build\exportar-biblioteca.py (formato en docs/biblioteca.md).</summary>
public sealed record LibraryCatalog([property: JsonPropertyName("componentes")] IReadOnlyList<LibraryComponent> Components)
{
    public static LibraryCatalog Read(string path) =>
        JsonSerializer.Deserialize(File.ReadAllBytes(path), LibraryJsonContext.Default.LibraryCatalog)
        ?? throw new JsonException("catalogo.json vacío.");

    /// <summary>Puente hasta que el exportador emita valor, límites y huella: símbolo y prefijo inferidos del id y la categoría, sin huella ni modelo eléctrico.</summary>
    public ComponentCatalog ToComponentCatalog() => new(1, Components.Select(c => c.ToDefinition()).ToList());
}

/// <summary><see cref="File"/> es la ruta del GLB relativa a la carpeta del catálogo.</summary>
public sealed record LibraryComponent(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("nombre")] string Name,
    [property: JsonPropertyName("categoria")] string Category,
    [property: JsonPropertyName("archivo")] string File,
    [property: JsonPropertyName("bytes")] long Bytes,
    [property: JsonPropertyName("pines")] IReadOnlyList<LibraryPin>? Pins = null)
{
    public ComponentDefinition ToDefinition()
    {
        var pins = (Pins ?? []).Where(p => !p.Internal).Select(p => new PinDefinition(p.Name, p.ToKind(), V(p.Position), V(p.Direction), p.Alias is null ? null : [p.Alias])).ToList();
        var kind = SymbolKindOf(pins.Count);
        var prefix = kind switch
        {
            SymbolKind.Resistor => "R", SymbolKind.Capacitor => "C", SymbolKind.Led => "LED", SymbolKind.Diode => "D",
            SymbolKind.Switch => "SW", SymbolKind.Source => "V", SymbolKind.Ic => "U", _ => "M",
        };
        return new ComponentDefinition(Id, Name, Category, prefix, pins, new ElectricalSpec(ElectricalModel.None, ValueOf(Id, kind)), new SymbolDefinition(kind));
    }

    private SymbolKind SymbolKindOf(int pinCount)
    {
        bool Starts(string s) => Id.StartsWith(s, StringComparison.OrdinalIgnoreCase);
        if (Starts("Resistencia")) return SymbolKind.Resistor;
        if (Starts("Ceramico") || Starts("Condensador") || Starts("Electrolitico")) return SymbolKind.Capacitor;
        if (Starts("LED_")) return SymbolKind.Led;
        if (Starts("Diodo")) return SymbolKind.Diode;
        if (Starts("Pulsador") || Starts("Interruptor")) return SymbolKind.Switch;
        if (Starts("Fuente") || Starts("Porta_18650") || Starts("Bateria")) return SymbolKind.Source;
        if (pinCount > 2 && (Pins ?? []).All(p => p.Name.All(char.IsAsciiDigit))) return SymbolKind.Ic;
        return SymbolKind.Module;
    }

    /// <summary>Valor del sufijo del id según el símbolo: resistencia 330, 4k7, 1M; condensador 100nF, 470uF; fuente 12V. 0 si no lo trae.</summary>
    internal static double ValueOf(string id, SymbolKind kind)
    {
        var unit = kind switch { SymbolKind.Capacitor => 'F', SymbolKind.Source => 'V', SymbolKind.Resistor => ' ', _ => '?' };
        if (unit == '?') return 0;
        var token = id.Split('_').FirstOrDefault(t => t.Length > 0 && char.IsAsciiDigit(t[0]) && (unit == ' ' ? t.All(c => char.IsAsciiDigit(c) || c is 'k' or 'M') : t[^1] == unit)) ?? "";
        token = token.TrimEnd(unit);
        var mult = 1.0;
        var text = token;
        foreach (var (letter, factor) in new[] { ('M', 1e6), ('k', 1e3), ('m', 1e-3), ('u', 1e-6), ('n', 1e-9), ('p', 1e-12) })
        {
            var at = token.IndexOf(letter, StringComparison.Ordinal);
            if (at < 0) continue;
            mult = factor;
            text = token[..at] + (at + 1 < token.Length ? "." + token[(at + 1)..] : "");
            break;
        }
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v * mult : 0;
    }

    private static Vector3 V(IReadOnlyList<float>? xyz) => xyz is { Count: 3 } ? new Vector3(xyz[0], xyz[1], xyz[2]) : Vector3.Zero;
}

public sealed record LibraryPin(
    [property: JsonPropertyName("nombre")] string Name,
    [property: JsonPropertyName("tipo")] string Type,
    [property: JsonPropertyName("pos")] IReadOnlyList<float>? Position,
    [property: JsonPropertyName("dir")] IReadOnlyList<float>? Direction,
    [property: JsonPropertyName("alias")] string? Alias = null,
    [property: JsonPropertyName("interno")] bool Internal = false)
{
    public PinKind ToKind() => Type switch
    {
        "macho" => PinKind.Male, "hembra" => PinKind.Female, "pata" => PinKind.Leg, "jst" => PinKind.Jst, "cable" => PinKind.Wire,
        "borne" or "borne_din" => PinKind.Terminal, _ => PinKind.Pad,
    };
}

[JsonSerializable(typeof(LibraryCatalog))]
internal sealed partial class LibraryJsonContext : JsonSerializerContext;
