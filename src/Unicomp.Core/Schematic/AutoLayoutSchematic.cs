using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>Fuente a la izquierda, GND abajo, señal de izquierda a derecha por niveles de red; dentro de cada nivel, ordenados por el baricentro de sus vecinos y en la primera fila libre (ningún símbolo con su etiqueta pisa a otro ni a un cable); cables por la rejilla de ocupación (<see cref="OccupancyGrid"/>), nunca por dentro de un símbolo; la conexión sin paso limpio queda sin trazar (<see cref="Sync.CircuitViews.PendingConnections"/>).</summary>
public static class AutoLayoutSchematic
{
    public const float ColumnSpacing = 6;
    public const float RowSpacing = 4;
    /// <summary>Unidades libres alrededor de la caja del símbolo: ahí van la referencia y el valor.</summary>
    public const float LabelMargin = 1;

    public static void Fill(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog, bool routeWires = true)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        if (circuit.Components.Any(c => schematic.SymbolOf(c.Reference) is null)) PlaceMissingSymbols(circuit, schematic, catalog);

        // Un cable se vuelve a trazar si ya no existe o si alguno de sus símbolos se movió; los demás conservan sus vértices.
        schematic.Wires.RemoveAll(s =>
        {
            var w = circuit.Wires.FirstOrDefault(w => w.Id == s.WireId);
            return w is null || s.Points[0] != PinPosition(w.A, circuit, schematic, catalog) || s.Points[^1] != PinPosition(w.B, circuit, schematic, catalog);
        });
        if (!routeWires) return;
        var missing = circuit.Wires.Where(w => schematic.Wires.All(s => s.WireId != w.Id)).ToList();
        if (missing.Count == 0) return;
        var grid = new OccupancyGrid(schematic.Symbols.Select(s => { var shape = Shape(s, circuit, catalog); return (shape.Bounds(s), s.LabelAt(shape.LabelAnchor)); }).ToList(), schematic.Wires.SelectMany(w => w.Points), LabelMargin);
        foreach (var w in schematic.Wires) grid.AddWire(w.Points);
        foreach (var w in missing)
        {
            var a = PinPosition(w.A, circuit, schematic, catalog);
            var b = PinPosition(w.B, circuit, schematic, catalog);
            // Sin paso limpio (un pin tapado por otro símbolo) no se traza nada: queda como conexión pendiente (ratsnest) y se reintenta en cada edición.
            if (grid.Route(a, b) is not { } points) continue;
            schematic.Wires.Add(new WireSegments(w.Id, points));
            grid.AddWire(points);
        }
    }

    private static void PlaceMissingSymbols(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        var adjacent = Adjacent(circuit, catalog);
        var levels = Levels(circuit, catalog, adjacent);
        var pending = circuit.Components.Where(c => schematic.SymbolOf(c.Reference) is null).GroupBy(c => levels[c.Reference]).OrderBy(g => g.Key);
        foreach (var group in pending)
        {
            // Baricentro: media de la Y de los vecinos ya colocados (niveles anteriores); sin vecinos, al final en su orden.
            float Barycenter(string reference)
            {
                var ys = adjacent[reference].Select(n => schematic.SymbolOf(n)?.Position.Y).OfType<float>().ToList();
                return ys.Count == 0 ? float.MaxValue : ys.Average();
            }
            foreach (var c in group.OrderBy(c => Barycenter(c.Reference)))
            {
                var shape = SymbolShapes.Of(catalog.Get(c.DefinitionId));
                for (var row = 0; ; row++)
                {
                    var symbol = new SymbolPlacement(c.Reference, new Point2(group.Key * ColumnSpacing, row * RowSpacing));
                    if (!IsFree(Footprint(shape, symbol), circuit, schematic, catalog)) continue;
                    schematic.Place(symbol);
                    break;
                }
            }
        }
    }

    /// <summary>Lo que «Ordenar» recoloca: símbolos que pisan (con su etiqueta) a otro anterior y cables que atraviesan un símbolo que se queda.</summary>
    public static (IReadOnlyList<string> Symbols, IReadOnlyList<string> Wires) Overlaps(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var kept = new List<((Point2 Min, Point2 Max) Footprint, (Point2 Min, Point2 Max) Bounds)>();
        var symbols = new List<string>();
        foreach (var s in schematic.Symbols)
        {
            var bounds = Shape(s, circuit, catalog).Bounds(s);
            var footprint = Expand(bounds, LabelMargin);
            if (kept.Any(k => Overlap(k.Footprint, footprint))) symbols.Add(s.Reference);
            else kept.Add((footprint, bounds));
        }
        var wires = schematic.Wires.Where(w => kept.Any(k => Crosses(w, k.Bounds))).Select(w => w.WireId).ToList();
        return (symbols, wires);
    }

    /// <summary>Recoloca solo lo solapado: cada símbolo que pisa a otro va al sitio libre más cercano y los cables que atraviesan un símbolo se vuelven a trazar; el resto, vértices incluidos, no se toca. Devuelve cuántos símbolos y cables cambiaron.</summary>
    public static int Arrange(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        var (symbols, wires) = Overlaps(circuit, schematic, catalog);
        var moved = symbols.Select(r => schematic.SymbolOf(r)!).ToList();
        foreach (var r in symbols) schematic.Remove(r);
        schematic.Wires.RemoveAll(w => wires.Contains(w.WireId) || circuit.Wires.Any(c => c.Id == w.WireId && (symbols.Contains(c.A.Component) || symbols.Contains(c.B.Component))));
        foreach (var s in moved) schematic.Place(s with { Position = NearestFree(s, circuit, schematic, catalog) });
        Fill(circuit, schematic, catalog);
        return symbols.Count + wires.Count;
    }

    /// <summary>Sitio libre más cercano (en espiral por distancia Manhattan) para el símbolo, que no está en el esquema.</summary>
    private static Point2 NearestFree(SymbolPlacement s, Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        var shape = Shape(s, circuit, catalog);
        for (var d = 0; ; d++)
            for (var dx = -d; dx <= d; dx++)
                foreach (var dy in new[] { d - Math.Abs(dx), Math.Abs(dx) - d })
                {
                    var p = new Point2(s.Position.X + dx, s.Position.Y + dy);
                    if (IsFree(Footprint(shape, s with { Position = p }), circuit, schematic, catalog)) return p;
                }
    }

    /// <summary>Caja del símbolo más el margen de la etiqueta: lo que no puede pisar a otra ni a un cable.</summary>
    public static (Point2 Min, Point2 Max) Footprint(SymbolShape shape, SymbolPlacement symbol)
    {
        ArgumentNullException.ThrowIfNull(shape);
        return Expand(shape.Bounds(symbol), LabelMargin);
    }

    private static bool IsFree((Point2 Min, Point2 Max) footprint, Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog) =>
        !schematic.Symbols.Any(o => Overlap(Footprint(Shape(o, circuit, catalog), o), footprint)) && !schematic.Wires.Any(w => Crosses(w, footprint));

    private static SymbolShape Shape(SymbolPlacement s, Circuit.Circuit circuit, ComponentCatalog catalog) => SymbolShapes.Of(catalog.Get(circuit.Component(s.Reference).DefinitionId));

    private static (Point2 Min, Point2 Max) Expand((Point2 Min, Point2 Max) r, float by) => (new Point2(r.Min.X - by, r.Min.Y - by), new Point2(r.Max.X + by, r.Max.Y + by));

    // Tocarse por el borde no es pisarse: así dos columnas a ColumnSpacing con módulos anchos caben.
    private static bool Overlap((Point2 Min, Point2 Max) a, (Point2 Min, Point2 Max) b) => a.Min.X < b.Max.X && a.Max.X > b.Min.X && a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y;

    /// <summary>Algún tramo del cable entra en la caja (encogida un pelo: el extremo del pin está en su borde y no cuenta).</summary>
    private static bool Crosses(WireSegments wire, (Point2 Min, Point2 Max) box)
    {
        var r = Expand(box, -0.01f);
        for (var i = 1; i < wire.Points.Count; i++)
        {
            var (a, b) = (wire.Points[i - 1], wire.Points[i]);
            var (dx, dy) = (b.X - a.X, b.Y - a.Y);
            float t0 = 0, t1 = 1;
            if (Clip(-dx, a.X - r.Min.X, ref t0, ref t1) && Clip(dx, r.Max.X - a.X, ref t0, ref t1) && Clip(-dy, a.Y - r.Min.Y, ref t0, ref t1) && Clip(dy, r.Max.Y - a.Y, ref t0, ref t1)) return true;
        }
        return false;
    }

    // Liang-Barsky: recorta el parámetro del segmento por un lado de la caja; false si queda vacío.
    private static bool Clip(float p, float q, ref float t0, ref float t1)
    {
        if (p == 0) return q >= 0;
        var t = q / p;
        if (p < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
        else { if (t < t0) return false; if (t < t1) t1 = t; }
        return true;
    }

    /// <summary>Vecinos de cada componente por redes que no sean GND.</summary>
    private static Dictionary<string, HashSet<string>> Adjacent(Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var adjacent = circuit.Components.ToDictionary(c => c.Reference, _ => new HashSet<string>());
        foreach (var net in circuit.Nets())
        {
            if (net.Pins.Any(p => IsGround(p, circuit, catalog))) continue;
            foreach (var a in net.Pins)
                foreach (var b in net.Pins)
                    if (a.Component != b.Component) adjacent[a.Component].Add(b.Component);
        }
        return adjacent;
    }

    /// <summary>Nivel de cada componente: fuentes en 0, el resto a la distancia en redes desde ellas (sin pasar por GND).</summary>
    private static Dictionary<string, int> Levels(Circuit.Circuit circuit, ComponentCatalog catalog, Dictionary<string, HashSet<string>> adjacent)
    {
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
            foreach (var n in adjacent[r])
                if (levels.TryAdd(n, levels[r] + 1)) queue.Enqueue(n);
        }
        var next = levels.Count == 0 ? 0 : levels.Values.Max() + 1;
        foreach (var c in circuit.Components) levels.TryAdd(c.Reference, next);
        return levels;
    }

    private static bool IsGround(PinRef p, Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        var def = catalog.Get(circuit.Component(p.Component).DefinitionId);
        return p.Pin.StartsWith("GND", StringComparison.OrdinalIgnoreCase) || def.Pins.Any(d => d.Name == p.Pin && d.Role == PinRole.Ground);
    }

    /// <summary>Extremo del pin según SymbolShapes, girado y volteado como el símbolo.</summary>
    public static Point2 PinPosition(PinRef pin, Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var def = catalog.Get(circuit.Component(pin.Component).DefinitionId);
        var symbol = schematic.SymbolOf(pin.Component) ?? throw new InvalidOperationException($"{pin.Component} no está en el esquema.");
        if (def.Pins.All(p => p.Name != pin.Pin)) throw new KeyNotFoundException($"{pin} no existe.");
        // Un tercer pin de un símbolo de dos terminales (potenciómetro) cae en el extremo derecho.
        var local = SymbolShapes.Of(def).Pins.FirstOrDefault(p => p.Name == pin.Pin)?.End ?? new Point2(1, 0);
        return symbol.ToWorld(local);
    }
}
