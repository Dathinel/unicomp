using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Fuente a la izquierda, GND abajo, señal de izquierda a derecha por niveles de red; cables ortogonales en L.</summary>
public static class AutoLayoutSchematic
{
    public const float ColumnSpacing = 6;
    public const float RowSpacing = 4;

    public static void Fill(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var levels = Levels(circuit, catalog);
        var rowsUsed = new Dictionary<int, int>();
        foreach (var s in schematic.Symbols)
        {
            var level = (int)MathF.Round(s.Position.X / ColumnSpacing);
            rowsUsed[level] = Math.Max(rowsUsed.GetValueOrDefault(level), (int)MathF.Round(s.Position.Y / RowSpacing) + 1);
        }
        foreach (var c in circuit.Components)
        {
            if (schematic.SymbolOf(c.Reference) is not null) continue;
            var level = levels.GetValueOrDefault(c.Reference);
            var row = rowsUsed.GetValueOrDefault(level);
            rowsUsed[level] = row + 1;
            schematic.Place(new SymbolPlacement(c.Reference, new Point2(level * ColumnSpacing, row * RowSpacing)));
        }

        // Un cable se vuelve a trazar si ya no existe o si alguno de sus símbolos se movió.
        schematic.Wires.RemoveAll(s =>
        {
            var w = circuit.Wires.FirstOrDefault(w => w.Id == s.WireId);
            return w is null || s.Points[0] != PinPosition(w.A, circuit, schematic, catalog) || s.Points[^1] != PinPosition(w.B, circuit, schematic, catalog);
        });
        foreach (var w in circuit.Wires)
        {
            if (schematic.Wires.Any(s => s.WireId == w.Id)) continue;
            var a = PinPosition(w.A, circuit, schematic, catalog);
            var b = PinPosition(w.B, circuit, schematic, catalog);
            schematic.Wires.Add(new WireSegments(w.Id, [a, new Point2(b.X, a.Y), b]));
        }
    }

    /// <summary>Nivel de cada componente: fuentes en 0, el resto a la distancia en redes desde ellas (sin pasar por GND).</summary>
    private static Dictionary<string, int> Levels(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var nets = circuit.Nets();
        var gndNets = nets.Where(n => n.Pins.Any(p => IsGround(p, circuit, catalog))).Select(n => n.Id).ToHashSet();
        var levels = new Dictionary<string, int>();
        var queue = new Queue<string>();
        foreach (var c in circuit.Components.Where(c => catalog.Get(c.DefinitionId).Symbol.Kind == SymbolKind.Source))
        {
            levels[c.Reference] = 0;
            queue.Enqueue(c.Reference);
        }
        while (queue.Count > 0)
        {
            var r = queue.Dequeue();
            foreach (var n in nets.Where(n => !gndNets.Contains(n.Id) && n.Pins.Any(p => p.Component == r)))
                foreach (var p in n.Pins)
                    if (levels.TryAdd(p.Component, levels[r] + 1)) queue.Enqueue(p.Component);
        }
        var next = levels.Count == 0 ? 0 : levels.Values.Max() + 1;
        foreach (var c in circuit.Components) levels.TryAdd(c.Reference, next);
        return levels;
    }

    private static bool IsGround(PinRef p, Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var def = catalog.Get(circuit.Component(p.Component).DefinitionId);
        return p.Pin.StartsWith("GND", StringComparison.OrdinalIgnoreCase) || (def.Symbol.Kind == SymbolKind.Source && def.Pins[^1].Name == p.Pin);
    }

    /// <summary>Dos terminales: izquierda y derecha; fuente: arriba (+) y abajo (−); ic/module: mitad a la izquierda, mitad a la derecha.</summary>
    public static Point2 PinPosition(PinRef pin, Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var def = catalog.Get(circuit.Component(pin.Component).DefinitionId);
        var origin = schematic.SymbolOf(pin.Component)?.Position ?? throw new InvalidOperationException($"{pin.Component} no está en el esquema.");
        var index = def.Pins.ToList().FindIndex(p => p.Name == pin.Pin);
        if (index < 0) throw new KeyNotFoundException($"{pin} no existe.");
        if (def.Symbol.Kind == SymbolKind.Source) return new Point2(origin.X, origin.Y + (index == 0 ? 1 : -1));
        if (def.Pins.Count <= 2) return new Point2(origin.X + (index == 0 ? -1 : 1), origin.Y);
        var half = (def.Pins.Count + 1) / 2;
        return index < half ? new Point2(origin.X - 2, origin.Y + index) : new Point2(origin.X + 2, origin.Y + index - half);
    }
}
