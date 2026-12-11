// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Schematic;

/// <summary>
/// Rellena lo que le falte al esquema sin mover lo que ya tiene: coloca los símbolos por flujo de señal (<see cref="SchematicPlacer"/>) y traza los cables por la
/// rejilla de ocupación (<see cref="OccupancyGrid"/>), nunca por dentro de un símbolo. Las redes de masa y alimentación de tres pines o más no llevan cable
/// (cada pin enseña su símbolo, <see cref="SchematicNets"/>); los cables de una misma red comparten tronco; el que saldría muy largo se parte y cada lado
/// acaba en una etiqueta con el nombre de la red; la conexión sin paso limpio queda sin trazar (<see cref="Sync.CircuitViews.PendingConnections"/>).
/// </summary>
public static class AutoLayoutSchematic
{
    public const float ColumnSpacing = 8;
    public const float RowSpacing = 4;
    /// <summary>Unidades libres entre lo que ocupa un símbolo (cuerpo, masas, alimentaciones y etiqueta) y lo del vecino.</summary>
    public const float LabelMargin = 0.5f;
    /// <summary>Cable nuevo, en unidades de rejilla, a partir del cual la conexión se parte en dos etiquetas de red.</summary>
    public const float LongWire = 10;

    /// <summary>reveal: pines sin cable que las cajas compactas deben enseñar (los que pide el paso de la guía).</summary>
    public static void Fill(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog, bool routeWires = true, IEnumerable<PinRef>? reveal = null)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var nets = new SchematicNets(circuit, catalog, reveal);
        // Un modelo nuevo con menos símbolos (de operacional doble a caja) deja atrás los canales que sobran.
        schematic.Symbols.RemoveAll(s => s.Unit > 0 && circuit.Components.FirstOrDefault(c => c.Reference == s.Reference) is { } c && s.Unit >= SymbolShapes.Units(catalog.Get(c.DefinitionId)));
        if (circuit.Components.Any(c => Enumerable.Range(0, SymbolShapes.Units(catalog.Get(c.DefinitionId))).Any(u => schematic.SymbolOf(c.Reference, u) is null)))
            SchematicPlacer.Place(circuit, schematic, nets);
        // La caja compacta apunta qué pines enseña y en qué orden: el siguiente pin cableado se añade al final sin correr las filas ni retrazar lo ya colocado.
        for (var i = 0; i < schematic.Symbols.Count; i++)
            if (schematic.Symbols[i] is { Compact: true } s && string.Join(' ', nets.Shown(s)) is var shown && shown != s.Shown) schematic.Symbols[i] = s with { Shown = shown };

        // Un cable se vuelve a trazar si ya no existe, si su red pasó a dibujarse con símbolos o si alguno de sus extremos se movió; los demás conservan sus vértices.
        schematic.Wires.RemoveAll(s =>
        {
            var w = circuit.Wires.FirstOrDefault(w => w.Id == s.WireId);
            return w is null || nets.IsPort(w) || s.Points[0] != nets.PinPosition(w.A, schematic) || s.Points[^1] != nets.PinPosition(w.B, schematic);
        });
        if (!routeWires) return;
        var missing = circuit.Wires.Where(w => !nets.IsPort(w) && schematic.Wires.All(s => s.WireId != w.Id)).ToList();
        if (missing.Count == 0) return;
        // Por dentro de un cuerpo (sin las puntas de sus patas), de una masa o de una flecha de alimentación no pasa ningún cable; por el extremo de un pin, solo los de su red.
        var blocked = new List<(Point2 Min, Point2 Max)>();
        var labels = new List<(Point2 Min, Point2 Max)>();
        var pins = new List<(Point2 At, int Net)>();
        var corridors = new List<(Point2 At, Point2 Out, int Net)>();
        foreach (var s in schematic.Symbols)
        {
            var shape = nets.Shape(s);
            var (min, max) = shape.Bounds(s);
            var (cx, cy) = ((min.X + max.X) / 2, (min.Y + max.Y) / 2);
            blocked.Add((new Point2(MathF.Min(min.X + 0.25f, cx), MathF.Min(min.Y + 0.25f, cy)), new Point2(MathF.Max(max.X - 0.25f, cx), MathF.Max(max.Y - 0.25f, cy))));
            blocked.AddRange(nets.Ports(s).Select(p => p.Bounds));
            labels.Add(nets.Boxes(s).Label);
            pins.AddRange(shape.Pins.Select(p => (s.ToWorld(p.End), nets.NetOf(new PinRef(s.Reference, p.Name)))));
            if (shape.Pins.Count > 2) corridors.AddRange(shape.Pins.Select(p => (s.ToWorld(p.End), s.Turn(p.Direction), nets.NetOf(new PinRef(s.Reference, p.Name)))));
        }
        var grid = new OccupancyGrid(blocked, labels, schematic.Wires.SelectMany(w => w.Points).Concat(pins.Select(p => p.At)), LabelMargin);
        foreach (var (at, pinNet) in pins) grid.BlockPin(at, pinNet);
        // El pasillo por el que sale cada pin cableado de una caja o un operacional: los cables de otros pines no corren por delante.
        foreach (var (at, d, pinNet) in corridors.Where(c => c.Net != 0)) grid.Reserve(new Point2(at.X + d.X * 0.5f, at.Y + d.Y * 0.5f), new Point2(at.X + d.X * 2, at.Y + d.Y * 2), pinNet);
        var flags = nets.Flags(schematic);
        foreach (var flag in flags) grid.AddLabel(flag.Bounds);
        var flagsOf = flags.GroupBy(f => f.Net).ToDictionary(g => g.Key, g => g.Select(f => f.At).ToList());
        foreach (var w in schematic.Wires)
        {
            var net = nets.NetOf(circuit.Wires.First(c => c.Id == w.WireId).A);
            foreach (var segment in w.Drawn()) grid.AddWire([segment.A, segment.B], net);
        }
        float Distance(Wire w)
        {
            var (a, b) = (nets.PinPosition(w.A, schematic), nets.PinPosition(w.B, schematic));
            return MathF.Abs(a.X - b.X) + MathF.Abs(a.Y - b.Y);
        }
        // De un pin lateral de un símbolo de más de dos patas (caja, operacional) el cable sale de frente; a una pieza de dos patas o a un pin de arriba o abajo llega por donde venga.
        (Point2 At, Point2 Out) Leaving(PinRef pin)
        {
            var (at, direction) = nets.Pin(pin, schematic);
            return (at, direction.Y == 0 && catalog.Get(circuit.Component(pin.Component).DefinitionId).Pins.Count > 2 ? direction : default);
        }
        bool IsMicro(PinRef p) => catalog.Get(circuit.Component(p.Component).DefinitionId).Electrical.Model == ElectricalModel.Microcontroller;
        bool ToMicro(Wire w) => IsMicro(w.A) || IsMicro(w.B);
        var microEnds = new HashSet<Point2>();
        // Primero los cortos: forman el nudo de cada red y los largos se cuelgan de él.
        foreach (var w in missing.OrderBy(Distance))
        {
            var (a, aOut) = Leaving(w.A);
            var (b, bOut) = Leaving(w.B);
            var net = nets.NetOf(w.A);
            // Sin paso limpio (un pin tapado por otro símbolo) no se traza nada: queda como conexión pendiente (ratsnest) y se reintenta en cada edición.
            if (grid.Route(a, b, net, aOut, bOut) is not { } points) continue;
            // Lo que llega al micro va por etiqueta (como el GPIO32 de Proteus) y el micro no arrastra cables por la hoja; salvo en línea recta y tan cerca que
            // las dos etiquetas (tramo, punta y texto cada una) quedarían enfrentadas: ahí el cable entero se lee mejor.
            var facing = points.Count == 2 && MathF.Abs(points[1].X - points[0].X) + MathF.Abs(points[1].Y - points[0].Y) < 2 * (1.5f + SymbolShape.CharWidth * nets.NameOf(net).Length) + 1;
            if ((!ToMicro(w) || facing) && grid.NewLength(points, net) <= LongWire)
            {
                schematic.Wires.Add(new WireSegments(w.Id, points));
                grid.AddWire(points, net);
                continue;
            }
            var name = nets.NameOf(net);
            if (!flagsOf.TryGetValue(net, out var ends)) flagsOf[net] = ends = [];
            var first = Side(points, aOut, IsMicro(w.A));
            var second = Side([.. points.Reverse()], bOut, IsMicro(w.B));
            second.Reverse();
            var joined = first[^1] == second[0];
            schematic.Wires.Add(new WireSegments(w.Id, [.. first, .. second.Skip(joined ? 1 : 0)], joined ? 0 : first.Count));

            // Un lado del cable partido: hasta la etiqueta más cercana de su red si queda a mano; si no, un tramo corto que sale del nudo hacia el otro extremo y estrena etiqueta.
            List<Point2> Side(IReadOnlyList<Point2> direct, Point2 pinOut, bool micro)
            {
                // El pin del micro estrena siempre su etiqueta, y el otro lado no se cuelga de ella: el cable al micro nunca se vuelve a unir entero.
                var near = micro ? null : ends.Where(f => !microEnds.Contains(f)).Select(f => grid.Route(direct[0], f, net, pinOut)).OfType<IReadOnlyList<Point2>>().Where(p => grid.NewLength(p, net) <= LongWire).MinBy(p => grid.NewLength(p, net));
                if (near is not null)
                {
                    grid.AddWire(near, net);
                    return [.. near];
                }
                var cells = OccupancyGrid.Cells(direct);
                var knot = 0;
                while (knot + 1 < cells.Count && grid.Owns(cells[knot + 1], net)) knot++;
                var at = cells[knot];
                var straight = Bends([.. cells.Take(Math.Min(knot + 2, cells.Count - 1) + 1)]);
                // Si sigue recto hacia el otro extremo pisa otra red o un texto, el tramo sale del nudo por otro lado; desde un nudo de cables, mejor de lado (el texto se lee en horizontal).
                var toward = MathF.Sign(direct[^1].X - at.X) is var sx && sx != 0 ? sx : 1;
                Point2[] sideways = [new(toward, 0), new(-toward, 0)], upright = [new(0, -1), new(0, 1)];
                var others = sideways.Concat(upright).Select(d => (Stub: Bends([.. cells.Take(knot + 1), new Point2(at.X + d.X / 2, at.Y + d.Y / 2), new Point2(at.X + d.X, at.Y + d.Y)]), Side: d.Y == 0))
                    .Where(o => !grid.Owns(new Point2(o.Stub[^1].X / 2 + at.X / 2, o.Stub[^1].Y / 2 + at.Y / 2), net)).ToList();
                var onNode = grid.OnWire(at, net) && straight[^1].X == straight[^2].X;
                var options = onNode ? others.Where(o => o.Side).Select(o => o.Stub).Append(straight).Concat(others.Where(o => !o.Side).Select(o => o.Stub)) : others.Select(o => o.Stub).Prepend(straight);
                var stub = options.FirstOrDefault(s => grid.Clear(s, FlagAt(s).Bounds, net)) ?? straight;
                grid.AddWire(stub, net);
                ends.Add(stub[^1]);
                if (micro) microEnds.Add(stub[^1]);
                grid.AddLabel(FlagAt(stub).Bounds);
                return stub;
            }

            NetFlag FlagAt(List<Point2> stub) => new(stub[^1], new Point2(MathF.Sign(stub[^1].X - stub[^2].X), MathF.Sign(stub[^1].Y - stub[^2].Y)), name, nets.IsGround(net), net);
        }

        // Deja de una polilínea a medio paso solo los extremos y los codos.
        static List<Point2> Bends(List<Point2> cells)
        {
            var path = new List<Point2> { cells[0] };
            for (var i = 1; i < cells.Count; i++)
            {
                if (i < cells.Count - 1 && (cells[i - 1].X == cells[i].X) == (cells[i].X == cells[i + 1].X)) continue;
                path.Add(cells[i]);
            }
            return path;
        }
    }

    /// <summary>Vuelve a colocar y trazar todo el esquema desde cero, como si viniera del 3D.</summary>
    public static void Relayout(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog, IEnumerable<PinRef>? reveal = null)
    {
        ArgumentNullException.ThrowIfNull(schematic);
        schematic.Symbols.Clear();
        schematic.Wires.Clear();
        Fill(circuit, schematic, catalog, reveal: reveal);
    }

    /// <summary>Lo que «Ordenar» recoloca: símbolos que pisan (con su etiqueta) a otro anterior y cables que atraviesan un símbolo que se queda.</summary>
    public static (IReadOnlyList<string> Symbols, IReadOnlyList<string> Wires) Overlaps(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        var nets = new SchematicNets(circuit, catalog);
        var kept = new List<SymbolPlacement>();
        var symbols = new List<string>();
        foreach (var s in schematic.Symbols)
        {
            if (kept.Any(k => SchematicPlacer.Clash(nets, s, k))) symbols.Add(s.Reference);
            else kept.Add(s);
        }
        var bodies = kept.Select(k => nets.Shape(k).Bounds(k)).ToList();
        var wires = schematic.Wires.Where(w => bodies.Any(b => Crosses(w, b))).Select(w => w.WireId).ToList();
        // Una etiqueta que pisa otra o en la que se apoya un cable de otra red parece de ese cable: cuenta el cable partido que la lleva.
        var netOf = schematic.Wires.ToDictionary(w => w.WireId, w => circuit.Wires.FirstOrDefault(c => c.Id == w.WireId) is { } c ? nets.NetOf(c.A) : 0);
        var flags = nets.Flags(schematic).Where(f => !f.Ground).ToList();
        for (var i = 0; i < flags.Count; i++)
        {
            var (min, max) = flags[i].Bounds;
            var hit = flags.Where((g, j) => j != i).Any(g => min.X < g.Bounds.Max.X && max.X > g.Bounds.Min.X && min.Y < g.Bounds.Max.Y && max.Y > g.Bounds.Min.Y)
                || schematic.Wires.Any(w => netOf[w.WireId] != flags[i].Net && Crosses(w, (min, max)));
            if (hit && schematic.Wires.FirstOrDefault(w => w.Gap > 0 && w.Gap < w.Points.Count && (w.Points[w.Gap - 1] == flags[i].At || w.Points[w.Gap] == flags[i].At)) is { } owner) wires.Add(owner.WireId);
        }
        return ([.. symbols.Distinct()], [.. wires.Distinct()]);
    }

    /// <summary>Recoloca solo lo solapado: cada símbolo que pisa a otro va al sitio libre más cercano y los cables que atraviesan un símbolo se vuelven a trazar; el resto, vértices incluidos, no se toca. Devuelve cuántos símbolos y cables cambiaron.</summary>
    public static int Arrange(Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        var (symbols, wires) = Overlaps(circuit, schematic, catalog);
        var nets = new SchematicNets(circuit, catalog);
        var kept = new List<SymbolPlacement>();
        var moved = new List<SymbolPlacement>();
        foreach (var s in schematic.Symbols)
        {
            if (kept.Any(k => SchematicPlacer.Clash(nets, s, k))) moved.Add(s);
            else kept.Add(s);
        }
        foreach (var s in moved) schematic.Symbols.Remove(s);
        schematic.Wires.RemoveAll(w => wires.Contains(w.WireId) || circuit.Wires.Any(c => c.Id == w.WireId && (symbols.Contains(c.A.Component) || symbols.Contains(c.B.Component))));
        foreach (var s in moved) schematic.Place(s with { Position = SchematicPlacer.NearestFree(nets, schematic, s) });
        Fill(circuit, schematic, catalog);
        return symbols.Count + wires.Count;
    }

    /// <summary>Caja del símbolo con las masas y alimentaciones de sus pines y su etiqueta, más el margen: lo que no puede pisar a otra ni a un cable.</summary>
    public static (Point2 Min, Point2 Max) Footprint(Circuit.Circuit circuit, ComponentCatalog catalog, SymbolPlacement symbol)
    {
        var (body, label) = new SchematicNets(circuit, catalog).Boxes(symbol);
        return (new Point2(MathF.Min(body.Min.X, label.Min.X) - LabelMargin, MathF.Min(body.Min.Y, label.Min.Y) - LabelMargin), new Point2(MathF.Max(body.Max.X, label.Max.X) + LabelMargin, MathF.Max(body.Max.Y, label.Max.Y) + LabelMargin));
    }

    /// <summary>Algún tramo dibujado del cable entra en la caja (encogida un pelo: el extremo del pin está en su borde y no cuenta).</summary>
    internal static bool Crosses(WireSegments wire, (Point2 Min, Point2 Max) box)
    {
        var r = (Min: new Point2(box.Min.X + 0.01f, box.Min.Y + 0.01f), Max: new Point2(box.Max.X - 0.01f, box.Max.Y - 0.01f));
        foreach (var (a, b) in wire.Drawn())
        {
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

    /// <summary>Extremo del pin según SymbolShapes, girado y volteado como el símbolo de la unidad que lo lleva.</summary>
    public static Point2 PinPosition(PinRef pin, Circuit.Circuit circuit, Schematic schematic, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(schematic);
        ArgumentNullException.ThrowIfNull(catalog);
        return new SchematicNets(circuit, catalog).PinPosition(pin, schematic);
    }
}
