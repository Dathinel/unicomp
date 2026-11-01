using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Editor;

public enum SchematicDrag { None, Symbol, Wire, Vertex, Rectangle }

/// <summary>Estado de edición del esquema sin interfaz, en coordenadas de rejilla: selección (una, Ctrl+clic, Ctrl+A o rectángulo), arrastre de símbolo o vértice, cable pendiente y valor en edición. La App traduce píxeles y pinta.</summary>
public sealed class SchematicSession(EditorSession editor)
{
    private const float PinRadius = 0.35f;
    private string? _selectedReference;
    private List<string> _selection = [];
    private string? _selectedWire;
    private string? _dragReference;
    private Point2 _grab;
    private int _dragVertex;
    private string? _editingReference;

    public CircuitViews Views => editor.Views;
    public SchematicDrag Drag { get; private set; }
    /// <summary>Desplazamiento en rejilla del símbolo arrastrado; el modelo no se toca hasta soltar, así deshacer es un solo paso.</summary>
    public Point2 DragOffset { get; private set; }
    /// <summary>Extremo libre del cable pendiente, posición del vértice arrastrado o esquina móvil del rectángulo.</summary>
    public Point2 Cursor { get; private set; }
    public PinRef? WireFrom { get; private set; }

    // Deshacer, rehacer o abrir otro montaje pueden quitar lo seleccionado: se comprueba en cada uso, nunca se da por existente.
    public string? SelectedReference => _selectedReference is { } r && Views.Schematic.SymbolOf(r) is not null ? r : null;
    /// <summary>Todos los símbolos seleccionados; SelectedReference es el principal (el último elegido).</summary>
    public IReadOnlyList<string> Selection => _selection.Where(r => Views.Schematic.SymbolOf(r) is not null).ToList();
    public string? SelectedWire => _selectedWire is { } w && Views.Schematic.Wires.Any(x => x.WireId == w) ? w : null;
    public string? EditingReference => _editingReference is { } r && Views.Schematic.SymbolOf(r) is not null ? r : null;
    /// <summary>Rectángulo de selección en curso (esquinas mínima y máxima), o null.</summary>
    public (Point2 Min, Point2 Max)? Rectangle => Drag == SchematicDrag.Rectangle ? Box(_grab, Cursor) : null;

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
            var (min, max) = Bounds(s);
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

    /// <summary>Botón izquierdo pulsado en g: con extend (Ctrl) añade o quita el símbolo de la selección; si no, empieza a arrastrar un vértice, un cable desde un pin, un símbolo o un rectángulo de selección. Devuelve el aviso para la barra de estado.</summary>
    public string? Press(Point2 g, bool extend = false)
    {
        Cursor = g;
        if (extend)
        {
            ToggleSelect(g);
            Drag = SchematicDrag.None;
            return null;
        }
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
            Select(reference);
            var position = Views.Schematic.SymbolOf(reference)!.Position;
            (_dragReference, DragOffset, _grab) = (reference, default, new Point2(g.X - position.X, g.Y - position.Y));
            Drag = SchematicDrag.Symbol;
            return null;
        }
        Select(null);
        _selectedWire = WireAt(g);
        _grab = g;
        Drag = _selectedWire is null ? SchematicDrag.Rectangle : SchematicDrag.None;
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
            case SchematicDrag.Rectangle:
                Cursor = g;
                return true;
            case SchematicDrag.Vertex:
                Cursor = new Point2(MathF.Round(g.X), MathF.Round(g.Y));
                return true;
            default:
                return false;
        }
    }

    /// <summary>Botón soltado en g: mueve el símbolo o el vértice, cablea pin a pin o cierra el rectángulo de selección. Devuelve el aviso para la barra de estado.</summary>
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
            case SchematicDrag.Rectangle when MathF.Abs(g.X - _grab.X) + MathF.Abs(g.Y - _grab.Y) > 0.5f:
                SelectRectangle(_grab, g);
                return _selection.Count == 0 ? null : $"{_selection.Count} seleccionados.";
            default:
                return null;
        }
        editor.ViewsChanged();
        return null;
    }

    /// <summary>Clic derecho: selecciona el símbolo o, si no hay, el cable bajo g, sin empezar ningún arrastre.</summary>
    public void Select(Point2 g)
    {
        Select(SymbolAt(g));
        _selectedWire = _selectedReference is null ? WireAt(g) : null;
    }

    /// <summary>Ctrl+clic: el símbolo bajo g entra en la selección o sale de ella.</summary>
    public void ToggleSelect(Point2 g)
    {
        if (SymbolAt(g) is not { } reference) return;
        if (!_selection.Remove(reference)) _selection.Add(reference);
        _selectedReference = _selection.Count > 0 ? _selection[^1] : null;
        _selectedWire = null;
    }

    /// <summary>Ctrl+A: todos los símbolos.</summary>
    public void SelectAll()
    {
        _selection = Views.Schematic.Symbols.Select(s => s.Reference).ToList();
        _selectedReference = _selection.Count > 0 ? _selection[^1] : null;
        _selectedWire = null;
    }

    /// <summary>Los símbolos cuya caja cae entera dentro del rectángulo de esquinas a y b.</summary>
    public void SelectRectangle(Point2 a, Point2 b)
    {
        var (min, max) = Box(a, b);
        _selection = Views.Schematic.Symbols.Where(s =>
        {
            var (lo, hi) = Bounds(s);
            return lo.X >= min.X && hi.X <= max.X && lo.Y >= min.Y && hi.Y <= max.Y;
        }).Select(s => s.Reference).ToList();
        _selectedReference = _selection.Count > 0 ? _selection[^1] : null;
        _selectedWire = null;
    }

    private void Select(string? reference)
    {
        _selectedReference = reference;
        _selection = reference is null ? [] : [reference];
    }

    /// <summary>Selecciona un símbolo por su referencia (inspector, «Ver en esquema»); null o uno que no está en el esquema deselecciona.</summary>
    public void SelectReference(string? reference)
    {
        Select(reference is { } r && Views.Schematic.SymbolOf(r) is not null ? r : null);
        _selectedWire = null;
    }

    /// <summary>Esc o pérdida de la captura: se suelta el gesto sin tocar el modelo.</summary>
    public void Cancel() => (Drag, WireFrom, _dragReference) = (SchematicDrag.None, null, null);

    /// <summary>Al sustituir el montaje (Nuevo, Abrir, Recuperar): nada seleccionado ni en edición y ningún gesto a medias, aunque el montaje nuevo repita las referencias.</summary>
    internal void Reset()
    {
        Cancel();
        Select(null);
        (_selectedWire, _editingReference, DragOffset, Cursor) = (null, null, default, default);
    }

    /// <summary>R: gira el símbolo seleccionado un cuarto de vuelta. Devuelve si había símbolo.</summary>
    public bool RotateSelected() => Apply(SelectedReference, Views.RotateSymbol);

    /// <summary>V: voltea el símbolo seleccionado.</summary>
    public bool FlipSelected() => Apply(SelectedReference, Views.FlipSymbol);

    /// <summary>Ctrl+L: recoloca solo lo que se pisa, sin tocar los vértices de los demás cables. Devuelve cuántos símbolos y cables cambiaron.</summary>
    public int Arrange()
    {
        var count = Views.ArrangeSchematic();
        if (count > 0) editor.ViewsChanged();
        return count;
    }

    /// <summary>Supr: borra toda la selección (un paso de deshacer) o el cable seleccionado. Devuelve si había algo que borrar.</summary>
    public bool DeleteSelected()
    {
        var selection = Selection;
        if (selection.Count > 0) Views.RemoveComponents(selection);
        else if (SelectedWire is { } wire) Views.Disconnect(wire);
        else return false;
        Select(null);
        _selectedWire = null;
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
        var before = Views.Circuit.Component(reference).DefinitionId;
        if (!Views.SetValue(reference, value))
        {
            editor.ViewsChanged();
            return editor.Notice;
        }
        editor.ViewsChanged();
        var def = Views.Catalog.Get(Views.Circuit.Component(reference).DefinitionId);
        return $"{reference} = {SymbolShapes.ValueText(def, value)}{(def.Id == before ? "" : $" (ahora {def.Name})")}.";
    }

    private bool Apply(string? reference, Action<string> edit)
    {
        if (reference is null) return false;
        edit(reference);
        editor.ViewsChanged();
        return true;
    }

    private (Point2 Min, Point2 Max) Bounds(SymbolPlacement s) => SymbolShapes.Of(Views.Catalog.Get(Views.Circuit.Component(s.Reference).DefinitionId)).Bounds(s);

    private static (Point2 Min, Point2 Max) Box(Point2 a, Point2 b) =>
        (new Point2(MathF.Min(a.X, b.X), MathF.Min(a.Y, b.Y)), new Point2(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y)));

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
