// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services;
using Unicomp.App.Services.Agent;
using Unicomp.App.Services.Crashes;
using Unicomp.App.Services.Settings;
using Unicomp.App.Shell;

namespace Unicomp.App;

public partial class App : Application
{
    private MainWindow? _window;
    private DispatcherQueueTimer? _saveTimer;

    public App()
    {
        InitializeComponent();
        // Una excepción en una continuación del hilo de la interfaz (await, async void) no pasa por UnhandledException:
        // DispatcherQueue cerraría la app con un error «stowed» de WinRT. Envuelto, deja informe y aviso, y la app sigue.
        SynchronizationContext.SetSynchronizationContext(new GuardedSynchronizationContext(SynchronizationContext.Current!, ex => ReportUnexpected(ex.ToString())));
        UnhandledException += (_, e) => e.Handled = ReportUnexpected(e.Exception?.ToString() ?? e.Message);
        UiTask.Reporter = (ex, notify) => ReportUnexpected(ex.ToString(), notify);
    }

    /// <summary>Los informes de fallo en <c>%LOCALAPPDATA%\Unicomp\fallos</c>: una app de ventana no tiene consola.</summary>
    public static CrashReporter Crashes { get; } = new(CrashReporter.DefaultFolder, typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?");

    /// <summary>Los ajustes de la persona; cada panel escribe en <see cref="SettingsStore.Current"/> y el temporizador los guarda.</summary>
    public static SettingsStore Settings { get; } = new(SettingsStore.DefaultPath);

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Program.Metrics.Milestone("lanzada");
        var commandLine = Environment.GetCommandLineArgs();
        bool selfTest = commandLine.Contains("--autoprueba", StringComparer.OrdinalIgnoreCase);
        bool measure = commandLine.Contains("--medir", StringComparer.OrdinalIgnoreCase);
        bool background = Program.Background;
        string? settingsWarning = Settings.Load();
        // Solo la autoprueba arranca con --tema claro|grafito (capturas), sobre una copia: no pisa ni guarda el tema de ajustes.json.
        AppSettings launch = Settings.Current;
        int themeArg = Array.FindIndex(commandLine, a => a.Equals("--tema", StringComparison.OrdinalIgnoreCase));
        if (selfTest && themeArg >= 0 && themeArg + 1 < commandLine.Length)
        {
            launch = Settings.Current.Clone();
            launch.Theme = commandLine[themeArg + 1];
            launch.Normalize();
        }

        Theme.ThemeResources.ApplyCurrent(launch);
        var window = new MainWindow(Settings, selfTest, measure, Program.Capture, Program.Chaos);
        _window = window;
        WindowPlacement.Restore(window, Settings.Current);
        var timer = UiTimers.Create(DispatcherQueue.GetForCurrentThread());
        _saveTimer = timer;
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += UiTimers.Guarded(() => { if (window.CanSaveSettings) SaveSettings(); });
        timer.Start();
        EventWaitHandle? closeEvent = null;
        RegisteredWaitHandle? closeWait = null;
        window.Closed += (_, _) =>
        {
            closeWait?.Unregister(null);
            closeEvent?.Dispose();
            timer.Stop();
            if (!window.CanSaveSettings) return;
            if (!background) WindowPlacement.Save(window, Settings.Current);
            SaveSettings(force: true);
        };
        if (background)
        {
            WindowPlacement.ShowInBackground(window);
        }
        else
        {
            window.Activate();
        }
        if (commandLine.Contains("--fondo", StringComparer.OrdinalIgnoreCase))
        {
            closeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, AgentPipe.CloseEventNameFor(AppDataPaths.Root));
            closeWait = ThreadPool.RegisterWaitForSingleObject(closeEvent,
                (_, _) => window.DispatcherQueue.TryEnqueue(() => UiTask.Run(window.CloseInBackgroundAsync())),
                null, Timeout.Infinite, executeOnlyOnce: false);
        }
        Program.Metrics.Milestone("ventana_activada");
        if (settingsWarning is not null)
        {
            window.Notify(NotificationSeverity.Warning, "Ajustes", settingsWarning);
        }
    }

    private static void SaveSettings(bool force = false)
    {
        try
        {
            Settings.SaveIfChanged(force);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            WriteError(ex.ToString());
        }
    }

    /// <summary>Un error que nadie esperaba (el modo caos lo cuenta como fallo; los esperables solo van a <c>fallos\</c>).</summary>
    internal static event Action<string>? UnexpectedReported;

    /// <summary>Deja un informe en <c>fallos\</c>; la ruta donde quedó, o <c>null</c>.</summary>
    internal static string? WriteError(string text) => Crashes.Write(text);

    /// <summary>
    /// Un error que nadie esperaba: informe en <c>fallos\</c> y, con ventana y <paramref name="notify"/>, «Algo falló» en
    /// el InfoBar (desde cualquier hilo). <c>true</c> si la app puede seguir; sin ventana no hay a quién avisar y cae.
    /// </summary>
    private bool ReportUnexpected(string details, bool notify = true)
    {
        string? path = WriteError(details);
        UnexpectedReported?.Invoke(details);
        if (_window is not { } window)
        {
            return false;
        }

        if (notify)
        {
            if (window.DispatcherQueue.HasThreadAccess)
            {
                window.ReportUnexpectedError(path);
            }
            else
            {
                window.DispatcherQueue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() => window.ReportUnexpectedError(path)));
            }
        }

        return true;
    }
}
