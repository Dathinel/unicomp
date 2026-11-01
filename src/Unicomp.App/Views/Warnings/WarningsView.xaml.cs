using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;

namespace Unicomp.App.Views.Warnings;

internal sealed partial class WarningsView : UserControl, IEditorView
{
    private EditorServices? _services;

    public WarningsView() => InitializeComponent();

    public void Attach(EditorServices services) => _services = services;

    /// <summary>Rehace la lista y devuelve cuántos avisos hay (para la pestaña y la barra de estado).</summary>
    public int Refresh()
    {
        List.Items.Clear();
        var warnings = _services?.Session.Warnings ?? [];
        foreach (var w in warnings)
        {
            List.Items.Add(new TextBlock { Text = w.Message, TextWrapping = TextWrapping.Wrap });
        }

        Empty.Visibility = warnings.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        return warnings.Count;
    }
}
