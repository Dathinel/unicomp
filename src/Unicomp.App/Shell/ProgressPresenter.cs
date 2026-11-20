using Microsoft.UI.Dispatching;
using Unicomp.App.Services.Notifications;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Progress;

namespace Unicomp.App.Shell;

/// <summary>
/// Lleva una operación larga a la barra del InfoBar (diseno-progreso.md): crea su <see cref="OperationProgress"/> con las duraciones
/// de las últimas ejecuciones (de los ajustes), repinta cada 400 ms desde el hilo de la interfaz (así también cambian solos el «quedan
/// ~6 s» y el «Sigue trabajando» aunque la tarea no diga nada), ofrece Cancelar y, al acabar, guarda lo que tardó cada fase.
/// </summary>
internal sealed class ProgressPresenter
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(400);

    private readonly IShellHost _shell;
    private readonly SettingsStore _settings;
    private readonly PhaseHistory _history;

    public ProgressPresenter(IShellHost shell, SettingsStore settings)
    {
        _shell = shell;
        _settings = settings;
        _history = new PhaseHistory(settings.Current.PhaseDurations);
    }

    /// <summary>Corre <paramref name="work"/> con su barra; se llama desde el hilo de la interfaz. Si cancela, lanza <see cref="OperationCanceledException"/> como cualquier tarea.</summary>
    public async Task<T> RunAsync<T>(string title, IReadOnlyList<ProgressPhase> plan, Func<IOperationReporter, Task<T>> work, bool canCancel = true, CancellationToken outer = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var progress = new OperationProgress(title, plan, _history, null, canCancel, outer);
        var timer = DispatcherQueue.GetForCurrentThread()?.CreateTimer();
        void Show() => _shell.ShowProgress(LongActionStatus.From(progress.Snapshot(), progress.Cancel));
        if (timer is not null)
        {
            timer.Interval = Tick;
            timer.Tick += (_, _) => Show();
            timer.Start();
        }

        Show();
        bool ok = false;
        try
        {
            var result = await work(progress);
            ok = true;
            return result;
        }
        finally
        {
            progress.Finish(ok);
            timer?.Stop();
            _shell.ShowProgress(null);
            _settings.SaveIfChanged();
        }
    }

    /// <summary>Lo mismo para una tarea sin resultado.</summary>
    public Task RunAsync(string title, IReadOnlyList<ProgressPhase> plan, Func<IOperationReporter, Task> work, bool canCancel = true, CancellationToken outer = default) =>
        RunAsync<bool>(title, plan, async reporter => { await work(reporter); return true; }, canCancel, outer);
}
