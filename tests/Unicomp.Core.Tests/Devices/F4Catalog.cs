using Unicomp.Core.Catalog;
using Unicomp.Core.Tests.Cosim;

namespace Unicomp.Core.Tests.Devices;

/// <summary>
/// El catálogo de las pruebas más las piezas de los dispositivos de F4 (extracto de la biblioteca en <c>Datos\catalogo-f4.json</c>)
/// y un DS18B20 en TO-92, que aún no está en la biblioteca 3D: la forma del BC547 con los pines GND, DQ y VDD.
/// </summary>
internal static class F4Catalog
{
    private static readonly Lazy<ComponentCatalog> s_catalog = new(() =>
    {
        var extra = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        var to92 = extra.Get("Transistor_BC547");
        string[] names = ["GND", "DQ", "VDD"];
        var ds18b20 = to92 with
        {
            Id = "DS18B20",
            Name = "DS18B20",
            ReferencePrefix = "U",
            Pins = [.. to92.Pins.Select((p, i) => p with { Name = names[i], Aliases = null, Role = i == 0 ? PinRole.Ground : i == 2 ? PinRole.PowerIn : PinRole.Bidirectional })],
            Electrical = new ElectricalSpec(ElectricalModel.Module, MaxVoltage: 5.5, MaxCurrent: 0.0015),
            Symbol = new SymbolDefinition(SymbolKind.Module),
        };
        var ids = extra.Components.Select(c => c.Id).ToHashSet();
        return EstacionMeteoTests.Catalog with { Components = [.. EstacionMeteoTests.Catalog.Components.Where(c => !ids.Contains(c.Id)), .. extra.Components, ds18b20] };
    });

    public static ComponentCatalog Catalog => s_catalog.Value;
}
