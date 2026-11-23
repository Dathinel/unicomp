using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Unicomp.App.Diagnostics;
using Unicomp.App.Services.Capture;
using Unicomp.App.Shell;

namespace Unicomp.App;

/// <summary>
/// Entrada propia (DISABLE_XAML_GENERATED_MAIN, D5): mide el arranque con <see cref="Metrics"/> y levanta el armazón
/// GDI de <see cref="StartupSplash"/> antes de cargar WinUI — la ventana tarda ~0,4 s en caliente y bastante más en
/// frío, y sin el armazón ese rato es un cuadro blanco. Es la versión recortada de Rodaje.App/Program.cs: sin motor
/// de video ni sesión de informes que orquestar.
/// </summary>
internal static class Program
{
    public static Metrics Metrics { get; } = new();

    /// <summary>Coordenada fuera de cualquier monitor para las ventanas de una ejecución <see cref="Background"/>.</summary>
    public const int OffScreen = -20000;

    /// <summary>Autoprueba, medición y captura: armazón y ventana fuera de pantalla y sin foco, para no estorbar a quien usa el equipo; <c>--visible</c> las deja a la vista.</summary>
    public static bool Background { get; private set; }

    /// <summary>Lo pedido con <c>--capturar</c> (MainWindow.Capture), o <c>null</c>.</summary>
    public static CaptureOptions? Capture { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] is "--unir" or "--diff")
            return Unicomp.Core.Collab.GitDriver.Run(args, Environment.CurrentDirectory, Console.Out, Console.Error);
        Metrics.Milestone("main");
        Capture = CaptureOptions.Parse(args, out string? captureError);
        if (captureError is not null)
        {
            // Argumentos que no valen: el motivo queda en resumen.txt si al menos se sabe la carpeta.
            try
            {
                if (Capture is { } capture) CaptureRun.WriteFailure(capture.Output, captureError);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return 1;
        }

        Background = (Capture is not null || args.Contains("--autoprueba", StringComparer.OrdinalIgnoreCase) || args.Contains("--medir", StringComparer.OrdinalIgnoreCase))
            && !args.Contains("--visible", StringComparer.OrdinalIgnoreCase);
        StartupWarmup.Start();
        try
        {
            // Los ajustes hacen falta ya (tamaño y paneles del armazón); App.OnLaunched los reutiliza cargados.
            App.Settings.Load();
            Metrics.Milestone("ajustes");
            StartupSplash.Show(App.Settings.Current);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Metrics.Milestone("winui_start");
            Application.Start(_ =>
            {
                // Lección de Rodaje: el contexto del dispatcher antes de crear App; el ctor lo envuelve con GuardedSynchronizationContext.
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                var app = new App();
                GC.KeepAlive(app);
            });
            Metrics.Milestone("winui_end");
        }
#pragma warning disable CA1031 // Último recurso: deja el motivo en un archivo junto al exe y en fallos\.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            StartupSplash.Close();
            try
            {
                App.WriteError(ex.ToString());
            }
            catch (Exception)
            {
            }

            try
            {
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "unicomp-error.txt"), $"{DateTime.Now:O}\n{ex}\n\n");
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            return 3;
        }

        return 0;
    }
}
