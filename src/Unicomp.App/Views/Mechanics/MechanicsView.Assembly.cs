// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// El ensamblaje en la pestaña Mecánica (diseno-cad.md §4.5–4.6, ronda C4): relaciones elegidas en el 3D o propuestas por las
/// uniones (con su editor: valor, límites, leva, invertir y suprimir), grados de libertad, arrastre con el resolvedor, estudios de
/// movimiento (crear, editar y quitar; con el KY-024 del circuito si está), interferencias y explosionado animado con sus pasos
/// editables. Lo que se mueve sin cambiar el modelo (arrastrar, reproducir, explosionar) llega al 3D por <see cref="FramesChanged"/>;
/// al soltar un arrastre, las Poses nuevas de lo que se movió son un paso de deshacer.
/// </summary>
internal sealed partial class MechanicsView
{
    private static readonly MateKind[] MateKinds =
    [
        MateKind.Coincident, MateKind.Concentric, MateKind.Distance, MateKind.Angle, MateKind.Parallel, MateKind.Perpendicular, MateKind.Tangent,
        MateKind.Lock, MateKind.Fixed, MateKind.Gear, MateKind.RackPinion, MateKind.Screw, MateKind.Cam, MateKind.DistanceLimit, MateKind.AngleLimit,
    ];

    /// <summary>Lo que se escribe para una relación: su valor, el mínimo y el máximo de un límite y los radios de una leva.</summary>
    private sealed record MateValues(Expr? Value, Expr? Min, Expr? Max, IReadOnlyDictionary<string, Expr>? Params);

    private ((List<MechPart> Parts, object Meshes) Key, InterferenceReport Report)? _interference;
    private MotionResult? _motion;
    // Cancela el estudio en curso (el CancellationTokenSource vive y se libera en RunStudyAsync).
    private Action? _cancelStudy;
    private DispatcherTimer? _timer;
    private (MateKind Kind, MateRef? First, MateValues Values)? _matePick;
    private bool _motorPick;
    private string? _editingMate;
    private Dictionary<string, Rigid>? _dragFrames;
    private HashSet<string>? _dragMoved;
    private Point3d _dragOffset;
    private IReadOnlyDictionary<string, Rigid>? _shown;
    private double _explode;
    private int _playStep;
    private readonly ConditionalWeakTable<MechPart, TriangleMesh> _refMeshes = new();

    /// <summary>Marcos de las piezas que el 3D pinta en lugar de sus Poses (arrastre, estudio, explosionado); null vuelve a las Poses.</summary>
    public event Action<IReadOnlyDictionary<string, Rigid>?>? FramesChanged;

    /// <summary>La malla (metros, en su marco) de una pieza modelada, de la escena: la pone el lienzo.</summary>
    public Func<MechPart, TriangleMesh?>? ModeledMesh { get; set; }

    /// <summary>Los Hz que simula un sensor del circuito (el KY-024 de la estación): la pone la ventana desde la sesión.</summary>
    public Func<string, double?>? SensorHz { get; set; }

    /// <summary>Las piezas elegidas con Ctrl+clic o con la caja, además de <see cref="SelectedPart"/>.</summary>
    public HashSet<string> SelectedParts { get; } = new(StringComparer.Ordinal);

    /// <summary>El último estudio calculado (la autoprueba lo mira).</summary>
    public MotionResult? Motion => _motion;

    /// <summary>¿Se está reproduciendo un estudio o animando el explosionado? (El 3D no resalta caras mientras.)</summary>
    public bool Animating => _timer?.IsEnabled == true;

    /// <summary>La última comprobación de interferencias, si sigue valiendo para el montaje de ahora.</summary>
    public InterferenceReport? InterferenceReport => _interference is { } i && _services is not null && MechanicsPanel.SameKey(i.Key, Key(_services.Session.Views.Assembly.Mechanics)) ? i.Report : null;

    /// <summary>¿Se está eligiendo una relación (o el eje de un motor) en el 3D?</summary>
    public bool PickingMate => _matePick is not null || _motorPick;

    /// <summary>Lleva a la vista la sección Ensamblaje del panel.</summary>
    public void ShowAssembly() => AssemblySummary.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });

    private (List<MechPart> Parts, object Meshes) Key(MechanicsModel model) =>
        MechanicsPanel.InterferenceKey(model, model.Parts.Where(p => p.Kind == PartKind.Modeled).Select(p => (object?)ModeledMesh?.Invoke(p)));

    private static string Count(int n, string one, string many) => SpanishNumbers.Count(n, one, many);

    private void ShowFrames(IReadOnlyDictionary<string, Rigid>? frames)
    {
        _shown = frames;
        FramesChanged?.Invoke(frames);
    }

    private void AttachAssembly()
    {
        foreach (var k in MateKinds) MateKindBox.Items.Add(AssemblySolver.KindName(k));
        MateKindBox.SelectedIndex = 0;
    }

    private void FillAssembly(MechanicsModel model)
    {
        Freedom.Children.Clear();
        MateList.Children.Clear();
        Contacts.Children.Clear();
        ExplodeSteps.Children.Clear();
        var solution = _panel!.Assembly;
        AssemblySummary.Text = model.Mates.Count == 0
            ? "Sin relaciones: cada pieza va donde está. «De las uniones» propone las de las uniones de fabricación; J elige dos caras en el 3D."
            : string.Create(Es, $"{Count(model.Mates.Count, "relación", "relaciones")}; {(solution.Issues.Count == 0 ? "todas se cumplen" : $"{solution.Issues.Count} en rojo")}; {(solution.Degrees == 1 ? "queda" : "quedan")} {Count(solution.Degrees, "grado", "grados")} de libertad (resuelto en {solution.Elapsed.TotalMilliseconds:0.#} ms).");
        foreach (var (text, grounded) in _panel.Freedom())
            Freedom.Children.Add(new TextBlock { Text = (grounded ? "⚓ " : "↻ ") + text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
        var bad = solution.Issues.Select(i => i.MateId).ToHashSet(StringComparer.Ordinal);
        foreach (var mate in model.Mates)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(StatusIcon(bad.Contains(mate.Id) ? CheckStatus.Fail : mate.Suppressed ? CheckStatus.Warning : CheckStatus.Pass));
            string id = mate.Id;
            var text = new Button
            {
                Content = new TextBlock { Text = (mate.Suppressed ? "(suprimida) " : "") + _panel.MateText(mate), Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap },
                Style = ThemeResources.Style("CatalogItemStyle"),
            };
            if (id == _editingMate) text.Background = ThemeResources.Brush("AccentSubtleBrush");
            AutomationProperties.SetName(text, "Editar la relación " + id);
            text.Click += (_, _) => EditMate(id);
            if (solution.Issues.FirstOrDefault(i => i.MateId == mate.Id) is { } issue) ToolTipService.SetToolTip(text, issue.Message);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var remove = new Button { Content = "Quitar", Padding = new Thickness(6, 2, 6, 2) };
            AutomationProperties.SetName(remove, "Quitar la relación " + mate.Id);
            remove.Click += (_, _) => RemoveMate(id);
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            MateList.Children.Add(row);
        }
        FillMateEditor(model);

        int selected = Studies.SelectedIndex;
        _fillingStudies = true;
        Studies.Items.Clear();
        foreach (var s in model.MotionStudies) Studies.Items.Add(s.Name);
        if (_pendingStudy is { } pending && model.MotionStudies.FindIndex(s => s.Id == pending) is >= 0 and var at) selected = at;
        _pendingStudy = null;
        if (Studies.Items.Count > 0) Studies.SelectedIndex = Math.Clamp(selected, 0, Studies.Items.Count - 1);
        _fillingStudies = false;
        FillStudyEditor(model);

        if (InterferenceReport is { } report)
        {
            var names = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
            string Name(string id) => names.GetValueOrDefault(id.Split('#')[0], id) + (id.Contains('#', StringComparison.Ordinal) ? id[id.IndexOf('#', StringComparison.Ordinal)..] : "");
            foreach (var c in report.Interferences)
                Contacts.Children.Add(ContactRow(c.Text(Name), CheckStatus.Fail, c.A.Split('#')[0]));
            int fits = report.Contacts.Count(c => c.Kind == ContactKind.Touch && c.Depth > 0);
            int touches = report.Contacts.Count(c => c.Kind == ContactKind.Touch);
            string min = report.MinClearance is { } m ? "; holgura mínima: " + m.Text(Name) : "";
            Contacts.Children.Add(ContactRow(string.Create(Es, $"{Count(report.Interferences.Count(), "choque", "choques")}, {Count(touches, "contacto", "contactos")} ({Count(fits, "ajuste", "ajustes")} de menos de 0,05 mm){min}. {Count(report.Candidates, "par", "pares")} cerca en {report.Elapsed.TotalMilliseconds:0} ms."),
                report.Interferences.Any() ? CheckStatus.Fail : CheckStatus.Pass, null));
        }
        ExplodeText.Text = model.Explode.Count == 0 ? "Sin pasos de explosionado." : $"{Count(model.Explode.Count, "paso", "pasos")}; Ctrl+Mayús+E explosiona o reúne.";
        FillExplodeSteps(model);
    }

    private UIElement ContactRow(string text, CheckStatus status, string? partId)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(StatusIcon(status));
        row.Children.Add(new TextBlock { Text = text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
        if (partId is null) return row;
        var button = new Button { Content = row, Style = ThemeResources.Style("CatalogItemStyle") };
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => Select(partId);
        return button;
    }

    // --- Valores de las relaciones ---

    private static bool UsesValue(MateKind k) => k is MateKind.Distance or MateKind.Angle or MateKind.Gear or MateKind.RackPinion or MateKind.Screw or MateKind.Cam;

    private static bool IsLimit(MateKind k) => k is MateKind.DistanceLimit or MateKind.AngleLimit;

    /// <summary>Lee una expresión de un campo: null si está vacío; false (y lo dice) si no se puede leer.</summary>
    private bool TryExpr(TextBox box, string what, out Expr? value)
    {
        value = null;
        string text = box.Text.Trim().Replace(',', '.');
        if (text.Length == 0) return true;
        try
        {
            value = Expr.Parse(text);
            return true;
        }
        catch (FormatException)
        {
            Say($"«{box.Text}» no vale como {what}: escriba un número o una expresión con las variables (T, holgura…).");
            return false;
        }
    }

    /// <summary>Los valores que pide <paramref name="kind"/>, de los campos dados; null (y lo dice) si falta alguno o no se lee.</summary>
    private MateValues? ReadValues(MateKind kind, TextBox value, TextBox min, TextBox max, TextBox radius, TextBox follower)
    {
        if (!TryExpr(value, "valor", out var v) || !TryExpr(min, "mínimo", out var lo) || !TryExpr(max, "máximo", out var hi)
            || !TryExpr(radius, "radio de la leva", out var r) || !TryExpr(follower, "radio del seguidor", out var f)) return null;
        string kindName = AssemblySolver.KindName(kind);
        if (UsesValue(kind) && v is null)
        {
            Say(kind switch
            {
                MateKind.Distance => "Distancia: escriba la distancia (mm) antes de elegir.",
                MateKind.Angle => "Ángulo: escriba el ángulo (°) antes de elegir.",
                MateKind.Gear => "Engranaje: escriba la razón z₁/z₂ (por ejemplo 0,5) antes de elegir.",
                MateKind.RackPinion => "Piñón y cremallera: escriba el radio primitivo del piñón (mm) antes de elegir.",
                MateKind.Screw => "Tornillo: escriba el avance por vuelta (mm) antes de elegir.",
                _ => "Leva: escriba la excentricidad (mm) antes de elegir.",
            });
            return null;
        }
        if (IsLimit(kind) && lo is null && hi is null)
        {
            Say($"{kindName}: escriba el mínimo, el máximo o los dos.");
            return null;
        }
        if (kind == MateKind.Cam && (r is null || f is null))
        {
            Say("Leva: escriba el radio de la leva y el del seguidor (mm).");
            return null;
        }
        return new MateValues(UsesValue(kind) ? v : null, IsLimit(kind) ? lo : null, IsLimit(kind) ? hi : null,
            kind == MateKind.Cam ? new Dictionary<string, Expr>(StringComparer.Ordinal) { ["radius"] = r!.Value, ["follower"] = f!.Value } : null);
    }

    private void Say(string text)
    {
        MateHint.Text = text;
        _services?.Shell.Hint(text);
    }

    private void OnMateKind(object sender, SelectionChangedEventArgs e)
    {
        var kind = MateKinds[Math.Max(0, MateKindBox.SelectedIndex)];
        MateValue.Visibility = UsesValue(kind) ? Visibility.Visible : Visibility.Collapsed;
        MateValue.PlaceholderText = kind switch { MateKind.Angle => "°", MateKind.Gear => "razón", MateKind.RackPinion => "radio", MateKind.Screw => "avance", MateKind.Cam => "excentr.", _ => "mm" };
        MateExtra.Visibility = IsLimit(kind) || kind == MateKind.Cam ? Visibility.Visible : Visibility.Collapsed;
        MateMin.Visibility = MateMax.Visibility = IsLimit(kind) ? Visibility.Visible : Visibility.Collapsed;
        MateRadius.Visibility = MateFollower.Visibility = kind == MateKind.Cam ? Visibility.Visible : Visibility.Collapsed;
    }

    // --- Relaciones ---

    /// <summary>Empieza a elegir en el 3D la relación del tipo de la lista (J), con los valores ya escritos: la primera cara o eje, luego la segunda (Fija: una).</summary>
    public void ArmMatePick()
    {
        var kind = MateKinds[Math.Max(0, MateKindBox.SelectedIndex)];
        if (ReadValues(kind, MateValue, MateMin, MateMax, MateRadius, MateFollower) is not { } values) return;
        _motorPick = false;
        _matePick = (kind, null, values);
        Say(kind == MateKind.Fixed ? "Haga clic en la pieza que queda fija." : $"{AssemblySolver.KindName(kind)}: haga clic en la primera cara o eje (Esc cancela).");
    }

    public void CancelMatePick()
    {
        _matePick = null;
        _motorPick = false;
        MateHint.Text = "";
    }

    /// <summary>Un clic en el 3D con la relación (o el motor) armada: guarda la primera referencia o crea la relación con la segunda. true si lo usó.</summary>
    public bool PickForMate(MechanicsSceneItem item, int face)
    {
        if (_services is null || (_matePick is null && !_motorPick)) return false;
        var r = RefOf(item, face);
        if (r is null)
        {
            Say("Ahí no hay una cara que sirva (ni plana ni cilíndrica); pruebe en otra.");
            return true;
        }
        if (_motorPick)
        {
            if (r.Kind != MateGeometry.Axis)
            {
                Say("El motor gira alrededor de un eje: haga clic en una cara cilíndrica (un eje, un agujero, un rodamiento).");
                return true;
            }
            _motorPick = false;
            NewStudy(r);
            return true;
        }
        var pick = _matePick!.Value;
        if (pick.Kind == MateKind.Fixed || pick.First is not null)
        {
            var mate = pick.Kind == MateKind.Fixed ? new Mate(NewMateId(), pick.Kind, r) : new Mate(NewMateId(), pick.Kind, pick.First!, r);
            mate = mate with { Value = pick.Values.Value, Min = pick.Values.Min, Max = pick.Values.Max, Params = pick.Values.Params };
            _matePick = null;
            UiTask.Run(AddMateAsync(mate));
            return true;
        }
        _matePick = (pick.Kind, r, pick.Values);
        Say($"Primera: {_services.Session.Views.Assembly.Mechanics.Parts.First(p => p.Id == r.PartId).Name} ({r.Face}). Ahora la segunda.");
        return true;
    }

    private string NewMateId()
    {
        var mates = _services!.Session.Views.Assembly.Mechanics.Mates;
        int n = mates.Count + 1;
        while (mates.Any(m => m.Id == "R" + n.ToString(CultureInfo.InvariantCulture))) n++;
        return "R" + n.ToString(CultureInfo.InvariantCulture);
    }

    // El CAD va con z arriba; la escena, con y arriba: (x, y, z) → (x, z, −y), como PartPanel.ToMesh.
    private static Point3d Up(Point3d v) => new(v.X, v.Z, -v.Y);

    private static MateRef FromKernel(string partId, FaceInfo info, string name) => info.Type switch
    {
        SurfaceType.Plane => new MateRef(partId, MateGeometry.Plane, Up(info.AxisPoint), Up(info.AxisDirection)) { Face = name },
        SurfaceType.Cylinder or SurfaceType.Cone or SurfaceType.Torus => new MateRef(partId, MateGeometry.Axis, Up(info.AxisPoint), Up(info.AxisDirection)) { Radius = info.Radius, Face = name },
        _ => new MateRef(partId, MateGeometry.Point, Up(info.Centroid), default) { Face = name },
    };

    /// <summary>
    /// La referencia de una cara de una pieza de la escena: la exacta del kernel en una modelada (plano, o eje de un cilindro o un cono),
    /// con su consulta topológica (D-001: la relación sigue a la cara al regenerar), o la ajustada a la malla en las demás, con el número
    /// de su cara. La cara va desde 1, como en el búfer de identificadores.
    /// </summary>
    public MateRef? RefOf(MechanicsSceneItem item, int face)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (_services is null || face <= 0 || _services.Session.Views.Assembly.Mechanics.Parts.FirstOrDefault(p => p.Id == item.PartId) is not { } part) return null;
        var session = _services.Session.Part;
        if (part.Kind == PartKind.Modeled && part.DefinitionId is { } def && session.ResultOf(part)?.Body is { } body
            && session.Service.TryUse(def, k => (k.Face(body.Shape, face), new PartRegenerator(k, session.Service.Cache).FaceRef(body, face)), out var got))
            return FromKernel(part.Id, got.Item1, $"cara {face}") with { Topo = got.Item2 };
        return IdBuffer.FittedFaces(item.Mesh) is { } faces && face - 1 < faces.Count ? MeshFaces.Ref(part.Id, faces[face - 1]) : null;
    }

    /// <summary>
    /// Rehace las referencias con cara de las relaciones y los motores (D-001): las de las modeladas por su consulta topológica en el
    /// cuerpo de ahora; las de láminas y comerciales, por su cara en la malla de ahora. No es un paso de deshacer: la verdad es la cara.
    /// </summary>
    private void RefreshMateRefs(MechanicsModel model)
    {
        if (_commercials is not { } commercials || (model.Mates.Count == 0 && model.MotionStudies.Count == 0 && model.FemStudies.Count == 0)) return;
        var session = _services!.Session.Part;
        MateRef? Modeled(MechPart part, MateRef r)
        {
            // Sin cuerpo al día (regenerando) o con el kernel ocupado se deja como está; se rehará en el siguiente Refresh.
            if (part.DefinitionId is not { } def || session.ResultOf(part)?.Body is not { } body) return r;
            return session.Service.TryUse(def, k => new PartRegenerator(k, session.Service.Cache).FindFace(body, r.Topo!) is int i ? FromKernel(part.Id, k.Face(body.Shape, i), r.Face) : null, out var fresh) ? fresh : r;
        }
        TriangleMesh? MeshOf(MechPart p) => p.Kind == PartKind.Modeled ? null : _refMeshes.GetValue(p, x => MechanicsMesh.Build(x, model, commercials) ?? new TriangleMesh([], [], [], []));
        MateRefresh.Apply(model, MateRefresh.Resolver(model, commercials, MeshOf, Modeled, IdBuffer.FittedFaces));
    }

    /// <summary>
    /// Añade la relación si se puede cumplir, y mueve lo que haga falta (un paso de deshacer); si no, lo dice y no la añade. Resuelve
    /// en otro hilo, sobre una copia (buscar las relaciones en conflicto puede tardar).
    /// </summary>
    public async Task<AssemblySolution?> AddMateAsync(Mate mate)
    {
        ArgumentNullException.ThrowIfNull(mate);
        var model = _services!.Session.Views.Assembly.Mechanics;
        var trial = MechanicsPanel.Snapshot(model);
        trial.Mates.Add(mate);
        var before = model.Parts.ToList();
        Say($"{AssemblySolver.KindName(mate.Kind)}: resolviendo…");
        var solution = await Task.Run(() => AssemblySolver.Solve(trial));
        model = _services.Session.Views.Assembly.Mechanics;
        if (!before.SequenceEqual(model.Parts))
        {
            Say("El montaje cambió mientras se resolvía la relación: vuelva a crearla.");
            return null;
        }
        if (!solution.Converged || solution.Issues.Any(i => i.MateId == mate.Id))
        {
            Say($"{AssemblySolver.KindName(mate.Kind)} no se puede cumplir con lo que ya hay: {solution.Issues.FirstOrDefault()?.Message ?? "las relaciones se contradicen"}. No se añadió.");
            return null;
        }
        _services.Session.Views.EditMechanics($"relación {AssemblySolver.KindName(mate.Kind).ToLowerInvariant()}", m =>
        {
            m.Mates.Add(mate);
            solution.ApplyTo(m);
        });
        MateHint.Text = $"{AssemblySolver.KindName(mate.Kind)} añadida: {Count(solution.Moved.Count, "pieza movida", "piezas movidas")}; {(solution.Degrees == 1 ? "queda" : "quedan")} {Count(solution.Degrees, "grado", "grados")} de libertad (Ctrl+Z la quita).";
        ShowFrames(null);
        Refresh();
        _services.Shell.Refresh(MateHint.Text);
        return solution;
    }

    private void RemoveMate(string id)
    {
        if (_editingMate == id) _editingMate = null;
        _services!.Session.Views.EditMechanics("quitar la relación " + id, m => m.Mates.RemoveAll(x => x.Id == id));
        Refresh();
    }

    /// <summary>Abre el editor de la relación <paramref name="id"/> (o lo cierra con null).</summary>
    public void EditMate(string? id)
    {
        _editingMate = id;
        if (_services is not null) FillMateEditor(_services.Session.Views.Assembly.Mechanics);
        Refresh();
    }

    private void FillMateEditor(MechanicsModel model)
    {
        if (_editingMate is null || model.Mates.FirstOrDefault(m => m.Id == _editingMate) is not { } mate)
        {
            _editingMate = null;
            MateEditor.Visibility = Visibility.Collapsed;
            return;
        }
        MateEditor.Visibility = Visibility.Visible;
        MateEditorTitle.Text = $"{AssemblySolver.Label(mate)}";
        EditValue.Visibility = UsesValue(mate.Kind) ? Visibility.Visible : Visibility.Collapsed;
        EditMin.Visibility = EditMax.Visibility = IsLimit(mate.Kind) ? Visibility.Visible : Visibility.Collapsed;
        EditCam.Visibility = mate.Kind == MateKind.Cam ? Visibility.Visible : Visibility.Collapsed;
        EditValue.Text = mate.Value?.Text ?? "";
        EditMin.Text = mate.Min?.Text ?? "";
        EditMax.Text = mate.Max?.Text ?? "";
        EditRadius.Text = mate.Params is { } p && p.TryGetValue("radius", out var radius) ? radius.Text : "";
        EditFollower.Text = mate.Params is { } q && q.TryGetValue("follower", out var follower) ? follower.Text : "";
        EditFlip.IsChecked = mate.Flip;
        EditSuppressed.IsChecked = mate.Suppressed;
    }

    private void OnApplyMate(object sender, RoutedEventArgs e) => UiTask.Run(ApplyMateEditAsync());

    private void OnCloseMate(object sender, RoutedEventArgs e) => EditMate(null);

    /// <summary>Aplica lo del editor a la relación elegida (un paso de deshacer) y mueve lo que haga falta si se puede cumplir; si no, queda en rojo.</summary>
    public async Task<bool> ApplyMateEditAsync()
    {
        if (_services is null || _editingMate is not { } id || _services.Session.Views.Assembly.Mechanics.Mates.FirstOrDefault(m => m.Id == id) is not { } mate) return false;
        if (ReadValues(mate.Kind, EditValue, EditMin, EditMax, EditRadius, EditFollower) is not { } v) return false;
        var edited = mate with { Value = v.Value, Min = v.Min, Max = v.Max, Params = v.Params ?? mate.Params, Flip = EditFlip.IsChecked == true, Suppressed = EditSuppressed.IsChecked == true };
        var model = _services.Session.Views.Assembly.Mechanics;
        var trial = MechanicsPanel.Snapshot(model);
        trial.Mates[trial.Mates.FindIndex(m => m.Id == id)] = edited;
        var before = model.Parts.ToList();
        var solution = await Task.Run(() => AssemblySolver.Solve(trial));
        model = _services.Session.Views.Assembly.Mechanics;
        bool fits = solution.Converged && !solution.Issues.Any(i => i.MateId == id);
        bool same = before.SequenceEqual(model.Parts);
        _services.Session.Views.EditMechanics("cambiar la relación " + id, m =>
        {
            int i = m.Mates.FindIndex(x => x.Id == id);
            if (i >= 0) m.Mates[i] = edited;
            if (fits && same) solution.ApplyTo(m);
        });
        Say(fits ? $"Relación {id} cambiada; {(solution.Degrees == 1 ? "queda" : "quedan")} {Count(solution.Degrees, "grado", "grados")} de libertad (Ctrl+Z lo deshace)."
            : $"Relación {id} cambiada, pero no se cumple: {solution.Issues.FirstOrDefault(i => i.MateId == id)?.Message ?? "las relaciones se contradicen"} (queda en rojo; Ctrl+Z lo deshace).");
        ShowFrames(null);
        Refresh();
        return fits;
    }

    /// <summary>Las relaciones que proponen las uniones de fabricación (un paso de deshacer); devuelve cuántas.</summary>
    public int ProposeMates()
    {
        var model = _services!.Session.Views.Assembly.Mechanics;
        var proposed = MateProposals.FromJoints(model);
        if (proposed.Count == 0)
        {
            _services.Shell.Hint("Las uniones no proponen nada nuevo.");
            return 0;
        }
        _services.Session.Views.EditMechanics("relaciones de las uniones", m => m.Mates.AddRange(proposed));
        Refresh();
        _services.Shell.Refresh($"{Count(proposed.Count, "relación propuesta", "relaciones propuestas")} por las uniones (Ctrl+Z las quita).");
        return proposed.Count;
    }

    // --- Arrastrar ---

    /// <summary>¿Se puede arrastrar la pieza? Si su cuerpo no está fijo.</summary>
    public bool CanDragPart(string partId) => _panel?.Assembly.FreedomOf(partId) is not { Grounded: true } && !PickingMate && !PickingFem;

    /// <summary>
    /// Arrastra la pieza: el punto agarrado (mm, ensamble, en la escena que se ve) hacia <paramref name="target"/>, con el resolvedor
    /// (lo demás se mueve lo mínimo); al soltar (target null) las Poses nuevas de lo que se movió quedan en un paso de deshacer. Si se
    /// veía el explosionado o un instante del estudio, se vuelve al montaje y el punto agarrado se lleva a su sitio en él.
    /// </summary>
    public void Drag(string partId, Point3d grab, Point3d? target)
    {
        var model = _services!.Session.Views.Assembly.Mechanics;
        if (target is not { } to)
        {
            if (_dragFrames is { } done && _dragMoved is { } moved && moved.Count > 0)
            {
                var name = model.Parts.FirstOrDefault(p => p.Id == partId)?.Name ?? partId;
                _services.Session.Views.EditMechanics("mover " + name, m =>
                {
                    for (int i = 0; i < m.Parts.Count; i++)
                        if (moved.Contains(m.Parts[i].Id) && done.TryGetValue(m.Parts[i].Id, out var f)) m.Parts[i] = m.Parts[i] with { Pose = f.ToPose() };
                });
                Refresh();
            }
            _dragFrames = null;
            _dragMoved = null;
            ShowFrames(null);
            return;
        }
        var start = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => Rigid.FromPose(p.Pose), StringComparer.Ordinal);
        if (_dragFrames is null)
        {
            // El punto agarrado está en la escena que se ve (explosionada o en un paso del estudio): el mismo punto de la pieza en su Pose.
            var seen = _shown is { } shown && shown.TryGetValue(partId, out var f) ? f : start[partId];
            _dragOffset = Vec.Sub(start[partId].Apply(seen.Inverse().Apply(grab)), grab);
            _dragMoved = new HashSet<string>(StringComparer.Ordinal);
            if (_explode > 0)
            {
                _timer?.Stop();
                _explode = 0;
                ExplodeAmount.Value = 0;
            }
        }
        var local = start[partId].Inverse().Apply(Vec.Add(grab, _dragOffset));
        var s = AssemblySolver.Solve(model, new AssemblySolveOptions { Start = _dragFrames ?? start, Drags = [new AssemblyDrag(partId, local, Vec.Add(to, _dragOffset))], Analyze = false });
        _dragFrames = new Dictionary<string, Rigid>(s.Frames, StringComparer.Ordinal);
        _dragMoved!.UnionWith(s.Moved);
        ShowFrames(_dragFrames);
    }

    // --- Estudio de movimiento ---

    private bool _fillingStudies;
    private string? _pendingStudy;

    private void OnStudyChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_fillingStudies || _services is null) return;
        FillStudyEditor(_services.Session.Views.Assembly.Mechanics);
    }

    private MotionStudy? ChosenStudy(MechanicsModel model) => Studies.SelectedIndex >= 0 && Studies.SelectedIndex < model.MotionStudies.Count ? model.MotionStudies[Studies.SelectedIndex] : null;

    /// <summary>Los sensores de pulsos del circuito (hall), que pueden conducir un motor.</summary>
    private List<string> PulseSensors() =>
        [.. _services!.Session.Views.Assembly.Circuit.Components.Select(c => c.Reference)
            .Where(r => _services.Session.Definition(r) is { Electrical.Sensor.Kind: var kind } && kind.StartsWith("hall", StringComparison.Ordinal))];

    private void FillStudyEditor(MechanicsModel model)
    {
        var study = ChosenStudy(model);
        RemoveStudy.IsEnabled = study is not null;
        StudySensor.Items.Clear();
        StudySensor.Items.Add("Sin sensor");
        var sensors = PulseSensors();
        var motor = study is { Motors.Count: > 0 } ? study.Motors[0] : null;
        if (motor?.Sensor is { } s && !sensors.Contains(s)) sensors.Add(s);
        foreach (var r in sensors) StudySensor.Items.Add(r);
        StudySensor.SelectedIndex = motor?.Sensor is { } sensor ? 1 + sensors.IndexOf(sensor) : 0;
        StudySpeed.Text = motor?.Speed.ToString("0.###", Es) ?? "";
        StudyPulses.Text = motor?.PulsesPerTurn.ToString("0.###", Es) ?? "";
        StudyDuration.Text = study?.Duration.ToString("0.###", Es) ?? "";
        StudySteps.Text = study?.Steps.ToString(Es) ?? "";
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private void OnApplyStudy(object sender, RoutedEventArgs e) => ApplyStudy();

    /// <summary>Lo del editor al estudio elegido (un paso de deshacer): velocidad o sensor del motor, pulsos por vuelta, duración y pasos.</summary>
    public bool ApplyStudy()
    {
        if (_services is null || ChosenStudy(_services.Session.Views.Assembly.Mechanics) is not { } study) return false;
        if (!TryNumber(StudySpeed.Text, out double speed) || !TryNumber(StudyPulses.Text, out double pulses) || pulses <= 0
            || !TryNumber(StudyDuration.Text, out double duration) || duration <= 0 || !int.TryParse(StudySteps.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int steps) || steps is < 1 or > 10000)
        {
            StudyText.Text = "Revise el estudio: velocidad (rpm), pulsos por vuelta (> 0), duración (s, > 0) y pasos (1 a 10000), con números.";
            return false;
        }
        string? sensor = StudySensor.SelectedIndex > 0 ? StudySensor.SelectedItem as string : null;
        int index = Studies.SelectedIndex;
        _services.Session.Views.EditMechanics("cambiar el estudio " + study.Name, m =>
        {
            var s = m.MotionStudies[index];
            var motors = s.Motors.Select((mo, k) => k == 0 ? mo with { Speed = speed, Sensor = sensor, PulsesPerTurn = pulses } : mo).ToList();
            m.MotionStudies[index] = s with { Motors = motors, Duration = duration, Steps = steps };
        });
        StudyText.Text = "Estudio cambiado: Calcular lo corre de nuevo.";
        Refresh();
        return true;
    }

    private void OnNewStudy(object sender, RoutedEventArgs e)
    {
        _matePick = null;
        _motorPick = true;
        Say("Nuevo estudio: haga clic en la cara cilíndrica del eje del motor (Esc cancela).");
    }

    /// <summary>Un estudio nuevo con un motor de 60 rpm sobre <paramref name="axis"/> y la gráfica de su giro (un paso de deshacer).</summary>
    public MotionStudy NewStudy(MateRef axis)
    {
        ArgumentNullException.ThrowIfNull(axis);
        var model = _services!.Session.Views.Assembly.Mechanics;
        int n = 1;
        while (model.MotionStudies.Any(s => s.Id == "E" + n.ToString(CultureInfo.InvariantCulture))) n++;
        string partName = model.Parts.FirstOrDefault(p => p.Id == axis.PartId)?.Name ?? axis.PartId;
        var study = new MotionStudy("E" + n.ToString(CultureInfo.InvariantCulture), $"Motor en {partName}")
        {
            Motors = [new Motor("MT1", MotorKind.Rotary, axis) { Speed = 60 }],
            Duration = 1,
            Steps = 60,
            Plot = new MotionPlot(PlotKind.Turn, axis) { Name = "giro de " + partName },
        };
        _services.Session.Views.EditMechanics("nuevo estudio", m => m.MotionStudies.Add(study));
        Say($"Estudio «{study.Name}»: 60 rpm durante 1 s en 60 pasos; cámbielo arriba y pulse Calcular.");
        _pendingStudy = study.Id;
        Refresh();
        return study;
    }

    private void OnRemoveStudy(object sender, RoutedEventArgs e)
    {
        if (_services is null || ChosenStudy(_services.Session.Views.Assembly.Mechanics) is not { } study) return;
        _services.Session.Views.EditMechanics("quitar el estudio " + study.Name, m => m.MotionStudies.RemoveAll(s => s.Id == study.Id));
        _motion = null;
        PlayStudy.IsEnabled = StudyTime.IsEnabled = false;
        StudyPlot.Visibility = Visibility.Collapsed;
        StudyText.Text = "";
        Refresh();
    }

    /// <summary>
    /// Calcula el estudio elegido en otro hilo (con choques paso a paso, dice el paso por el que va) y lo deja listo para reproducir.
    /// Volver a pulsar Calcular cancela el anterior: solo el último deja su resultado.
    /// </summary>
    public async Task<MotionResult?> RunStudyAsync()
    {
        if (_services is null || _commercials is not { } commercials) return null;
        var model = _services.Session.Views.Assembly.Mechanics;
        if (ChosenStudy(model) is not { } study)
        {
            _services.Shell.Hint("No hay estudios de movimiento en este montaje: «Motor en el 3D» crea uno.");
            return null;
        }
        _cancelStudy?.Invoke();
        using var cts = new CancellationTokenSource();
        Action cancel = cts.Cancel;
        _cancelStudy = cancel;
        var snapshot = MechanicsPanel.Snapshot(model);
        var hz = study.Motors.Where(m => m.Sensor is not null).Select(m => m.Sensor!).Distinct(StringComparer.Ordinal).ToDictionary(s => s, s => SensorHz?.Invoke(s), StringComparer.Ordinal);
        var modeled = snapshot.Parts.Where(p => p.Kind == PartKind.Modeled).ToDictionary(p => p.Id, p => ModeledMesh?.Invoke(p), StringComparer.Ordinal);
        int steps = Math.Max(1, study.Steps);
        StudyText.Text = "Calculando…";
        // Los pasos llegan por el grupo de hilos y pueden adelantarse unos a otros: solo se enseña uno mayor que el último, y nada tras acabar.
        int shown = 0;
        bool over = false;
        var progress = new Progress<int>(k =>
        {
            if (cts.IsCancellationRequested || over || k <= shown) return;
            shown = k;
            StudyText.Text = $"Calculando… paso {k.ToString(Es)} de {steps.ToString(Es)} (Calcular otra vez lo empieza de nuevo).";
        });
        MotionResult r;
        try
        {
            // Una barra con Cancelar (la de la ventana) además de «Calcular otra vez»; cada paso del movimiento da su avance.
            r = await _services.Progress.RunAsync("Calculando el estudio de movimiento", Unicomp.App.Shell.MechanicsPlans.Study, p => Task.Run(() =>
            {
                var steps2 = new Progress<int>(k =>
                {
                    ((IProgress<int>)progress).Report(k);
                    p.Advance(Math.Min(1.0, k / (double)steps));
                });
                // Las piezas quietas guardan su árbol de cajas y su sólido de un paso a otro.
                using var cache = new Interference.Cache();
                return MotionRunner.Run(snapshot, study, s => hz.GetValueOrDefault(s),
                    (frames, moving) => Interference.FirstClash(snapshot, commercials, frames, moving, part => modeled.GetValueOrDefault(part.Id), cache: cache), steps2, p.Cancellation);
            }, p.Cancellation), outer: cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Cancelado desde la barra (uno nuevo ya pone su propio texto): no se queda en «Calculando… paso k de N».
            if (!cts.IsCancellationRequested) StudyText.Text = "Cálculo cancelado.";
            return null;
        }
        finally
        {
            over = true;
            if (ReferenceEquals(_cancelStudy, cancel)) _cancelStudy = null;
        }
        if (cts.IsCancellationRequested) return null;
        _motion = r;
        string speeds = string.Join("; ", r.Speeds.Values.Select(v => v.Source));
        string plot = r.Plot.Count > 0 ? string.Create(Es, $"; {study.Plot?.Name ?? "gráfica"}: {r.Plot[^1]:0.#} {r.PlotUnit} al final") : "";
        StudyText.Text = (r.Converged ? $"{Count(r.Frames.Count - 1, "paso", "pasos")} en {study.Duration.ToString(Es)} s; {speeds}{plot}." : r.Message ?? "")
            + (r.FirstCollision is { } k ? string.Create(Es, $" Primer choque en el paso {k} (t = {r.Times[k] * 1000:0.#} ms): {r.Collision}.") : " Sin choques.");
        PlayStudy.IsEnabled = StudyTime.IsEnabled = r.Frames.Count > 1;
        DrawPlot(r);
        return r;
    }

    private void DrawPlot(MotionResult r)
    {
        StudyPlot.Children.Clear();
        StudyPlot.Visibility = r.Plot.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (r.Plot.Count < 2) return;
        double w = Math.Max(StudyPlot.ActualWidth, 340), h = StudyPlot.Height;
        double min = r.Plot.Min(), max = r.Plot.Max(), span = Math.Max(max - min, 1e-9);
        var line = new Polyline { Stroke = ThemeResources.Brush("AccentBrush"), StrokeThickness = 1.5 };
        for (int i = 0; i < r.Plot.Count; i++) line.Points.Add(new Windows.Foundation.Point(w * i / (r.Plot.Count - 1), h - 4 - (h - 8) * (r.Plot[i] - min) / span));
        StudyPlot.Children.Add(line);
        if (r.FirstCollision is { } k)
        {
            double x = w * k / (r.Plot.Count - 1);
            StudyPlot.Children.Add(new Line { X1 = x, X2 = x, Y1 = 0, Y2 = h, Stroke = ThemeResources.Brush("WarningErrorBrush"), StrokeThickness = 1 });
        }
    }

    private void OnStudyTime(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => ShowStudyAt(e.NewValue);

    /// <summary>Enseña el estudio en el instante t (0..1 de su duración).</summary>
    public void ShowStudyAt(double t)
    {
        if (_motion is not { Frames.Count: > 1 } r) return;
        int k = (int)Math.Round(Math.Clamp(t, 0, 1) * (r.Frames.Count - 1));
        ShowFrames(r.Frames[k]);
    }

    private void OnPlayStudy(object sender, RoutedEventArgs e)
    {
        if (_motion is not { Frames.Count: > 1 } r) return;
        _playStep = 0;
        // Un paso del estudio por cuadro: a cámara lenta si el estudio es corto (el rotor a 2274 rpm se vería quieto en tiempo real).
        Animate(() =>
        {
            StudyTime.Value = (double)_playStep / (r.Frames.Count - 1);
            return ++_playStep < r.Frames.Count;
        });
    }

    // --- Interferencias ---

    /// <summary>Comprueba interferencias y holguras en otro hilo; lo que choca queda en rojo en Comprobaciones y bloquea Fabricar.</summary>
    public async Task<InterferenceReport?> CheckInterferenceAsync(Unicomp.Core.Progress.IOperationReporter? joined = null)
    {
        if (_services is null || _commercials is not { } commercials) return null;
        var model = _services.Session.Views.Assembly.Mechanics;
        var snapshot = MechanicsPanel.Snapshot(model);
        var key = Key(model);
        var modeled = snapshot.Parts.Where(p => p.Kind == PartKind.Modeled).ToDictionary(p => p.Id, p => ModeledMesh?.Invoke(p), StringComparer.Ordinal);
        var exact = ExactBodies(snapshot);
        _services.Shell.Hint("Comprobando interferencias…");
        var report = await _services.Progress.RunOrJoinAsync(joined, "Comprobando choques", Unicomp.App.Shell.MechanicsPlans.Interference,
            _ => Task.Run(() => Interference.Check(snapshot, commercials, new InterferenceOptions { Modeled = p => modeled.GetValueOrDefault(p.Id), Exact = exact })));
        _interference = (key, report);
        Refresh();
        int clashes = report.Interferences.Count();
        _services.Shell.Refresh(clashes > 0 ? $"{Count(clashes, "choque", "choques")} entre piezas: van en Comprobaciones y Fabricar no exporta." : "Sin choques entre piezas.");
        return report;
    }

    /// <summary>Lo exacto con OCCT entre piezas modeladas: sus cuerpos, copiados con el candado de cada pieza.</summary>
    private KernelBodies? ExactBodies(MechanicsModel snapshot)
    {
        var session = _services!.Session.Part;
        if (session.Service.Kernel is not { } kernel) return null;
        var bodies = new Dictionary<string, (string Definition, NamedShape Body)>(StringComparer.Ordinal);
        foreach (var p in snapshot.Parts.Where(p => p.Kind == PartKind.Modeled && p.DefinitionId is not null))
            if (session.ResultOf(p)?.Body is { } body) bodies[p.Id] = (p.DefinitionId!, body);
        if (bodies.Count < 1) return null;
        return new KernelBodies(kernel, p => bodies.TryGetValue(p.Id, out var b) && session.Service.TryUse(b.Definition, k => k.Copy(b.Body.Shape), out var copy) ? copy : null);
    }

    // --- Explosionado ---

    /// <summary>Pasos automáticos por las uniones (un paso de deshacer); devuelve cuántos.</summary>
    public int AutoExplode()
    {
        if (_services is null || AutoExplodeSteps() is not { } steps) return 0;
        _services.Session.Views.EditMechanics("explosionado automático", m =>
        {
            m.Explode.Clear();
            m.Explode.AddRange(steps);
        });
        Refresh();
        _services.Shell.Refresh($"{Count(steps.Count, "paso", "pasos")} de explosionado por las uniones; Ctrl+Mayús+E lo anima.");
        return steps.Count;
    }

    /// <summary>Los pasos automáticos por las uniones y relaciones (C4), sin escribirlos en el montaje; null sin biblioteca de comerciales.</summary>
    public List<ExplodeStep>? AutoExplodeSteps()
    {
        if (_services is null || _commercials is not { } commercials) return null;
        var model = _services.Session.Views.Assembly.Mechanics;
        var boxes = ExplodedView.Boxes(model, commercials, ModeledMesh);
        return ExplodedView.Auto(model, ExplodedView.Centers(boxes), boxes: boxes);
    }

    /// <summary>La caja de todas las piezas (metros), para el giro alrededor en Mecánica; null sin piezas o sin biblioteca.</summary>
    public Core.Geometry.Aabb? PartsBounds()
    {
        if (_services is null || _commercials is not { } commercials || _services.Session.Views.Assembly.Mechanics.Parts.Count == 0) return null;
        var boxes = ExplodedView.Boxes(_services.Session.Views.Assembly.Mechanics, commercials, ModeledMesh).Values.ToList();
        static Core.Geometry.Vector3 M(double x, double y, double z) => new((float)(x / 1000), (float)(y / 1000), (float)(z / 1000));
        return new Core.Geometry.Aabb(M(boxes.Min(b => b.Min.X), boxes.Min(b => b.Min.Y), boxes.Min(b => b.Min.Z)), M(boxes.Max(b => b.Max.X), boxes.Max(b => b.Max.Y), boxes.Max(b => b.Max.Z)));
    }

    /// <summary>Enseña los marcos de una toma grabada (A2) como los de la física al simular; null vuelve a las Poses.</summary>
    public void ShowTakeFrames(IReadOnlyDictionary<string, Rigid>? frames) => ShowFrames(frames);

    private void FillExplodeSteps(MechanicsModel model)
    {
        var names = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        for (int i = 0; i < model.Explode.Count; i++)
        {
            var step = model.Explode[i];
            int index = i;
            var row = new Grid { ColumnSpacing = 4 };
            foreach (var w in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto }) row.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            string what = step.Name.Length > 0 ? step.Name : string.Join(", ", step.Parts.Take(3).Select(p => names.GetValueOrDefault(p, p))) + (step.Parts.Count > 3 ? "…" : "");
            row.Children.Add(new TextBlock { Text = $"{(i + 1).ToString(Es)}. {what}", Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var distance = new TextBox { Text = step.Distance.ToString("0.#", Es), Width = 64 };
            AutomationProperties.SetName(distance, $"Distancia del paso {i + 1} de explosionado (mm)");
            distance.LostFocus += (_, _) => SetExplodeDistance(index, distance.Text);
            distance.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) SetExplodeDistance(index, distance.Text);
            };
            Grid.SetColumn(distance, 1);
            row.Children.Add(distance);
            foreach (var (label, column, name, action) in new (string, int, string, Action)[]
            {
                ("↑", 2, "Subir el paso", () => MoveExplodeStep(index, -1)),
                ("↓", 3, "Bajar el paso", () => MoveExplodeStep(index, 1)),
                ("✕", 4, "Quitar el paso", () => RemoveExplodeStep(index)),
            })
            {
                var button = new Button { Content = label, Padding = new Thickness(6, 2, 6, 2) };
                AutomationProperties.SetName(button, $"{name} {i + 1} de explosionado");
                button.Click += (_, _) => action();
                Grid.SetColumn(button, column);
                row.Children.Add(button);
            }
            ExplodeSteps.Children.Add(row);
        }
    }

    /// <summary>La distancia (mm) del paso <paramref name="index"/> del explosionado (un paso de deshacer); false si no es un número ≥ 0.</summary>
    public bool SetExplodeDistance(int index, string text)
    {
        if (_services is null || index < 0 || index >= _services.Session.Views.Assembly.Mechanics.Explode.Count) return false;
        if (!TryNumber(text, out double d) || d < 0)
        {
            ExplodeText.Text = $"«{text}» no vale como distancia: escriba los mm (0 o más).";
            return false;
        }
        if (Math.Abs(_services.Session.Views.Assembly.Mechanics.Explode[index].Distance - d) < 1e-9) return true;
        _services.Session.Views.EditMechanics("distancia del explosionado", m => m.Explode[index] = m.Explode[index] with { Distance = d });
        SetExplode(_explode);
        Refresh();
        return true;
    }

    /// <summary>Sube (−1) o baja (+1) un paso del explosionado (un paso de deshacer): el orden en que salen las piezas.</summary>
    public bool MoveExplodeStep(int index, int by)
    {
        int to = index + by;
        if (_services is null || index < 0 || to < 0 || to >= _services.Session.Views.Assembly.Mechanics.Explode.Count) return false;
        _services.Session.Views.EditMechanics("ordenar el explosionado", m => (m.Explode[index], m.Explode[to]) = (m.Explode[to], m.Explode[index]));
        SetExplode(_explode);
        Refresh();
        return true;
    }

    private void RemoveExplodeStep(int index)
    {
        if (_services is null || index < 0 || index >= _services.Session.Views.Assembly.Mechanics.Explode.Count) return;
        _services.Session.Views.EditMechanics("quitar un paso del explosionado", m => m.Explode.RemoveAt(index));
        SetExplode(_explode);
        Refresh();
    }

    private void OnExplodeAmount(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => SetExplode(e.NewValue);

    /// <summary>Enseña el explosionado en <paramref name="t"/> (0 armado, 1 explosionado), sin tocar el modelo.</summary>
    public void SetExplode(double t)
    {
        _explode = t;
        if (_services is null) return;
        var model = _services.Session.Views.Assembly.Mechanics;
        ShowFrames(t <= 0 || model.Explode.Count == 0 ? null : ExplodedView.Frames(model, t));
    }

    /// <summary>Ctrl+Mayús+E: explosiona o reúne con animación (1,5 s).</summary>
    public void ToggleExplode()
    {
        if (_services is null) return;
        if (_services.Session.Views.Assembly.Mechanics.Explode.Count == 0 && AutoExplode() == 0) return;
        double from = _explode, to = _explode < 0.5 ? 1 : 0;
        int frame = 0;
        const int Frames = 90;
        Animate(() =>
        {
            ExplodeAmount.Value = from + (to - from) * ++frame / Frames;
            return frame < Frames;
        });
    }

    private void Animate(Func<bool> tick)
    {
        _timer?.Stop();
        _timer = Shell.UiTimers.Track(new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / 60) });
        _timer.Tick += (_, _) =>
        {
            if (!tick()) _timer?.Stop();
        };
        _timer.Start();
    }
}
