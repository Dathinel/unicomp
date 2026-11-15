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
        Sketch.Attach(services);
    }

    public CanvasView View { get; private set; }

    /// <summary>Montaje, Esquema o Dividido: en Esquema el 3D deja de pintar; al mostrar el esquema se encuadra.</summary>
    public void Show(CanvasView view)
    {
        View = view;
        // Mecánica (boceto) tapa el lienzo entero y el 3D deja de pintar.
        bool sketch = view == CanvasView.Mechanics;
        Sketch.Visibility = sketch ? Visibility.Visible : Visibility.Collapsed;
        AssemblyColumn.Width = new GridLength(view == CanvasView.Schematic ? 0 : 1, GridUnitType.Star);
        SchematicColumn.Width = new GridLength(view is CanvasView.Assembly or CanvasView.Mechanics ? 0 : 1, GridUnitType.Star);
        SplitLine.Visibility = view == CanvasView.Split ? Visibility.Visible : Visibility.Collapsed;
        Assembly.Active = view is not (CanvasView.Schematic or CanvasView.Mechanics);
        Schematic.Visibility = view is CanvasView.Assembly or CanvasView.Mechanics ? Visibility.Collapsed : Visibility.Visible;
        if (sketch)
        {
            UpdateLayout();
            Sketch.Fit();
        }
        else if (view != CanvasView.Assembly)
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
