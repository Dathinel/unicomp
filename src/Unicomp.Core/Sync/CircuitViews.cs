using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Sync;

/// <summary>Mantiene Layout3D y Schematic coherentes con el Circuit (D-001): editar en cualquier vista actualiza el Circuit y la otra vista solo rellena lo que le falta.</summary>
public sealed class CircuitViews(ComponentCatalog catalog, Assembly assembly)
{
    public ComponentCatalog Catalog { get; } = catalog;
    public Assembly Assembly { get; private set; } = assembly;
    public Circuit.Circuit Circuit => Assembly.Circuit;
    public Layout3D.Layout3D Layout => Assembly.Layout3D;
    public Schematic.Schematic Schematic => Assembly.Schematic;
    public EditHistory History { get; } = new();
    /// <summary>Sube con cada edición, deshacer o rehacer que pueda cambiar el Circuit: quien lo analice sabe si reconstruir.</summary>
    public int ElectricalVersion { get; private set; }
    /// <summary>Sube con los cambios solo de presentación (mover, girar o voltear símbolos, vértices de cable).</summary>
    public int VisualVersion { get; private set; }

    public CircuitViews(ComponentCatalog catalog) : this(catalog, new Assembly()) { }

    public string AddComponent(string definitionId, Point2? schematicPosition = null, Hole? anchor3D = null, double? value = null, float rotation3D = 0)
    {
        var def = Catalog.Get(definitionId);
        var reference = "";
        Edit(anchor3D is not null, () =>
        {
            reference = Circuit.NewReference(def.ReferencePrefix);
            Circuit.Components.Add(new ComponentInstance(reference, definitionId, value));
            if (schematicPosition is { } p) Schematic.Place(new SymbolPlacement(reference, p));
            if (anchor3D is { } h) Plug(reference, h, rotation3D);
        });
        return reference;
    }

    public void RemoveComponent(string reference) => Edit(false, () =>
    {
        Circuit.Remove(reference);
        Layout.Remove(reference);
        Schematic.Remove(reference);
    });

    /// <summary>Desde el esquema: cable lógico pin a pin; el 3D tiende uno recto.</summary>
    public Wire Connect(PinRef a, PinRef b, string? color = null)
    {
        Wire? wire = null;
        Edit(false, () => wire = Circuit.Connect(a, b, color));
        return wire!;
    }

    /// <summary>Desde el esquema: quita el cable lógico y su cable 3D; si la protoboard sigue uniendo los pines, el cable vuelve.</summary>
    public void Disconnect(string circuitWireId) => Edit(false, () =>
    {
        Circuit.Wires.RemoveAll(w => w.Id == circuitWireId);
        Layout.Wires.RemoveAll(w => w.CircuitWireId == circuitWireId);
    });

    /// <summary>Abre o cierra un interruptor o pulsador.</summary>
    public void SetClosed(string reference, bool closed) => Edit(false, () =>
    {
        int i = Circuit.Components.FindIndex(c => c.Reference == reference);
        if (i >= 0) Circuit.Components[i] = Circuit.Components[i] with { Closed = closed };
    });

    public void MoveSymbol(string reference, Point2 position) => Edit(false, visual: true, apply: () => Schematic.Place(Symbol(reference) with { Position = position }));

    public void RotateSymbol(string reference) => Edit(false, visual: true, apply: () => Schematic.Place(Symbol(reference) with { Rotation = (Symbol(reference).Rotation + 1) % 4 }));

    public void FlipSymbol(string reference) => Edit(false, visual: true, apply: () => Schematic.Place(Symbol(reference) with { Mirrored = !Symbol(reference).Mirrored }));

    /// <summary>Mueve un vértice interior de un cable del esquema; los extremos los fijan los pines.</summary>
    public void MoveWireVertex(string wireId, int index, Point2 position) => Edit(false, visual: true, apply: () =>
    {
        var i = Schematic.Wires.FindIndex(w => w.WireId == wireId);
        if (i < 0 || index <= 0 || index >= Schematic.Wires[i].Points.Count - 1) throw new ArgumentOutOfRangeException(nameof(index), $"El cable {wireId} no tiene vértice interior {index}.");
        var points = Schematic.Wires[i].Points.ToList();
        points[index] = position;
        Schematic.Wires[i] = Schematic.Wires[i] with { Points = points };
    });

    /// <summary>Valor propio de la instancia (ohmios, faradios, voltios…); null vuelve al del catálogo.</summary>
    public void SetValue(string reference, double? value) => Edit(false, () =>
    {
        var i = Circuit.Components.FindIndex(c => c.Reference == reference);
        if (i < 0) throw new KeyNotFoundException($"No existe {reference}.");
        Circuit.Components[i] = Circuit.Components[i] with { Value = value };
    });

    private SymbolPlacement Symbol(string reference) => Schematic.SymbolOf(reference) ?? throw new KeyNotFoundException($"{reference} no está en el esquema.");

    /// <summary>Desde el 3D: clava el primer pin del componente en un hueco; las uniones por la protoboard pasan al Circuit.</summary>
    public void Place3D(string reference, Hole anchor, float rotationDegrees = 0) => Edit(true, () => Plug(reference, anchor, rotationDegrees));

    /// <summary>Desde el 3D: cable físico entre huecos o pines; el Circuit recibe los cables lógicos que haga falta.</summary>
    public void Connect3D(Terminal a, Terminal b, string? color = null) => Edit(true, () => Layout.AddWire(a, b, color));

    public void Disconnect3D(string layoutWireId) => Edit(true, () => Layout.Wires.RemoveAll(w => w.Id == layoutWireId));

    public void Undo() => History.Undo();
    public void Redo() => History.Redo();

    public IReadOnlyList<Net> Nets() => Circuit.Nets();

    private void Plug(string reference, Hole anchor, float rotationDegrees)
    {
        var board = new Breadboard(Layout.Board ?? throw new InvalidOperationException("El montaje no tiene protoboard."));
        var def = Catalog.Get(Circuit.Component(reference).DefinitionId);
        var old = Layout.PlacementOf(reference) is { } p ? Layout3D.AutoPlace3D.PinHoles(board, p, def).ToList() : [];
        Layout.Place(Layout3D.AutoPlace3D.PlacementAt(board, def, reference, anchor, rotationDegrees));
        // Los cables que llegaban a la columna de un pin siguen al pin a su columna nueva.
        var moved = Layout3D.AutoPlace3D.PinHoles(board, Layout.PlacementOf(reference)!, def).ToDictionary(x => x.Pin, x => x.Hole);
        Terminal Follow(Terminal t)
        {
            if (t.Hole is not { } h) return t;
            var pin = old.FirstOrDefault(o => o.Hole.Column == h.Column && board.NetOf(o.Hole) == board.NetOf(h)).Pin;
            if (pin is null || !moved.TryGetValue(pin, out var target)) return t;
            var dest = new Hole(h.Row, target.Column);
            return board.IsValid(dest) && board.NetOf(dest) == board.NetOf(target) ? Terminal.Of(dest) : Terminal.Of(new PinRef(reference, pin));
        }
        for (var i = 0; i < Layout.Wires.Count; i++)
            Layout.Wires[i] = Layout.Wires[i] with { A = Follow(Layout.Wires[i].A), B = Follow(Layout.Wires[i].B) };
    }

    /// <summary>Cada edición es un salto entre dos instantáneas de montaje.json: deshacer y rehacer son exactos.</summary>
    private void Edit(bool from3D, Action apply, bool visual = false)
    {
        var before = AssemblyJson.Write(Assembly);
        apply();
        Reconcile(from3D);
        var after = AssemblyJson.Write(Assembly);
        History.Execute(() => { Assembly = AssemblyJson.Read(after); Bump(visual); }, () => { Assembly = AssemblyJson.Read(before); Bump(visual); });
    }

    private void Bump(bool visual)
    {
        if (visual) VisualVersion++;
        else ElectricalVersion++;
    }

    /// <summary>Desde el 3D manda lo físico: cables lógicos sin unión física se quitan. Desde el esquema manda el Circuit: el 3D realiza lo que falte. Al final las dos vistas rellenan.</summary>
    private void Reconcile(bool from3D)
    {
        if (from3D)
        {
            var physical = Layout3D.AutoPlace3D.Nets(Circuit, Layout, Catalog);
            Circuit.Wires.RemoveAll(w => !physical.Connected(w.A, w.B));
        }
        Layout3D.AutoPlace3D.Fill(Circuit, Layout, Catalog);
        foreach (var net in Layout3D.AutoPlace3D.Nets(Circuit, Layout, Catalog).Build())
            for (var i = 1; i < net.Pins.Count; i++)
                if (!Circuit.Connected(net.Pins[0], net.Pins[i])) Circuit.Connect(net.Pins[0], net.Pins[i]);
        AutoLayoutSchematic.Fill(Circuit, Schematic, Catalog);
    }
}
