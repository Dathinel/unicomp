using Unicomp.Core.Editor;
using Unicomp.Core.Report;
using Unicomp.Core.Sync;

namespace Unicomp.App.Services;

public sealed class ConnectionsPanel
{
    private CircuitViews? _views;
    private (int Electrical, int Visual) _version;
    public IReadOnlyList<ConnectionRow> Rows { get; private set; } = [];

    public bool Refresh(EditorSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var views = session.Views;
        var version = (views.ElectricalVersion, views.VisualVersion);
        if (ReferenceEquals(_views, views) && _version == version) return false;
        Rows = ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog);
        (_views, _version) = (views, version);
        return true;
    }
}
