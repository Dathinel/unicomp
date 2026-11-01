using Microsoft.UI.Xaml;

namespace Unicomp.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => WriteError(e.Exception.ToString());
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var commandLine = Environment.GetCommandLineArgs();
        bool selfTest = commandLine.Contains("--autoprueba", StringComparer.OrdinalIgnoreCase);
        bool measure = commandLine.Contains("--medir", StringComparer.OrdinalIgnoreCase);
        _window = new MainWindow(selfTest, measure);
        _window.Activate();
    }

    /// <summary>Una app de ventana no tiene consola: el error queda en <c>unicomp-error.txt</c> junto al exe.</summary>
    internal static void WriteError(string text)
    {
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "unicomp-error.txt"), $"{DateTime.Now:O}\n{text}\n\n");
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
