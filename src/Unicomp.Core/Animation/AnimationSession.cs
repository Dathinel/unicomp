// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Rodaje.Core.Timing;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Animation;

/// <summary>Qué claves inserta «I» en lo elegido.</summary>
public enum KeyKind { LocationRotation, Location, Rotation, Visible, Hidden }

public enum TimelineRowKind { Summary, Channel }

/// <summary>Una fila de la hoja de claves: un objeto (con todas sus claves) o uno de sus canales. <see cref="Missing"/>: el objeto ya no existe en el montaje.</summary>
public sealed record TimelineRow(TimelineRowKind Kind, string Target, string Label, string Property, int Index, bool Missing, int KeyCount);

/// <summary>
/// La animación del montaje vista desde el editor (ronda A1): el reloj, el autoclave, la selección de claves, las filas del panel, la pose
/// de cada objeto en el cabezal y la cámara que manda. Lee el montaje y nunca lo escribe (D-001): todas las ediciones van por
/// <see cref="Sync.CircuitViews.EditAnimation"/>, un paso de deshacer cada una. Sin ventanas: lo que el panel hace con el ratón son llamadas a esta clase.
/// </summary>
public sealed class AnimationSession
{
    /// <summary>El objeto de las propiedades que son de toda la escena.</summary>
    public const string SceneTarget = "escena";

    private readonly EditorSession _owner;
    private readonly HashSet<KeyRef> _selection = [];
    private IReadOnlyList<ClipKey> _clipboard = [];
    private long? _lastWall;
    private Sync.CircuitViews? _views;
    private (AnimationModel? Model, int Version, long Ticks, Dictionary<string, TargetPose> Pose) _cache = (null, -1, long.MinValue, []);
    private (AnimationModel? Model, int Version, AnimationSampler Sampler, Dictionary<(string, string), int> Masks)? _built;

    public AnimationSession(EditorSession owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        _owner = owner;
    }

    private readonly AnimationTransport _transport = new();

    /// <summary>El reloj, siempre con la tasa y el rango del montaje de ahora (tras abrir otro, deshacer o editarlos).</summary>
    public AnimationTransport Transport
    {
        get
        {
            Sync();
            return _transport;
        }
    }

    /// <summary>El panel de animación está abierto: la escena enseña la pose animada. Cerrado, el montaje se ve tal cual.</summary>
    public bool Open { get; set; }

    /// <summary>Autoclave (el botón rojo): mover o girar una pieza en el 3D inserta clave en el cuadro actual en vez de mover el montaje.</summary>
    public bool AutoKey { get; set; }

    /// <summary>Ver por la cámara que manda en el cabezal (Num 0).</summary>
    public bool LookThrough { get; set; }

    /// <summary>La cámara elegida en el panel: a la que «I» pone claves si no hay piezas elegidas y a la que Ctrl+B liga al marcador.</summary>
    public string? ActiveCameraId { get; set; }

    /// <summary>La cámara orbital del lienzo: de ella salen las cámaras nuevas y las claves de cámara. La pone la App.</summary>
    public OrbitCamera? ViewCamera { get; set; }

    /// <summary>Las piezas elegidas en la pestaña Mecánica (ids de MechPart); la App las pone. Vacío en Montaje.</summary>
    public Func<IReadOnlyCollection<string>> MechanicsSelection { get; set; } = () => [];

    /// <summary>Cuadro de la vista Curvas o Hoja de claves: la que enseña el panel (lo guarda la sesión para que sobreviva a cambiar de pestaña).</summary>
    public bool ShowCurves { get; set; }

    private int _selectionVersion;

    /// <summary>Cambia cuando cambia la selección de claves: el panel sabe cuándo repintar los rombos elegidos.</summary>
    public int SelectionVersion
    {
        get
        {
            Sync();
            return _selectionVersion;
        }
    }

    public IReadOnlySet<KeyRef> Selection
    {
        get
        {
            Sync();
            return _selection;
        }
    }

    /// <summary>Un aviso para la barra de estado tras la última orden («R1 está animada: activa el autoclave»), o null.</summary>
    public string? Notice { get; private set; }

    private Sync.CircuitViews Views => _owner.Views;

    public AnimationModel? Model
    {
        get
        {
            Sync();
            return Views.Assembly.Animation;
        }
    }

    /// <summary>Hay algo que evaluar y el panel está abierto: la escena enseña la pose.</summary>
    public bool Evaluating => Open && Model is { Actions.Count: > 0 };

    /// <summary>Cambia con cada edición, deshacer, rehacer o apertura: el panel sabe cuándo redibujar las filas.</summary>
    public int Version => HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Views), Views.AnimationVersion);

    /// <summary>Tras abrir otro montaje o deshacer: el reloj toma la tasa y el rango del montaje y la selección suelta lo que ya no existe.</summary>
    private (Sync.CircuitViews? Views, AnimationModel? Model, int Version) _synced;

    private void Sync()
    {
        var model = Views.Assembly.Animation;
        // Barato en cada cuadro: el trabajo solo se hace si cambió el montaje, su animación o una edición.
        if (_synced == (Views, model, Views.AnimationVersion)) return;
        _synced = (Views, model, Views.AnimationVersion);
        if (!ReferenceEquals(Views, _views))
        {
            _views = Views;
            _selection.Clear();
            _selectionVersion++;
            ActiveCameraId = null;
        }
        if (model is null)
        {
            if (_transport.Rate != Rational.Fps30 || _transport.Range != new TimeRange(0, 10 * Time.TicksPerSecond)) _transport.Configure(Rational.Fps30, new TimeRange(0, 10 * Time.TicksPerSecond));
            return;
        }
        if (!_transport.Rate.Equals(model.FrameRate) || _transport.Range != model.Range) _transport.Configure(model.FrameRate, model.Range);
        if (_selection.Count > 0 && _selection.RemoveWhere(k => AnimationEdit.Channel(model, k.Target, k.Property, k.Index)?.Keys.Exists(x => x.Time == k.Time) != true) > 0) _selectionVersion++;
        if (ActiveCameraId is { } id && model.Cameras.All(c => c.Id != id)) ActiveCameraId = null;
    }

    // --- Reloj ---

    /// <summary>Espacio: reproduce o para. <paramref name="wall"/> es <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.</summary>
    public void TogglePlay(long wall)
    {
        Sync();
        if (Transport.Playing) { Transport.Pause(); _lastWall = null; }
        else { Transport.Play(AnimationTransport.FromStopwatch(wall)); _lastWall = AnimationTransport.FromStopwatch(wall); }
        _owner.Touch();
    }

    /// <summary>Un cuadro del bucle de pintado: avanza el cabezal con el tiempo de pared. Devuelve si hay que repintar.</summary>
    public bool Tick(long wall)
    {
        if (!Transport.Playing) return false;
        long now = AnimationTransport.FromStopwatch(wall);
        long elapsed = now - (_lastWall ?? now);
        _lastWall = now;
        bool moved = Transport.Advance(elapsed, now);
        if (!Transport.Playing) _lastWall = null;
        return moved;
    }

    public void Seek(long ticks)
    {
        Sync();
        Transport.Seek(ticks);
        _owner.Touch();
    }

    /// <summary>Mayús+←: para y va al primer cuadro.</summary>
    public void GoToStart()
    {
        Sync();
        _lastWall = null;
        _transport.Pause();
        _transport.Seek(_transport.Range.Start);
        _owner.Touch();
    }

    /// <summary>Mayús+→: para y va al último cuadro.</summary>
    public void GoToEnd()
    {
        Sync();
        _lastWall = null;
        _transport.Pause();
        _transport.SeekFrame(_transport.LastFrame);
        _owner.Touch();
    }

    public void StepFrames(long frames)
    {
        Sync();
        _lastWall = null;
        Transport.StepFrames(frames);
        _owner.Touch();
    }

    /// <summary>↑ y ↓: al cuadro de la clave siguiente o anterior (de lo elegido o, sin elegir, de todo). Devuelve si había.</summary>
    public bool JumpToKey(bool next)
    {
        if (Model is not { } model) return false;
        var targets = KeyTargets();
        long from = Transport.FrameStartTicks;
        long? to = next ? AnimationEdit.NextKeyTime(model, from, targets) : AnimationEdit.PreviousKeyTime(model, from, targets);
        if (to is null) return false;
        Transport.Pause();
        Transport.Seek(to.Value);
        _owner.Touch();
        return true;
    }

    // --- Filas ---

    private HashSet<string>? KeyTargets()
    {
        var targets = ChosenTargets().Select(t => t.Target).ToHashSet(StringComparer.Ordinal);
        return targets.Count == 0 ? null : targets;
    }

    public bool TargetExists(string target) =>
        target == SceneTarget || Views.Circuit.ByUid(target) is not null || Views.Assembly.Mechanics.Parts.Exists(p => p.Id == target) || Model?.Cameras.Exists(c => c.Id == target) == true
        || Views.Layout.Wires.Exists(w => w.Id == target);

    public string TargetLabel(string target)
    {
        if (target == SceneTarget) return "Escena";
        if (Views.Circuit.ByUid(target) is { } component) return component.Reference;
        if (Views.Assembly.Mechanics.Parts.Find(p => p.Id == target) is { } part) return string.IsNullOrEmpty(part.Name) ? part.Id : $"{part.Id} · {part.Name}";
        if (Model?.Cameras.Find(c => c.Id == target) is { } camera) return "Cámara · " + camera.Name;
        if (Views.Layout.Wires.Exists(w => w.Id == target)) return "Cable " + target;
        return "falta " + target;
    }

    public static string ChannelLabel(string property, int index)
    {
        string axis = index switch { 0 => "X", 1 => "Y", 2 => "Z", _ => index.ToString(CultureInfo.InvariantCulture) };
        return property switch
        {
            AnimProperties.Location => "Ubicación " + axis,
            AnimProperties.Rotation => "Rotación " + (index switch { 0 => "W", 1 => "X", 2 => "Y", 3 => "Z", _ => axis }),
            AnimProperties.RotationEuler => "Rotación " + axis + " (°)",
            AnimProperties.Visible => "Visible",
            AnimProperties.Opacity => "Opacidad",
            AnimProperties.Grow => "Crecer",
            _ => $"{property}[{index}]",
        };
    }

    /// <summary>Las filas de la hoja de claves: cada objeto animado y, debajo, sus canales.</summary>
    public IReadOnlyList<TimelineRow> Rows()
    {
        var rows = new List<TimelineRow>();
        if (Model is not { } model) return rows;
        foreach (var action in model.Actions)
        {
            bool missing = !TargetExists(action.Target);
            rows.Add(new TimelineRow(TimelineRowKind.Summary, action.Target, TargetLabel(action.Target), "", 0, missing, action.Channels.SelectMany(c => c.Keys.Select(k => k.Time)).Distinct().Count()));
            foreach (var channel in action.Channels)
                rows.Add(new TimelineRow(TimelineRowKind.Channel, action.Target, ChannelLabel(channel.Property, channel.Index), channel.Property, channel.Index, missing, channel.Keys.Count));
        }
        return rows;
    }

    // --- Selección ---

    public void SelectKeys(IEnumerable<KeyRef> keys, bool extend = false)
    {
        if (!extend) _selection.Clear();
        foreach (var k in keys) _selection.Add(k);
        _selectionVersion++;
        _owner.Touch();
    }

    /// <summary>A: elige todas las claves.</summary>
    public void SelectAllKeys() => SelectKeys(AnimationEdit.Keys(Model ?? new AnimationModel()).ToList());

    public void ToggleKey(KeyRef key)
    {
        if (!_selection.Remove(key)) _selection.Add(key);
        _selectionVersion++;
        _owner.Touch();
    }

    public void ClearSelection()
    {
        if (_selection.Count == 0) return;
        _selection.Clear();
        _selectionVersion++;
        _owner.Touch();
    }

    /// <summary>Las claves de un objeto (todas sus filas) a ese tick: el rombo de la fila resumen.</summary>
    public IReadOnlyList<KeyRef> KeysOfObjectAt(string target, long time) =>
        [.. AnimationEdit.Keys(Model ?? new AnimationModel(), new HashSet<string> { target }).Where(k => k.Time == time)];

    // --- Lo que se anima ahora ---

    /// <summary>Los objetos que «I» y el portapapeles tocan: las piezas elegidas y, si no hay, la cámara elegida en el panel.</summary>
    private List<(string Target, string Kind)> ChosenTargets()
    {
        var list = new List<(string, string)>();
        foreach (string reference in _owner.Selection)
            if (Views.Circuit.Components.Find(c => c.Reference == reference) is { Uid.Length: > 0 } c) list.Add((c.Uid, "component"));
        foreach (string id in MechanicsSelection())
            if (Views.Assembly.Mechanics.Parts.Exists(p => p.Id == id)) list.Add((id, "part"));
        if (list.Count == 0 && ActiveCameraId is { } cam && Model?.Cameras.Exists(c => c.Id == cam) == true) list.Add((cam, "camera"));
        return list;
    }

    /// <summary>Ubicación (mm) y giro de un objeto como se ve ahora: la pose animada si el panel está abierto y la tiene, y si no el montaje.</summary>
    private (Vec3 Location, Quaternion Rotation)? CurrentPose(string target, string kind)
    {
        (Vec3, Quaternion)? baseline = kind switch
        {
            "component" => Views.Circuit.ByUid(target) is { } c && Views.Layout.PlacementOf(c.Reference) is { } p
                ? (new Vec3(p.Position.X, p.Position.Y, p.Position.Z) * 1000f, Quaternion.CreateFromAxisAngle(Vec3.UnitY, p.RotationDegrees * MathF.PI / 180f)) : null,
            "part" => Views.Assembly.Mechanics.Parts.Find(x => x.Id == target) is { } part
                ? (new Vec3(part.Pose.Position.X, part.Pose.Position.Y, part.Pose.Position.Z), new Quaternion(part.Pose.Qx, part.Pose.Qy, part.Pose.Qz, part.Pose.Qw)) : null,
            "camera" => ViewCamera is { } view ? CameraKeyOf(ViewPoint.From(view)) : null,
            _ => null,
        };
        if (baseline is not { } b) return null;
        if (PoseOf(target) is { } pose && kind != "camera") return (pose.LocationOver(b.Item1), pose.HasRotation ? pose.Rotation : b.Item2);
        return b;
    }

    private static (Vec3, Quaternion) CameraKeyOf(ViewPoint view) => (view.Eye * 1000f, view.Orientation());

    /// <summary>I: inserta claves en el cuadro actual, de lo elegido, con lo que se ve ahora. Un solo paso de deshacer. Devuelve cuántos objetos recibieron claves.</summary>
    public int InsertKey(KeyKind kind)
    {
        Sync();
        var targets = ChosenTargets();
        if (targets.Count == 0)
        {
            Notice = "Elige una pieza o una cámara para insertar la clave.";
            _owner.Touch();
            return 0;
        }
        long at = Transport.FrameStartTicks;
        var plan = new List<(string Target, Vec3 Location, Quaternion Rotation)>();
        foreach (var (target, targetKind) in targets)
        {
            if (kind is KeyKind.Visible or KeyKind.Hidden) { plan.Add((target, default, default)); continue; }
            if (CurrentPose(target, targetKind) is { } p) plan.Add((target, p.Location, p.Rotation));
        }
        if (plan.Count == 0) return 0;
        string names = string.Join(", ", plan.Select(p => TargetLabel(p.Target)));
        Edit($"clave en {names}", model =>
        {
            foreach (var (target, location, rotation) in plan)
            {
                if (kind is KeyKind.LocationRotation or KeyKind.Location) KeyLocation(model, target, at, location);
                if (kind is KeyKind.LocationRotation or KeyKind.Rotation) KeyRotation(model, target, at, rotation);
                if (kind is KeyKind.Visible or KeyKind.Hidden) AnimationEdit.InsertKey(model, target, AnimProperties.Visible, 0, at, kind == KeyKind.Visible ? 1 : 0, KeyInterpolation.Constant);
            }
        });
        Notice = null;
        return plan.Count;
    }

    private static void KeyLocation(AnimationModel model, string target, long at, Vec3 mm)
    {
        AnimationEdit.InsertKey(model, target, AnimProperties.Location, 0, at, mm.X);
        AnimationEdit.InsertKey(model, target, AnimProperties.Location, 1, at, mm.Y);
        AnimationEdit.InsertKey(model, target, AnimProperties.Location, 2, at, mm.Z);
    }

    private static void KeyRotation(AnimationModel model, string target, long at, Quaternion q)
    {
        // Mismo hemisferio que la clave anterior: así el camino corto del slerp es el giro que se quiso.
        if (AnimationEdit.Channel(model, target, AnimProperties.Rotation, 0)?.Keys.LastOrDefault(k => k.Time < at) is { } w)
        {
            double? Component(int index) => AnimationEdit.Channel(model, target, AnimProperties.Rotation, index)?.Keys.Find(k => k.Time == w.Time)?.Value;
            if (Component(1) is { } x && Component(2) is { } y && Component(3) is { } z && Quaternion.Dot(new Quaternion((float)x, (float)y, (float)z, (float)w.Value), q) < 0) q = -q;
        }
        AnimationEdit.InsertKey(model, target, AnimProperties.Rotation, 0, at, q.W);
        AnimationEdit.InsertKey(model, target, AnimProperties.Rotation, 1, at, q.X);
        AnimationEdit.InsertKey(model, target, AnimProperties.Rotation, 2, at, q.Y);
        AnimationEdit.InsertKey(model, target, AnimProperties.Rotation, 3, at, q.Z);
    }

    /// <summary>
    /// Autoclave: la pieza se soltó en esa posición (metros; null si solo se giró) y con ese giro. Inserta las claves en el cuadro actual; si la
    /// pieza no tenía animación y el cuadro no es el primero, también guarda su posición del montaje en el primero (Blender no lo hace: aquí
    /// evita que salte al inicio). Devuelve false si el autoclave está apagado, la pieza no se puede animar o aún no está colocada (sin sitio
    /// en el montaje no se vería: primero se coloca, como sin autoclave).
    /// </summary>
    public bool AutoKeyPlacement(string reference, Core.Geometry.Vector3? position, float yawDegrees)
    {
        if (!AutoKey || Views.Circuit.Components.Find(c => c.Reference == reference) is not { Uid.Length: > 0 } component) return false;
        if (Views.Layout.PlacementOf(reference) is not { } layout) return false;
        Sync();
        long at = Transport.FrameStartTicks, first = Transport.FirstFrameTicks;
        var q = Quaternion.CreateFromAxisAngle(Vec3.UnitY, yawDegrees * MathF.PI / 180f);
        bool hadRotation = Model is { } m && AnimationEdit.Channel(m, component.Uid, AnimProperties.Rotation, 0) is not null;
        bool turned = Math.Abs(((yawDegrees - layout.RotationDegrees) % 360 + 540) % 360 - 180) > 0.01f;
        bool animated = Model is { } model && AnimationEdit.ActionOf(model, component.Uid) is not null;
        bool rotation = position is null || turned || hadRotation;
        Edit($"mover {reference} (clave)", model =>
        {
            if (!animated && at > first)
            {
                var start = layout;
                if (position is not null) KeyLocation(model, component.Uid, first, new Vec3(start.Position.X, start.Position.Y, start.Position.Z) * 1000f);
                if (rotation) KeyRotation(model, component.Uid, first, Quaternion.CreateFromAxisAngle(Vec3.UnitY, start.RotationDegrees * MathF.PI / 180f));
            }
            if (position is { } p) KeyLocation(model, component.Uid, at, new Vec3(p.X, p.Y, p.Z) * 1000f);
            if (rotation) KeyRotation(model, component.Uid, at, q);
        });
        Notice = null;
        return true;
    }

    /// <summary>La pieza tiene claves de posición o giro (moverla sin autoclave no se vería).</summary>
    public bool IsAnimated(string reference) =>
        Evaluating && Views.Circuit.Components.Find(c => c.Reference == reference) is { Uid.Length: > 0 } component
        && Model is { } model && AnimationEdit.ActionOf(model, component.Uid) is { } action
        && action.Channels.Exists(c => c.Property is AnimProperties.Location or AnimProperties.Rotation or AnimProperties.RotationEuler);

    // --- Ediciones de claves ---

    private void Edit(string label, Action<AnimationModel> change)
    {
        Views.EditAnimation(label, change);
        Sync();
        _owner.Touch();
    }

    /// <summary>Alt+I y Supr: borra las claves elegidas (o, con <paramref name="atCursor"/>, las de lo elegido en el cuadro actual). Devuelve cuántas.</summary>
    public int DeleteKeys(bool atCursor = false)
    {
        if (Model is not { } model) return 0;
        var doomed = atCursor
            ? AnimationEdit.Keys(model, KeyTargets()).Where(k => k.Time == Transport.FrameStartTicks).ToList()
            : _selection.ToList();
        if (doomed.Count == 0) return 0;
        Edit($"borrar {doomed.Count} {(doomed.Count == 1 ? "clave" : "claves")}", m => AnimationEdit.DeleteKeys(m, doomed));
        _selection.ExceptWith(doomed);
        _selectionVersion++;
        return doomed.Count;
    }

    /// <summary>Mueve las claves elegidas (arrastre en la hoja de claves o en Curvas). La selección las sigue.</summary>
    public void MoveSelected(long dt, double dv = 0)
    {
        if (_selection.Count == 0 || dt == 0 && dv == 0) return;
        var chosen = _selection.ToList();
        IReadOnlyList<KeyRef> moved = [];
        Edit(dt != 0 ? "mover claves en el tiempo" : "mover claves", m => moved = AnimationEdit.MoveKeys(m, chosen, dt, dv));
        _selection.Clear();
        _selection.UnionWith(moved);
        _selectionVersion++;
    }

    /// <summary>Escala el tiempo de las claves elegidas respecto al cabezal.</summary>
    public void ScaleSelected(double factor)
    {
        if (_selection.Count == 0) return;
        var chosen = _selection.ToList();
        long pivot = Transport.FrameStartTicks;
        IReadOnlyList<KeyRef> moved = [];
        Edit("escalar claves en el tiempo", m => moved = AnimationEdit.ScaleKeys(m, chosen, pivot, factor));
        _selection.Clear();
        _selection.UnionWith(moved);
        _selectionVersion++;
    }

    public void SetInterpolation(KeyInterpolation interp)
    {
        if (_selection.Count == 0) return;
        var chosen = _selection.ToList();
        Edit("interpolación de las claves", m => AnimationEdit.SetInterpolation(m, chosen, interp));
    }

    public void SetHandleType(HandleType type)
    {
        if (_selection.Count == 0) return;
        var chosen = _selection.ToList();
        Edit("manejadores de las claves", m => AnimationEdit.SetHandleType(m, chosen, type));
    }

    public void SetValue(KeyRef key, double value) => Edit("valor de la clave", m => AnimationEdit.SetValue(m, key, value));

    public void SetHandle(KeyRef key, bool left, long time, double value) => Edit("manejador de la clave", m => AnimationEdit.SetHandle(m, key, left, time, value));

    /// <summary>Extrapolación (constante, lineal o ciclo) de los canales de las propiedades de las claves elegidas; el ciclo repite el tramo, como el modificador Ciclos de Blender.</summary>
    public void SetExtrapolationOfSelection(Extrapolation extrapolation)
    {
        var chosen = _selection.Select(k => (k.Target, k.Property)).Distinct().ToList();
        if (chosen.Count == 0) return;
        Edit("extrapolación de los canales", m => { foreach (var (target, property) in chosen) AnimationEdit.SetExtrapolation(m, target, property, extrapolation); });
    }

    public void SetExtrapolation(string target, string property, Extrapolation extrapolation) =>
        Edit("extrapolación", m => AnimationEdit.SetExtrapolation(m, target, property, extrapolation));

    /// <summary>Ctrl+C.</summary>
    public int Copy()
    {
        if (Model is not { } model) return 0;
        _clipboard = AnimationEdit.Copy(model, _selection);
        return _clipboard.Count;
    }

    /// <summary>Ctrl+V: pega con la primera clave en el cuadro actual (en la pieza elegida si lo copiado era de un solo objeto).</summary>
    public int Paste()
    {
        if (_clipboard.Count == 0) return 0;
        string? to = ChosenTargets() is [var only] ? only.Target : null;
        long at = Transport.FrameStartTicks;
        IReadOnlyList<KeyRef> pasted = [];
        Edit("pegar claves", m => pasted = AnimationEdit.Paste(m, _clipboard, at, to));
        _selection.Clear();
        _selection.UnionWith(pasted);
        _selectionVersion++;
        return pasted.Count;
    }

    // --- Marcadores y cámaras ---

    /// <summary>M: un marcador en el cuadro actual (si ya hay uno, se quita: como en Blender, M de nuevo no apila).</summary>
    public void ToggleMarker()
    {
        long at = Transport.FrameStartTicks;
        bool has = Model?.Markers.Exists(m => m.Time == at) == true;
        Edit(has ? "quitar el marcador" : "marcador", m =>
        {
            if (has) AnimationEdit.RemoveMarker(m, at); else AnimationEdit.AddMarker(m, at);
        });
    }

    public void RenameMarker(long time, string name) => Edit("renombrar el marcador", m => AnimationEdit.RenameMarker(m, time, name));

    public void MoveMarker(long time, long to) => Edit("mover el marcador", m => AnimationEdit.MoveMarker(m, time, to));

    /// <summary>Añade una cámara con la vista del lienzo y le pone la primera clave en el cuadro actual. Es la elegida.</summary>
    public AnimCamera? AddCameraFromView()
    {
        if (ViewCamera is not { } view) return null;
        AnimCamera? camera = null;
        long at = Transport.FrameStartTicks;
        var (location, rotation) = CameraKeyOf(ViewPoint.From(view));
        float fov = view.FieldOfView;
        Edit("cámara desde la vista", m =>
        {
            camera = AnimationEdit.AddCamera(m, lens: new CameraLens(FocalLength: 36 / (2 * Math.Tan(fov / 2))));
            KeyLocation(m, camera.Id, at, location);
            KeyRotation(m, camera.Id, at, rotation);
        });
        ActiveCameraId = camera?.Id;
        return camera;
    }

    public void RemoveCamera(string id) => Edit("quitar la cámara", m => AnimationEdit.RemoveCamera(m, id));

    /// <summary>Ctrl+B: liga la cámara elegida al marcador del cuadro actual (lo crea). Devuelve false si no hay cámara elegida.</summary>
    public bool BindCameraToMarker()
    {
        if (ActiveCameraId is not { } id || Model?.Cameras.Exists(c => c.Id == id) != true)
        {
            Notice = "Elige una cámara en el panel (o añade una desde la vista) para ligarla al marcador.";
            _owner.Touch();
            return false;
        }
        long at = Transport.FrameStartTicks;
        Edit("cámara del marcador", m => AnimationEdit.BindCamera(m, at, id));
        Notice = null;
        return true;
    }

    public void SetDuration(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0.1) return;
        long end = Time.FromSeconds(seconds).Ticks;
        Edit("duración de la animación", m => m.Range = new TimeRange(m.Range.Start, Math.Max(m.Range.Start + Time.TicksPerSecond / 100, end)));
    }

    public void SetFrameRate(Rational rate) => Edit("tasa de cuadros", m => m.FrameRate = rate);

    // --- Pose ---

    private void EnsureBuilt()
    {
        var model = Views.Assembly.Animation;
        if (_built is { } b && ReferenceEquals(b.Model, model) && b.Version == Views.AnimationVersion) return;
        var masks = new Dictionary<(string, string), int>();
        if (model is not null)
            foreach (var action in model.Actions)
                foreach (var channel in action.Channels)
                    masks[(action.Target, channel.Property)] = masks.GetValueOrDefault((action.Target, channel.Property)) | 1 << channel.Index;
        _built = (model, Views.AnimationVersion, new AnimationSampler(model ?? new AnimationModel()), masks);
        _cache = (null, -1, long.MinValue, []);
    }

    /// <summary>El tick en que se evalúa lo que se ve: entre cuadros mientras reproduce y el cuadro exacto parado.</summary>
    public long EvaluatedTicks => OfflineTicks ?? (Transport.Playing ? Transport.Ticks : Transport.FrameStartTicks);

    /// <summary>Instante exacto en una sesión aislada de exportación; null usa el cabezal de la interfaz.</summary>
    public long? OfflineTicks { get; set; }

    /// <summary>Dibuja las trayectorias del explosionado en la vista y en el render.</summary>
    public bool ShowTrails { get; set; }

    /// <summary>Lo que la animación manda sobre ese objeto en el cabezal; null si el panel está cerrado o no tiene claves.</summary>
    public TargetPose? PoseOf(string target)
    {
        if (!Evaluating) return null;
        return PoseAt(EvaluatedTicks).GetValueOrDefault(target);
    }

    /// <summary>La pose de todos los objetos animados en ese tick (con el panel abierto o no): la que usan la vista previa y el render.</summary>
    public IReadOnlyDictionary<string, TargetPose> PoseAt(long ticks)
    {
        Sync();
        EnsureBuilt();
        var (model, version, sampler, masks) = _built!.Value;
        if (_cache.Model == model && _cache.Version == version && _cache.Ticks == ticks) return _cache.Pose;
        var pose = new Dictionary<string, TargetPose>(StringComparer.Ordinal);
        foreach (var v in sampler.Sample(ticks))
        {
            if (!pose.TryGetValue(v.Target, out var target)) pose[v.Target] = target = new TargetPose();
            int mask = masks.GetValueOrDefault((v.Target, v.Property));
            switch (v.Property)
            {
                case AnimProperties.Location:
                    target.Location = new Vec3((float)v.Value[0], v.Value.Length > 1 ? (float)v.Value[1] : 0, v.Value.Length > 2 ? (float)v.Value[2] : 0);
                    target.LocationMask = mask & 7;
                    break;
                case AnimProperties.Rotation when (mask & 15) == 15 && v.Value.Length >= 4:
                    target.Rotation = new Quaternion((float)v.Value[1], (float)v.Value[2], (float)v.Value[3], (float)v.Value[0]);
                    target.HasRotation = true;
                    break;
                case AnimProperties.RotationEuler when (mask & 7) == 7 && v.Value.Length >= 3 && !target.HasRotation:
                    // Euler XYZ de Blender: primero X, luego Y, luego Z.
                    const double ToRad = Math.PI / 180;
                    target.Rotation = Quaternion.CreateFromAxisAngle(Vec3.UnitZ, (float)(v.Value[2] * ToRad)) * Quaternion.CreateFromAxisAngle(Vec3.UnitY, (float)(v.Value[1] * ToRad)) * Quaternion.CreateFromAxisAngle(Vec3.UnitX, (float)(v.Value[0] * ToRad));
                    target.HasRotation = true;
                    break;
                case AnimProperties.Visible:
                    target.Visible = v.Value.Length > 0 && v.Value[0] >= 0.5;
                    break;
                case AnimProperties.Opacity:
                    target.Opacity = v.Value.Length > 0 ? Math.Clamp(v.Value[0], 0, 1) : null;
                    break;
                case AnimProperties.Grow:
                    target.Grow = v.Value.Length > 0 ? Math.Clamp(v.Value[0], 0, 1) : null;
                    break;
            }
        }
        _cache = (model, version, ticks, pose);
        return pose;
    }

    // --- Cámara ---

    /// <summary>La cámara que manda en el cabezal (la del último marcador ligado), o null.</summary>
    public AnimCamera? CameraAtCursor => Model is { } model ? AnimationEdit.ActiveCamera(model, EvaluatedTicks) : null;

    /// <summary>Desde dónde mira la cámara que manda en el cabezal; <paramref name="sceneCenter"/> (metros) es adonde mira una cámara sin giro ni objetivo. Null si no hay cámara o no tiene claves de posición.</summary>
    public ViewPoint? CameraView(Vec3 sceneCenter)
    {
        if (CameraAtCursor is not { } camera || PoseAt(EvaluatedTicks).GetValueOrDefault(camera.Id) is not { LocationMask: 7 } pose) return null;
        var eye = pose.Location / 1000f;
        Vec3 target;
        if (camera.Target is { } what && PositionOf(what) is { } looked) target = looked;
        else if (pose.HasRotation)
        {
            float distance = camera.Lens.FocusDistance > 0 ? (float)camera.Lens.FocusDistance / 1000f : Math.Max(0.05f, Vec3.Distance(eye, sceneCenter));
            target = eye + ViewPoint.Forward(pose.Rotation) * distance;
        }
        else target = sceneCenter;
        return new ViewPoint(eye, target, ViewPoint.FovOf(camera.Lens));
    }

    /// <summary>Dónde está (metros) un objeto del montaje con la animación puesta.</summary>
    private Vec3? PositionOf(string target)
    {
        var pose = PoseAt(EvaluatedTicks).GetValueOrDefault(target);
        if (Views.Circuit.ByUid(target) is { } c && Views.Layout.PlacementOf(c.Reference) is { } p)
            return (pose?.LocationOver(new Vec3(p.Position.X, p.Position.Y, p.Position.Z) * 1000f) ?? new Vec3(p.Position.X, p.Position.Y, p.Position.Z) * 1000f) / 1000f;
        if (Views.Assembly.Mechanics.Parts.Find(x => x.Id == target) is { } part)
            return (pose?.LocationOver(new Vec3(part.Pose.Position.X, part.Pose.Position.Y, part.Pose.Position.Z)) ?? new Vec3(part.Pose.Position.X, part.Pose.Position.Y, part.Pose.Position.Z)) / 1000f;
        return null;
    }
}
