using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Unicomp.App.Shell;

/// <summary>Barra de título: menús y botones lanzan acciones por su id (Tag); la ventana las despacha.</summary>
internal sealed partial class TitleBar : UserControl
{
    public TitleBar()
    {
        InitializeComponent();
        SizeChanged += (_, e) =>
        {
            DocumentText.Visibility = e.NewSize.Width < 1300 ? Visibility.Collapsed : Visibility.Visible;
            ReportButton.Visibility = e.NewSize.Width < 1100 ? Visibility.Collapsed : Visibility.Visible;
        };
    }

    /// <summary>Se pulsó un menú o un botón con ese id.</summary>
    public event Action<string>? ActionInvoked;

    /// <summary>Nombre del montaje en el centro, con «•» si hay cambios sin guardar.</summary>
    public void SetDocument(string name, bool dirty) => DocumentText.Text = dirty ? name + " •" : name;

    public void SetSimulating(bool running)
    {
        SimulateButton.Content = running ? "■ Parar" : "▶ Simular";
        SimulateItem.Text = running ? "Parar" : "Simular";
    }

    public void SetHistory(bool canUndo, bool canRedo)
    {
        UndoItem.IsEnabled = canUndo;
        RedoItem.IsEnabled = canRedo;
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            ActionInvoked?.Invoke(id);
        }
    }
}
