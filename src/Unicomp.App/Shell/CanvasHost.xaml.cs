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
            var scene = (panel?.Scene() ?? []).Concat(ModeledItems()).ToList();
            var origin = panel?.Origin ?? panel?.Model;
            bool frame = _mechanicsFramed is null || !ReferenceEquals(_mechanicsFramed, origin);
            Assembly.ShowMechanics(scene);
            Assembly.SelectedMechanicsPart = selected;
            if (frame && scene.Count > 0)
            {
                Assembly.Camera.Frame(Views.Mechanics.Logic.MechanicsPanel.FocusBounds(scene));
                _mechanicsFramed = origin;
            }
        };
        Sketch.Attach(services);
        Part.Attach(services);
        Drawing.Attach(services);
        Assembly.MechanicsClicked += ray =>
        {
            if (PartOpen) Part.PickAt(ray);
        };
        Part.SceneChanged += items =>
        {
            if (!PartOpen) return;
            // El resto del montaje en fantasma (diseno-cad.md §8.1) y la pieza abierta encima.
            string? active = services.Session.Part.Definition is { } d ? services.Session.Part.Instance(d)?.Id : null;
            var ghosts = (Mechanics.Panel?.Scene() ?? []).Where(i => i.PartId != active).Select(i => i with { Ghost = true });
            var scene = ghosts.Concat(items).ToList();
            Assembly.ShowMechanics(scene);
            Assembly.SelectedMechanicsPart = null;
            if (items.Count > 0 && !ReferenceEquals(_partFramed, services.Session.Part.Definition?.Id))
            {
                Assembly.Camera.Frame(Views.Mechanics.Logic.MechanicsPanel.Bounds(items));
                _partFramed = services.Session.Part.Definition?.Id;
            }
        };
        _services = services;
    }

    private EditorServices? _services;
    private object? _partFramed;

    /// <summary>En Mecánica, si está abierto el contexto Pieza (el árbol de operaciones en lugar del panel de piezas).</summary>
    public bool PartOpen { get; private set; }

    // La malla del visor de cada malla del kernel: se convierte una vez (y el 3D sube a la GPU una vez cada una).
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Core.Cad.Kernel.SolidMesh, Core.Geometry.TriangleMesh> _modeledMeshes = new();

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
                var tri = _modeledMeshes.GetValue(mesh, m => Views.Mechanics.Logic.PartPanel.ToMesh(m));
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

    public CanvasView View { get; private set; }

    /// <summary>En Mecánica, si está abierto el contexto Boceto en lugar de la escena con su panel.</summary>
    public bool SketchOpen { get; private set; }

    /// <summary>En Mecánica, si está abierta la subvista Planos.</summary>
    public bool DrawingOpen { get; private set; }

    /// <summary>Montaje, Esquema, Dividido o Mecánica: en Esquema el 3D deja de pintar; al mostrar el esquema se encuadra; en Mecánica el 3D pinta Mechanics o, con <paramref name="sketch"/>, se abre el boceto.</summary>
    public void Show(CanvasView view, bool sketch = false, bool part = false, bool drawing = false)
    {
        View = view;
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
        SchematicColumn.Width = new GridLength(view is CanvasView.Assembly or CanvasView.Mechanics ? 0 : 1, GridUnitType.Star);
        MechanicsColumn.Width = new GridLength(mechanics ? 400 : 0);
        Mechanics.Visibility = mechanics && !SketchOpen && !PartOpen ? Visibility.Visible : Visibility.Collapsed;
        _mechanicsFramed = null;
        SplitLine.Visibility = view == CanvasView.Split ? Visibility.Visible : Visibility.Collapsed;
        Assembly.Active = view != CanvasView.Schematic && !SketchOpen && !DrawingOpen;
        Schematic.Visibility = view is CanvasView.Assembly or CanvasView.Mechanics ? Visibility.Collapsed : Visibility.Visible;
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
