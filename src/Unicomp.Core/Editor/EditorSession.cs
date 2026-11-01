using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Editor;

public enum EditorMode { Select, Place, Wire }

/// <summary>Pieza a pintar: el componente y su transformación, y si está seleccionada o es el fantasma de colocar.</summary>
public sealed record SceneInstance(string Reference, string DefinitionId, Vec3 Position, float RotationDegrees, bool Selected, bool Ghost);

public sealed record SceneWire(string Id, WireRoute Route, string Color);

public sealed record PinLabel(string Text, Vec3 Position);

/// <summary>Estado del editor 3D sin interfaz: modo, fantasma, selección, cable a medias y red resaltada. La App solo traduce ratón y teclado.</summary>
public sealed class EditorSession
{
    /// <summary>Paleta de cables: nombre y color RGB (0..1).</summary>
    public static readonly IReadOnlyList<(string Name, float R, float G, float B)> WireColors =
    [
        ("rojo", 0.85f, 0.15f, 0.15f), ("negro", 0.12f, 0.12f, 0.12f), ("amarillo", 0.95f, 0.78f, 0.2f),
        ("verde", 0.18f, 0.62f, 0.3f), ("azul", 0.2f, 0.45f, 0.9f), ("blanco", 0.92f, 0.92f, 0.92f),
    ];

    private const float PinPickRadius = 0.0015f;
    private const float HolePickRadius = Breadboard.Pitch;
    private readonly ComponentCatalog _catalog;

    public EditorSession(ComponentCatalog catalog, Assembly? assembly = null)
    {
        _catalog = catalog;
        Views = assembly is null ? new CircuitViews(catalog) : new CircuitViews(catalog, assembly);
        Board = new Breadboard(Views.Layout.Board ?? BreadboardKind.Points830);
    }

    public CircuitViews Views { get; private set; }
    public Breadboard Board { get; }
    public EditorMode Mode { get; private set; }
    public string? Placing { get; private set; }
    public float PlacingRotation { get; private set; }
    public Placement? Ghost { get; private set; }
    public string? Selected { get; private set; }
    public Terminal? WireStart { get; private set; }
    public string WireColor { get; set; } = WireColors[0].Name;
    public Hole? HoverHole { get; private set; }
    public IReadOnlyList<Hole> HoverNet { get; private set; } = [];
    /// <summary>Sube con cada cambio visible: la App vuelve a pintar cuando lo ve distinto.</summary>
    public int Revision { get; private set; }

    public Guide? Guide { get; private set; }
    /// <summary>Paso que el alumno tiene delante; avanza con GuideNext solo cuando se cumple.</summary>
    public int GuideStep { get; private set; }
    public GuideProgress? GuideProgress => Guide is { } g ? GuideRunner.Evaluate(g, Views.Circuit, _catalog) : null;

    public string Status => $"{Views.Circuit.Components.Count} componentes, {Views.Layout.Wires.Count} cables";

    public void BeginPlace(string definitionId)
    {
        _catalog.Get(definitionId);
        Mode = EditorMode.Place;
        Placing = definitionId;
        PlacingRotation = 0;
        Ghost = null;
        WireStart = null;
        Revision++;
    }

    public void BeginWire()
    {
        Mode = Mode == EditorMode.Wire ? EditorMode.Select : EditorMode.Wire;
        Placing = null;
        Ghost = null;
        WireStart = null;
        Revision++;
    }

    public void Cancel()
    {
        Mode = EditorMode.Select;
        Placing = null;
        Ghost = null;
        WireStart = null;
        Revision++;
    }

    /// <summary>El ratón se movió sin botones: mueve el fantasma o resalta el hueco y su red. Devuelve si algo cambió.</summary>
    public bool MoveCursor(Ray ray)
    {
        var before = Revision;
        if (Mode == EditorMode.Place && Placing is { } id)
        {
            var hole = HoleAt(ray, HolePickRadius * 50);
            var ghost = hole is { } h ? AutoPlace3D.PlacementAt(Board, _catalog.Get(id), "?", h, PlacingRotation) : null;
            if (ghost != Ghost) { Ghost = ghost; Revision++; }
        }
        var hover = HoleAt(ray, HolePickRadius);
        if (hover != HoverHole)
        {
            HoverHole = hover;
            HoverNet = hover is { } hh ? NetHoles(hh) : [];
            Revision++;
        }
        return Revision != before;
    }

    public void Click(Ray ray)
    {
        switch (Mode)
        {
            case EditorMode.Place when Placing is { } id && Ghost?.Anchor is { } anchor:
                var def = _catalog.Get(id);
                if (!AutoPlace3D.PinHoles(Ghost, def).All(x => Board.IsValid(x.Hole))) return;
                Selected = Views.AddComponent(id, anchor3D: anchor, rotation3D: PlacingRotation);
                Mode = EditorMode.Select;
                Placing = null;
                Ghost = null;
                break;
            case EditorMode.Wire:
                if (TerminalAt(ray) is not { } t) return;
                if (WireStart is not { } start) { WireStart = t; break; }
                if (start != t) Views.Connect3D(start, t, WireColor);
                WireStart = null;
                break;
            case EditorMode.Select:
                Selected = Pick(ray);
                break;
            default:
                return;
        }
        Revision++;
    }

    /// <summary>R: gira 90° el fantasma o el componente seleccionado.</summary>
    public void Rotate()
    {
        if (Mode == EditorMode.Place)
        {
            PlacingRotation = (PlacingRotation + 90) % 360;
            if (Ghost?.Anchor is { } h && Placing is { } id) Ghost = AutoPlace3D.PlacementAt(Board, _catalog.Get(id), "?", h, PlacingRotation);
        }
        else if (Selected is { } reference && Views.Layout.PlacementOf(reference) is { Anchor: { } anchor } p)
        {
            Views.Place3D(reference, anchor, (p.RotationDegrees + 90) % 360);
        }
        else return;
        Revision++;
    }

    public void DeleteSelected()
    {
        if (Selected is not { } reference) return;
        Views.RemoveComponent(reference);
        Selected = null;
        Revision++;
    }

    public void Undo()
    {
        if (!Views.History.CanUndo) return;
        Views.Undo();
        AfterHistory();
    }

    public void Redo()
    {
        if (!Views.History.CanRedo) return;
        Views.Redo();
        AfterHistory();
    }

    /// <summary>Otra vista (el esquema) editó Views directamente: se suelta lo que ya no exista y se repinta.</summary>
    public void ViewsChanged() => AfterHistory();

    public IEnumerable<SceneInstance> Instances()
    {
        foreach (var p in Views.Layout.Placements)
            yield return new SceneInstance(p.Reference, Views.Circuit.Component(p.Reference).DefinitionId, p.Position.ToNumerics(), p.RotationDegrees, p.Reference == Selected, false);
        if (Ghost is { } g && Placing is { } id)
            yield return new SceneInstance("?", id, g.Position.ToNumerics(), g.RotationDegrees, false, true);
    }

    public IEnumerable<SceneWire> Wires()
    {
        foreach (var w in Views.Layout.Wires)
            if (AutoPlace3D.Route(w, Views.Circuit, Views.Layout, _catalog) is { } route)
                yield return new SceneWire(w.Id, route, w.Color ?? WireColors[0].Name);
    }

    /// <summary>Un rótulo por pin de cada componente colocado, en la punta del pin.</summary>
    public IEnumerable<PinLabel> PinLabels()
    {
        foreach (var p in Views.Layout.Placements)
            foreach (var pin in _catalog.Get(Views.Circuit.Component(p.Reference).DefinitionId).Pins)
                yield return new PinLabel(pin.Name, AutoPlace3D.PinPosition(p, pin).Position.ToNumerics());
    }

    /// <summary>Posición del extremo de un cable a medias, para pintarlo hasta el ratón.</summary>
    public Vec3? TerminalPosition(Terminal t)
    {
        if (t.Hole is { } h) return Board.Position(h).ToNumerics();
        var pin = t.Pin!.Value;
        if (Views.Layout.PlacementOf(pin.Component) is not { } p) return null;
        return AutoPlace3D.PinPosition(p, _catalog.Get(Views.Circuit.Component(pin.Component).DefinitionId).Pin(pin.Pin)).Position.ToNumerics();
    }

    public void OpenGuide(Guide? guide)
    {
        Guide = guide;
        GuideStep = 0;
        Revision++;
    }

    /// <summary>Pasa al paso siguiente si el actual está cumplido y queda alguno.</summary>
    public bool GuideNext()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count - 1 || GuideProgress is not { } p || !p.Done[GuideStep]) return false;
        GuideStep++;
        Revision++;
        return true;
    }

    /// <summary>Pines del alumno que toca el paso actual (los dos extremos de un «conectar» ya colocados), para resaltarlos en el esquema.</summary>
    public IEnumerable<PinRef> GuidePins()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count || g.Steps[GuideStep] is not { Kind: GuideStepKind.Connect } step || GuideProgress is not { } p) yield break;
        foreach (var text in new[] { step.From!, step.To! })
        {
            var pin = Guides.GuideStep.ParsePin(text);
            if (p.Mapping.TryGetValue(pin.Component, out var reference)) yield return new PinRef(reference, pin.Pin);
        }
    }

    /// <summary>Puntos a marcar en 3D para el paso actual: los huecos de la huella en la zona sugerida al colocar, o las puntas de los pines al conectar.</summary>
    public IEnumerable<Vec3> GuideMarkers()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count) yield break;
        var step = g.Steps[GuideStep];
        if (step.Kind == GuideStepKind.Place && step.SuggestedHole is { } text)
        {
            var hole = Guides.GuideStep.ParseHole(text);
            if (!Board.IsValid(hole)) yield break;
            var def = _catalog.Get(step.DefinitionId!);
            IEnumerable<Hole> holes = def.Footprint is null ? [hole] : AutoPlace3D.PinHoles(AutoPlace3D.PlacementAt(Board, def, "?", hole, step.Rotation), def).Select(x => x.Hole).Where(Board.IsValid);
            foreach (var h in holes) yield return Board.Position(h).ToNumerics();
        }
        foreach (var pin in GuidePins())
            if (TerminalPosition(Terminal.Of(pin)) is { } p) yield return p;
    }

    public void Save(Stream stream, byte[]? thumbnailPng) => UnicompFile.Save(stream, Views.Assembly, thumbnailPng);

    public void Load(Stream stream)
    {
        Views = new CircuitViews(_catalog, UnicompFile.Load(stream));
        Cancel();
        Selected = null;
    }

    /// <summary>Pin más cercano al rayo si lo roza; si no, el hueco bajo el ratón.</summary>
    public Terminal? TerminalAt(Ray ray)
    {
        PinRef? best = null;
        float bestDistance = PinPickRadius;
        foreach (var p in Views.Layout.Placements)
            foreach (var pin in _catalog.Get(Views.Circuit.Component(p.Reference).DefinitionId).Pins)
            {
                float d = ray.DistanceTo(AutoPlace3D.PinPosition(p, pin).Position.ToNumerics());
                if (d < bestDistance) (best, bestDistance) = (new PinRef(p.Reference, pin.Name), d);
            }
        if (best is { } pinRef) return Terminal.Of(pinRef);
        return HoleAt(ray, HolePickRadius) is { } h ? Terminal.Of(h) : null;
    }

    /// <summary>Componente cuya caja toca el rayo más cerca del ojo.</summary>
    public string? Pick(Ray ray)
    {
        string? best = null;
        float bestT = float.MaxValue;
        foreach (var p in Views.Layout.Placements)
        {
            var def = _catalog.Get(Views.Circuit.Component(p.Reference).DefinitionId);
            var box = (def.Bounds ?? new Aabb(new Vector3(-0.005f, -0.005f, -0.005f), new Vector3(0.005f, 0.005f, 0.005f))).Placed(p.Position.ToNumerics(), p.RotationDegrees);
            if (ray.HitAabb(box) is { } t && t < bestT) (best, bestT) = (p.Reference, t);
        }
        return best;
    }

    private Hole? HoleAt(Ray ray, float maxDistance)
    {
        if (ray.HitPlaneY(0) is not { } t) return null;
        var (hole, distance) = Board.NearestHole(Vector3.From(ray.At(t)));
        return distance <= maxDistance ? hole : null;
    }

    /// <summary>Huecos de la red del hueco: su tira o riel más las tiras unidas por cables hueco-hueco.</summary>
    private List<Hole> NetHoles(Hole hole)
    {
        var uf = new UnionFind<int>();
        foreach (var w in Views.Layout.Wires)
            if (w.A.Hole is { } a && w.B.Hole is { } b) uf.Union(Board.NetOf(a), Board.NetOf(b));
        int net = Board.NetOf(hole);
        return Board.Holes().Where(h => uf.Same(Board.NetOf(h), net)).ToList();
    }

    private void AfterHistory()
    {
        if (Selected is { } s && Views.Layout.PlacementOf(s) is null) Selected = null;
        WireStart = null;
        Revision++;
    }
}
