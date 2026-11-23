namespace Unicomp.App.Services.Documents;

/// <summary>
/// Una cola de trabajos que corren de uno en uno y en el orden en que se encolaron (rondas E1/E2, quinta revisión): cada trabajo
/// empieza en el contexto de quien lo encoló (la interfaz) y manda a otro hilo lo que tarda. Con una clave, un trabajo igual que
/// aún no ha terminado no se repite (el doble clic): se devuelve el que ya está. Cerrar espera a que se vacíe, con un tope.
/// </summary>
/// <remarks>Se usa desde un solo hilo (la interfaz): ni encolar ni <see cref="Busy"/> se protegen para varios hilos.</remarks>
public sealed class SerialWork
{
    private Task _tail = Task.CompletedTask;
    private readonly Dictionary<string, Task> _pending = new(StringComparer.Ordinal);

    /// <summary>Hay algo encolado o corriendo.</summary>
    public bool Busy => !_tail.IsCompleted;

    public Task<T> Enqueue<T>(Func<Task<T>> job, string? key = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (key is not null && _pending.TryGetValue(key, out var same) && !same.IsCompleted && same is Task<T> again) return again;
        var previous = _tail;
        var task = Run();
        _tail = task;
        if (key is not null) _pending[key] = task;
        return task;

        async Task<T> Run()
        {
            // El fallo del trabajo anterior es de quien lo encoló; este corre igual.
            await previous.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            return await job();
        }
    }

    public Task Enqueue(Func<Task> job, string? key = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        return Enqueue(async () =>
        {
            await job();
            return true;
        }, key);
    }

    /// <summary>Espera a que la cola se vacíe (también lo que se encole mientras); false si pasa <paramref name="max"/>.</summary>
    public async Task<bool> DrainAsync(TimeSpan max)
    {
        var deadline = DateTime.UtcNow + max;
        while (Busy)
        {
            var tail = _tail;
            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero) return false;
            var done = tail.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            if (await Task.WhenAny(done, Task.Delay(left)) != done) return false;
        }
        return true;
    }
}
