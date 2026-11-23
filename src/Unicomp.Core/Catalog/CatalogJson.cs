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

    public static ComponentCatalog Read(string json)
    {
        var catalog = JsonSerializer.Deserialize(json, CatalogJsonContext.Default.ComponentCatalog)
            ?? throw new JsonException("catalogo.json vacío.");
        Validate(catalog);
        return catalog;
    }

    public static void Validate(ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (catalog.Version is < 1 or > 3 || catalog.Components is null) throw new JsonException("Versión o componentes del catálogo no válidos.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var component in catalog.Components)
        {
            if (component is null || string.IsNullOrWhiteSpace(component.Id) || !ids.Add(component.Id)
                || component.Pins is null || component.Electrical is null || component.Symbol is null)
                throw new JsonException("Definición de componente incompleta o repetida.");
            foreach (var pin in component.Pins)
                if (pin is null || string.IsNullOrWhiteSpace(pin.Name) || !Finite(pin.Position) || !Finite(pin.Direction))
                    throw new JsonException($"Pin no válido en {component.Id}.");
            foreach (var port in component.Ports ?? [])
            {
                if (port is null || string.IsNullOrWhiteSpace(port.Name) || string.IsNullOrWhiteSpace(port.Kind) || !Finite(port.Position)
                    || !Finite(port.Direction) || port.Direction.Length < .001 || !double.IsFinite(port.W) || port.W <= 0
                    || !double.IsFinite(port.H) || port.H <= 0 || !double.IsFinite(port.R) || port.R < 0
                    || port.PlugClearance is { } clearance && (clearance.Count != 2 || clearance.Any(v => !double.IsFinite(v) || v < 0)))
                    throw new JsonException($"Puerto no válido en {component.Id}.");
                if (port.Kind.StartsWith("usb-", StringComparison.Ordinal)
                    && !component.Pins.Any(p => p.Kind == PinKind.Usb && (p.Position - port.Position).Length < .00001f && (p.Direction - port.Direction).Length < .001f))
                    throw new JsonException($"El puerto {component.Id}/{port.Name} no coincide con su pin Usb.");
            }
            foreach (var hole in component.MountingHoles ?? [])
                if (hole is null || !Finite(hole.Position) || !Finite(hole.Direction) || hole.Direction.Length < .001
                    || !double.IsFinite(hole.D) || hole.D <= 0 || !double.IsFinite(hole.PadD) || hole.PadD < hole.D)
                    throw new JsonException($"Fijación no válida en {component.Id}.");
            foreach (var zone in component.Keepouts ?? [])
                if (zone is null || !Finite(zone.Box.Min) || !Finite(zone.Box.Max) || zone.Box.Min.X > zone.Box.Max.X
                    || zone.Box.Min.Y > zone.Box.Max.Y || zone.Box.Min.Z > zone.Box.Max.Z)
                    throw new JsonException($"Zona reservada no válida en {component.Id}.");
            if (component.Source is { } source && !Rodaje.Packages.PackageVersion.TryParse(source.Version, out _))
                throw new JsonException("Versión de origen no válida.");
        }
    }

    private static bool Finite(Geometry.Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    public static ComponentCatalog ReadFile(string path) => Read(File.ReadAllText(path));
}
