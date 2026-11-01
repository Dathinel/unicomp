using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Views.Catalog;

internal sealed partial class CatalogView : UserControl, IEditorView
{
    private ComponentDefinition[] _components = [];

    public CatalogView() => InitializeComponent();

    /// <summary>Se pulsó un componente: la ventana decide si va al 3D o al esquema.</summary>
    public event Action<ComponentDefinition>? Picked;

    public void Attach(EditorServices services)
    {
        _components = [.. services.Session.Views.Catalog.Components.OrderBy(c => c.Category, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal)];
        List.Items.Clear();
        foreach (var c in _components)
        {
            List.Items.Add($"{c.Name}  ·  {c.Category}");
        }
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        int index = List.Items.IndexOf(e.ClickedItem);
        if (index >= 0 && index < _components.Length)
        {
            Picked?.Invoke(_components[index]);
        }
    }
}
