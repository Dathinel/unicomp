// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Unicomp.App.Services.Settings;
using Unicomp.App.Theme;

namespace Unicomp.App.Shell;

internal sealed partial class CanvasHost : UserControl, IEditorView
{
    private bool _schematicPressed;

    public CanvasHost()
    {
        InitializeComponent();
        // GotFocus y LostFocus suben desde el esquema y su cuadro de valor: el borde se queda mientras el foco esté dentro.
        GotFocus += (_, _) => Frame.BorderBrush = ThemeResources.Brush("AccentBrush");
        LostFocus += (_, _) => Frame.BorderBrush = ThemeResources.Brush(PartOpen ? "AccentBrush" : "TransparentBrush");
        PointerPressed += (_, _) =>
        {
            if (FocusManager.GetFocusedElement(XamlRoot) is not TextBox)
            {
                Focus(FocusState.Pointer);
            }
        };
        // La pestaña Código (F2.4) tapa el lienzo entero, como el boceto; se crea aquí porque no es una vista XAML.
        Code.Visibility = Visibility.Collapsed;
        Grid.SetColumnSpan(Code, 3);
        Layers.Children.Add(Code);
        Assembly.PointerPressed += (_, _) => _schematicPressed = false;
        Schematic.PointerPressed += (_, _) => _schematicPressed = true;
    }

    public void Attach(EditorServices services)
    {
        Assembly.Attach(services);
        Schematic.Attach(services);
        Mechanics.Attach(services);
        Mechanics.SceneChanged += (panel, selected) =>
        {
            if (View != CanvasView.Mechanics || PartOpen) return;
            var scene = FemScene((panel?.Scene() ?? []).Concat(ModeledItems()).ToList());
            // El mapa de voladizos (C7) sustituye la malla de la pieza elegida; sin el tinte de elegida, que cambiaría sus colores.
            bool map = Mechanics.ShowOverhangs && selected is not null && panel?.Printing(selected) is not null;
            if (map) scene = [.. scene.Select(i => i.PartId == selected ? i with { Mesh = panel!.Printing(selected!)!.Map, Status = Core.Mechanics.CheckStatus.Pass } : i)];
            var origin = panel?.Origin ?? panel?.Model;
            bool frame = _mechanicsFramed is null || !ReferenceEquals(_mechanicsFramed, origin);
            _baseScene = scene;
            Assembly.ShowMechanics(Moved(scene));
            Assembly.SelectedMechanicsPart = map ? null : selected;
            Assembly.SelectedMechanicsParts = Mechanics.SelectedParts;
            if (frame && scene.Count > 0)
            {
                // Con el ancho y el alto del lienzo (la caja entra entera), como las capturas.
                Assembly.Fit([Views.Mechanics.Logic.MechanicsPanel.FocusBounds(scene)]);
                _mechanicsFramed = origin;
            }
        };
        // Arrastrar, reproducir un estudio o explosionar mueven las piezas en el 3D sin tocar el modelo.
        Mechanics.FramesChanged += frames =>
        {
            _frames = frames;
            if (View == CanvasView.Mechanics && !PartOpen && _baseScene is { } scene) Assembly.ShowMechanics(Moved(scene));
        };
        Mechanics.ModeledMesh = p => ModeledItems().FirstOrDefault(i => i.PartId == p.Id)?.Mesh;
        Assembly.Animating = () => Mechanics.Animating;
        Mechanics.SensorHz = reference => services.Session.Definition(reference) is { Electrical.Sensor.Kind: var kind } def && kind.StartsWith("hall", StringComparison.Ordinal)
            && services.Session.StimulusOf(reference) is { } stimulus ? stimulus * def.Electrical.Param("hzPerUnit", 1) : null;
        Sketch.Attach(services);
        Part.Attach(services);
        Drawing.Attach(services);
        Code.Attach(services);
        Assembly.MechanicsClicked += ray =>
        {
            if (PartOpen) Part.PickAt(ray);
        };
        Assembly.MechanicsPicked += (hit, _, ctrl) =>
        {
            if (PartOpen || View != CanvasView.Mechanics) return;
            var item = Assembly.ItemOf(hit);
            if (Mechanics.PickingFem)
            {
                if (item is not null) Mechanics.PickForFem(item, hit.Face);
                return;
            }
            if (Mechanics.PickingMate)
            {
                if (item is not null) Mechanics.PickForMate(item, hit.Face);
                return;
            }
            if (item is not null) Mechanics.SelectMany([item.PartId], ctrl);
            else if (!ctrl) Mechanics.Select(null);
        };
        Assembly.MechanicsBoxed += (hits, window, rect) =>
        {
            if (PartOpen)
            {
                Part.PickMany([.. hits.Select(h => h.Ray)], window, rect, Assembly.ScreenPoint);
                return;
            }
            var parts = window ? Assembly.PartsInside(rect) : hits.Select(h => Assembly.ItemOf(h.Hit)?.PartId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            Mechanics.SelectMany(parts, add: false);
            services.Shell.Hint($"{parts.Count} piezas elegidas con la caja ({(window ? "ventana: solo las que caen enteras" : "cruce: las que toca")}).");
        };
        Assembly.CanDragPart = hit => !PartOpen && Assembly.ItemOf(hit) is { Ghost: false } item && (Mechanics.PhysicsCanDrag(item.PartId) || Mechanics.CanDragPart(item.PartId));
        Assembly.MechanicsDragged += (hit, grab, target) =>
        {
            if (Assembly.ItemOf(hit) is not { } item) return;
            static Core.Cad.Kernel.Point3d P(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
            // Con la física en marcha tira el muelle (F5); si no, el resolvedor del ensamblaje.
            if (Mechanics.PhysicsDrag(item.PartId, P(grab), target is { } pt ? P(pt) : null)) return;
            Mechanics.Drag(item.PartId, P(grab), target is { } t ? P(t) : null);
        };
        Part.SceneChanged += items =>
        {
            if (!PartOpen) return;
            // El resto del montaje en fantasma (diseno-cad.md §8.1) y la pieza abierta encima.
            string? active = services.Session.Part.Definition is { } d ? services.Session.Part.Instance(d)?.Id : null;
            var ghosts = (Mechanics.Panel?.Scene() ?? []).Concat(ModeledItems()).Where(i => i.PartId != active).Select(i => i with { Ghost = true });
            var scene = ghosts.Concat(items).ToList();
            Assembly.ShowMechanics(scene);
            Assembly.SelectedMechanicsPart = null;
            if (items.Count > 0 && !ReferenceEquals(_partFramed, services.Session.Part.Definition?.Id))
            {
                // Con el ancho del lienzo: con el panel de la pieza el 3D es alto y estrecho y Frame (solo el alto) cortaba la caja. El
                // panel estrecha el lienzo después de este primer encuadre: FitAndKeep vuelve a encuadrar al cambiar el tamaño.
                Assembly.FitAndKeep([Views.Mechanics.Logic.MechanicsPanel.Bounds(items)]);
                _partFramed = services.Session.Part.Definition?.Id;
            }
        };
        _services = services;
    }

    private EditorServices? _services;
    private object? _partFramed;
    private List<Views.Mechanics.Logic.MechanicsSceneItem>? _baseScene;
    private IReadOnlyDictionary<string, Core.Mechanics.Rigid>? _frames;

    /// <summary>La escena con las piezas donde dicen los marcos de ahora (arrastre, estudio, explosionado): mundo · (Pose⁻¹ ∘ marco).</summary>
    private List<Views.Mechanics.Logic.MechanicsSceneItem> Moved(List<Views.Mechanics.Logic.MechanicsSceneItem> scene)
    {
        if (_frames is not { } frames || _services is null) return scene;
        var poses = _services.Session.Views.Assembly.Mechanics.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => p.Pose, StringComparer.Ordinal);
        return [.. scene.Select(i => frames.TryGetValue(i.PartId, out var f) && poses.TryGetValue(i.PartId, out var pose) && f != Core.Mechanics.Rigid.FromPose(pose)
            ? i with { World = i.World * Core.Mechanics.Rigid.FromPose(pose).Inverse().Then(f).ToWorldMeters() } : i)];
    }

    /// <summary>Con un mapa de esfuerzos puesto: la pieza del estudio con sus colores y el marcador del peor nodo, y lo demás en fantasma.</summary>
    private List<Views.Mechanics.Logic.MechanicsSceneItem> FemScene(List<Views.Mechanics.Logic.MechanicsSceneItem> scene)
    {
        if (Mechanics.FemOverlay is not { } fem) return scene;
        var shown = scene.Select(i => i.PartId == fem.PartId ? i with { Mesh = fem.Map, Map = true } : i with { Ghost = true }).ToList();
        if (scene.FirstOrDefault(i => i.PartId == fem.PartId) is { } first) shown.Add(first with { Mesh = fem.Marker, Map = true });
        return shown;
    }

    /// <summary>En Mecánica, si está abierto el contexto Pieza (el árbol de operaciones en lugar del panel de piezas).</summary>
    public bool PartOpen { get; private set; }

    // La malla del visor de cada malla del kernel: se convierte una vez (y el 3D sube a la GPU una vez cada una).
    private readonly Views.Mechanics.Logic.ModeledMeshCache _modeledMeshes = new();

    /// <summary>
    /// Las piezas modeladas para la escena de Mecánica, cada instancia con su resultado (su T y su variante): la malla al día o
    /// la del .unicomp, teñida según su árbol; si se está regenerando, la última buena en gris. Aquí no se tesela ni se regenera.
    /// </summary>
    public List<Views.Mechanics.Logic.MechanicsSceneItem> ModeledItems()
    {
        var items = new List<Views.Mechanics.Logic.MechanicsSceneItem>();
        if (_services?.Session.Part is not { } part) return items;
        foreach (var def in part.Mechanics.PartDefinitions)
        {
            foreach (var p in part.Instances(def))
            {
                var (mesh, fresh, result) = part.Shown(def, p);
                if (mesh is null) continue;
                // Con su color (Appearance) y los colores de cara que trajo un STEP; la malla guardada del archivo, sin resultado, va con el de la pieza.
                var tri = _modeledMeshes.Get(mesh, def.Surface?.Resolve(part.Mechanics.Files), m => Views.Mechanics.Logic.PartPanel.ToMesh(m, Views.Mechanics.Logic.PartPanel.Appearance(def),
                    result?.Body is { } body ? Core.Cad.PartRegenerator.FaceColors(def, body) : null));
                var status = result?.Features.Any(f => f.Status is Core.Cad.FeatureStatus.Error or Core.Cad.FeatureStatus.Blocked) == true ? Core.Mechanics.CheckStatus.Fail
                    : result?.Blocks == true ? Core.Mechanics.CheckStatus.Warning : Core.Mechanics.CheckStatus.Pass;
                foreach (var pose in (p.Copies ?? []).Prepend(p.Pose))
                    items.Add(new Views.Mechanics.Logic.MechanicsSceneItem(p.Id, tri, Core.Mechanics.MechanicsMesh.World(pose), status) { Stale = !fresh });
            }
        }
        return items;
    }

    // El modelo mecánico que se encuadró la última vez: al abrir otro montaje (o deshacer) se encuadra de nuevo.
    private object? _mechanicsFramed;

    /// <summary>La pestaña Código: el programa de cada micro (F2.4).</summary>
    public Views.Code.CodeView Code { get; } = new();

    public CanvasView View { get; private set; }

    /// <summary>En Mecánica, si está abierto el contexto Boceto en lugar de la escena con su panel.</summary>
    public bool SketchOpen { get; private set; }

    /// <summary>En Mecánica, si está abierta la subvista Planos.</summary>
    public bool DrawingOpen { get; private set; }

    /// <summary>Montaje, Esquema, Dividido o Mecánica: en Esquema el 3D deja de pintar; al mostrar el esquema se encuadra; en Mecánica el 3D pinta Mechanics o, con <paramref name="sketch"/>, se abre el boceto.</summary>
    public void Show(CanvasView view, bool sketch = false, bool part = false, bool drawing = false)
    {
        Part.CancelBlenderIfPartChanged(_services?.Session.Part.Definition?.Id);
        View = view;
        bool code = view == CanvasView.Code;
        Code.Visibility = code ? Visibility.Visible : Visibility.Collapsed;
        if (code) Code.Refresh();
        bool mechanics = view == CanvasView.Mechanics;
        DrawingOpen = mechanics && drawing;
        Drawing.Visibility = DrawingOpen ? Visibility.Visible : Visibility.Collapsed;
        if (DrawingOpen) (sketch, part) = (false, false);
        // El boceto es un contexto de Mecánica (diseno-cad.md §8.1): tapa el lienzo entero y el 3D deja de pintar.
        SketchOpen = mechanics && sketch;
        // La pieza también: el panel pasa a ser su árbol y el lienzo lleva el marco del acento.
        PartOpen = mechanics && part && !SketchOpen;
        Part.Visibility = PartOpen ? Visibility.Visible : Visibility.Collapsed;
        Frame.BorderThickness = new Thickness(PartOpen ? 3 : 1);
        if (PartOpen) Frame.BorderBrush = ThemeResources.Brush("AccentBrush");
        _partFramed = null;
        Sketch.Visibility = SketchOpen ? Visibility.Visible : Visibility.Collapsed;
        AssemblyColumn.Width = new GridLength(view == CanvasView.Schematic ? 0 : 1, GridUnitType.Star);
        SchematicColumn.Width = new GridLength(view is CanvasView.Assembly or CanvasView.Mechanics or CanvasView.Code ? 0 : 1, GridUnitType.Star);
        MechanicsColumn.Width = new GridLength(mechanics ? 400 : 0);
        Mechanics.Visibility = mechanics && !SketchOpen && !PartOpen ? Visibility.Visible : Visibility.Collapsed;
        _mechanicsFramed = null;
        SplitLine.Visibility = view == CanvasView.Split ? Visibility.Visible : Visibility.Collapsed;
        Assembly.Active = view is not (CanvasView.Schematic or CanvasView.Code) && !SketchOpen && !DrawingOpen;
        Schematic.Visibility = view is CanvasView.Assembly or CanvasView.Mechanics or CanvasView.Code ? Visibility.Collapsed : Visibility.Visible;
        if (SketchOpen)
        {
            UpdateLayout();
            Sketch.Fit();
        }
        else if (PartOpen)
        {
            UpdateLayout();
            Mechanics.Refresh();
            Part.Refresh();
        }
        else if (mechanics)
        {
            // Se encuadra con el ancho nuevo del lienzo, no con el de la vista anterior.
            UpdateLayout();
            Mechanics.Refresh();
        }

        if (!mechanics) Assembly.ShowMechanics(null);
        if (view is CanvasView.Schematic or CanvasView.Split)
        {
            // La columna acaba de cambiar de ancho: se encuadra con el tamaño ya aplicado, no con el de la vista anterior.
            UpdateLayout();
            Schematic.Fit();
        }
    }

    /// <summary>El esquema recibe las acciones de edición: solo en Esquema o, en Dividido, si fue la última vista pulsada.</summary>
    // shortcut: en Dividido manda el último clic, no una selección compartida; D3 la comparte entre las dos vistas.
    public bool ShowingSchematic => View == CanvasView.Schematic || (View == CanvasView.Split && _schematicPressed);
}
