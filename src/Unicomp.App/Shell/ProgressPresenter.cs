// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

    /// <summary>La última foto de una operación acabada (la autoprueba mira que llegó a 100 %).</summary>
    public ProgressSnapshot? Last { get; private set; }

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
        var timer = (DispatcherQueue.GetForCurrentThread() is { } uiQueue ? UiTimers.Create(uiQueue) : null);
        void Show() => _shell.ShowProgress(LongActionStatus.From(progress.Snapshot(), progress.Cancel));
        if (timer is not null)
        {
            timer.Interval = Tick;
            timer.Tick += UiTimers.Guarded(() => Show());
            timer.Start();
        }

        Show();
        bool ok = false;
        try
        {
            var result = await work(progress);
            // Una tarea que devuelve false (Verificar con errores, Cargar que no arranca) falló: ni 100 % ni su fase en las estimaciones.
            ok = result is not false;
            return result;
        }
        finally
        {
            progress.Finish(ok);
            Last = progress.Snapshot();
            timer?.Stop();
            _shell.ShowProgress(null);
            _settings.SaveIfChanged();
        }
    }

    /// <summary>
    /// Para una operación que a veces corre sola y a veces dentro de otra (comprobar choques, que también hace la exportación): si ya hay
    /// un reportero, las fases van en su barra; si no, una barra propia. Así no se tapan dos barras entre sí.
    /// </summary>
    public Task<T> RunOrJoinAsync<T>(IOperationReporter? outer, string title, IReadOnlyList<ProgressPhase> plan, Func<IOperationReporter, Task<T>> work, bool canCancel = false) =>
        outer is not null ? work(outer) : RunAsync(title, plan, work, canCancel);

    /// <summary>
    /// Lo mismo dentro de un diálogo (el InfoBar queda tapado): la barra, la línea y el botón Cancelar son los del diálogo. La línea
    /// queda con el último estado; el texto final lo pone quien llama.
    /// </summary>
    public async Task<T> RunInDialogAsync<T>(string title, IReadOnlyList<ProgressPhase> plan, Microsoft.UI.Xaml.Controls.ProgressBar bar, Microsoft.UI.Xaml.Controls.TextBlock line,
        Microsoft.UI.Xaml.Controls.Button? cancel, Func<OperationProgress, Task<T>> work, Func<T, bool>? succeeded = null)
    {
        ArgumentNullException.ThrowIfNull(work);
        using var progress = new OperationProgress(title, plan, _history);
        bool ok = false;
        try
        {
            using var binder = new ProgressBinder(progress, bar, line, cancel);
            var result = await work(progress);
            ok = succeeded?.Invoke(result) ?? true;
            return result;
        }
        finally
        {
            progress.Finish(ok);
            _settings.SaveIfChanged();
        }
    }

    /// <summary>Lo mismo para una tarea sin resultado.</summary>
    public Task RunAsync(string title, IReadOnlyList<ProgressPhase> plan, Func<IOperationReporter, Task> work, bool canCancel = true, CancellationToken outer = default) =>
        RunAsync<bool>(title, plan, async reporter => { await work(reporter); return true; }, canCancel, outer);
}
