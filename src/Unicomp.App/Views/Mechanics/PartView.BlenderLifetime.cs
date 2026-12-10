namespace Unicomp.App.Views.Mechanics;

internal sealed partial class PartView
{
    private CancellationTokenSource? _blenderStop;
    private string? _blenderPartId;

    private CancellationTokenSource BeginBlenderEdit(string partId)
    {
        if (_blenderStop is not null) throw new InvalidOperationException("Ya hay una edición en Blender abierta.");
        _blenderPartId = partId;
        return _blenderStop = new CancellationTokenSource();
    }

    internal void CancelBlenderIfPartChanged(string? partId)
    {
        if (_blenderPartId != partId) _blenderStop?.Cancel();
    }

    public void Dispose()
    {
        _blenderStop?.Cancel();
        _cyclesStop?.Cancel();
        _cyclesStop?.Dispose();
        _cyclesStop = null;
        _previewTimer?.Stop();
    }
}
