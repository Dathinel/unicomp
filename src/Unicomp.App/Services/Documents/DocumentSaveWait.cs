namespace Unicomp.App.Services.Documents;

/// <summary>Espera de Shell: al vencer el cierre, el guardado continúa y su resultado sigue teniendo destinatario.</summary>
public static class DocumentSaveWait
{
    public static async Task<SaveOutcome?> WaitAsync(Task<SaveOutcome> saving, TimeSpan? maximum,
        Action pending, Action<Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(saving);
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentNullException.ThrowIfNull(failed);
        // La observación empieza antes de competir con el plazo. Su continuación conserva el contexto de la interfaz
        // y avisa del error aunque quien cerraba ya haya recibido «Aún se está guardando».
        var observed = ObserveAsync();
        using var delay = new CancellationTokenSource();
        if (maximum is { } max && await Task.WhenAny(observed, Task.Delay(max, delay.Token)) != observed && !observed.IsCompleted)
        {
            // Si el resultado ya se avisó mientras la continuación esperaba su turno, no se tapa con «Aún se está guardando».
            pending();
            return null;
        }

        await delay.CancelAsync();
        return await observed;

        async Task<SaveOutcome?> ObserveAsync()
        {
            try { return await saving; }
            catch (Exception error)
            {
                failed(error);
                return null;
            }
        }
    }
}
