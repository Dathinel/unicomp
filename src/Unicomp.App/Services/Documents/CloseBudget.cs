namespace Unicomp.App.Services.Documents;

/// <summary>Presupuesto compartido por guardar, descartar y vaciar las colas al cerrar; excluye los diálogos.</summary>
public sealed class CloseBudget(TimeSpan maximum, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long? _started;

    public void Start() => _started ??= _clock.GetTimestamp();

    public TimeSpan Remaining
    {
        get
        {
            Start();
            var left = maximum - _clock.GetElapsedTime(_started!.Value);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }
}
