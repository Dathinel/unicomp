using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Crashes;
using Unicomp.App.Services.Settings;
using Unicomp.App.Shell;

namespace Unicomp.App;

public partial class App : Application
{
    private static readonly CrashReporter s_crashes = new(CrashReporter.DefaultFolder, typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?");
    private MainWindow? _window;
    private DispatcherQueueTimer? _saveTimer;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => WriteError(e.Exception.ToString());
        UiTask.Reporter = (ex, _) => WriteError(ex.ToString());
    }

    /// <summary>Los ajustes de la persona; cada panel escribe en <see cref="SettingsStore.Current"/> y el temporizador los guarda.</summary>
    public static SettingsStore Settings { get; } = new(SettingsStore.DefaultPath);

    /// <summary>El aviso de <see cref="SettingsStore.Load"/> si el archivo estaba dañado (lo muestra la ventana cuando tenga InfoBar).</summary>
    public static string? SettingsWarning { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        bool selfTest = commandLine.Contains("--autoprueba", StringComparer.OrdinalIgnoreCase);
        bool measure = commandLine.Contains("--medir", StringComparer.OrdinalIgnoreCase);
        SettingsWarning = Settings.Load();
        var window = new MainWindow(Settings, selfTest, measure);
        _window = window;
        WindowPlacement.Restore(window, Settings.Current);
        var timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _saveTimer = timer;
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += (_, _) => SaveSettings();
        timer.Start();
        window.Closed += (_, _) =>
        {
            timer.Stop();
            WindowPlacement.Save(window, Settings.Current);
            SaveSettings(force: true);
        };
        window.Activate();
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

    /// <summary>Una app de ventana no tiene consola: el error queda como informe en <c>%LOCALAPPDATA%\Unicomp\fallos</c>.</summary>
    internal static void WriteError(string text) => s_crashes.Write(text);
}
