using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Editor;

public enum SchematicDrag { None, Symbol, Wire, Vertex }

/// <summary>Estado de edición del esquema sin interfaz, en coordenadas de rejilla: selección, arrastre de símbolo o vértice, cable pendiente y valor en edición. La App traduce píxeles y pinta.</summary>
public sealed class SchematicSession(EditorSession editor)
{
    private const float PinRadius = 0.35f;
    private string? _selectedReference;
    private string? _selectedWire;
    private string? _dragReference;
    private Point2 _grab;
    private int _dragVertex;
    private string? _editingReference;

    public CircuitViews Views => editor.Views;
    public SchematicDrag Drag { get; private set; }
    /// <summary>Desplazamiento en rejilla del símbolo arrastrado; el modelo no se toca hasta soltar, así deshacer es un solo paso.</summary>
    public Point2 DragOffset { get; private set; }
    /// <summary>Extremo libre del cable pendiente o posición del vértice arrastrado.</summary>
    public Point2 Cursor { get; private set; }
    public PinRef? WireFrom { get; private set; }

    // Deshacer, rehacer o abrir otro montaje pueden quitar lo seleccionado: se comprueba en cada uso, nunca se da por existente.
    public string? SelectedReference => _selectedReference is { } r && Views.Schematic.SymbolOf(r) is not null ? r : null;
    public string? SelectedWire => _selectedWire is { } w && Views.Schematic.Wires.Any(x => x.WireId == w) ? w : null;
    public string? EditingReference => _editingReference is { } r && Views.Schematic.SymbolOf(r) is not null ? r : null;

    /// <summary>Símbolo tal como se pinta: el arrastrado va desplazado.</summary>
    public SymbolPlacement Placed(SymbolPlacement s) =>
        Drag == SchematicDrag.Symbol && s.Reference == _dragReference ? s with { Position = new Point2(s.Position.X + DragOffset.X, s.Position.Y + DragOffset.Y) } : s;

    /// <summary>Puntos del cable tal como se pintan: el vértice arrastrado sigue al cursor.</summary>
    public IEnumerable<Point2> Points(WireSegments w) =>
        w.Points.Select((p, i) => Drag == SchematicDrag.Vertex && w.WireId == SelectedWire && i == _dragVertex ? Cursor : p);

    public Point2 PinEnd(PinRef pin) => AutoLayoutSchematic.PinPosition(pin, Views.Circuit, Views.Schematic, Views.Catalog);

    public PinRef? PinAt(Point2 g)
    {
        foreach (var s in Views.Schematic.Symbols)
            foreach (var p in SymbolShapes.Of(Views.Catalog.Get(Views.Circuit.Component(s.Reference).DefinitionId)).Pins)
                if (Near(s.ToWorld(p.End), g)) return new PinRef(s.Reference, p.Name);
        return null;
    }

    public string? SymbolAt(Point2 g)
    {
        foreach (var s in Views.Schematic.Symbols)
        {
            var (min, max) = SymbolShapes.Of(Views.Catalog.Get(Views.Circuit.Component(s.Reference).DefinitionId)).Bounds(s);
            if (g.X >= min.X && g.X <= max.X && g.Y >= min.Y && g.Y <= max.Y) return s.Reference;
        }
        return null;
    }

    /// <summary>Vértice interior del cable seleccionado bajo el cursor, o -1.</summary>
    public int VertexAt(Point2 g)
    {
        var w = Views.Schematic.Wires.FirstOrDefault(w => w.WireId == SelectedWire);
        if (w is null) return -1;
        for (var i = 1; i < w.Points.Count - 1; i++)
            if (Near(w.Points[i], g)) return i;
        return -1;
    }

    public string? WireAt(Point2 g)
    {
        foreach (var w in Views.Schematic.Wires)
            for (var i = 1; i < w.Points.Count; i++)
                if (DistanceToSegment(g, w.Points[i - 1], w.Points[i]) < 0.3f) return w.WireId;
        return null;
    }

    /// <summary>Botón izquierdo pulsado en g: empieza a arrastrar un vértice, un cable desde un pin o un símbolo, o selecciona. Devuelve el aviso para la barra de estado.</summary>
    public string? Press(Point2 g)
    {
        Cursor = g;
        if (VertexAt(g) is var vertex && vertex >= 0)
        {
            _dragVertex = vertex;
            Drag = SchematicDrag.Vertex;
            return null;
        }
        if (PinAt(g) is { } pin)
        {
            WireFrom = pin;
            Drag = SchematicDrag.Wire;
            return $"Cable desde {pin}: suelta sobre otro pin.";
        }
        if (SymbolAt(g) is { } reference)
        {
            (_selectedReference, _selectedWire) = (reference, null);
            var position = Views.Schematic.SymbolOf(reference)!.Position;
            (_dragReference, DragOffset, _grab) = (reference, default, new Point2(g.X - position.X, g.Y - position.Y));
            Drag = SchematicDrag.Symbol;
            return null;
        }
        (_selectedReference, _selectedWire) = (null, WireAt(g));
        Drag = SchematicDrag.None;
        return null;
    }

    /// <summary>Ratón movido con el botón pulsado. Devuelve si hay que repintar.</summary>
    public bool Move(Point2 g)
    {
        switch (Drag)
        {
            case SchematicDrag.Symbol when _dragReference is { } r && Views.Schematic.SymbolOf(r) is { } s:
                DragOffset = new Point2(MathF.Round(g.X - s.Position.X - _grab.X), MathF.Round(g.Y - s.Position.Y - _grab.Y));
                return true;
            case SchematicDrag.Wire:
                Cursor = g;
                return true;
            case SchematicDrag.Vertex:
                Cursor = new Point2(MathF.Round(g.X), MathF.Round(g.Y));
                return true;
            default:
                return false;
        }
    }

    /// <summary>Botón soltado en g: mueve el símbolo o el vértice, o cablea pin a pin. Devuelve el aviso para la barra de estado.</summary>
    public string? Release(Point2 g)
    {
        var drag = Drag;
        var from = WireFrom;
        var reference = _dragReference;
        (Drag, WireFrom, _dragReference) = (SchematicDrag.None, null, null);
        switch (drag)
        {
            case SchematicDrag.Symbol when reference is not null && Views.Schematic.SymbolOf(reference) is { } s && DragOffset != default:
                Views.MoveSymbol(reference, new Point2(s.Position.X + DragOffset.X, s.Position.Y + DragOffset.Y));
                break;
            case SchematicDrag.Vertex when SelectedWire is { } wireId:
                var w = Views.Schematic.Wires.First(x => x.WireId == wireId);
                if (_dragVertex >= w.Points.Count - 1 || w.Points[_dragVertex] == Cursor) return null;
                Views.MoveWireVertex(wireId, _dragVertex, Cursor);
                break;
            case SchematicDrag.Wire when from is { } a && PinAt(g) is { } b && b != a && Views.Schematic.SymbolOf(a.Component) is not null:
                var wire = Views.Connect(a, b);
                editor.ViewsChanged();
                return $"Cable {wire.Id}: {a} → {b} (en el 3D se tiende solo).";
            default:
                return null;
        }
        editor.ViewsChanged();
        return null;
    }

    /// <summary>Clic derecho: selecciona el símbolo o, si no hay, el cable bajo g, sin empezar ningún arrastre.</summary>
    public void Select(Point2 g)
    {
        _selectedReference = SymbolAt(g);
        _selectedWire = _selectedReference is null ? WireAt(g) : null;
    }

    /// <summary>Esc o pérdida de la captura: se suelta el gesto sin tocar el modelo.</summary>
    public void Cancel() => (Drag, WireFrom, _dragReference) = (SchematicDrag.None, null, null);

    /// <summary>R: gira el símbolo seleccionado un cuarto de vuelta. Devuelve si había símbolo.</summary>
    public bool RotateSelected() => Apply(SelectedReference, Views.RotateSymbol);

    /// <summary>V: voltea el símbolo seleccionado.</summary>
    public bool FlipSelected() => Apply(SelectedReference, Views.FlipSymbol);

    /// <summary>Supr: borra el símbolo o el cable seleccionado. Devuelve si había algo que borrar.</summary>
    public bool DeleteSelected()
    {
        if (SelectedReference is { } reference) Views.RemoveComponent(reference);
        else if (SelectedWire is { } wire) Views.Disconnect(wire);
        else return false;
        (_selectedReference, _selectedWire) = (null, null);
        editor.ViewsChanged();
        return true;
    }

    /// <summary>Doble clic en g: abre la edición del valor del símbolo. Devuelve el texto actual, o null si no hay símbolo.</summary>
    public string? BeginEditValue(Point2 g)
    {
        if (SymbolAt(g) is not { } reference) return null;
        _editingReference = reference;
        var c = Views.Circuit.Component(reference);
        return SymbolShapes.ValueText(Views.Catalog.Get(c.DefinitionId), c.Value);
    }

    public void CancelEditValue() => _editingReference = null;

    /// <summary>Intro o pérdida de foco: aplica el texto como valor. Devuelve el aviso para la barra de estado.</summary>
    public string? CommitValue(string text)
    {
        if (EditingReference is not { } reference) { _editingReference = null; return null; }
        _editingReference = null;
        if (SymbolShapes.ParseValue(text) is not { } value) return $"«{text}» no es un valor; se deja el de antes.";
        Views.SetValue(reference, value);
        editor.ViewsChanged();
        return $"{reference} = {SymbolShapes.ValueText(Views.Catalog.Get(Views.Circuit.Component(reference).DefinitionId), value)}.";
    }

    private bool Apply(string? reference, Action<string> edit)
    {
        if (reference is null) return false;
        edit(reference);
        editor.ViewsChanged();
        return true;
    }

    private static bool Near(Point2 a, Point2 b)
    {
        var (dx, dy) = (a.X - b.X, a.Y - b.Y);
        return dx * dx + dy * dy <= PinRadius * PinRadius;
    }

    private static float DistanceToSegment(Point2 p, Point2 a, Point2 b)
    {
        var (abx, aby) = (b.X - a.X, b.Y - a.Y);
        var len2 = abx * abx + aby * aby;
        var t = len2 == 0 ? 0 : Math.Clamp(((p.X - a.X) * abx + (p.Y - a.Y) * aby) / len2, 0, 1);
        var (dx, dy) = (a.X + t * abx - p.X, a.Y + t * aby - p.Y);
        return MathF.Sqrt(dx * dx + dy * dy);
    }
}
