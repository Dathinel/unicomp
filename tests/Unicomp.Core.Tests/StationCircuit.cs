using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Tests;

/// <summary>La estación meteorológica de Sensores (netlist de simulacion\proteus\ESPERADO.md): 28 piezas y 17 redes, con las redes en estrella desde su primer pin como las deja CircuitViews al venir del 3D.</summary>
internal static class StationCircuit
{
    private static readonly Vector3 Down = new(0, -1, 0);

    private static readonly string[][] Nets =
    [
        ["U3.VIN", "U1.8", "CD1.1"],
        ["U3.3V3", "NTC1.1", "RT2.1", "RL2.1", "RM1.1", "RAO.1", "RV1.1", "RPU.1", "RLED.1", "U2.8", "U2.6", "HALL.VCC"],
        ["U3.GND", "RT1.2", "RT3.2", "RD2.2", "RD4.2", "CF1.2", "CF2.2", "CD1.2", "RL1.2", "RM2.2", "RV1.3", "U1.4", "U2.4", "U2.5", "HALL.GND"],
        ["NTC1.2", "RT1.1", "U1.3"],
        ["RT2.2", "RT3.1", "RT4.1", "U1.2"],
        ["U1.1", "RT4.2", "RD1.1"],
        ["RD1.2", "RD2.1", "CF1.1", "U3.G32"],
        ["RL2.2", "LDR1.1"],
        ["LDR1.2", "RL1.1", "U1.5"],
        ["U1.7", "U1.6", "RD3.1"],
        ["RD3.2", "RD4.1", "CF2.1", "U3.G33"],
        ["RM1.2", "RM2.1", "U3.G35"],
        ["HALL.OUT", "R150.1"],
        ["R150.2", "RAO.2", "U2.2", "U3.G34"],
        ["RV1.2", "U2.3", "RH1.1"],
        ["U2.1", "RPU.2", "LED2.K", "RH1.2", "U3.G27"],
        ["RLED.2", "LED2.A"],
    ];

    public static ComponentCatalog Catalog()
    {
        var exported = StudentTestSupport.ExportedCatalog();
        var r = exported.Get("Resistencia_1k");
        ComponentDefinition Two(string id, string prefix, ElectricalModel model, SymbolKind kind) => r with { Id = id, Name = id, ReferencePrefix = prefix, Electrical = new(model, model == ElectricalModel.Capacitor ? 1e-7 : 10_000), Symbol = new(kind) };
        var hall = new ComponentDefinition("Hall_49E", "Hall 49E", "sensores", "HALL",
            [new("GND", PinKind.Leg, default, Down, Role: PinRole.Ground), new("OUT", PinKind.Leg, default, Down, Role: PinRole.Output), new("VCC", PinKind.Leg, default, Down, Role: PinRole.PowerIn)],
            new(ElectricalModel.Module), new(SymbolKind.Module));
        return exported with
        {
            Components =
            [
                .. exported.Components,
                Two("Ceramico_100n", "C", ElectricalModel.Capacitor, SymbolKind.Capacitor),
                Two("NTC_10k", "NTC", ElectricalModel.Resistor, SymbolKind.Thermistor),
                Two("LDR", "LDR", ElectricalModel.Resistor, SymbolKind.Ldr),
                hall,
            ],
        };
    }

    public static Circuit.Circuit Build()
    {
        var circuit = new Circuit.Circuit { Name = "Estación meteorológica" };
        void Add(string reference, string id, double? value = null) => circuit.Components.Add(new ComponentInstance(reference, id, value));
        Add("U1", "LM358");
        Add("NTC1", "NTC_10k", 12_540);
        foreach (var (name, ohms) in new (string, double)[]
        {
            ("RT1", 5600), ("RT2", 30_000), ("RT3", 20_000), ("RT4", 8200), ("RD1", 10_000), ("RD2", 20_000), ("RD3", 10_000), ("RD4", 20_000),
            ("RL1", 4700), ("RL2", 910), ("RM1", 10_000), ("RM2", 10_000), ("R150", 150), ("RAO", 1000), ("RH1", 1e6), ("RPU", 10_000), ("RLED", 1000),
        }) Add(name, "Resistencia_1k", ohms);
        foreach (var c in new[] { "CF1", "CF2", "CD1" }) Add(c, "Ceramico_100n");
        Add("LDR1", "LDR", 15_000);
        Add("U2", "LM358");
        Add("HALL", "Hall_49E");
        Add("RV1", "Potenciometro_B10K", 100_000);
        Add("LED2", "LED_5mm_Rojo");
        Add("U3", "ESP32_DevKit_30P");
        foreach (var net in Nets)
            for (var i = 1; i < net.Length; i++) circuit.Connect(Pin(net[0]), Pin(net[i]));
        return circuit;
    }

    private static PinRef Pin(string text)
    {
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        return new PinRef(text[..dot], text[(dot + 1)..]);
    }
}

/// <summary>Cifras de legibilidad del esquema sobre la retícula de medio paso: largo de cable (lo compartido por una misma red cuenta una vez) y puntos donde se tocan cables de redes distintas (un cruce es un punto; un solape, todos los suyos).</summary>
internal static class SchematicMetrics
{
    public static (int Crossings, float Length) Wires(Circuit.Circuit circuit, Schematic.Schematic schematic)
    {
        var netOf = new Dictionary<string, int>();
        var nets = circuit.Nets();
        foreach (var w in circuit.Wires) netOf[w.Id] = nets.First(n => n.Pins.Contains(w.A)).Id;
        var edges = new HashSet<(int Net, int X, int Y, bool Horizontal)>();
        var points = new Dictionary<(int X, int Y), HashSet<int>>();
        foreach (var w in schematic.Wires)
        {
            var net = netOf[w.WireId];
            foreach (var (a, b) in w.Drawn())
            {
                var (ax, ay, bx, by) = ((int)MathF.Round(a.X * 2), (int)MathF.Round(a.Y * 2), (int)MathF.Round(b.X * 2), (int)MathF.Round(b.Y * 2));
                var n = Math.Max(Math.Abs(bx - ax), Math.Abs(by - ay));
                for (var k = 0; k <= n; k++)
                {
                    var (x, y) = n == 0 ? (ax, ay) : (ax + (bx - ax) * k / n, ay + (by - ay) * k / n);
                    if (!points.TryGetValue((x, y), out var set)) points[(x, y)] = set = [];
                    set.Add(net);
                    if (k < n) edges.Add((net, Math.Min(x, ax + (bx - ax) * (k + 1) / n), Math.Min(y, ay + (by - ay) * (k + 1) / n), ay == by));
                }
            }
        }
        return (points.Values.Count(s => s.Count > 1), edges.Count / 2f);
    }
}
