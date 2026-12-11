// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Editor;

public enum SchematicDrag { None, Symbol, Wire, Vertex, Rectangle, Label }

/// <summary>Estado de edición del esquema sin interfaz, en coordenadas de rejilla: selección (una, Ctrl+clic, Ctrl+A o rectángulo), arrastre de símbolo, etiqueta o vértice, cable pendiente, valor en edición y portapapeles. La App traduce píxeles y pinta.</summary>
public sealed class SchematicSession(EditorSession editor)
{
    private const float PinRadius = 0.35f;
    /// <summary>Salto en rejilla de cada pegado sobre el anterior, para que no caiga encima.</summary>
    public const float PasteStep = 2;
    private string? _selectedReference;
    private List<string> _selection = [];
    private string? _selectedWire;
    private PinRef? _selectedPort;
    private string? _dragReference;
    private int _dragUnit;
    private int _selectedUnit;
    private Point2 _grab;
    private int _dragVertex;
    private string? _editingReference;
    private SchematicClipboard? _clipboard;
    private int _pasteCount;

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
    public string? SelectedWire => _selectedWire is { } w && Views.Circuit.Wires.Any(x => x.Id == w) ? w : null;
    /// <summary>Pin cuyo símbolo de masa o alimentación está elegido: Supr lo suelta de su red.</summary>
    public PinRef? SelectedPort => _selectedPort is { } p && SelectedWire is not null && Views.Circuit.Wires.Any(w => w.A == p || w.B == p) ? p : null;
    public string? EditingReference => _editingReference is { } r && Views.Schematic.SymbolOf(r) is not null ? r : null;
    /// <summary>Rectángulo de selección en curso (esquinas mínima y máxima), o null.</summary>
    public (Point2 Min, Point2 Max)? Rectangle => Drag == SchematicDrag.Rectangle ? Box(_grab, Cursor) : null;

    private SchematicNets Shapes => new(Views.Circuit, Views.Catalog);

    /// <summary>Símbolo tal como se pinta: el arrastrado va desplazado y la etiqueta arrastrada sigue al ratón.</summary>
    public SymbolPlacement Placed(SymbolPlacement s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Reference != _dragReference || s.Unit != _dragUnit) return s;
        if (Drag == SchematicDrag.Symbol) return s with { Position = new Point2(s.Position.X + DragOffset.X, s.Position.Y + DragOffset.Y) };
        if (Drag != SchematicDrag.Label) return s;
        var o = s.LabelOffset ?? default;
        return s with { LabelOffset = new Point2(o.X + DragOffset.X, o.Y + DragOffset.Y) };
    }

    /// <summary>El esquema tal como se pinta mientras dura un arrastre (símbolo, etiqueta o vértice); sin arrastre, el del montaje.</summary>
    public Schematic.Schematic Preview() => Drag is SchematicDrag.Symbol or SchematicDrag.Label or SchematicDrag.Vertex
        ? new Schematic.Schematic { Symbols = [.. Views.Schematic.Symbols.Select(Placed)], Wires = [.. Views.Schematic.Wires.Select(w => w with { Points = [.. Points(w)] })] }
        : Views.Schematic;

    /// <summary>Dónde se pintan la referencia y el valor del símbolo: la etiqueta arrastrada sigue al ratón.</summary>
    public Point2 LabelPosition(SymbolPlacement s)
    {
        var placed = Placed(s);
        return Shapes.Shape(placed).LabelAt(placed);
    }

    /// <summary>Símbolo cuya etiqueta (referencia y valor, dos líneas) está bajo g, o null. El cuerpo del símbolo manda si se pisan.</summary>
    public string? LabelAt(Point2 g) => LabelUnder(g)?.Reference;

    private SymbolPlacement? LabelUnder(Point2 g)
    {
        var nets = Shapes;
        foreach (var s in Views.Schematic.Symbols)
        {
            var shape = nets.Shape(s);
            var (reference, value) = nets.Texts(s);
            var (lo, hi) = shape.LabelBox(s, reference, value);
            var (min, max) = shape.Bounds(s);
            var onBody = g.X >= min.X && g.X <= max.X && g.Y >= min.Y && g.Y <= max.Y;
            // Media rejilla de más a cada lado: una referencia corta sigue siendo fácil de agarrar.
            if (!onBody && g.X >= lo.X - 0.25f && g.X <= hi.X + 0.25f && g.Y >= lo.Y && g.Y <= hi.Y + 0.1f) return s;
        }
        return null;
    }

    /// <summary>Puntos del cable tal como se pintan: el vértice arrastrado sigue al cursor.</summary>
    public IEnumerable<Point2> Points(WireSegments w) =>
        w.Points.Select((p, i) => Drag == SchematicDrag.Vertex && w.WireId == SelectedWire && i == _dragVertex ? Cursor : p);

    public Point2 PinEnd(PinRef pin) => AutoLayoutSchematic.PinPosition(pin, Views.Circuit, Views.Schematic, Views.Catalog);

    public PinRef? PinAt(Point2 g)
    {
        var nets = Shapes;
        foreach (var s in Views.Schematic.Symbols)
            foreach (var p in nets.Shape(s).Pins)
                if (Near(s.ToWorld(p.End), g)) return new PinRef(s.Reference, p.Name);
        return null;
    }

    public string? SymbolAt(Point2 g) => UnitAt(g)?.Reference;

    private SymbolPlacement? UnitAt(Point2 g)
    {
        var nets = Shapes;
        foreach (var s in Views.Schematic.Symbols)
        {
            var (min, max) = nets.Shape(s).Bounds(s);
            if (g.X >= min.X && g.X <= max.X && g.Y >= min.Y && g.Y <= max.Y) return s;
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

    /// <summary>Cable bajo g: uno dibujado o, sobre un símbolo de masa o alimentación, uno de los de ese pin (el que tiñe su red; Supr actúa sobre el pin, <see cref="SelectedPort"/>).</summary>
    public string? WireAt(Point2 g) => DrawnWireAt(g) ?? (PortAt(g) is { } pin ? Views.Circuit.Wires.FirstOrDefault(w => w.A == pin || w.B == pin)?.Id : null);

    private string? DrawnWireAt(Point2 g)
    {
        foreach (var w in Views.Schematic.Wires)
            foreach (var s in w.Drawn())
                if (DistanceToSegment(g, s.A, s.B) < 0.3f) return w.WireId;
        return null;
    }

    /// <summary>Pin cuyo símbolo de masa o alimentación está bajo g.</summary>
    private PinRef? PortAt(Point2 g)
    {
        var nets = Shapes;
        foreach (var port in Views.Schematic.Symbols.SelectMany(nets.Ports))
            if (g.X >= port.Bounds.Min.X - 0.2f && g.X <= port.Bounds.Max.X + 0.2f && g.Y >= port.Bounds.Min.Y - 0.2f && g.Y <= port.Bounds.Max.Y + 0.2f) return port.Pin;
        return null;
    }

    /// <summary>Pin bajo g para la punta del multímetro: el propio pin, un extremo del cable o el pin del símbolo de masa o alimentación.</summary>
    public PinRef? ProbeAt(Point2 g) => PinAt(g) ?? (DrawnWireAt(g) is { } id ? Views.Circuit.Wires.First(w => w.Id == id).A : PortAt(g));

    /// <summary>Botón izquierdo pulsado en g: con extend (Ctrl) añade o quita el símbolo de la selección; si no, empieza a arrastrar un vértice, un cable desde un pin, un símbolo o un rectángulo de selección. Devuelve el aviso para la barra de estado.</summary>
    public string? Press(Point2 g, bool extend = false)
    {
        Cursor = g;
        if (editor.Mode == EditorMode.Measure)
        {
            // Multímetro: cada clic en un pin o cable del esquema pone una punta, como en el 3D.
            Drag = SchematicDrag.None;
            if (ProbeAt(g) is not { } probe) return "Multímetro: pulsa un pin o un cable.";
            editor.Probe(Unicomp.Core.Nets.Terminal.Of(probe));
            editor.Touch();
            return $"Punta en {probe}.";
        }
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
        if (LabelUnder(g) is { } labeled)
        {
            Select(labeled.Reference);
            (_dragReference, _dragUnit, _selectedUnit, DragOffset, _grab) = (labeled.Reference, labeled.Unit, labeled.Unit, default, g);
            Drag = SchematicDrag.Label;
            return "Arrastra la etiqueta a donde quieras (Capas › Etiquetas la oculta).";
        }
        if (UnitAt(g) is { } symbol)
        {
            Select(symbol.Reference);
            (_dragReference, _dragUnit, _selectedUnit, DragOffset, _grab) = (symbol.Reference, symbol.Unit, symbol.Unit, default, new Point2(g.X - symbol.Position.X, g.Y - symbol.Position.Y));
            Drag = SchematicDrag.Symbol;
            return null;
        }
        Select(null);
        SetWire(WireAt(g), DrawnWireAt(g) is null ? PortAt(g) : null);
        _grab = g;
        Drag = _selectedWire is null ? SchematicDrag.Rectangle : SchematicDrag.None;
        return SelectedPort is { } port ? $"Conexión de {port} a su red: Supr la quita y deja unidos los demás pines." : null;
    }

    /// <summary>Ratón movido con el botón pulsado. Devuelve si hay que repintar.</summary>
    public bool Move(Point2 g)
    {
        switch (Drag)
        {
            case SchematicDrag.Symbol when _dragReference is { } r && Views.Schematic.SymbolOf(r, _dragUnit) is { } s:
                DragOffset = new Point2(MathF.Round(g.X - s.Position.X - _grab.X), MathF.Round(g.Y - s.Position.Y - _grab.Y));
                return true;
            case SchematicDrag.Label:
                DragOffset = new Point2(MathF.Round(g.X - _grab.X), MathF.Round(g.Y - _grab.Y));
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
            case SchematicDrag.Symbol when reference is not null && Views.Schematic.SymbolOf(reference, _dragUnit) is { } s && DragOffset != default:
                Views.MoveSymbol(reference, new Point2(s.Position.X + DragOffset.X, s.Position.Y + DragOffset.Y), _dragUnit);
                break;
            case SchematicDrag.Label when reference is not null && Views.Schematic.SymbolOf(reference, _dragUnit) is { } s && DragOffset != default:
                var o = s.LabelOffset ?? default;
                var moved = new Point2(o.X + DragOffset.X, o.Y + DragOffset.Y);
                Views.MoveLabel(reference, moved == default ? null : moved, _dragUnit);
                break;
            case SchematicDrag.Vertex when SelectedWire is { } wireId:
                var w = Views.Schematic.Wires.First(x => x.WireId == wireId);
                if (_dragVertex >= w.Points.Count - 1 || w.Points[_dragVertex] == Cursor) return null;
                Views.MoveWireVertex(wireId, _dragVertex, Cursor);
                break;
            case SchematicDrag.Wire when from is { } a && PinAt(g) is { } b && b != a && Views.Schematic.SymbolOf(a.Component) is not null:
                var wire = Views.Connect(a, b, fromSchematic: true);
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
        var under = UnitAt(g);
        _selectedUnit = under?.Unit ?? 0;
        Select(under?.Reference);
        SetWire(_selectedReference is null ? WireAt(g) : null, _selectedReference is null && DrawnWireAt(g) is null ? PortAt(g) : null);
    }

    /// <summary>Ctrl+clic: el símbolo bajo g entra en la selección o sale de ella.</summary>
    public void ToggleSelect(Point2 g)
    {
        if (SymbolAt(g) is not { } reference) return;
        if (!_selection.Remove(reference)) _selection.Add(reference);
        _selectedReference = _selection.Count > 0 ? _selection[^1] : null;
        SetWire(null);
    }

    /// <summary>Ctrl+A: todos los símbolos.</summary>
    public void SelectAll()
    {
        _selection = Views.Schematic.Symbols.Select(s => s.Reference).Distinct().ToList();
        _selectedReference = _selection.Count > 0 ? _selection[^1] : null;
        SetWire(null);
    }

    /// <summary>Los símbolos cuya caja cae entera dentro del rectángulo de esquinas a y b.</summary>
    public void SelectRectangle(Point2 a, Point2 b)
    {
        var (min, max) = Box(a, b);
        // Las redes del esquema una vez por selección, no una por símbolo (con 1500 piezas era cuadrático: modo caos, semilla 102).
        var nets = Shapes;
        _selection = Views.Schematic.Symbols.Where(s =>
        {
            var (lo, hi) = nets.Shape(s).Bounds(s);
            return lo.X >= min.X && hi.X <= max.X && lo.Y >= min.Y && hi.Y <= max.Y;
        }).Select(s => s.Reference).Distinct().ToList();
        _selectedReference = _selection.Count > 0 ? _selection[^1] : null;
        SetWire(null);
    }

    private void Select(string? reference)
    {
        editor.ClearConnectionSelection();
        _selectedReference = reference;
        _selection = reference is null ? [] : [reference];
    }

    // El cable elegido tiñe su red también en el 3D: ese cambio no pasa por Views, así que se avisa al editor.
    private void SetWire(string? wireId, PinRef? port = null)
    {
        editor.ClearConnectionSelection();
        if (wireId == _selectedWire && port == _selectedPort) return;
        _selectedPort = port;
        _selectedWire = wireId;
        editor.Touch();
    }

    /// <summary>Selecciona un símbolo por su referencia (inspector, «Ver en esquema»); null o uno que no está en el esquema deselecciona.</summary>
    public void SelectReference(string? reference)
    {
        Select(reference is { } r && Views.Schematic.SymbolOf(r) is not null ? r : null);
        SetWire(null);
    }

    /// <summary>Elige un cable lógico por su id («Ir» de un comentario a un cable sin tendido en el 3D); uno que no existe deselecciona.</summary>
    public void SelectWire(string? wireId)
    {
        Select((string?)null);
        SetWire(wireId is { } id && Views.Circuit.Wires.Any(w => w.Id == id) ? id : null);
    }

    /// <summary>Esc o pérdida de la captura: se suelta el gesto sin tocar el modelo.</summary>
    public void Cancel() => (Drag, WireFrom, _dragReference) = (SchematicDrag.None, null, null);

    /// <summary>Al sustituir el montaje (Nuevo, Abrir, Recuperar): nada seleccionado ni en edición y ningún gesto a medias, aunque el montaje nuevo repita las referencias.</summary>
    internal void Reset()
    {
        Cancel();
        Select(null);
        (_selectedWire, _selectedPort, _editingReference, DragOffset, Cursor) = (null, null, null, default, default);
    }

    private int SelectedUnit => SelectedReference is { } r && Views.Schematic.SymbolOf(r, _selectedUnit) is not null ? _selectedUnit : 0;

    /// <summary>R: gira el símbolo seleccionado (el canal pulsado de un operacional) un cuarto de vuelta. Devuelve si había símbolo.</summary>
    public bool RotateSelected() => Apply(SelectedReference, r => Views.RotateSymbol(r, SelectedUnit));

    /// <summary>V: voltea el símbolo seleccionado.</summary>
    public bool FlipSelected() => Apply(SelectedReference, r => Views.FlipSymbol(r, SelectedUnit));

    /// <summary>Alterna la caja del módulo seleccionado entre todos sus pines y solo los cableados. Devuelve si lo que queda es la caja compacta; null si lo seleccionado no es una caja.</summary>
    public bool? ToggleAllPins()
    {
        if (SelectedReference is not { } r || !SymbolShapes.CanCompact(Views.Catalog.Get(Views.Circuit.Component(r).DefinitionId))) return null;
        var compact = !Views.Schematic.SymbolOf(r)!.Compact;
        Views.SetCompact(r, compact);
        editor.ViewsChanged();
        return compact;
    }

    /// <summary>Recoloca y vuelve a trazar todo el esquema por flujo de señal (un paso de deshacer).</summary>
    public void Relayout()
    {
        Views.RelayoutSchematic();
        editor.ViewsChanged();
    }

    /// <summary>Ctrl+L: recoloca solo lo que se pisa, sin tocar los vértices de los demás cables. Devuelve cuántos símbolos y cables cambiaron.</summary>
    public int Arrange()
    {
        var count = Views.ArrangeSchematic();
        if (count > 0) editor.ViewsChanged();
        return count;
    }

    /// <summary>Flechas: mueve la selección en rejilla (un paso de deshacer). Devuelve si había símbolos seleccionados.</summary>
    public bool Nudge(int dx, int dy)
    {
        var selection = Selection;
        if (selection.Count == 0) return false;
        Views.Group(selection.Count == 1 ? $"mover {selection[0]}" : $"mover {selection.Count} símbolos", () =>
        {
            foreach (var s in Views.Schematic.Symbols.Where(s => selection.Contains(s.Reference)).ToList())
                Views.MoveSymbol(s.Reference, new Point2(s.Position.X + dx, s.Position.Y + dy), s.Unit);
        });
        editor.ViewsChanged();
        return true;
    }

    /// <summary>Ctrl+C: la selección (piezas, símbolos y los cables entre ellas) al portapapeles de la sesión. Devuelve si había algo.</summary>
    public bool Copy()
    {
        var selection = Selection;
        if (selection.Count == 0) return false;
        _clipboard = SchematicClipboard.From(Views, selection);
        _pasteCount = 0;
        return true;
    }

    /// <summary>Ctrl+X: copia y borra la selección.</summary>
    public bool Cut() => Copy() && DeleteSelected();

    /// <summary>Ctrl+V: pega lo copiado con referencias nuevas (pegar dos veces crea R3 y R4), cada vez un salto más abajo y a la derecha, y lo deja seleccionado. Devuelve las referencias nuevas (vacío sin portapapeles).</summary>
    public IReadOnlyList<string> Paste(string? label = null)
    {
        if (_clipboard is null || _clipboard.Items.Count == 0) return [];
        _pasteCount++;
        var pasted = Views.Paste(_clipboard, new Point2(PasteStep * _pasteCount, PasteStep * _pasteCount), label);
        _selection = [.. pasted];
        _selectedReference = pasted[^1];
        SetWire(null);
        editor.ViewsChanged();
        return pasted;
    }

    /// <summary>Ctrl+D: copia y pega la selección en un paso.</summary>
    public IReadOnlyList<string> Duplicate()
    {
        if (!Copy()) return [];
        var selection = Selection;
        return Paste(selection.Count == 1 ? $"duplicar {selection[0]}" : $"duplicar {selection.Count} piezas");
    }

    /// <summary>Supr: borra toda la selección (un paso de deshacer) o el cable seleccionado. Devuelve si había algo que borrar.</summary>
    public bool DeleteSelected()
    {
        var selection = Selection;
        if (selection.Count > 0) Views.RemoveComponents(selection, fromSchematic: true);
        else if (SelectedPort is { } port) Views.DetachPin(port);
        else if (SelectedWire is { } wire) Views.Disconnect(wire, fromSchematic: true);
        else return false;
        Select(null);
        SetWire(null);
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
        return editor.Notice ?? $"{reference} = {SymbolShapes.ValueText(def, value)}{(def.Id == before ? "" : $" (ahora {def.Name})")}.";
    }

    private bool Apply(string? reference, Action<string> edit)
    {
        if (reference is null) return false;
        edit(reference);
        editor.ViewsChanged();
        return true;
    }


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
