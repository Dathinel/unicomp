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
        LostFocus += (_, _) => Frame.BorderBrush = ThemeResources.Brush("TransparentBrush");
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
            if (View != CanvasView.Mechanics) return;
            var scene = panel?.Scene() ?? [];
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
    }

    // El modelo mecánico que se encuadró la última vez: al abrir otro montaje (o deshacer) se encuadra de nuevo.
    private object? _mechanicsFramed;

    public CanvasView View { get; private set; }

    /// <summary>En Mecánica, si está abierto el contexto Boceto en lugar de la escena con su panel.</summary>
    public bool SketchOpen { get; private set; }

    /// <summary>Montaje, Esquema, Dividido o Mecánica: en Esquema el 3D deja de pintar; al mostrar el esquema se encuadra; en Mecánica el 3D pinta Mechanics o, con <paramref name="sketch"/>, se abre el boceto.</summary>
    public void Show(CanvasView view, bool sketch = false)
    {
        View = view;
        bool mechanics = view == CanvasView.Mechanics;
        // El boceto es un contexto de Mecánica (diseno-cad.md §8.1): tapa el lienzo entero y el 3D deja de pintar.
        SketchOpen = mechanics && sketch;
        Sketch.Visibility = SketchOpen ? Visibility.Visible : Visibility.Collapsed;
        AssemblyColumn.Width = new GridLength(view == CanvasView.Schematic ? 0 : 1, GridUnitType.Star);
        SchematicColumn.Width = new GridLength(view is CanvasView.Assembly or CanvasView.Mechanics ? 0 : 1, GridUnitType.Star);
        MechanicsColumn.Width = new GridLength(mechanics ? 400 : 0);
        Mechanics.Visibility = mechanics && !SketchOpen ? Visibility.Visible : Visibility.Collapsed;
        _mechanicsFramed = null;
        SplitLine.Visibility = view == CanvasView.Split ? Visibility.Visible : Visibility.Collapsed;
        Assembly.Active = view != CanvasView.Schematic && !SketchOpen;
        Schematic.Visibility = view is CanvasView.Assembly or CanvasView.Mechanics ? Visibility.Collapsed : Visibility.Visible;
        if (SketchOpen)
        {
            UpdateLayout();
            Sketch.Fit();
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
