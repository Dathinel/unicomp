namespace Unicomp.App.Services.Documents;

/// <summary>El guardado de código y montaje que comparten las dos rutas de cierre de Shell.</summary>
public static class DocumentSavePipeline
{
    public static async Task<SaveOutcome?> RunAsync(Func<Task<SaveOutcome>> save,
        CloseBudget? closing, Action pending, Action<Exception> failed)
    {
        ArgumentNullException.ThrowIfNull(save);
        closing?.Start();
        var saving = SaveAllAsync();
        return await DocumentSaveWait.WaitAsync(saving, closing?.Remaining, pending, failed);

        async Task<SaveOutcome> SaveAllAsync()
        {
            return await save();
        }
    }
}
