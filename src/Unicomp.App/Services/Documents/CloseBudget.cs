namespace Unicomp.App.Services.Documents;

/// <summary>Presupuesto compartido por guardar, descartar y vaciar las colas al cerrar; excluye los diálogos.</summary>
public sealed class CloseBudget(TimeSpan maximum, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long? _started;
    private TimeSpan _elapsed;

    public void Start() => _started ??= _clock.GetTimestamp();

    /// <summary>Un diálogo puede venir después del drenaje: conserva lo consumido sin contar la decisión humana.</summary>
    public void Pause()
    {
        if (_started is not { } started) return;
        _elapsed += _clock.GetElapsedTime(started);
        _started = null;
    }

    public TimeSpan Remaining
    {
        get
        {
            Start();
            var left = maximum - _elapsed - _clock.GetElapsedTime(_started!.Value);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }
}
