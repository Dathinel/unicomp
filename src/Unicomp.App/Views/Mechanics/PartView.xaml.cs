// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Windows.System;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// El contexto Pieza (ronda C2.9): enseña el árbol y el inspector de la <see cref="PartSession"/> y la pieza en el 3D. La
/// regeneración va en segundo plano: mientras tanto se ve la forma anterior (o la malla guardada en el .unicomp). Escribir en
/// un campo regenera una copia como vista previa sin tocar el historial; Intro lo acepta (un paso de deshacer).
/// </summary>
internal sealed partial class PartView : UserControl, IEditorView
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;
    private EditorServices? _services;
    private MaterialLibrary? _materials;
    private PartResult? _result;
    private PartResult? _preview;
    private int _generation;
    private int _previewGeneration;
    private (PartResult? For, SolidMesh? Mesh) _shownMesh;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _previewTimer;
    private (string Feature, string Key, string Value)? _pending;
    private string _sectionPlane = "xy";
    private string _sectionOffset = "0";
    private string? _measured;

    public PartView() => InitializeComponent();

    /// <summary>La pieza para el 3D cambió (regeneración, vista previa o elección): el lienzo la vuelve a pintar.</summary>
    public event Action<IReadOnlyList<MechanicsSceneItem>>? SceneChanged;

    /// <summary>El último resultado enseñado (el de la pieza abierta, al día o no).</summary>
    internal PartResult? Result => _result;

    /// <summary>La regeneración en curso (la autoprueba la espera).</summary>
    internal Task<PartResult>? Regenerating { get; private set; }

    private PartSession Part => _services!.Session.Part;

    public void Attach(EditorServices services)
    {
        _services = services;
        (_materials, _, _) = MechanicsPanel.Load(EditorServices.LibraryDirectory, EditorServices.LibraryLocations);
        _previewTimer = Shell.UiTimers.Create(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
        _previewTimer.Interval = TimeSpan.FromMilliseconds(150);
        _previewTimer.IsRepeating = false;
        _previewTimer.Tick += Shell.UiTimers.Guarded(() => StartPreview());
    }

    /// <summary>Los botones de la barra (para que la ventana les ponga la pista con su tecla).</summary>
    public IEnumerable<FrameworkElement> ToolButtons => Tools.Children.OfType<StackPanel>().SelectMany(p => p.Children).OfType<FrameworkElement>().Where(e => e.Tag is string);

    /// <summary>Rehace el panel con la pieza abierta; si su árbol cambió, la regenera en segundo plano.</summary>
    public void Refresh()
    {
        CancelBlenderIfPartChanged(_services?.Session.Part.Definition?.Id);
        if (_services is null || Part.Definition is not { } part)
        {
            Breadcrumb.Text = "Montaje › Mecánica";
            Status.Text = "No hay pieza abierta: «Nueva pieza» en Mecánica.";
            return;
        }

        Breadcrumb.Text = $"Montaje › Mecánica › {part.Name}";
        _preview = null;
        if (Part.Current(part) is { } current) _result = current;
        else StartRegeneration(part);
        Fill(part);
    }

    private void Fill(PartDefinition part)
    {
        bool fresh = _result is not null && Part.Current(part) == _result;
        Status.Text = (Part.Notice is { } notice ? notice + " " : "") + PartPanel.Status(part, fresh ? _result : null);
        FillTree(part);
        FillInspector(part);
        FillVariables(part);
        FillMeasure(part);
        if (MeshExpander.IsExpanded) FillMesh();
        PushScene(part);
    }

    private async void StartRegeneration(PartDefinition part)
    {
        int generation = ++_generation;
        try
        {
            Regenerating = Part.RegenerateAsync(part);
            var r = await Regenerating;
            if (generation != _generation || Part.Definition is not { } now || now.Id != part.Id) return;
            _result = r;
            Fill(now);
            _services?.Shell.Hint(PartPanel.Status(now, r));
        }
        catch (OperationCanceledException)
        {
        }
        catch (KernelException e)
        {
            Status.Text = e.Message;
        }
#pragma warning disable CA1031 // async void: una excepción aquí cerraría la app; se dice en la barra de la pieza.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Status.Text = "No se pudo regenerar la pieza: " + e.Message;
        }
    }

    /// <summary>Espera a que termine la regeneración en curso (la autoprueba y las acciones que necesitan la forma al día).</summary>
    internal async Task<PartResult?> SettleAsync()
    {
        while (Regenerating is { IsCompleted: false } task)
        {
            try { await task; }
            catch (OperationCanceledException) { }
        }
        await Task.Yield();
        return Part.Definition is { } d ? Part.Current(d) ?? _result : _result;
    }

    // --- Árbol ---

    private void FillTree(PartDefinition part)
    {
        Tree.Children.Clear();
        foreach (var row in PartPanel.Tree(part, _result))
        {
            if (row.FeatureId is null)
            {
                Tree.Children.Add(new TextBlock { Text = row.Text, Style = ThemeResources.Style("CaptionTextStyle"), Foreground = ThemeResources.Brush("AccentBrush"), Margin = new Thickness(8, 2, 0, 2) });
                continue;
            }

            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            header.Children.Add(StatusIcon(row.Status));
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = row.Text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            if (row.Message is { } m && row.Status is FeatureStatus.Error or FeatureStatus.Warning)
                text.Children.Add(new TextBlock { Text = m, Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            header.Children.Add(text);
            var button = new Button { Content = header, Style = ThemeResources.Style("CatalogItemStyle"), Margin = new Thickness(8 + 16 * row.Depth, 0, 0, 0) };
            if (row.FeatureId == Part.Selected) button.Background = ThemeResources.Brush("AccentSubtleBrush");
            AutomationProperties.SetName(button, row.Text);
            string id = row.FeatureId;
            button.Click += (_, _) =>
            {
                Part.Select(id == "origin" ? null : id);
                _picking = null;
                Fill(part);
            };
            button.DoubleTapped += (_, _) =>
            {
                if (part.Find(id) is { Kind: FeatureKinds.Sketch })
                {
                    _services!.Session.Sketch.Activate(id);
                    _services.Shell.Invoke("view.sketch");
                }
            };
            Tree.Children.Add(button);
        }
    }

    private static FontIcon StatusIcon(FeatureStatus status)
    {
        string key = status switch { FeatureStatus.Error or FeatureStatus.Blocked => "WarningError", FeatureStatus.Warning => "Warning", _ => "GuideDone" };
        string brush = status switch
        {
            FeatureStatus.Error => "WarningErrorBrush",
            FeatureStatus.Warning => "WarningBrush",
            FeatureStatus.Suppressed or FeatureStatus.RolledBack or FeatureStatus.Blocked => "StrokeBrush",
            _ => "AccentBrush",
        };
        return new FontIcon { Glyph = ThemeResources.Icon(key + "Glyph"), Foreground = ThemeResources.Brush(brush), FontSize = ThemeResources.Size("IconFontSize"), VerticalAlignment = VerticalAlignment.Top };
    }

    // --- Inspector ---

    private NamedShape? BodyBefore(PartDefinition part, string featureId)
    {
        if (_result is null) return null;
        int at = part.IndexOf(featureId);
        for (int i = at - 1; i >= 0; i--)
            if (_result.Of(part.Features[i].Id)?.Body is { } b) return b;
        return null;
    }

    // Si la pieza se está regenerando no se espera: la lista sale vacía y se rellena al terminar.
    private List<(TopoRef Ref, string Text)> Faces(PartDefinition part, NamedShape body) =>
        Part.Service.TryUse(part.Id, k => PartPanel.NamedFaces(new PartRegenerator(k, Part.Service.Cache), part, body).ToList(), out var faces) ? faces : [];

    private List<(TopoRef Ref, string Text)> Bodies(PartDefinition part, NamedShape body) =>
        Part.Service.TryUse(part.Id, k => PartPanel.NamedBodies(new PartRegenerator(k, Part.Service.Cache), part, body).ToList(), out var bodies) ? bodies : [];

    private void FillInspector(PartDefinition part)
    {
        Inspector.Children.Clear();
        if (Part.Selected is not { } id || part.Find(id) is not { } f)
        {
            Inspector.Children.Add(new TextBlock { Text = "Elija una operación del árbol, o cree una con la barra de arriba (E extruir, F redondeo, H agujero…).", Style = ThemeResources.Style("PlaceholderTextStyle"), TextWrapping = TextWrapping.Wrap });
            return;
        }

        var name = new TextBox { Text = f.Name, Header = FeatureKinds.Label(f.Kind) };
        AutomationProperties.SetName(name, "Nombre de la operación");
        name.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (Part.Rename(id, name.Text)) Refresh();
        };
        Inspector.Children.Add(name);

        var body = BodyBefore(part, id);
        var faces = body is null ? [] : Faces(part, body).ToList();
        // Los cuerpos solo para las operaciones que los eligen (y NamedBodies no da nada con uno solo): esto corre en la interfaz.
        var bodies = body is null || !PartPanel.ChoosesBodies(f) ? [] : Bodies(part, body);
        var known = faces.Concat(bodies).ToList();
        foreach (var field in PartPanel.Fields(part, f, body, _ => faces, bodies))
        {
            switch (field.Kind)
            {
                case PartFieldKind.Expression:
                {
                    var box = new TextBox { Header = field.Label, Text = field.Value, PlaceholderText = field.Hint };
                    AutomationProperties.SetName(box, field.Label);
                    string key = field.Key, original = field.Value;
                    box.TextChanged += (_, _) =>
                    {
                        _pending = (id, key, box.Text);
                        _previewTimer?.Stop();
                        _previewTimer?.Start();
                    };
                    box.KeyDown += (_, e) =>
                    {
                        if (e.Key != VirtualKey.Enter) return;
                        e.Handled = true;
                        Commit(id, key, box.Text, original);
                    };
                    box.LostFocus += (_, _) => Commit(id, key, box.Text, original);
                    Inspector.Children.Add(box);
                    break;
                }
                case PartFieldKind.Reference when field.Choices.Count == 0:
                {
                    var list = f.RefList(field.Key);
                    Inspector.Children.Add(new TextBlock
                    {
                        Text = $"{field.Label}: {(list.Count == 0 ? "nada elegido" : string.Join(", ", list))}",
                        Style = ThemeResources.Style("BodyTextStyle"),
                        TextWrapping = TextWrapping.Wrap,
                    });
                    Inspector.Children.Add(PickButton(f, field.Key, field.Label));
                    if (list.Count > 0) Inspector.Children.Add(ClearButton(id, field.Key, field.Label));
                    break;
                }
                case PartFieldKind.Choice:
                case PartFieldKind.Reference:
                {
                    var combo = new ComboBox { Header = field.Label, HorizontalAlignment = HorizontalAlignment.Stretch };
                    AutomationProperties.SetName(combo, field.Label);
                    foreach (var (_, text) in field.Choices) combo.Items.Add(text);
                    int selected = -1;
                    for (int i = 0; i < field.Choices.Count; i++) if (field.Choices[i].Value == field.Value) selected = i;
                    combo.SelectedIndex = selected;
                    string key = field.Key;
                    bool reference = field.Kind == PartFieldKind.Reference;
                    var choices = field.Choices;
                    combo.SelectionChanged += (_, _) =>
                    {
                        if (combo.SelectedIndex < 0) return;
                        string value = choices[combo.SelectedIndex].Value;
                        if (reference)
                        {
                            // «—» la quita; en una lista (cuerpos) suma o quita, como un clic en el 3D. Un solo paso de deshacer.
                            if (PartPanel.WithRefChoice(f, key, value, known) is not null)
                                Part.Update(id, x => PartPanel.WithRefChoice(x, key, value, known) ?? x, $"referencia {key}");
                        }
                        else
                        {
                            var (param, text) = PartPanel.ParamFor(f, key, value);
                            Part.SetParam(id, param, text);
                        }
                        Refresh();
                    };
                    Inspector.Children.Add(combo);
                    if (reference) Inspector.Children.Add(PickButton(f, key, field.Label));
                    break;
                }
            }
        }

        if (_result?.Of(id) is { } r)
        {
            if (r.Message is { } m) Inspector.Children.Add(new TextBlock { Text = m, Style = ThemeResources.Style("BodyTextStyle"), Foreground = ThemeResources.Brush(r.Status == FeatureStatus.Error ? "WarningErrorBrush" : "WarningBrush"), TextWrapping = TextWrapping.Wrap });
            foreach (var note in r.Notes) Inspector.Children.Add(new TextBlock { Text = note, Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap });
        }
    }

    // --- Elegir en el 3D ---

    private (string Feature, string Key, PickKind Kind, bool Multi)? _picking;

    /// <summary>La referencia que se está eligiendo con el ratón en el 3D, o null.</summary>
    internal (string Feature, string Key)? Picking => _picking is { } p ? (p.Feature, p.Key) : null;

    private Button PickButton(Feature f, string key, string label)
    {
        var (kind, multi) = PartPanel.PickFor(f, key);
        bool armed = _picking is { } p && p.Feature == f.Id && p.Key == key;
        string what = kind switch { PickKind.Edge => "aristas", PickKind.Vertex => "vértices", _ => "caras" };
        var button = new Button { Content = armed ? $"Eligiendo {what} en el 3D (pulse para terminar)" : $"Elegir {(multi ? what : what[..^1])} en el 3D", Margin = new Thickness(0, 2, 0, 6) };
        if (armed) button.Background = ThemeResources.Brush("AccentSubtleBrush");
        AutomationProperties.SetName(button, $"Elegir en el 3D: {label}");
        string id = f.Id;
        button.Click += (_, _) =>
        {
            ArmPick(armed ? null : id, key);
            if (Part.Definition is { } part) Fill(part);
        };
        return button;
    }

    private Button ClearButton(string id, string key, string label)
    {
        var button = new Button { Content = "Quitar lo elegido", Margin = new Thickness(0, 0, 0, 6) };
        AutomationProperties.SetName(button, $"Quitar lo elegido: {label}");
        button.Click += (_, _) =>
        {
            Part.Update(id, x => x.WithoutRef(key), $"quitar {key}");
            Refresh();
        };
        return button;
    }

    /// <summary>Empieza (o, con null, termina) a elegir en el 3D la referencia <paramref name="key"/> de la operación.</summary>
    internal void ArmPick(string? featureId, string key)
    {
        if (featureId is null || Part.Definition?.Find(featureId) is not { } f)
        {
            _picking = null;
            return;
        }
        var (kind, multi) = PartPanel.PickFor(f, key);
        _picking = (featureId, key, kind, multi);
        string what = kind switch { PickKind.Edge => "una arista", PickKind.Vertex => "un vértice", _ => "una cara" };
        _services?.Shell.Hint($"Haga clic en {what} de la pieza{(multi ? " (cada clic suma; otra vez la quita)" : "")}. Se elige sobre la forma de antes de «{f.Name}».");
    }

    /// <summary>
    /// Un clic en el 3D (rayo del visor) con una referencia armada: elige la cara, arista o vértice del cuerpo de antes de la
    /// operación y lo guarda como consulta topológica (un paso de deshacer). Devuelve si eligió algo.
    /// </summary>
    internal bool PickAt(Unicomp.Core.Geometry.Ray ray)
    {
        if (_picking is not { } p || Part.Definition is not { } part || part.Find(p.Feature) is not { } f) return false;
        var body = BodyBefore(part, p.Feature);
        if (body is null)
        {
            _services?.Shell.Hint("Aún no hay sólido antes de esta operación: no hay nada que elegir.");
            return false;
        }
        var (origin, direction) = PartPanel.ToPart(ray, Part.Instance(part)?.Pose ?? default);
        if (!Part.Service.TryUse(part.Id, k => PartPick.Pick(new PartRegenerator(k, Part.Service.Cache), body, origin, direction, p.Kind), out var hit))
        {
            _services?.Shell.Hint("La pieza se está regenerando: vuelva a hacer clic en un momento.");
            return false;
        }
        if (hit is not { } h)
        {
            _services?.Shell.Hint("Ahí no hay pieza: haga clic sobre ella.");
            return false;
        }
        Part.Update(p.Feature, x => x.WithRefs(p.Key, PartPanel.WithPicked(x, p.Key, h.Ref, p.Multi)), $"elegir {p.Key} en el 3D");
        if (!p.Multi) _picking = null;
        _services?.Shell.Hint($"Elegido: {h.Ref}.");
        Refresh();
        return true;
    }

    /// <summary>
    /// Selección por caja en el 3D (Mayús + arrastre) con un campo de varias referencias armado, en un solo paso de deshacer: las caras
    /// que se ven dentro de la caja (un rayo por cada una); las aristas y los vértices de esas caras cuyos puntos, proyectados con
    /// <paramref name="toScreen"/> (metros de la escena a DIP), caen todos dentro (ventana) o alguno dentro (cruce). Las ya elegidas se
    /// quedan. Devuelve cuántas añadió.
    /// </summary>
    internal int PickMany(IReadOnlyList<Unicomp.Core.Geometry.Ray> rays, bool window, Windows.Foundation.Rect box, Func<System.Numerics.Vector3, Windows.Foundation.Point> toScreen)
    {
        ArgumentNullException.ThrowIfNull(rays);
        ArgumentNullException.ThrowIfNull(toScreen);
        if (_picking is not { Multi: true } p || Part.Definition is not { } part || part.Find(p.Feature) is null)
        {
            _services?.Shell.Hint("La caja elige cuando está armado un campo de varias caras, aristas o vértices («Elegir en el 3D»).");
            return 0;
        }
        if (BodyBefore(part, p.Feature) is not { } body)
        {
            _services?.Shell.Hint("Aún no hay sólido antes de esta operación: no hay nada que elegir.");
            return 0;
        }
        var pose = Part.Instance(part)?.Pose ?? default;
        var world = MechanicsMesh.World(pose);
        // Del marco de la pieza (mm, z arriba) a la pantalla, como PartPanel.ToMesh y la Pose de la instancia.
        bool Inside(Point3d q) => box.Contains(toScreen(System.Numerics.Vector3.Transform(new System.Numerics.Vector3((float)q.X, (float)q.Z, (float)-q.Y) * 0.001f, world)));
        if (!Part.Service.TryUse(part.Id, k =>
        {
            var regenerator = new PartRegenerator(k, Part.Service.Cache);
            var faces = new SortedSet<int>();
            foreach (var ray in rays)
            {
                var (origin, direction) = PartPanel.ToPart(ray, pose);
                if (k.Ray(body.Shape, origin, Vec.Normalize(direction)) is { Length: > 0 } hits) faces.Add(hits[0].Face);
            }
            var found = new List<TopoRef>();
            switch (p.Kind)
            {
                case PickKind.Face:
                    found.AddRange(faces.Select(f => regenerator.FaceRef(body, f)));
                    break;
                case PickKind.Edge:
                    foreach (int e in faces.SelectMany(f => k.Adjacent(body.Shape, SubshapeKind.Face, f, SubshapeKind.Edge)).Distinct())
                    {
                        var info = k.Edge(body.Shape, e);
                        if (info.Degenerated) continue;
                        // shortcut: la arista se prueba por su principio, su mitad y su final (y el punto opuesto si es cerrada); una curva muy torcida que sale y entra de la caja puede quedar fuera en ventana. Muestrear la curva si se ve.
                        Point3d[] samples = info.Closed ? [info.Start, info.Mid, Vec.Sub(Vec.Scale(info.Center, 2), info.Mid)] : [info.Start, info.Mid, info.End];
                        if (!(window ? samples.All(Inside) : samples.Any(Inside))) continue;
                        try
                        {
                            found.Add(regenerator.EdgeRef(body, e));
                        }
                        catch (FeatureException)
                        {
                        }
                    }
                    break;
                default:
                    foreach (int v in faces.SelectMany(f => k.Adjacent(body.Shape, SubshapeKind.Face, f, SubshapeKind.Vertex)).Distinct())
                    {
                        if (!Inside(k.SubshapeBounds(body.Shape, SubshapeKind.Vertex, v).Min)) continue;
                        try
                        {
                            found.Add(regenerator.VertexRef(body, v));
                        }
                        catch (FeatureException)
                        {
                        }
                    }
                    break;
            }
            return found;
        }, out var refs))
        {
            _services?.Shell.Hint("La pieza se está regenerando: vuelva a hacer la caja en un momento.");
            return 0;
        }
        var current = part.Find(p.Feature)!.RefList(p.Key).Select(PartPanel.Key).ToHashSet(StringComparer.Ordinal);
        var added = refs.Where(r => current.Add(PartPanel.Key(r))).ToList();
        if (added.Count == 0)
        {
            _services?.Shell.Hint("La caja no añadió nada nuevo.");
            return 0;
        }
        Part.Update(p.Feature, x => x.WithRefs(p.Key, [.. x.RefList(p.Key), .. added]), $"elegir {added.Count} con la caja");
        _services?.Shell.Hint($"{added.Count} elegidas con la caja ({(window ? "ventana" : "cruce")}).");
        Refresh();
        return added.Count;
    }

    private void Commit(string featureId, string key, string value, string original)
    {
        _previewTimer?.Stop();
        _pending = null;
        if (value == original || Part.Definition?.Find(featureId)?.Param(key) == value) return;
        Part.SetParam(featureId, key, value);
        _services?.Shell.Refresh();
    }

    /// <summary>Vista previa en vivo: regenera una copia de la pieza con lo que se está escribiendo, sin pasar por el historial.</summary>
    private async void StartPreview()
    {
        if (_pending is not { } p || Part.Definition is not { } part) return;
        var copy = part.Clone();
        int i = copy.IndexOf(p.Feature);
        if (i < 0) return;
        copy.Features[i] = copy.Features[i].With(p.Key, p.Value);
        int generation = ++_previewGeneration;
        try
        {
            var r = await Part.Service.RegenerateAsync(copy, Part.Context(copy));
            if (generation != _previewGeneration) return;
            _preview = r;
            Status.Text = r.Of(p.Feature) is { Status: FeatureStatus.Error, Message: { } m } ? "Vista previa: " + m : "Vista previa (Intro la acepta): " + PartPanel.Status(copy, r);
            PushScene(part);
        }
        catch (Exception e) when (e is OperationCanceledException or KernelException)
        {
        }
#pragma warning disable CA1031 // async void: una excepción aquí cerraría la app.
        catch (Exception e)
#pragma warning restore CA1031
        {
            Status.Text = "Vista previa: " + e.Message;
        }
    }

    // --- Variables y variantes ---

    private void FillVariables(PartDefinition part)
    {
        Variables.Children.Clear();
        var values = Part.Values(part);
        foreach (var v in part.Variables)
        {
            var box = new TextBox { Header = v.Name, Text = v.Expr };
            string shown = values.Values.TryGetValue(v.Name, out var q) ? string.Create(Es, $"= {q.Value:0.###} {q.Unit}") : values.Errors.GetValueOrDefault(v.Name, "");
            ToolTipService.SetToolTip(box, shown);
            AutomationProperties.SetName(box, $"Expresión de {v.Name}");
            var variable = v;
            box.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                if (!Part.SetVariable(variable.Name, box.Text, variable.Unit, variable.Comment)) _services?.Shell.Hint(Part.Notice ?? "");
                Refresh();
            };
            Variables.Children.Add(box);
        }

        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var newName = new TextBox { PlaceholderText = "nombre" };
        var newExpr = new TextBox { PlaceholderText = "expresión (40, ancho/2…)" };
        AutomationProperties.SetName(newName, "Nombre de la variable nueva");
        AutomationProperties.SetName(newExpr, "Expresión de la variable nueva");
        Grid.SetColumn(newExpr, 1);
        var add = new Button { Content = "Añadir" };
        Grid.SetColumn(add, 2);
        add.Click += (_, _) =>
        {
            if (!Part.SetVariable(newName.Text.Trim(), newExpr.Text)) _services?.Shell.Hint(Part.Notice ?? "");
            Refresh();
        };
        row.Children.Add(newName);
        row.Children.Add(newExpr);
        row.Children.Add(add);
        Variables.Children.Add(row);

        if (part.Configurations.Count > 0 && Part.Instance(part) is { } instance)
        {
            var combo = new ComboBox { Header = "Variante de la tabla de diseño", HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.Items.Add("Base");
            foreach (var c in part.Configurations) combo.Items.Add(c.Name);
            combo.SelectedIndex = instance.Configuration is { } current ? part.Configurations.FindIndex(c => c.Name == current) + 1 : 0;
            combo.SelectionChanged += (_, _) =>
            {
                Part.UseConfiguration(instance.Id, combo.SelectedIndex <= 0 ? null : part.Configurations[combo.SelectedIndex - 1].Name);
                Refresh();
            };
            Variables.Children.Add(combo);
        }
    }

    // --- Medir ---

    private void FillMeasure(PartDefinition part)
    {
        MeasurePanel.Children.Clear();
        if (_result?.Body is not { } body || Part.Service.Kernel is null)
        {
            MeasurePanel.Children.Add(new TextBlock { Text = "Sin sólido todavía.", Style = ThemeResources.Style("PlaceholderTextStyle") });
            return;
        }

        var material = part.MaterialId ?? Part.Instance(part)?.MaterialId;
        var found = material is null ? null : _materials?.Find(material);
        double density = found?.Density is > 0 ? found.Density / 1000 : 1.24;
        if (_physical is not { } cached || !ReferenceEquals(cached.Body, body) || cached.Density != density)
        {
            MeasurePanel.Children.Add(new TextBlock { Text = "Calculando volumen y masa…", Style = ThemeResources.Style("PlaceholderTextStyle") });
            ComputePhysical(part, body, density);
            return;
        }
        var p = cached.Properties;
        MeasurePanel.Children.Add(new TextBlock
        {
            Text = string.Create(Es, $"Volumen {p.Volume / 1000:0.##} cm³ · masa {p.Mass:0.#} g ({found?.Name ?? "PLA, 1,24 g/cm³"}) · centro de gravedad ({p.Center.X:0.#}; {p.Center.Y:0.#}; {p.Center.Z:0.#}) mm"),
            Style = ThemeResources.Style("BodyTextStyle"),
            TextWrapping = TextWrapping.Wrap,
        });

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var plane = new ComboBox { Width = 90 };
        foreach (var name in new[] { "XY", "XZ", "YZ" }) plane.Items.Add(name);
        plane.SelectedIndex = _sectionPlane switch { "xz" => 1, "yz" => 2, _ => 0 };
        AutomationProperties.SetName(plane, "Plano de la sección");
        var offset = new TextBox { Text = _sectionOffset, Width = 70 };
        AutomationProperties.SetName(offset, "Desfase de la sección en milímetros");
        var go = new Button { Content = "Sección exacta" };
        go.Click += (_, _) =>
        {
            _sectionPlane = plane.SelectedIndex switch { 1 => "xz", 2 => "yz", _ => "xy" };
            _sectionOffset = offset.Text;
            _measured = Section(part, body);
            FillMeasure(part);
        };
        row.Children.Add(plane);
        row.Children.Add(offset);
        row.Children.Add(go);
        MeasurePanel.Children.Add(row);
        if (_measured is { } text) MeasurePanel.Children.Add(new TextBlock { Text = text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap });
    }

    private (NamedShape Body, double Density, PhysicalProperties Properties)? _physical;

    /// <summary>Volumen, masa y centro de gravedad en otro hilo (con el candado de la pieza); al terminar, se rehace Medir.</summary>
    private async void ComputePhysical(PartDefinition part, NamedShape body, double density)
    {
        var service = Part.Service;
        string id = part.Id;
        try
        {
            var p = await Task.Run(() => service.Use(id, k => PartMeasure.Physical(k, body.Shape, density)));
            _physical = (body, density, p);
            if (ReferenceEquals(_result?.Body, body) && Part.Definition is { } now && now.Id == id) FillMeasure(now);
        }
        catch (KernelException e)
        {
            Status.Text = e.Message;
        }
    }

    private string Section(PartDefinition part, NamedShape body)
    {
        if (!double.TryParse(_sectionOffset.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return "El desfase no es un número.";
        var frame = _sectionPlane switch { "xz" => Frame3d.XZ, "yz" => Frame3d.YZ, _ => Frame3d.XY };
        frame = frame with { Origin = Vec.Scale(frame.Normal, d) };
        try
        {
            var s = Part.Service.Use(part.Id, k => PartMeasure.Section(k, body.Shape, frame));
            return string.Create(Es, $"Sección {_sectionPlane.ToUpperInvariant()} a {d:0.##} mm: A = {s.Area:0.##} mm², Iu = {s.Iu:0} mm⁴, Iv = {s.Iv:0} mm⁴, centroide ({s.Centroid.X:0.##}; {s.Centroid.Y:0.##}; {s.Centroid.Z:0.##}).");
        }
        catch (KernelException e)
        {
            return e.Message;
        }
    }

    // --- 3D ---

    /// <summary>La pieza al 3D: la teselación se hace en otro hilo (con el candado de la pieza) y se guarda para no repetirla.</summary>
    private async void PushScene(PartDefinition part)
    {
        var shown = _preview ?? _result;
        SolidMesh? mesh;
        if (shown?.Body is { } body && Part.Service.Kernel is not null)
        {
            if (!ReferenceEquals(_shownMesh.For, shown) && Part.MeshOf(part, shown) is { } done) _shownMesh = (shown, done);
            if (!ReferenceEquals(_shownMesh.For, shown))
            {
                var service = Part.Service;
                string id = part.Id;
                try
                {
                    _shownMesh = (shown, await Task.Run(() => service.Mesh(id, body)));
                }
                catch (KernelException e)
                {
                    Status.Text = e.Message;
                    return;
                }
                if (!ReferenceEquals(shown, _preview ?? _result)) return;
            }
            mesh = _shownMesh.Mesh;
        }
        else mesh = Part.StoredMesh(part);
        if (mesh is null || Part.Definition?.Id != part.Id)
        {
            SceneChanged?.Invoke([]);
            return;
        }

        var instance = Part.Instance(part);
        var tint = shown?.Features.Any(f => f.Status is FeatureStatus.Error or FeatureStatus.Blocked) == true ? CheckStatus.Fail
            : shown?.Blocks == true ? CheckStatus.Warning : CheckStatus.Pass;
        mesh = part.Detail?.Combine(mesh) ?? mesh;
        var triangle = PartPanel.ToMesh(mesh, part.Surface is { } surface ? new Vector4(surface.BaseColor[0], surface.BaseColor[1], surface.BaseColor[2], surface.BaseColor[3]) : PartPanel.Appearance(part));
        triangle.Surface = part.Surface?.Resolve(Part.Mechanics.Files);
        SceneChanged?.Invoke([new MechanicsSceneItem(instance?.Id ?? part.Id, triangle, MechanicsMesh.World(instance?.Pose ?? default), tint)]);
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) _services?.Shell.Invoke(id);
    }
}
