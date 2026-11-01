using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Unicomp.App.Theme;

namespace Unicomp.App.Shell;

internal sealed partial class CanvasHost : UserControl, IEditorView
{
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
    }

    public void Attach(EditorServices services)
    {
        Assembly.Attach(services);
        Schematic.Attach(services);
    }

    /// <summary>Esquema a la vista (si no, el 3D).</summary>
    public bool ShowingSchematic
    {
        get => Schematic.Visibility == Visibility.Visible;
        set => Schematic.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
}
