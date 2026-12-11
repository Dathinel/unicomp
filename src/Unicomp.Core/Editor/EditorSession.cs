// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Editor;

public enum EditorMode { Select, Place, Wire, Move, Measure }

/// <summary>Pieza a pintar: el componente y su transformación, y si está seleccionada o es el fantasma de colocar. <c>Orientation</c>: el giro completo cuando la animación (A1) lo manda; si no, solo el giro sobre Y.</summary>
public sealed record SceneInstance(string Reference, string DefinitionId, Vec3 Position, float RotationDegrees, bool Selected, bool Ghost, System.Numerics.Quaternion? Orientation = null)
{
    /// <summary>La matriz con la que se pinta: el giro completo si la animación lo manda y, si no, el del montaje sobre Y; luego el sitio.</summary>
    public System.Numerics.Matrix4x4 World => WorldOf(Position, RotationDegrees, Orientation);

    /// <summary>La misma matriz para quien solo tiene los datos sueltos (las cámaras virtuales).</summary>
    public static System.Numerics.Matrix4x4 WorldOf(Vec3 position, float rotationDegrees, System.Numerics.Quaternion? orientation) =>
        (orientation is { } q ? System.Numerics.Matrix4x4.CreateFromQuaternion(q) : System.Numerics.Matrix4x4.CreateRotationY(rotationDegrees * MathF.PI / 180f))
        * System.Numerics.Matrix4x4.CreateTranslation(position);
}

/// <summary>Highlighted: pertenece a la red del cable seleccionado en cualquiera de las dos vistas (NetHighlight, C5).</summary>
public sealed record SceneWire(string Id, WireRoute Route, string Color, bool Selected = false, bool Highlighted = false);

public sealed record PinLabel(string Text, Vec3 Position);

/// <summary>Icono de aviso sobre un componente, con el texto del aviso y la severidad mayor de los suyos (la App elige forma y color).</summary>
public sealed record WarningIcon(string Reference, Vec3 Position, string Text, Severity Severity);

/// <summary>Cable con lo que circula por él para la animación: corriente (A, de Start a End si es positiva) y tensión de la red (V).</summary>
public sealed record WireFlow(string Id, WireRoute Route, float Amps, float Volts);

/// <summary>Estado del editor 3D sin interfaz: modo, fantasma, selección, cable a medias y red resaltada. La App solo traduce ratón y teclado.</summary>
public sealed partial class EditorSession
{
    private const float PinPickRadius = 0.0015f;
    private const float PinTieRadius = 0.0003f;
    private const float WirePickRadius = 0.0015f;
    private const float VertexPickRadius = 0.0028f;
    private const float HolePickRadius = Breadboard.Pitch;
    /// <summary>Hasta dónde, fuera del cuerpo de una placa, el fantasma de una pieza con huella sigue clavándose en ella.</summary>
    private const float BoardReach = 3 * Breadboard.Pitch;
    private ComponentCatalog _catalog;
    private ComponentCatalog _installedCatalog;
    private readonly Dictionary<(string Definition, string Pin), Aabb> _legBounds = [];

    public EditorSession(ComponentCatalog catalog, Assembly? assembly = null)
    {
        _installedCatalog = catalog;
        catalog = assembly is null ? catalog : AssemblyLibrary.Restore(assembly, catalog);
        _catalog = catalog;
        // Las piezas con un modelo que el catálogo no reconoce (montaje escrito a mano) se quitan, no fallan al pintar.
        var dropped = assembly is null ? [] : AssemblyJson.DropUnknown(assembly, catalog);
        Views = assembly is null ? new CircuitViews(catalog) : new CircuitViews(catalog, assembly);
        // Un archivo sin posiciones en el 3D (una guía escrita a mano): lo que no cabe en una placa queda suelto en la mesa en vez de «sin sitio». No es un paso de deshacer.
        if (Unplaced.Count > 0) AutoPlace3D.Fill(Views.Circuit, Views.Layout, catalog);
        Board = Views.Layout.NewBoard() ?? new Breadboard(BreadboardKind.Points830);
        Live = new LiveSimulation(catalog);
        Schematic = new SchematicSession(this);
        Sketch = new Cad.SketchSession(this);
        Part = new Cad.PartSession(this);
        Animation = new Animation.AnimationSession(this);
        Analyze();
        if (dropped.Count > 0) Notice = DroppedNotice(dropped);
    }

    /// <summary>Añade las nuevas piezas sin cambiar definiciones utilizadas por el montaje abierto.</summary>
    public void RefreshLibrary(ComponentCatalog installed)
    {
        ArgumentNullException.ThrowIfNull(installed);
        AssemblyLibrary.Capture(Views.Assembly, Views.Catalog);
        _installedCatalog = installed;
        _catalog = AssemblyLibrary.Restore(Views.Assembly, installed);
        Views.SetCatalog(_catalog);
        Live.SetCatalog(_catalog);
        Analyze();
    }

    public bool CanUpdateDefinition(string reference)
    {
        if (Definition(reference) is not { Source: { } source } current) return false;
        return _installedCatalog.Find(source.Component ?? current.Id)?.Source is { } latest
            && Rodaje.Packages.PackageVersion.Parse(latest.Version) > Rodaje.Packages.PackageVersion.Parse(source.Version);
    }

    public bool UpdateDefinition(string reference)
    {
        if (Definition(reference) is not { } current || !CanUpdateDefinition(reference)) return false;
        var latest = _installedCatalog.Get(current.Source?.Component ?? current.Id);
        var usedPins = Views.Circuit.Wires.SelectMany(w => new[] { w.A, w.B }).Where(p => p.Component == reference).Select(p => p.Pin);
        if (usedPins.Any(name => !latest.Pins.Any(p => p.Matches(name))))
        {
            Notice = "La definición nueva quita pines conectados. Desconéctalos antes de actualizar.";
            return false;
        }
        Views.UpdateDefinition(reference, latest);
        _catalog = Views.Catalog;
        Live.SetCatalog(_catalog);
        Analyze();
        return true;
    }

    public CircuitViews Views { get; private set; }
    /// <summary>Edición del esquema: selección, arrastres y valor en edición, sobre el mismo Views.</summary>
    public SchematicSession Schematic { get; }
    /// <summary>Edición de bocetos del CAD (C1) sobre el mismo Views y el mismo historial.</summary>
    public Cad.SketchSession Sketch { get; }
    /// <summary>El contexto Pieza del CAD (C2): la pieza abierta, su árbol y su regeneración, sobre el mismo historial.</summary>
    public Cad.PartSession Part { get; }
    /// <summary>Los programas de los micros guardados dentro del montaje (<c>codigo/…</c>, F2.4).</summary>
    public Code.CodeWorkspace Code { get; } = new();

    /// <summary>La animación del montaje (ronda A1): reloj, autoclave, claves y pose; solo la lee, nunca mueve el montaje (D-001).</summary>
    public Animation.AnimationSession Animation { get; }
    /// <summary>Las protoboards del montaje (una de 830 si no tiene ninguna).</summary>
    public BoardSet Board { get; private set; }
    public EditorMode Mode { get; private set; }
    /// <summary>Definición del fantasma: lo que se coloca o lo que se está moviendo.</summary>
    public string? Placing { get; private set; }
    /// <summary>Componente que se arrastra en modo Move.</summary>
    public string? Moving { get; private set; }
    public float PlacingRotation { get; private set; }
    public Placement? Ghost { get; private set; }
    /// <summary>Protoboard que se está llevando por la mesa (modo Move) y dónde quedaría al soltarla, ya con el imán; null si ninguna.</summary>
    public int? MovingBoard { get; private set; }
    public BoardPlacement? BoardGhost { get; private set; }
    /// <summary>Pieza principal de la selección (la última elegida); Selection trae todas las de Ctrl+clic o Ctrl+A.</summary>
    public string? Selected { get; private set; }
    public IReadOnlyList<string> Selection => _selection;
    private List<string> _selection = [];
    public string? SelectedWire { get; private set; }
    public Terminal? SelectedConnection { get; private set; }
    public Terminal? WireStart { get; private set; }
    public string WireColor { get; set; } = WireColors.Default;
    /// <summary>Forma de los cables nuevos; null deja elegir a <see cref="Layout3D.Layout3D.DefaultShape"/> (puente si es corto de hueco a hueco).</summary>
    public WireShape? NewWireShape { get; set; }
    public LiveSimulation Live { get; }
    /// <summary>Avisos del Circuit: los calcula <see cref="Analysis"/> fuera del hilo de quien edita y llegan con <see cref="Analyzed"/> (C1); hasta entonces se ven los de la edición anterior.</summary>
    public IReadOnlyList<CircuitWarning> Warnings { get; private set; } = [];
    /// <summary>Progreso de la guía abierta, del mismo cálculo que los avisos; null sin guía o hasta que termine el primero.</summary>
    public GuideProgress? GuideProgress { get; private set; }
    /// <summary>Cálculo en curso de avisos y progreso de guía sobre una copia del montaje; el siguiente cambio lo cancela y lanza otro. Quien necesite el resultado al instante (pruebas, autoprueba) lo espera.</summary>
    public Task Analysis { get; private set; } = Task.CompletedTask;
    /// <summary>Salta, en el hilo del cálculo, cuando <see cref="Warnings"/> y <see cref="GuideProgress"/> están al día: la App lo lleva a su hilo y repinta.</summary>
    public event Action? Analyzed;
    /// <summary>Pieza cuyo icono de aviso recibió el último clic (la App abre la pestaña Avisos); null si el clic fue a otra cosa.</summary>
    public string? ClickedWarning { get; private set; }
    public Terminal? ProbeA { get; private set; }
    public Terminal? ProbeB { get; private set; }
    /// <summary>Texto del aviso cuyo icono está bajo el ratón.</summary>
    public string? HoverWarning { get; private set; }
    public Hole? HoverHole { get; private set; }
    public IReadOnlyList<Hole> HoverNet { get; private set; } = [];
    /// <summary>Sonda (C4): tensión a masa y corriente del cable o la pata bajo el ratón, solo con instantánea de simulación y sin fantasma; null si no hay nada que medir.</summary>
    public Measurement? HoverProbe { get; private set; }
    /// <summary>La tira bajo el ratón no admite lo que se está haciendo (se pinta en rojo): cableando, ya está en la red de origen; colocando, el fantasma no cabe.</summary>
    public bool HoverBlocked { get; private set; }
    /// <summary>Último aviso al usuario (hueco ocupado…); se borra en la siguiente acción.</summary>
    public string? Notice { get; private set; }
    /// <summary>Sube con cada cambio visible: la App vuelve a pintar cuando lo ve distinto.</summary>
    public int Revision { get; private set; }
    private Vec3? _cursor;
    // Último punto de la mesa bajo el ratón mientras se coloca o se mueve una pieza.
    private Vector3? _placePoint;

    public Guide? Guide { get; private set; }
    /// <summary>Ruta de la guía abierta; con el paso, va a montaje.json al guardar y se reabre al cargar.</summary>
    public string? GuidePath { get; private set; }
    /// <summary>Paso que el alumno tiene delante; avanza con GuideNext solo cuando se cumple.</summary>
    public int GuideStep { get; private set; }

    /// <summary>«N componentes · M cables», con el plural bien (fallo 5 del repaso con ratón).</summary>
    public string Status => $"{Plural(Views.Circuit.Components.Count, "componente")} · {Plural(Views.Layout.Wires.Count, "cable")}";

    /// <summary>Piezas sin sitio en el 3D (un archivo que no las trae colocadas, hasta la primera edición: el montaje deja en la mesa lo que no cabe en una placa); se colocan a mano con <see cref="BeginMove(string)"/> o se quitan.</summary>
    public IReadOnlyList<string> Unplaced => Views.Circuit.Components.Where(c => Views.Layout.PlacementOf(c.Reference) is null).Select(c => c.Reference).ToList();

    /// <summary>Por qué cada pieza sin sitio no está en la placa, separando «no cabe en la protoboard» (módulo más grande que ella o sin patas para protoboard) de «la protoboard no tiene huecos libres»; null si todas tienen sitio.</summary>
    public string? UnplacedNotice
    {
        get
        {
            var u = Unplaced;
            if (u.Count == 0) return null;
            bool Fits(string reference)
            {
                if (Definition(reference) is not { Footprint: not null } def) return false;
                var box = AutoPlace3D.BoxOf(def, AutoPlace3D.OnTable(def, reference, 0, 0, 0));
                if (box is null) return true;
                float w = box.Value.Max.X - box.Value.Min.X, d = box.Value.Max.Z - box.Value.Min.Z;
                return Board.Boards.Any(b => (w <= b.Bounds.Max.X - b.Bounds.Min.X && d <= b.Bounds.Max.Z - b.Bounds.Min.Z) || (d <= b.Bounds.Max.X - b.Bounds.Min.X && w <= b.Bounds.Max.Z - b.Bounds.Min.Z));
            }
            var big = u.Where(r => !Fits(r)).ToList();
            var full = u.Except(big).ToList();
            var parts = new List<string>();
            if (big.Count > 0) parts.Add($"{string.Join(", ", big)} no {(big.Count == 1 ? "cabe" : "caben")} en la protoboard (módulo grande o sin patas para protoboard)");
            if (full.Count > 0) parts.Add($"{string.Join(", ", full)}: la protoboard no tiene huecos libres");
            return $"{Plural(u.Count, "pieza")} sin colocar: {string.Join("; ", parts)}. {(u.Count == 1 ? "Colócala" : "Colócalas")} a mano.";
        }
    }

    private static string Plural(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";

    public void BeginPlace(string definitionId)
    {
        _catalog.Get(definitionId);
        Cancel();
        Mode = EditorMode.Place;
        Placing = definitionId;
    }

    /// <summary>Colocar con el fantasma ya sobre un hueco y con ese giro (el «Colocar» de la guía); el ratón lo mueve desde ahí.</summary>
    public void BeginPlace(string definitionId, Hole at, float rotation)
    {
        BeginPlace(definitionId);
        PlacingRotation = rotation;
        Ghost = PlacementPreview(definitionId, Board.IsValid(at) ? at : null);
        Revision++;
    }

    /// <summary>Dónde quedaría la pieza: con huella y un hueco, clavada en él (giro a pasos de 90°); con el ratón en la mesa fuera de las placas, suelta con su caja centrada en ese punto y el giro que lleve; una pieza sin huella con el ratón sobre una placa, en el sitio libre más cercano de la mesa.</summary>
    private Placement? PlacementPreview(string definitionId, Hole? hole, Vector3? point = null)
    {
        var def = _catalog.Get(definitionId);
        string reference = Moving ?? "?";
        if (def.Footprint is not null && hole is { } h) return AutoPlace3D.PlacementAt(Board, def, reference, h, Breadboard.Quarter(PlacingRotation) * 90);
        if (point is { } p && Board.BoardAt(p, BoardReach) is null) return AutoPlace3D.OnTable(def, reference, p.X, p.Z, PlacingRotation);
        return def.Footprint is null ? AutoPlace3D.FreeStanding(def, reference, Views.Circuit, Views.Layout, _catalog, PlacingRotation) : null;
    }

    /// <summary>Añade una protoboard pegada a la última (un paso de deshacer) y devuelve su índice.</summary>
    public int AddBoard(BreadboardKind kind)
    {
        Cancel();
        int index = Views.AddBoard(kind);
        Changed();
        return index;
    }

    /// <summary>Quita una protoboard vacía; si no se puede, <see cref="Notice"/> dice por qué.</summary>
    public bool RemoveBoard(int index)
    {
        Cancel();
        bool removed = Views.RemoveBoard(index);
        Notice = Views.Notice;
        Changed();
        return removed;
    }

    /// <summary>Lleva la protoboard como fantasma hasta el clic que la suelta (R la gira 90°); cerca de otra se pega a ella. Falso si no existe.</summary>
    public bool BeginMoveBoard(int index)
    {
        Cancel();
        if (index < 0 || index >= Views.Layout.Boards.Count) return false;
        Mode = EditorMode.Move;
        MovingBoard = index;
        BoardGhost = Views.Layout.Boards[index];
        Revision++;
        return true;
    }

    /// <summary>Protoboard bajo el rayo; null si cae fuera de todas.</summary>
    public int? BoardAt(Ray ray) => ray.HitPlaneY(0) is { } t ? Board.BoardAt(Vector3.From(ray.At(t))) : null;

    public void BeginWire()
    {
        var wire = Mode != EditorMode.Wire;
        Cancel();
        if (wire) Mode = EditorMode.Wire;
    }

    /// <summary>Multímetro: clic en un hueco o pin para cada punta.</summary>
    public void BeginMeasure()
    {
        var measure = Mode != EditorMode.Measure;
        Cancel();
        if (measure) Mode = EditorMode.Measure;
    }

    /// <summary>Lectura entre las dos puntas; null si falta una punta o alguna cae en un hueco sin red.</summary>
    public Measurement? Reading
    {
        get
        {
            if (ProbeA is not { } a || ProbeB is not { } b) return null;
            return NodeOf(a) is int na && NodeOf(b) is int nb ? Live.Measure(na, nb) : null;
        }
    }

    /// <summary>Lectura entre las dos puntas en un modo del multímetro (V⎓, V~, A, Ω, continuidad, Hz); null si falta una punta o alguna cae en un hueco sin red.</summary>
    public MeterReading? Read(MeterFunction mode) =>
        ProbeA is { } a && ProbeB is { } b && NodeOf(a) is int na && NodeOf(b) is int nb ? Live.Read(mode, na, nb) : null;

    /// <summary>Amperímetro en serie con un cable del montaje 3D: la corriente de ese tramo, positiva de A a B.</summary>
    public MeterReading ReadWireAmps(string layoutWireId) =>
        MeterReading.Of(MeterFunction.Amps, Live.Snapshot is { } snap && BranchCurrents.Wires(Views.Circuit, Views.Layout, _catalog, snap.PinCurrents).TryGetValue(layoutWireId, out double amps) ? amps : null, "A");

    private int? NodeOf(Terminal t)
    {
        IEnumerable<PinRef> pins = t.Pin is { } p ? [p] : AutoPlace3D.Nets(Views.Circuit, Views.Layout, _catalog).PinsOf(t);
        foreach (var pin in pins)
            if (Live.Node(pin) is int n) return n;
        return null;
    }

    /// <summary>Píxeles que hay que arrastrar para que una pulsación deje de ser un clic.</summary>
    public const float DragThreshold = DragGesture.Threshold;
    /// <summary>La pulsación en curso y si ya es arrastre; la App la comparte con la cámara: una sola decisión acumulativa.</summary>
    public DragGesture Gesture { get; } = new();
    private bool _pressed;
    private string? _moveCandidate;
    private (string Reference, string Pin)? _legCandidate;

    /// <summary>Pata de la pieza seleccionada que se está arrastrando a otro hueco (B9); null si no.</summary>
    public (string Reference, string Pin)? LegDrag { get; private set; }

    /// <summary>Vértice interior del cable seleccionado que se está arrastrando (D3); null si no.</summary>
    public (string WireId, int Index)? VertexDrag { get; private set; }
    private (string WireId, int Index)? _vertexCandidate;
    /// <summary>Copia viva de los vértices interiores mientras dura el arrastre; los extremos los resuelve la ruta.</summary>
    private List<Vector3>? _vertexDragPoints;

    /// <summary>Pulsador cerrado mientras dura el clic (C3); null si no hay ninguno apretado.</summary>
    public string? HeldSwitch { get; private set; }
    /// <summary>Pieza interactiva (pulsador, interruptor, potenciómetro) bajo el ratón en modo selección: la App pone el cursor de mano.</summary>
    public string? HoverInteractive { get; private set; }
    private (string Reference, double Position)? _turn;

    /// <summary>Botón izquierdo pulsado: un pulsador se cierra en caliente hasta soltar; sobre una pata de la pieza seleccionada pasará a doblarla (B9) y sobre una pieza clavada a moverla al superar DragThreshold; si no, es un clic (o la App orbita).</summary>
    public void PressAt(Ray ray, Point2 screen)
    {
        CommitTurn();
        Gesture.Press(screen);
        _pressed = true;
        if (Mode == EditorMode.Select && Pick(ray) is { } held && Definition(held) is { IsMomentary: true })
        {
            HeldSwitch = held;
            Live.SetClosed(held, true);
            Revision++;
        }
        _legCandidate = Mode == EditorMode.Select && Selected is { } s && CanSpan(s) && TerminalAt(ray) is { Pin: { } pin } && pin.Component == s ? (s, pin.Pin) : null;
        _vertexCandidate = Mode == EditorMode.Select && SelectedWire is { } sw && WireVertexAt(ray) is { } vi ? (sw, vi) : null;
        _moveCandidate = _legCandidate is null && _vertexCandidate is null && Mode == EditorMode.Select && PickWire(ray) is null && Pick(ray) is { } reference && Views.Layout.PlacementOf(reference) is not null ? reference : null;
    }

    /// <summary>Ratón movido con el botón pulsado. Devuelve si la sesión se queda el gesto (mueve una pieza o dobla una pata) o la App puede orbitar.</summary>
    public bool MoveTo(Ray ray, Point2 screen)
    {
        Gesture.Move(screen);
        if (_legCandidate is { } leg && Gesture.Dragged) { _legCandidate = null; LegDrag = leg; HoverHole = null; }
        if (_moveCandidate is { } reference && Gesture.Dragged) { _moveCandidate = null; StartMove(reference); }
        if (_vertexCandidate is { } vc && Gesture.Dragged) { _vertexCandidate = null; BeginVertexDrag(vc); }
        UpdateVertexDrag(ray);
        MoveCursor(ray);
        return Mode == EditorMode.Move || _moveCandidate is not null || _legCandidate is not null || LegDrag is not null || VertexDrag is not null;
    }

    /// <summary>Botón soltado: clic si no se arrastró o si se estaba moviendo una pieza; con extend (Ctrl) el clic añade o quita de la selección; arrastrando una pata, la deja en el hueco de debajo. Devuelve si hubo clic (o soltó una pata).</summary>
    public bool ReleaseAt(Ray ray, Point2 screen, bool extend = false)
    {
        Gesture.Move(screen);
        bool click = _pressed && (Mode == EditorMode.Move || !Gesture.Dragged);
        Gesture.Release();
        _pressed = false;
        _moveCandidate = null;
        _legCandidate = null;
        _vertexCandidate = null;
        ReleaseSwitch();
        if (LegDrag is { } leg)
        {
            LegDrag = null;
            DropLeg(leg, ray);
            return true;
        }
        if (VertexDrag is { } vd)
        {
            var points = _vertexDragPoints;
            VertexDrag = null;
            _vertexDragPoints = null;
            if (points is not null) { Views.SetWireRoutePoints(vd.WireId, points); AfterHistory(); }
            return true;
        }
        if (click && extend && Mode == EditorMode.Select) ToggleSelect(ray);
        else if (click) Click(ray);
        return click;
    }

    private void ReleaseSwitch()
    {
        if (HeldSwitch is not { } held) return;
        HeldSwitch = null;
        Live.SetClosed(held, false);
        Revision++;
    }

    /// <summary>Rueda sobre el potenciómetro bajo el ratón: cada muesca mueve el cursor su <see cref="ComponentDefinition.TurnStep"/> en caliente (sin rearmar); <see cref="CommitTurn"/> deja el giro como un solo paso de deshacer. Devuelve si había potenciómetro.</summary>
    /// <remarks>Sobre un sensor la rueda cambia su estímulo (<see cref="SensorDial.Turn"/>, pendiente hasta salir de la pieza); con <paramref name="cursor"/> (Mayús) gira el trimmer del sensor que lo tiene, como el KY-024.</remarks>
    public bool TurnHovered(float notches, bool cursor = false)
    {
        if (HoverInteractive is not { } reference || Definition(reference) is not { } def) return false;
        if (def.Electrical.Sensor is { } sensor && !(cursor && def.HasCursor))
            return SetStimulus(reference, SensorDial.Turn(sensor.Quantity, StimulusOf(reference) ?? sensor.Quantity.Default, notches), commit: false);
        return TurnTo(reference, PositionOf(reference) + notches * def.TurnStep, commit: false);
    }

    /// <summary>Lleva el cursor del potenciómetro o del trimmer a <paramref name="position"/> (0..1) en caliente; con commit deja el paso de deshacer (el deslizador del inspector lo da al soltar). Devuelve si la pieza tiene cursor.</summary>
    public bool TurnTo(string reference, double position, bool commit = true)
    {
        if (Definition(reference) is not { HasCursor: true }) return false;
        if (_turn is { } other && other.Reference != reference) CommitTurn();
        _turn = (reference, Math.Clamp(position, 0, 1));
        Live.SetPosition(reference, _turn.Value.Position);
        Notice = null;
        Revision++;
        if (commit) CommitTurn();
        return true;
    }

    /// <summary>Cierra el giro en curso en un paso de deshacer «girar RV1» sin rearmar la simulación (el elemento vivo ya lleva la posición). Devuelve si había giro.</summary>
    public bool CommitTurn()
    {
        if (_turn is not { } turn) return false;
        _turn = null;
        if (!Views.Circuit.Components.Exists(c => c.Reference == turn.Reference)) return false;
        Views.SetPosition(turn.Reference, turn.Position);
        // Otra edición pudo rearmar la simulación con la posición vieja mientras se giraba.
        Live.SetPosition(turn.Reference, turn.Position);
        KeepSimulation();
        Changed();
        return true;
    }

    private void CloseLiveInteraction(bool commit)
    {
        ReleaseSwitch();
        if (commit) { CommitTurn(); CommitStimulus(); }
        else { _turn = null; _stimulus = null; }
    }

    /// <summary>Cursor del potenciómetro tal como se ve: el giro en curso, o el guardado (al medio si nunca se giró).</summary>
    public double PositionOf(string reference) => _turn is { } t && t.Reference == reference ? t.Position : Views.Circuit.Component(reference).Position ?? Definition(reference)?.DefaultPosition ?? 0.5;

    private (string Reference, double Value)? _stimulus;

    /// <summary>Magnitud del sensor tal como se ve (el cambio en curso, el guardado o el de fábrica), ya dentro de su rango; null si la pieza no es un sensor. La etiqueta sale de <c>Definition.Electrical.Sensor.Quantity.Label(valor)</c>.</summary>
    public double? StimulusOf(string reference)
    {
        if (Definition(reference) is not { Electrical.Sensor: not null } def) return null;
        var c = Views.Circuit.Component(reference);
        return Simulation.SensorModels.Stimulus(def, _stimulus is { } s && s.Reference == reference ? c with { Stimulus = s.Value } : c);
    }

    /// <summary>Cambia en caliente la magnitud de un sensor (temperatura del NTC, luz de la LDR, viento del KY-024), sin rearmar la simulación ni volver a t = 0. Con commit deja un paso de deshacer «estímulo de NTC1»; sin él (mientras se arrastra un deslizador) el cambio queda vivo y pendiente hasta <see cref="CommitStimulus"/>. Devuelve si la pieza es un sensor.</summary>
    public bool SetStimulus(string reference, double value, bool commit = true)
    {
        if (Definition(reference) is not { Electrical.Sensor: { } sensor }) return false;
        if (_stimulus is { } other && other.Reference != reference) CommitStimulus();
        _stimulus = (reference, Math.Clamp(value, sensor.Quantity.Min, sensor.Quantity.Max));
        Live.SetStimulus(reference, _stimulus.Value.Value);
        Notice = null;
        Revision++;
        if (commit) CommitStimulus();
        return true;
    }

    /// <summary>Cierra el cambio de estímulo en curso en un paso de deshacer, sin rearmar la simulación (el elemento vivo ya lo lleva). Devuelve si había cambio.</summary>
    public bool CommitStimulus()
    {
        if (_stimulus is not { } s) return false;
        _stimulus = null;
        if (!Views.Circuit.Components.Exists(c => c.Reference == s.Reference)) return false;
        Views.SetStimulus(s.Reference, s.Value);
        Live.SetStimulus(s.Reference, s.Value);
        KeepSimulation();
        Changed();
        return true;
    }

    /// <summary>Interruptor (no pulsador): alterna en caliente y deja un paso de deshacer; la simulación sigue sin rearmar ni volver a t = 0.</summary>
    private void ToggleSwitch(string reference, bool closed)
    {
        Live.SetClosed(reference, closed);
        Views.SetClosed(reference, closed);
        KeepSimulation();
    }

    /// <summary>Generador de señales: cambia la señal de una fuente en caliente (la simulación sigue sin rearmar ni volver a t = 0) y la deja en el montaje como un paso de deshacer, igual que un interruptor.</summary>
    public void SetSignal(string reference, SignalSpec signal)
    {
        Live.SetSignal(reference, signal);
        Views.SetSignal(reference, signal);
        KeepSimulation();
        Changed();
    }

    /// <summary>El programa de un micro (la carpeta de su sketch, F1.7): se guarda en el montaje y se puede deshacer; rearma la simulación.</summary>
    public void SetFirmware(string reference, string? sketch)
    {
        Views.SetFirmware(reference, sketch);
        Changed();
    }

    /// <summary>La placa con que se compila el programa de un micro (F2.4): se guarda en el montaje y se puede deshacer.</summary>
    public void SetFqbn(string reference, string? fqbn)
    {
        Views.SetFqbn(reference, fqbn);
        Changed();
    }

    // La edición ya está en el elemento vivo: el siguiente Changed() solo recalcula avisos (deshacer sí rearma, como cualquier edición).
    private void KeepSimulation()
    {
        _analyzed = (Views, Views.ElectricalVersion);
        _simulated = CircuitSignature();
    }

    /// <summary>Suelta la pata en el hueco bajo el rayo: la pieza queda con esa separación (o con el ancla nueva, si era la pata de anclaje) en un paso de deshacer; si no vale, Notice dice por qué.</summary>
    private void DropLeg((string Reference, string Pin) leg, Ray ray)
    {
        string? reason = "Suelta la pata sobre un hueco.";
        if (HoleAt(ray, HolePickRadius) is { } hole && LegTarget(leg, hole, out reason) is { } target)
        {
            Views.SetLegSpan(leg.Reference, target.Span, target.Anchor);
            reason = Views.Notice;
        }
        Notice = reason;
        Changed();
    }

    /// <summary>Separación y ancla que deja soltar esa pata en <paramref name="hole"/>, o null con el motivo: el hueco tiene que estar en la fila o columna de la otra pata y todas las patas caber.</summary>
    private (int Span, Hole Anchor)? LegTarget((string Reference, string Pin) leg, Hole hole, out string? reason)
    {
        var p = Views.Layout.PlacementOf(leg.Reference)!;
        if (Definition(leg.Reference) is not { Footprint: { } fp } def) { reason = "La pieza no está en el catálogo."; return null; }
        bool anchorLeg = fp.Pins.First(x => x.ColumnOffset == 0).Pin == leg.Pin;
        var other = AutoPlace3D.PinHoles(Board, p, Views.Circuit, _catalog).First(x => x.Pin != leg.Pin).Hole;
        var anchor = anchorLeg ? hole : p.Anchor!.Value;
        if (!Board.IsValid(other) || AutoPlace3D.LegSpanBetween(Board, def, anchor, anchorLeg ? other : hole, p.RotationDegrees) is not { } span)
        {
            reason = "La pata tiene que ir en la fila o columna de la otra pata.";
            return null;
        }
        reason = Misfit(AutoPlace3D.PlacementAt(Board, def, leg.Reference, anchor, p.RotationDegrees), def, leg.Reference, span);
        return reason is null ? (span, anchor) : null;
    }

    /// <summary>Separación de patas de una pieza clavada (inspector, B9): un paso de deshacer si cabe; si no, deja el motivo en Notice y devuelve false.</summary>
    public bool SetLegSpan(string reference, int span)
    {
        Notice = null;
        if (Views.Layout.PlacementOf(reference) is not { Anchor: not null } p || !CanSpan(reference)) return false;
        if (span < 1) { Notice = "La separación mínima es 1 hueco."; return false; }
        if (Definition(reference) is not { } def || !Fits(p, def, reference, span)) return false;
        Views.SetLegSpan(reference, span);
        Notice = Views.Notice;
        Changed();
        return true;
    }

    /// <summary>Separación vigente de la pieza en huecos, o null si no la admite o no está clavada.</summary>
    public int? LegSpanOf(string reference) =>
        Views.Layout.PlacementOf(reference) is { Anchor: not null } && Definition(reference) is { } def ? AutoPlace3D.LegSpanOf(def, Views.Circuit.Component(reference).LegSpan) : null;

    /// <summary>Patas que no caen donde las trae el modelo (B9): la App las pinta como tubo del cuerpo al hueco (<see cref="LegMesh"/>) y oculta la malla original.</summary>
    public IEnumerable<(string Reference, string Pin, Hole Hole)> BentLegs()
    {
        foreach (var p in Views.Layout.Placements)
        {
            var c = Views.Circuit.Component(p.Reference);
            if (c.LegSpan is null) continue;
            if (_catalog.Find(c.DefinitionId) is not { } def) continue;
            foreach (var (pin, hole) in AutoPlace3D.PinHoles(Board, p, def, c.LegSpan))
            {
                if (!Board.IsValid(hole)) continue;
                var at = AutoPlace3D.PinPosition(p, def.Pin(pin)).Position;
                var h = Board.Position(hole);
                if (MathF.Abs(at.X - h.X) + MathF.Abs(at.Z - h.Z) > 0.0005f) yield return (p.Reference, pin, hole);
            }
        }
    }

    /// <summary>Ruta que pinta la vista para una pata doblada; guarda su caja original para seleccionar la misma geometría.</summary>
    public WireRoute LegRoute(string reference, string pin, Aabb legBox)
    {
        var def = Definition(reference)!;
        _legBounds[(def.Id, pin)] = legBox;
        var placement = Views.Layout.PlacementOf(reference)!;
        var hole = AutoPlace3D.PinHoles(Board, placement, Views.Circuit, _catalog).First(x => def.Pin(x.Pin).Matches(pin)).Hole;
        return LegMesh.Route(placement, def.Pin(pin), legBox, def.SeatY, Board.Position(hole));
    }

    private bool CanSpan(string reference) => Views.Layout.PlacementOf(reference) is { Anchor: not null } && Definition(reference) is { } def && AutoPlace3D.CanSpan(def.Footprint);

    /// <summary>El modelo de esa pieza, o null si la referencia no existe o el catálogo no lo reconoce: quien la usa degrada, no lanza.</summary>
    public ComponentDefinition? Definition(string reference) =>
        Views.Circuit.Components.FirstOrDefault(c => c.Reference == reference) is { } c ? _catalog.Find(c.DefinitionId) : null;

    private int? SpanOf(string? reference) => reference is null ? null : Views.Circuit.Component(reference).LegSpan;

    /// <summary>Ctrl+clic: la pieza bajo el rayo entra en la selección o sale de ella; los cables no se multiseleccionan.</summary>
    public void ToggleSelect(Ray ray)
    {
        ClearConnectionSelection();
        if (Pick(ray) is not { } reference) return;
        if (!_selection.Remove(reference)) _selection.Add(reference);
        Selected = _selection.Count > 0 ? _selection[^1] : null;
        SelectedWire = null;
        Notice = null;
        Revision++;
    }

    /// <summary>Ctrl+A: todas las piezas colocadas.</summary>
    public void SelectAll()
    {
        ClearConnectionSelection();
        _selection = Views.Layout.Placements.Select(p => p.Reference).ToList();
        Selected = _selection.Count > 0 ? _selection[^1] : null;
        SelectedWire = null;
        Revision++;
    }

    private void Select(string? reference)
    {
        ClearConnectionSelection();
        Selected = reference;
        _selection = reference is null ? [] : [reference];
    }

    /// <summary>Selecciona una pieza colocada por su referencia (inspector, «Ver en montaje»); null o una referencia sin colocar deselecciona.</summary>
    public void SelectReference(string? reference)
    {
        Select(reference is { } r && Views.Layout.PlacementOf(r) is not null ? r : null);
        SelectedWire = null;
        Revision++;
    }

    /// <summary>Bandas de una resistencia con valor propio (el GLB trae las del modelo del catálogo, que ya no valen); null si no es el caso. Con <paramref name="fiveBand"/>, el código de cinco (película metálica al 1 %).</summary>
    public IReadOnlyList<BandColor>? OwnBands(string reference, bool fiveBand = false) =>
        Views.Circuit.Component(reference) is { Value: not null } c && _catalog.Find(c.DefinitionId) is { } def ? ResistorBands.Of(def, c.Value, fiveBand) : null;

    /// <summary>Rótulo con el valor propio de cada pieza colocada cuyo valor no es el del modelo («4,7 kΩ» sobre su caja).</summary>
    public IEnumerable<(string Reference, string Text, Vec3 Position)> ValueLabels()
    {
        foreach (var p in Views.Layout.Placements)
        {
            var c = Views.Circuit.Component(p.Reference);
            if (c.Value is null && c.Signal is null) continue;
            if (_catalog.Find(c.DefinitionId) is not { } def) continue;
            var text = Unicomp.Core.Schematic.SymbolShapes.LabelText(def, c);
            if (text.Length == 0) continue;
            yield return (p.Reference, text, p.Position.ToNumerics() + new Vec3(0, (def.Bounds?.Max.Y ?? 0.01f) + 0.003f, 0));
        }
    }

    /// <summary>Lo más que sube el rótulo de referencia sobre la base de su pieza: una antena o un mástil lo llevarían al aire, lejos del cuerpo.</summary>
    public const float ReferenceLabelLift = 0.012f;

    /// <summary>Rótulo con la referencia (R1, U1) de cada pieza colocada, 2 mm sobre el centro de su caja; en una pieza suelta alta, a <see cref="ReferenceLabelLift"/> de la mesa (en una pinchada, Min.Y es la punta de las patas bajo la placa), sobre el cuerpo.</summary>
    public IEnumerable<(string Reference, Vec3 Position)> ReferenceLabels()
    {
        foreach (var p in Views.Layout.Placements)
        {
            var box = BoxOf(p);
            yield return (p.Reference, new Vec3((box.Min.X + box.Max.X) / 2, (p.Anchor is null ? MathF.Min(box.Max.Y, box.Min.Y + ReferenceLabelLift) : box.Max.Y) + 0.002f, (box.Min.Z + box.Max.Z) / 2));
        }
    }

    /// <summary>Botón pulsado sobre un componente, clavado o suelto en la mesa: empieza a arrastrarlo. Devuelve si hay algo que mover.</summary>
    public bool BeginMove(Ray ray) =>
        Mode == EditorMode.Select && PickWire(ray) is null && Pick(ray) is { } reference && StartMove(reference);

    /// <summary>Desde el aviso de «sin sitio» o el inspector: mueve la pieza (clavada o suelta) o, si no tiene sitio, la lleva como fantasma hasta el clic que la deja. Falso si no existe.</summary>
    public bool BeginMove(string reference)
    {
        Cancel();
        return StartMove(reference);
    }

    private bool StartMove(string reference)
    {
        if (Mode != EditorMode.Select || Views.Circuit.Components.All(c => c.Reference != reference)) return false;
        var p = Views.Layout.PlacementOf(reference);
        Mode = EditorMode.Move;
        Moving = reference;
        Placing = Views.Circuit.Component(reference).DefinitionId;
        PlacingRotation = p?.RotationDegrees ?? 0;
        Ghost = p;
        Select(reference);
        SelectedWire = null;
        Revision++;
        return true;
    }

    public void Cancel()
    {
        CloseLiveInteraction(commit: true);
        Mode = EditorMode.Select;
        Placing = null;
        Moving = null;
        _moveCandidate = null;
        _legCandidate = null;
        _vertexCandidate = null;
        VertexDrag = null;
        _vertexDragPoints = null;
        LegDrag = null;
        PlacingRotation = 0;
        Ghost = null;
        _placePoint = null;
        MovingBoard = null;
        BoardGhost = null;
        WireStart = null;
        ProbeA = ProbeB = null;
        _guidePlacing = null;
        ProbeWire = null;
        ScopeArm = null;
        Notice = null;
        Revision++;
    }

    /// <summary>El ratón se movió: mueve el fantasma, el extremo del cable a medias o resalta el hueco y su red. Devuelve si algo cambió.</summary>
    public bool MoveCursor(Ray ray)
    {
        var before = Revision;
        bool ghostMoved = false;
        if (MovingBoard is { } movingBoard && BoardGhost is { } boardGhost && ray.HitPlaneY(0) is { } onTable)
        {
            var at = ray.At(onTable);
            var snapped = BoardSet.Snap(Views.Layout.Boards, movingBoard, boardGhost with { Position = new Vector3(at.X, 0, at.Z) });
            if (snapped != BoardGhost) { BoardGhost = snapped; Revision++; }
        }
        if (Mode is EditorMode.Place or EditorMode.Move && Placing is { } id)
        {
            // Sobre una placa (y un poco más allá de su borde) la pieza con huella se clava en el hueco más cercano; fuera, va suelta a la mesa.
            _placePoint = ray.HitPlaneY(0) is { } hit ? Vector3.From(ray.At(hit)) : null;
            Hole? hole = _placePoint is { } at && Board.BoardAt(at, BoardReach) is not null ? Board.NearestHole(at).Hole : null;
            var ghost = PlacementPreview(id, hole, _placePoint);
            if (ghost != Ghost) { Ghost = ghost; ghostMoved = true; Revision++; }
        }
        var warning = WarningIconAt(ray)?.Text;
        if (warning != HoverWarning) { HoverWarning = warning; Revision++; }
        var interactive = Mode == EditorMode.Select && Pick(ray) is { } picked && Definition(picked) is { IsInteractive: true } ? picked : null;
        // Al dejar el potenciómetro, su giro cierra el paso de deshacer (si no, girar dos seguidos perdería el primero).
        if (_turn is { } turning && turning.Reference != interactive) CommitTurn();
        if (_stimulus is { } stimulating && stimulating.Reference != interactive) CommitStimulus();
        if (interactive != HoverInteractive) { HoverInteractive = interactive; Revision++; }
        var probe = warning is null && Mode is not (EditorMode.Place or EditorMode.Move) ? ProbeUnder(ray) : null;
        if (probe != HoverProbe) { HoverProbe = probe; Revision++; }
        if (probe is null) HoverPin = null;
        var hover = HoleAt(ray, HolePickRadius);
        // Si cabe se decide solo al cambiar de hueco o de fantasma: mira todas las patas clavadas (caro con muchas piezas).
        if (hover != HoverHole || ghostMoved)
        {
            HoverHole = hover;
            HoverNet = hover is { } hh ? NetHoles(hh) : [];
            HoverBlocked = hover is { } hb && Blocked(hb);
            Revision++;
        }
        if (WireStart is not null)
        {
            var cursor = TerminalAt(ray) is { } t ? TerminalPosition(t) : ray.HitPlaneY(0) is { } d ? ray.At(d) : null;
            if (cursor != _cursor) { _cursor = cursor; Revision++; }
        }
        return Revision != before;
    }

    public void Click(Ray ray)
    {
        Notice = null;
        ClickedWarning = null;
        switch (Mode)
        {
            case EditorMode.Place when Placing is { } id && Ghost is not null:
                if (!Fits(Ghost, _catalog.Get(id), null, GuidedSpan(id, Ghost))) return;
                Select(AddGuided(id, Ghost));
                SelectedWire = null;
                Mode = EditorMode.Select;
                Placing = null;
                Ghost = null;
                break;
            case EditorMode.Move when MovingBoard is { } index && BoardGhost is { } boardGhost:
                if (!Views.MoveBoard(index, boardGhost.Position, boardGhost.RotationDegrees))
                {
                    Notice = Views.Notice;
                    Revision++;
                    return;
                }
                Mode = EditorMode.Select;
                MovingBoard = null;
                BoardGhost = null;
                break;
            case EditorMode.Move when Moving is { } moving:
                var current = Views.Layout.PlacementOf(moving);
                if (Ghost is { } ghost && ghost != current)
                {
                    if (!Fits(ghost, _catalog.Get(Placing!), moving, SpanOf(moving))) return;
                    // Autoclave (A1): se pone clave en el cuadro actual en vez de mover el montaje; sin él, una pieza animada no se deja mover a ciegas.
                    if (Animation.AutoKeyPlacement(moving, ghost.Position, ghost.RotationDegrees) || NoteAnimated(moving))
                    {
                        Mode = EditorMode.Select;
                        Moving = null;
                        Placing = null;
                        Ghost = null;
                        break;
                    }
                    string? label = current is null ? $"colocar {moving}" : null;
                    if (ghost.Anchor is { } target) Views.Place3D(moving, target, ghost.RotationDegrees, label);
                    else Views.PlaceFree(moving, ghost.Position, ghost.RotationDegrees, label);
                    Notice = Views.Notice;
                }
                Mode = EditorMode.Select;
                Moving = null;
                Placing = null;
                Ghost = null;
                break;
            case EditorMode.Wire:
                if (TerminalAt(ray) is not { } t) return;
                if (WireStart is not { } start)
                {
                    // Desde la alimentación el cable sale rojo y desde tierra negro (WireColorPolicy); lo demás conserva el color elegido.
                    WireColor = SuggestedWireColor(t) ?? WireColor;
                    WireStart = t;
                    _cursor = TerminalPosition(t);
                    break;
                }
                if (start != t) Views.Connect3D(start, t, WireColor, NewWireShape);
                WireStart = null;
                break;
            case EditorMode.Measure:
                if (TerminalAt(ray) is { } probe) Probe(probe);
                else if (ScopeArm is null && PickWire(ray) is { } wire) { ProbeWire = wire; Revision++; }
                else return;
                break;
            case EditorMode.Select:
                // El icono de aviso flota sobre la pieza, fuera de su caja: pulsarlo la selecciona.
                if (WarningIconAt(ray) is { } icon) { Select(icon.Reference); SelectedWire = null; ClickedWarning = icon.Reference; break; }
                SelectedWire = PickWire(ray);
                Select(SelectedWire is null ? Pick(ray) : null);
                // Un interruptor alterna con el clic; el pulsador ya se cerró al apretar y se abre al soltar (PressAt/ReleaseAt).
                if (Selected is { } s && Views.Circuit.Component(s) is { } c && _catalog.Find(c.DefinitionId) is { Electrical.Model: ElectricalModel.Switch, IsMomentary: false })
                    ToggleSwitch(s, !c.Closed);
                break;
            default:
                return;
        }
        Changed();
    }

    /// <summary>Clic derecho: selecciona lo que haya bajo el rayo (cable antes que pieza) sin alternar pulsadores ni cambiar de modo.</summary>
    public void SelectAt(Ray ray)
    {
        SelectedWire = PickWire(ray);
        Select(SelectedWire is null ? Pick(ray) : null);
        Revision++;
    }

    /// <summary>Una pieza con claves no se mueve con el panel abierto sin autoclave: se vería quieta. Avisa y devuelve si lo hizo.</summary>
    private bool NoteAnimated(string reference)
    {
        if (!Animation.IsAnimated(reference)) return false;
        Notice = $"{reference} está animada: activa el autoclave (●) o pon una clave con I para moverla en el tiempo.";
        return true;
    }

    /// <summary>R: gira 90° el fantasma, la protoboard que se lleva o el componente seleccionado. Una pieza suelta en la mesa gira sobre el centro de su caja y admite cualquier paso (15°); una clavada, solo cuartos de vuelta.</summary>
    public void Rotate(float degrees = 90)
    {
        Notice = null;
        const string quarterOnly = "Una pieza clavada gira de 90° en 90°.";
        if (MovingBoard is not null && BoardGhost is { } boardGhost)
        {
            BoardGhost = BoardSet.Snap(Views.Layout.Boards, MovingBoard.Value, boardGhost with { RotationDegrees = (boardGhost.RotationDegrees + 90) % 360 });
        }
        else if (Mode is EditorMode.Place or EditorMode.Move)
        {
            if (Ghost?.Anchor is not null && degrees % 90 != 0) { Notice = quarterOnly; Revision++; return; }
            PlacingRotation = (((PlacingRotation + degrees) % 360) + 360) % 360;
            if (Placing is { } id)
                Ghost = Ghost?.Anchor is { } held
                    ? PlacementPreview(id, held)
                    : PlacementPreview(id, null, _placePoint ?? (Ghost is { } g ? AutoPlace3D.CenterOf(_catalog.Get(id), g) : null));
        }
        else if (Selected is { } reference && Views.Layout.PlacementOf(reference) is { } p)
        {
            var def = _catalog.Find(Views.Circuit.Component(reference).DefinitionId);
            if (def is null) return;
            var rotation = (((p.RotationDegrees + degrees) % 360) + 360) % 360;
            if (Animation.AutoKeyPlacement(reference, null, rotation) || NoteAnimated(reference)) { Changed(); return; }
            if (p.Anchor is { } anchor)
            {
                if (degrees % 90 != 0) { Notice = quarterOnly; Revision++; return; }
                if (!Fits(AutoPlace3D.PlacementAt(Board, def, reference, anchor, rotation), def, reference, SpanOf(reference))) return;
                Views.Place3D(reference, anchor, rotation, $"girar {reference}");
                Notice = Views.Notice;
            }
            else
            {
                var center = AutoPlace3D.CenterOf(def, p);
                var turned = AutoPlace3D.OnTable(def, reference, center.X, center.Z, rotation);
                if (!Fits(turned, def, reference, null)) return;
                Views.PlaceFree(reference, turned.Position, turned.RotationDegrees, $"girar {reference}");
            }
        }
        else return;
        Changed();
    }

    /// <summary>Supr: quita toda la selección (un paso de deshacer) o el cable seleccionado.</summary>
    public void DeleteSelected()
    {
        if (_selection.Count > 0) Views.RemoveComponents(_selection);
        else if (SelectedWire is { } wire) Views.Disconnect3D(wire);
        else return;
        Select(null);
        SelectedWire = null;
        Changed();
    }

    public void Undo()
    {
        CloseLiveInteraction(commit: true);
        if (!Views.History.CanUndo) return;
        Views.Undo();
        AfterHistory();
    }

    public void Redo()
    {
        CloseLiveInteraction(commit: true);
        if (!Views.History.CanRedo) return;
        Views.Redo();
        AfterHistory();
    }

    /// <summary>Otra vista (el esquema) editó Views directamente: se suelta lo que ya no exista y se repinta.</summary>
    public void ViewsChanged() => AfterHistory();

    /// <summary>Cambió algo visible fuera de Views (el cable elegido en el esquema): el 3D vuelve a pintar.</summary>
    internal void Touch() => Revision++;

    public IEnumerable<SceneInstance> Instances()
    {
        foreach (var p in Views.Layout.Placements)
        {
            var component = Views.Circuit.Component(p.Reference);
            var position = p.Position.ToNumerics();
            System.Numerics.Quaternion? orientation = null;
            // Con el panel de animación abierto, las claves mandan sobre el montaje (solo en pantalla: el Layout no cambia).
            if (Animation.PoseOf(component.Uid) is { } pose)
            {
                if (pose.Visible == false) continue;
                if (pose.HasLocation) position = pose.LocationOver(position * 1000f) / 1000f;
                if (pose.HasRotation) orientation = pose.Rotation;
            }
            yield return new SceneInstance(p.Reference, component.DefinitionId, position, p.RotationDegrees, _selection.Contains(p.Reference), false, orientation);
        }
        if (Ghost is { } g && Placing is { } id && (Moving is null || g != Views.Layout.PlacementOf(Moving)))
            yield return new SceneInstance(Moving ?? "?", id, g.Position.ToNumerics(), g.RotationDegrees, false, true);
    }

    public IEnumerable<SceneWire> Wires()
    {
        var net = HighlightedNet();
        var nets = net.Count == 0 && SelectedConnection is null ? null : AutoPlace3D.Nets(Views.Circuit, Views.Layout, _catalog);
        foreach (var w in Views.Layout.Wires)
            if (AutoPlace3D.Route(w, Views.Circuit, Views.Layout, _catalog) is { } route)
            {
                // Durante el arrastre la ruta sale de la copia viva de vértices (D3); los extremos se re-resuelven siempre.
                if (VertexDrag is { } vd && vd.WireId == w.Id && _vertexDragPoints is { } dpts)
                    route = new WireRoute(route.Shape, [route.Start, ..dpts, route.End]);
                // Con el panel de animación abierto, el cable que aún no se ha puesto no se ve y el que se está poniendo crece (A2).
                if (Animation.PoseOf(w.Id) is { } pose)
                {
                    if (pose.Visible == false || pose.Grow <= 0) continue;
                    if (pose.Grow is { } grow && grow < 1) route = route.Partial((float)grow);
                }
                yield return new SceneWire(w.Id, route, w.Color ?? WireColors.Default, w.Id == SelectedWire,
                    nets is not null && (nets.PinsOf(w.A).Any(net.Contains) || SelectedConnection is { } terminal && nets.Connected(terminal, w.A)));
            }
    }

    /// <summary>Pines de la red elegida en la tabla o en cualquiera de las dos vistas: las dos la tiñen de NetHighlight.</summary>
    public IReadOnlySet<PinRef> HighlightedNet()
    {
        var pins = new HashSet<PinRef>();
        if (SelectedConnection is { } terminal)
        {
            var identity = new PinIdentity(Views.Circuit, _catalog);
            pins.UnionWith(AutoPlace3D.Nets(Views.Circuit, Views.Layout, _catalog).PinsOf(terminal));
            if (terminal.Pin is { } pin) pins.Add(identity.Of(pin));
            foreach (var net in Views.Circuit.Nets())
                if (net.Pins.Any(p => pins.Contains(identity.Of(p)))) pins.UnionWith(net.Pins.Select(identity.Of));
            return pins;
        }
        if (Schematic.SelectedWire is { } id && Views.Circuit.Wires.FirstOrDefault(w => w.Id == id) is { } logical)
            pins.UnionWith(Views.Circuit.Nets().FirstOrDefault(n => n.Pins.Contains(logical.A))?.Pins ?? [logical.A, logical.B]);
        if (SelectedWire is { } layoutId && Views.Layout.Wires.FirstOrDefault(w => w.Id == layoutId) is { } physical)
            pins.UnionWith(AutoPlace3D.Nets(Views.Circuit, Views.Layout, _catalog).PinsOf(physical.A));
        // Sin nada elegido, el camino del corto que detuvo la simulación (D-013).
        if (pins.Count == 0 && Live.Fault is { } fault) pins.UnionWith(fault.Path);
        return pins;
    }

    /// <summary>Marcas para las patas y el terminal elegidos en la tabla, incluso si la red no tiene cable.</summary>
    public IEnumerable<Vec3> ConnectionMarkers()
    {
        if (SelectedConnection is not { } terminal) yield break;
        var marked = new HashSet<Vec3>();
        foreach (var target in HighlightedNet().Select(Terminal.Of).Append(terminal))
            if (TerminalPosition(target) is { } position && marked.Add(position)) yield return position;
    }

    /// <summary>Un icono por componente con aviso, 6 mm sobre su caja; varios avisos de la misma pieza van en un solo texto con la severidad mayor.</summary>
    public IEnumerable<WarningIcon> WarningIcons() => WarningIcons(AllWarnings);

    /// <summary>Iconos de una lista concreta, como los avisos guardados en una toma.</summary>
    public IEnumerable<WarningIcon> WarningIcons(IEnumerable<CircuitWarning> warnings)
    {
        ArgumentNullException.ThrowIfNull(warnings);
        foreach (var group in warnings.GroupBy(w => w.ComponentId))
        {
            if (Views.Layout.PlacementOf(group.Key) is not { } p) continue;
            float top = _catalog.Find(Views.Circuit.Component(group.Key).DefinitionId)?.Bounds?.Max.Y ?? 0.01f;
            yield return new WarningIcon(group.Key, p.Position.ToNumerics() + new Vec3(0, top + 0.006f, 0), string.Join(" · ", group.Select(w => w.Message)), group.Max(w => w.Severity));
        }
    }

    public void SetProbes(Terminal? a, Terminal? b)
    {
        (ProbeA, ProbeB) = (a, b);
        ProbeWire = null;
        Revision++;
    }

    /// <summary>Pone una punta del multímetro: la primera (+) y luego la segunda (−); con las dos puestas, empieza de nuevo. La usan el 3D y el esquema.</summary>
    public void Probe(Terminal terminal)
    {
        Revision++;
        if (ScopeArm is { } channel)
        {
            ScopeProbes[channel] = terminal;
            ScopeArm = null;
            return;
        }
        ProbeWire = null;
        if (ProbeA is null || ProbeB is not null) (ProbeA, ProbeB) = (terminal, null);
        else ProbeB = terminal;
    }

    /// <summary>Puntas de los cuatro canales del osciloscopio (null = canal apagado); siguen puestas al cambiar de modo y se sueltan con otro montaje.</summary>
    public Terminal?[] ScopeProbes { get; } = new Terminal?[LiveSimulation.ScopeChannels];

    /// <summary>Canal que espera su punta: el próximo <see cref="Probe"/> (clic en un pin o hueco del 3D o del esquema) va a él y no al multímetro.</summary>
    public int? ScopeArm { get; private set; }

    /// <summary>Prepara el canal (0..3) para que el próximo clic de Medir le ponga la punta; null cancela.</summary>
    public void ArmScope(int? channel)
    {
        if (channel is { } c) ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)c, (uint)ScopeProbes.Length, nameof(channel));
        if (channel is not null && Mode != EditorMode.Measure) BeginMeasure();
        ScopeArm = channel;
        Revision++;
    }

    /// <summary>Cable del montaje que el amperímetro tiene en serie (clic sobre un cable con Medir); null si las puntas van a pines o huecos.</summary>
    public string? ProbeWire { get; private set; }

    /// <summary>
    /// Lo que marca el multímetro en esa función según dónde estén las puntas: en A, en serie con el cable pulsado o con el pin de la
    /// punta + si solo hay una (la corriente que entra a la pieza por él); si no, entre las dos puntas. null sin puntas suficientes.
    /// </summary>
    public MeterReading? Meter(MeterFunction function)
    {
        if (function == MeterFunction.Amps && ProbeWire is { } wire) return ReadWireAmps(wire);
        if (function == MeterFunction.Amps && ProbeB is null && ProbeA?.Pin is { } pin) return Live.ReadAmps(pin);
        return Read(function);
    }

    /// <summary>Avisos que solo se ven en marcha (<see cref="SimulationSnapshot.Warnings"/>): quedan hasta Reiniciar.</summary>
    public IReadOnlyList<CircuitWarning> LiveWarnings => Live.Snapshot?.Warnings ?? [];

    /// <summary>Los avisos del montaje y los de la marcha, sin repetir el mismo mensaje.</summary>
    public IReadOnlyList<CircuitWarning> AllWarnings => LiveWarnings.Count == 0 ? Warnings : [.. Warnings.Concat(LiveWarnings.Where(w => !Warnings.Any(x => x.ComponentId == w.ComponentId && x.Code == w.Code && x.PinId == w.PinId)))];

    private WarningIcon? WarningIconAt(Ray ray) => WarningIcons().FirstOrDefault(w => ray.DistanceTo(w.Position) < 0.004f);

    /// <summary>Corriente y tensión por cada cable según la última instantánea; nada sin simulación.</summary>
    public IEnumerable<WireFlow> Flows()
    {
        if (Live.Snapshot is not { } snap) yield break;
        var nets = AutoPlace3D.Nets(Views.Circuit, Views.Layout, _catalog);
        // La corriente de cada tramo, repartida por Kirchhoff sobre los cables de su red; positiva de A a B.
        var amps = BranchCurrents.Wires(Views.Circuit, Views.Layout, _catalog, snap.PinCurrents);
        foreach (var w in Wires())
        {
            var layoutWire = Views.Layout.Wires.First(x => x.Id == w.Id);
            if (VoltageAt(layoutWire.A) is not double a || VoltageAt(layoutWire.B) is not double) continue;
            yield return new WireFlow(w.Id, w.Route, (float)amps.GetValueOrDefault(w.Id), (float)a);
        }
        double? VoltageAt(Terminal t)
        {
            IEnumerable<PinRef> pins = t.Pin is { } p ? [p] : nets.PinsOf(t);
            foreach (var pin in pins)
                if (snap.Voltage(pin) is double v) return v;
            return null;
        }
    }

    /// <summary>La pata bajo el ratón cuando el globo enseña su lectura (para añadirle lo que leería el ADC de un micro); null sobre un cable o sin globo.</summary>
    public PinRef? HoverPin { get; private set; }

    /// <summary>La pata o el cable bajo el rayo, con su tensión a masa y la corriente de ese tramo (<see cref="BranchCurrents"/>); null sin instantánea o sin nada debajo.</summary>
    private Measurement? ProbeUnder(Ray ray)
    {
        if (Live.Snapshot is not { } snap) return null;
        Terminal terminal;
        double? amps;
        if (TerminalAt(ray) is { Pin: { } pin })
        {
            terminal = Terminal.Of(pin);
            HoverPin = pin;
            amps = snap.PinCurrent(pin) is double i ? Math.Abs(i) : null;
        }
        else if (PickWire(ray) is { } id)
        {
            terminal = Views.Layout.Wires.First(w => w.Id == id).A;
            HoverPin = null;
            amps = BranchCurrents.Wires(Views.Circuit, Views.Layout, _catalog, snap.PinCurrents).TryGetValue(id, out double i) ? Math.Abs(i) : null;
        }
        else return null;
        IEnumerable<PinRef> pins = terminal.Pin is { } p ? [p] : AutoPlace3D.Nets(Views.Circuit, Views.Layout, _catalog).PinsOf(terminal);
        double? volts = null;
        foreach (var candidate in pins) volts ??= snap.Voltage(candidate);
        return volts is null ? null : new Measurement(volts, amps, null);
    }

    /// <summary>Cable a medias, del primer terminal al ratón; null si no hay.</summary>
    public SceneWire? PendingWire()
    {
        if (WireStart is not { } start || TerminalPosition(start) is not { } a || _cursor is not { } b) return null;
        var route = WireRoute.Build(NewWireShape ?? WireShape.Arc, Vector3.From(a), Vector3.Up, Vector3.From(b), Vector3.Up, []);
        return new SceneWire("?", route, WireColor);
    }

    /// <summary>Un rótulo por pin de cada componente colocado: en la superficie si la pata está clavada, por arriba si baja de una pieza suelta y, si no, en la punta del pin.</summary>
    public IEnumerable<PinLabel> PinLabels()
    {
        foreach (var p in Views.Layout.Placements)
        {
            if (Definition(p.Reference) is not { } def) continue;
            foreach (var pin in def.Pins)
            {
                var at = PinAt(p, pin.Name);
                yield return new PinLabel(pin.Name, new Vec3(at.X, MathF.Max(0, at.Y), at.Z));
            }
        }
    }

    /// <summary>Posición del extremo de un cable a medias, para pintarlo hasta el ratón.</summary>
    public Vec3? TerminalPosition(Terminal t)
    {
        if (t.Hole is { } h) return Board.IsValid(h) ? Board.Position(h).ToNumerics() : null;
        var pin = t.Pin!.Value;
        if (Views.Layout.PlacementOf(pin.Component) is not { } p) return null;
        return PinAt(p, pin.Pin).ToNumerics();
    }

    /// <summary>Punto accesible del pin: superficie si está clavado, por arriba si baja de una pieza suelta, punta del modelo si está al aire.</summary>
    private Vector3 PinAt(Placement p, string pin)
    {
        var c = Views.Circuit.Component(p.Reference);
        return _catalog.Find(c.DefinitionId) is { } def ? AutoPlace3D.PinConnection(Board, p, def, c.LegSpan, pin).Position : p.Position;
    }

    /// <summary>Cajas de las protoboards y de cada pieza colocada, por separado: encuadrar sus esquinas deja fuera el aire que hay entre ellas.</summary>
    public IReadOnlyList<Aabb> SceneBoxes()
    {
        var half = new Vec3(BoardSet.TagWidth / 2, 0, BoardSet.TagWidth / 2);
        var tags = Board.Boards.Count < 2 ? [] : Board.Boards.Select(b => Board.TagSpot(b.Index).ToNumerics()).Select(t => new Aabb(Vector3.From(t - half), Vector3.From(t + half)));
        return [.. Board.Boards.Select(b => b.Bounds), .. tags, .. Views.Layout.Placements.Select(BoxOf)];
    }

    /// <summary>Caja de las protoboards (su cuerpo y su rótulo) y de todo lo colocado, para encuadrar la cámara.</summary>
    public Aabb SceneBounds()
    {
        var min = new Vec3(float.MaxValue);
        var max = new Vec3(float.MinValue);
        foreach (var b in Board.Boards)
        {
            min = Vec3.Min(min, b.Bounds.Min.ToNumerics());
            max = Vec3.Max(max, b.Bounds.Max.ToNumerics());
            // Con varias placas cada una lleva su rótulo «Placa N» fuera del cuerpo: también tiene que entrar en el encuadre.
            if (Board.Boards.Count < 2) continue;
            var tag = Board.TagSpot(b.Index).ToNumerics();
            var half = new Vec3(BoardSet.TagWidth / 2, 0, BoardSet.TagWidth / 2);
            min = Vec3.Min(min, tag - half);
            max = Vec3.Max(max, tag + half);
        }
        foreach (var p in Views.Layout.Placements)
        {
            var box = BoxOf(p);
            min = Vec3.Min(min, box.Min.ToNumerics());
            max = Vec3.Max(max, box.Max.ToNumerics());
        }
        return new Aabb(Vector3.From(min), Vector3.From(max));
    }

    public void OpenGuide(Guide? guide, string? path = null)
    {
        Guide = guide;
        GuidePath = guide is null ? null : path;
        GuideStep = 0;
        // El montaje sabe ya qué guía tiene abierta (las anclas de comentario de sus pasos la miran), sin esperar a guardar. Cerrar la
        // guía (también al abrir otro montaje) no borra la del archivo: la lee Load justo después.
        if (guide is not null) Views.Assembly.GuidePath = GuidePath;
        _guideReadings.Clear();
        Revision++;
        AnalyzeWarnings();
    }

    /// <summary>Color que la convención sugiere para un cable que sale de ese terminal (rojo con alimentación, negro con tierra), o null.</summary>
    public string? SuggestedWireColor(Terminal terminal) => WireColorPolicy.Suggest(RolesOf(terminal));

    private IEnumerable<PinRole> RolesOf(Terminal t)
    {
        IEnumerable<PinRef> pins = t.Pin is { } p ? [p] : AutoPlace3D.Nets(Views.Circuit, Views.Layout, _catalog).PinsOf(t);
        foreach (var pin in pins)
            if (_catalog.Find(Views.Circuit.Component(pin.Component).DefinitionId) is { } def && def.Pins.Any(x => x.Matches(pin.Pin)))
                yield return def.Pin(pin.Pin).Role;
    }

    /// <summary>Pasa al paso siguiente si el actual está cumplido y queda alguno.</summary>
    public bool GuideNext()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count - 1 || GuideProgress is not { } p || !p.Done[GuideStep]) return false;
        GuideStep++;
        Revision++;
        return true;
    }

    public bool GuidePrevious()
    {
        if (Guide is null || GuideStep == 0) return false;
        GuideStep--;
        Revision++;
        return true;
    }

    public void GuideReset()
    {
        GuideStep = 0;
        _guideReadings.Clear();
        Revision++;
        AnalyzeWarnings();
    }

    /// <summary>«Colocar» del paso actual: el fantasma sobre el hueco sugerido con el giro (y la separación de patas) del paso o, sin hueco, la pieza ya colocada (en su sitio de la mesa si lo trae) y seleccionada; queda con la referencia y el valor de la guía. False si el paso no es de colocar o si su hueco no existe en este montaje (<see cref="Notice"/> dice qué falta).</summary>
    public bool GuidePlace()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count || g.Steps[GuideStep] is not { Kind: GuideStepKind.Place, DefinitionId: { } id } step) return false;
        var def = _catalog.Get(id);
        if (step.SuggestedHole is { } text)
        {
            var hole = Guides.GuideStep.ParseHole(text);
            if (!Board.IsValid(hole))
            {
                Cancel();
                Notice = hole.Board >= Board.Boards.Count
                    ? $"Este paso va en la placa {hole.Board + 1} y el montaje tiene {Board.Boards.Count}: añádela en el inspector (Añadir placa)."
                    : $"El hueco {text} del paso no existe en esta protoboard.";
                return false;
            }
            BeginPlace(id, hole, step.Fit(Board, def, hole)?.Rotation ?? Board.TableRotation(hole, step.Rotation));
            _guidePlacing = step;
            return true;
        }
        Cancel();
        _guidePlacing = step;
        Select(AddGuided(id, step.Table is [var x, var z] ? AutoPlace3D.OnTable(def, "?", (float)(x / 1000), (float)(z / 1000), step.Rotation) : null));
        SelectedWire = null;
        Changed();
        return true;
    }

    /// <summary>Pines del alumno que toca el paso actual (los extremos de un «conectar» o las puntas de un «medir» que son pines de piezas ya colocadas), para resaltarlos en el esquema.</summary>
    public IEnumerable<PinRef> GuidePins()
    {
        foreach (var t in GuideEnds())
            if (t.Pin is { } pin) yield return pin;
    }

    /// <summary>Puntos a marcar en 3D para el paso actual: los huecos de la huella en la zona sugerida al colocar, o los extremos (pines o huecos) al conectar o medir.</summary>
    public IEnumerable<Vec3> GuideMarkers()
    {
        if (Guide is not { } g || GuideStep >= g.Steps.Count) yield break;
        var step = g.Steps[GuideStep];
        if (step.Kind == GuideStepKind.Place && step.SuggestedHole is { } text)
        {
            var hole = Guides.GuideStep.ParseHole(text);
            if (!Board.IsValid(hole)) yield break;
            var def = _catalog.Find(step.DefinitionId!);
            if (def is null) yield break;
            IEnumerable<Hole> holes = def.Footprint is null ? [hole] : step.PinHoles(Board, def).Select(x => x.Hole);
            foreach (var h in holes) yield return Board.Position(h).ToNumerics();
        }
        foreach (var t in GuideEnds())
            if (TerminalPosition(t) is { } p) yield return p;
    }

    private static string DroppedNotice(List<(string Reference, string DefinitionId)> dropped) =>
        $"{(dropped.Count == 1 ? "Se quitó 1 pieza" : $"Se quitaron {dropped.Count} piezas")} que el catálogo no reconoce: {string.Join(", ", dropped.Select(d => $"{d.Reference} ({d.DefinitionId})"))}.";

    /// <summary>Guarda el montaje con la guía y el paso en curso (no pasan por deshacer: se escriben aquí).</summary>
    public void Save(Stream stream, byte[]? thumbnailPng) => PrepareSave(thumbnailPng)(stream);

    /// <summary>Lo mismo en dos tiempos: toma el montaje aquí y devuelve quién lo escribe, que puede correr en otro hilo (<see cref="UnicompFile.Prepare"/>).</summary>
    public Action<Stream> PrepareSave(byte[]? thumbnailPng)
    {
        CloseLiveInteraction(commit: true);
        _ = Views.Schematic;
        // Sin la guía cargada (su archivo no estaba al abrir), se guarda la del montaje tal cual: no se pierde la guía ni las anclas de sus pasos.
        if (Guide is not null)
        {
            Views.Assembly.GuidePath = GuidePath;
            Views.Assembly.GuideStep = GuideStep;
        }
        var extra = new Dictionary<string, byte[]>(Part.CacheEntries(), StringComparer.Ordinal);
        foreach (var (name, data) in Code.Entries) extra[name] = data;
        return UnicompFile.Prepare(Views.Assembly, thumbnailPng, extra);
    }

    /// <summary>Abre un montaje; si guarda una guía que existe, la reabre en su paso. La caché del CAD que traiga se usa para no regenerar.</summary>
    public void Load(Stream stream) => PrepareLoad(stream)();

    /// <summary>Lee y prepara una carga en otro hilo; la acción devuelta aplica al editor desde la interfaz.</summary>
    public Action PrepareLoad(Stream stream)
    {
        var assembly = UnicompFile.Load(stream);
        Dictionary<string, byte[]>? cache = null;
        IReadOnlyDictionary<string, byte[]> code = new Dictionary<string, byte[]>();
        if (stream.CanSeek)
        {
            stream.Position = 0;
            cache = UnicompFile.ReadEntries(stream, Cad.PartCache.Folder);
            stream.Position = 0;
            code = UnicompFile.ReadEntries(stream, Unicomp.Core.Code.CodeWorkspace.Folder);
        }
        var restoredCatalog = AssemblyLibrary.Restore(assembly, _installedCatalog);
        var missing = AssemblyLibrary.Missing(assembly, _installedCatalog);
        var dropped = AssemblyJson.DropUnknown(assembly, restoredCatalog);
        Guide? guide = null;
        string? notice = missing.Count > 0
            ? "Faltan paquetes: " + string.Join(" · ", missing.Select(r => $"{r.Package} ≥ {r.Min}"))
            : null;
        if (assembly.GuidePath is { } path && File.Exists(path))
        {
            try { guide = GuideJson.ReadFile(path); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or FormatException or IOException)
            { notice = $"La guía «{Path.GetFileName(path)}» no se pudo leer ({ex.Message}): el montaje abre sin guía."; }
        }
        return () =>
        {
            if (cache is not null) Part.ImportCache(cache);
            Code.Import(code);
            Reset(new CircuitViews(restoredCatalog, assembly));
            if (guide is not null)
            {
                OpenGuide(guide, assembly.GuidePath);
                GuideStep = Math.Clamp(assembly.GuideStep, 0, Math.Max(0, Guide!.Steps.Count - 1));
            }
            if (notice is not null) Notice = notice;
            if (dropped.Count > 0) Notice = DroppedNotice(dropped);
        };
    }

    /// <summary>Montaje nuevo y vacío sobre esa protoboard, sin guía; la historia empieza de cero.</summary>
    public void Clear(BreadboardKind board = BreadboardKind.Points830)
    {
        var views = new CircuitViews(_installedCatalog);
        views.Layout.Board = board;
        Code.Clear();
        Reset(views);
    }

    private void Reset(CircuitViews views)
    {
        CloseLiveInteraction(commit: false);
        Views = views;
        _catalog = views.Catalog;
        Live.SetCatalog(_catalog);
        // Abrir un archivo sin posiciones en el 3D (una guía escrita a mano) por Load, que es el camino de la App, también deja lo que no cabe en una placa suelto en la mesa, no «sin colocar».
        if (Unplaced.Count > 0) AutoPlace3D.Fill(Views.Circuit, Views.Layout, _catalog);
        Cancel();
        Select(null);
        SelectedWire = null;
        Schematic.Reset();
        Array.Clear(ScopeProbes);
        OpenGuide(null);
        _simulated = null;
        Analyze();
    }

    /// <summary>Pin más cercano al rayo si lo roza; si no, el hueco bajo el ratón. Con la cámara inclinada el rayo cruza la pata de varios pines de una hilera a la misma distancia: entre los empatados gana el que está más cerca del ojo, que es el que se ve.</summary>
    public Terminal? TerminalAt(Ray ray)
    {
        var near = new List<(PinRef Pin, float Distance, float Along)>();
        foreach (var p in Views.Layout.Placements)
        {
            if (Definition(p.Reference) is not { } def) continue;
            foreach (var pin in def.Pins)
            {
                float d = PinDistance(ray, p, pin);
                if (d < PinPickRadius) near.Add((new PinRef(p.Reference, pin.Name), d, Vec3.Dot(PinAt(p, pin.Name).ToNumerics() - ray.Origin, ray.Direction)));
            }
        }
        if (near.Count > 0)
        {
            float closest = near.Min(x => x.Distance);
            return Terminal.Of(near.Where(x => x.Distance <= closest + PinTieRadius).MinBy(x => x.Along).Pin);
        }
        return HoleAt(ray, HolePickRadius) is { } h ? Terminal.Of(h) : null;
    }

    private float PinDistance(Ray ray, Placement placement, PinDefinition pin)
    {
        if (Definition(placement.Reference) is not { } def) return ray.DistanceTo(placement.Position.ToNumerics());
        var hole = AutoPlace3D.PinHoles(Board, placement, Views.Circuit, _catalog).FirstOrDefault(x => def.Pin(x.Pin).Matches(pin.Name)).Hole;
        // Suelta en la mesa, la punta de una pata que baja queda bajo el cuerpo: se pica toda la pata, hasta donde asoma por arriba.
        if (pin.Direction.Y < -0.5f && placement.Anchor is null) return ray.DistanceTo(AutoPlace3D.PinPosition(placement, pin).Position.ToNumerics(), AutoPlace3D.LoosePinTop(placement, def, pin).ToNumerics());
        if (pin.Direction.Y >= -0.5f || !Board.IsValid(hole)) return ray.DistanceTo(PinAt(placement, pin.Name).ToNumerics());
        var box = _legBounds.GetValueOrDefault((def.Id, pin.Name),
            new Aabb(new Vector3(pin.Position.X - LegMesh.Radius, pin.Position.Y, pin.Position.Z - LegMesh.Radius),
                new Vector3(pin.Position.X + LegMesh.Radius, def.SeatY + LegMesh.Radius, pin.Position.Z + LegMesh.Radius)));
        var route = LegMesh.Route(placement, pin, box, def.SeatY, Board.Position(hole));
        float distance = float.MaxValue;
        for (var i = 1; i < route.Points.Count; i++)
        {
            var a = route.Points[i - 1].ToNumerics();
            var b = route.Points[i].ToNumerics();
            if (a.Y < 0 && b.Y < 0) continue;
            if (a.Y < 0) a = Vec3.Lerp(a, b, -a.Y / (b.Y - a.Y));
            if (b.Y < 0) b = Vec3.Lerp(b, a, -b.Y / (a.Y - b.Y));
            distance = MathF.Min(distance, ray.DistanceTo(a, b));
        }
        return distance;
    }

    /// <summary>Componente cuya caja toca el rayo más cerca del ojo.</summary>
    public string? Pick(Ray ray)
    {
        string? best = null;
        float bestT = float.MaxValue;
        foreach (var p in Views.Layout.Placements)
            if (ray.HitBox(LocalBox(p), p.Position.ToNumerics(), p.RotationDegrees) is { } t && t < bestT) (best, bestT) = (p.Reference, t);
        return best;
    }

    /// <summary>Cable cuyo tubo roza el rayo: distancia a los tramos entre muestras de su eje, así que un cable largo responde en todo su recorrido.</summary>
    public string? PickWire(Ray ray)
    {
        string? best = null;
        float bestDistance = WirePickRadius;
        foreach (var w in Wires())
        {
            var from = w.Route.At(0).ToNumerics();
            for (var i = 1; i <= 48; i++)
            {
                var to = w.Route.At(i / 48f).ToNumerics();
                float d = ray.DistanceTo(from, to);
                if (d < bestDistance) (best, bestDistance) = (w.Id, d);
                from = to;
            }
        }
        return best;
    }

    /// <summary>Índice del vértice interior del cable seleccionado que toca el rayo (D3); los extremos no se ofrecen — los fijan los terminales.</summary>
    public int? WireVertexAt(Ray ray)
    {
        if (SelectedWire is not { } id || Views.Layout.Wires.FirstOrDefault(w => w.Id == id) is not { } wire) return null;
        if (AutoPlace3D.Route(wire, Views.Circuit, Views.Layout, _catalog) is not { } route) return null;
        int? best = null;
        float bestDistance = VertexPickRadius;
        for (var i = 1; i < route.Points.Count - 1; i++)
        {
            float d = ray.DistanceTo(route.Points[i].ToNumerics());
            if (d < bestDistance) (best, bestDistance) = (i - 1, d);
        }
        return best;
    }

    /// <summary>Vértices interiores de la ruta del cable seleccionado (D3): donde la App pinta los tiradores y donde el arrastre pica.</summary>
    public IReadOnlyList<Vector3> SelectedWireVertices()
    {
        if (VertexDrag is { } vd && _vertexDragPoints is { } dpts) return dpts;
        if (SelectedWire is not { } id || Views.Layout.Wires.FirstOrDefault(w => w.Id == id) is not { } wire) return [];
        if (AutoPlace3D.Route(wire, Views.Circuit, Views.Layout, _catalog) is not { } route) return [];
        return route.Points.Skip(1).Take(route.Points.Count - 2).ToList();
    }

    /// <summary>«Enderezar» sobre el cable seleccionado (D3): borra sus vértices arrastrados y vuelve al trazado calculado. Devuelve si había cable.</summary>
    public bool StraightenSelectedWire()
    {
        if (SelectedWire is not { } id) return false;
        Views.StraightenWire(id);
        AfterHistory();
        return true;
    }

    /// <summary>Empieza el arrastre de un vértice: copia los interiores actuales de la ruta como lista viva (los extremos siempre se re-resuelven).</summary>
    private void BeginVertexDrag((string WireId, int Index) v)
    {
        VertexDrag = v;
        if (Views.Layout.Wires.FirstOrDefault(w => w.Id == v.WireId) is { } wire &&
            AutoPlace3D.Route(wire, Views.Circuit, Views.Layout, _catalog) is { } route)
        {
            _vertexDragPoints = route.Points.Skip(1).Take(route.Points.Count - 2).ToList();
        }
        Revision++;
    }

    /// <summary>Arrastre en curso: el vértice sigue el rayo en su propio plano horizontal (conserva su altura).</summary>
    private void UpdateVertexDrag(Ray ray)
    {
        if (VertexDrag is not { } vd || _vertexDragPoints is not { } pts || vd.Index >= pts.Count) return;
        if (ray.HitPlaneY(pts[vd.Index].Y) is not { } d) return;
        var next = Vector3.From(ray.At(d));
        if ((next - pts[vd.Index]).Length > 1e-6f) { pts[vd.Index] = next; Revision++; }
    }

    private Aabb BoxOf(Placement p) => LocalBox(p).Placed(p.Position.ToNumerics(), p.RotationDegrees);

    /// <summary>Caja de la pieza en su propio marco; un cubo de 1 cm si el catálogo no trae medidas.</summary>
    private Aabb LocalBox(Placement p) =>
        _catalog.Find(Views.Circuit.Component(p.Reference).DefinitionId)?.Bounds ?? new Aabb(new Vector3(-0.005f, -0.005f, -0.005f), new Vector3(0.005f, 0.005f, 0.005f));

    /// <summary>Todas las patas caen en huecos válidos y libres; si no, deja el aviso.</summary>
    private bool Fits(Placement placement, ComponentDefinition def, string? except, int? legSpan)
    {
        if (Misfit(placement, def, except, legSpan) is { } reason) { Notice = reason; return false; }
        return true;
    }

    /// <summary>Por qué no cabe (pata fuera o hueco ocupado; suelta en la mesa, que pisa una protoboard u otra pieza suelta), o null si cabe.</summary>
    private string? Misfit(Placement placement, ComponentDefinition def, string? except, int? legSpan)
    {
        if (placement.Anchor is null)
        {
            // Por su rectángulo girado: a 45° la envolvente dejaría mesa muerta en las esquinas.
            if (AutoPlace3D.FloorOf(def, placement) is not { } floor) return null;
            if (Views.Layout.Boards.Any(b => floor.Overlaps(BoardSet.Floor(b)))) return "No cabe: pisa la protoboard.";
            return Views.Layout.Placements.FirstOrDefault(p => p.Reference != except && p.Anchor is null && floor.Overlaps(LocalBox(p).Floor(p.Position.ToNumerics(), p.RotationDegrees))) is { } other ? $"No cabe: pisa a {other.Reference}." : null;
        }

        var holes = AutoPlace3D.PinHoles(Board, placement, def, legSpan).ToList();
        if (!holes.All(x => Board.IsValid(x.Hole))) return "No cabe: alguna pata queda fuera de la protoboard.";
        // Un DIP con una fila sobre el riel de la 400: el riel tiene un hueco menos cada cinco y dos patas irían al mismo.
        if (holes.Select(x => x.Hole).Distinct().Count() != holes.Count) return "No cabe: dos patas caerían en el mismo hueco.";
        var occupied = AutoPlace3D.OccupiedHoles(Views.Circuit, Views.Layout, _catalog, except);
        return holes.FirstOrDefault(x => occupied.Contains(x.Hole)) is { Pin: not null } clash ? $"El hueco {clash.Hole} está ocupado." : null;
    }

    /// <summary>Cableando: la tira ya está en la red del origen (hueco o pata clavada). Colocando: el fantasma no cabe. Doblando una pata: ahí no puede ir. Lo demás siempre vale.</summary>
    private bool Blocked(Hole hole)
    {
        if (WireStart is { } start) return OriginHole(start) is { } origin && StripNets().Same(Board.NetOf(origin), Board.NetOf(hole));
        if (LegDrag is { } leg) return LegTarget(leg, hole, out _) is null;
        return Mode is EditorMode.Place or EditorMode.Move && Ghost is { } g && Placing is { } id && Misfit(g, _catalog.Get(id), Moving, SpanOf(Moving)) is not null;
    }

    /// <summary>El hueco de un terminal: el suyo, o el de la pata clavada; null si el pin está fuera de la protoboard.</summary>
    private Hole? OriginHole(Terminal t)
    {
        if (t.Hole is { } h) return h;
        var pin = t.Pin!.Value;
        if (Views.Layout.PlacementOf(pin.Component) is not { } p) return null;
        var hole = AutoPlace3D.PinHoles(Board, p, Views.Circuit, _catalog).FirstOrDefault(x => x.Pin == pin.Pin).Hole;
        return Board.IsValid(hole) ? hole : null;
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
        var uf = StripNets();
        int net = Board.NetOf(hole);
        return Board.Holes().Where(h => uf.Same(Board.NetOf(h), net)).ToList();
    }

    /// <summary>Las tiras y rieles unidos entre sí por cables hueco-hueco.</summary>
    private UnionFind<int> StripNets()
    {
        var uf = new UnionFind<int>();
        foreach (var w in Views.Layout.Wires)
            if (w.A.Hole is { } a && w.B.Hole is { } b && Board.IsValid(a) && Board.IsValid(b)) uf.Union(Board.NetOf(a), Board.NetOf(b));
        return uf;
    }

    private void AfterHistory()
    {
        if (!ReferenceEquals(_catalog, Views.Catalog))
        {
            _catalog = Views.Catalog;
            Live.SetCatalog(_catalog);
        }
        ClearConnectionSelection();
        Notice = Views.Notice;
        _selection.RemoveAll(r => Views.Layout.PlacementOf(r) is null);
        if (Selected is { } s && !_selection.Contains(s)) Selected = _selection.Count > 0 ? _selection[^1] : null;
        if (SelectedWire is { } w && Views.Layout.Wires.All(x => x.Id != w)) SelectedWire = null;
        WireStart = null;
        Changed();
    }

    private (CircuitViews Views, int Version) _analyzed = (null!, -1);
    private int _warningsVersion = -1;

    /// <summary>Repinta y, si el montaje cambió, recalcula avisos; la simulación solo se reinicia si cambió el Circuit.</summary>
    private void Changed()
    {
        Revision++;
        if (!ReferenceEquals(_analyzed.Views, Views) || _analyzed.Version != Views.ElectricalVersion) Analyze();
        // Un estímulo, un giro o un interruptor no rearman la simulación, pero sí cuentan para un paso «ajustar» de la guía.
        else if (_warningsVersion != Views.WarningsVersion || Guide is not null && _guideElectrical != Views.ElectricalVersion) AnalyzeWarnings();
    }

    private void Analyze()
    {
        Board = Views.Layout.NewBoard() ?? new Breadboard(BreadboardKind.Points830);
        // Lo resaltado bajo el ratón es del montaje de antes: un hueco de una placa que ya no está no se puede pintar.
        if (HoverHole is { } hover && !Board.IsValid(hover)) (HoverHole, HoverBlocked) = (null, false);
        HoverNet = HoverHole is { } hole ? NetHoles(hole) : [];
        _analyzed = (Views, Views.ElectricalVersion);
        AnalyzeWarnings();
        // Mover o añadir una placa, o mover una pieza suelta, sube la versión sin tocar el Circuit: la simulación sigue donde iba.
        string signature = CircuitSignature();
        if (signature == _simulated) return;
        _simulated = signature;
        Live.Set(Views.Circuit);
    }

    /// <summary>El Circuit con que está armada la simulación; null obliga a rearmar.</summary>
    private string? _simulated;

    private string CircuitSignature() => string.Join('|', Views.Circuit.Components) + '#' + string.Join('|', Views.Circuit.Wires);

    private int _analysisVersion, _appliedVersion;
    private readonly object _analysisLock = new();
    private GuideCache? _guideCache;

    /// <summary>Lo que decidió el último progreso: las redes solo cambian con ElectricalVersion, y aparte cuentan los colores de los cables y si hay errores.</summary>
    private sealed record GuideCache(Guide Guide, CircuitViews Views, int Electrical, string Colors, bool Errors, string Measured, GuideProgress Progress);

    /// <summary>Avisos y progreso de guía en un Task sobre la instantánea JSON del montaje (la siguiente edición muta el Assembly en el sitio). Cada cambio sube la versión: el cálculo que la ve superada se abandona y un resultado viejo nunca pisa uno más nuevo. El progreso se reutiliza mientras no cambie nada de lo que mira.</summary>
    private void AnalyzeWarnings()
    {
        _warningsVersion = Views.WarningsVersion;
        _guideElectrical = Views.ElectricalVersion;
        int version = Interlocked.Increment(ref _analysisVersion);
        string json = Views.Snapshot;
        var guide = Guide;
        var views = Views;
        int electrical = Views.ElectricalVersion;
        var readings = new Dictionary<int, double>(_guideReadings);
        string measured = string.Join(",", readings.Select(r => $"{r.Key}:{(guide is { } gg && r.Key < gg.Steps.Count && GuideRunner.InRange(gg.Steps[r.Key], r.Value) ? 1 : 0)}"));
        Analysis = Task.Run(() =>
        {
            try
            {
                var a = AssemblyJson.Read(json);
                AssemblyJson.DropUnknown(a, _catalog);
                if (version != Volatile.Read(ref _analysisVersion)) return;
                var warnings = CircuitAnalysis.Warnings(a.Circuit, _catalog, a.Layout3D);
                GuideProgress? progress = null;
                if (guide is { } g)
                {
                    string colors = string.Join(",", a.Layout3D.Wires.Select(w => w.Color));
                    bool errors = warnings.Any(w => w.Severity == Severity.Error);
                    var cache = _guideCache;
                    progress = cache is not null && ReferenceEquals(cache.Guide, g) && ReferenceEquals(cache.Views, views) && cache.Electrical == electrical && cache.Colors == colors && cache.Errors == errors && cache.Measured == measured
                        ? cache.Progress
                        : GuideRunner.Evaluate(g, a.Circuit, _catalog, a.Layout3D, warnings, readings);
                    _guideCache = new GuideCache(g, views, electrical, colors, errors, measured, progress);
                }
                lock (_analysisLock)
                {
                    if (version < _appliedVersion) return;
                    _appliedVersion = version;
                    Warnings = warnings;
                    GuideProgress = progress;
                }
                Analyzed?.Invoke();
            }
            // Un fallo del análisis no se traga: deja el aviso degradado AVISOS_FALLO en vez de una lista vacía en silencio (M17).
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
                lock (_analysisLock)
                {
                    if (version < _appliedVersion) return;
                    _appliedVersion = version;
                    Warnings = [CircuitAnalysis.AnalysisFailed(ex)];
                    GuideProgress = null;
                }
                Analyzed?.Invoke();
            }
        });
    }

    /// <summary>«Arreglar» de un aviso (<see cref="WarningFixes"/>) en un paso de deshacer; false con el motivo en <see cref="Notice"/>.</summary>
    public bool Fix(CircuitWarning warning)
    {
        Notice = WarningFixes.Apply(Views, warning);
        if (Notice is not null) { Revision++; return false; }
        AfterHistory();
        return true;
    }

    /// <summary>Selecciona un cable físico por su id (desde el panel Avisos); null o un id que no existe deselecciona.</summary>
    public void SelectWire(string? wireId)
    {
        SelectedWire = wireId is { } id && Views.Layout.Wires.Any(w => w.Id == id) ? id : null;
        Select(null);
        Revision++;
    }

    /// <summary>Selecciona la red de una fila sin editar el montaje ni añadir un paso a deshacer.</summary>
    public void SelectConnection(Terminal terminal)
    {
        Select(null);
        SelectedWire = null;
        Schematic.SelectReference(null);
        SelectedConnection = terminal;
        Revision++;
    }

    internal void ClearConnectionSelection()
    {
        if (SelectedConnection is null) return;
        SelectedConnection = null;
        Revision++;
    }
}
