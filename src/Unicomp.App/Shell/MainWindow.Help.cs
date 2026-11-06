using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Rodaje.App.Services;
using Unicomp.App.Services.Crashes;
using Unicomp.App.Services.Shortcuts;

namespace Unicomp.App.Shell;

/// <summary>Ayuda: guía de usuario en el navegador, hoja de atajos imprimible y la carpeta de informes de fallos.</summary>
internal sealed partial class MainWindow
{
    /// <summary>Ayuda › Guía de usuario: <c>docs/guia/README.md</c> del repositorio, abierto con el visor por defecto.</summary>
    private void OpenUserGuide()
    {
        if (FindRepoFile(@"docs\guia\README.md") is not { } path)
        {
            Notify(NotificationSeverity.Warning, "Guía de usuario", "No está docs\\guia\\README.md junto al programa.");
            return;
        }

        OpenWithShell(path, "la guía de usuario");
    }

    /// <summary>Ayuda › Hoja de atajos: HTML imprimible en temporal con las teclas vigentes (atajos.json incluido).</summary>
    private void OpenShortcutSheet()
    {
        string path = Path.Combine(Path.GetTempPath(), "unicomp-atajos.html");
        try
        {
            File.WriteAllText(path, ShortcutGuide.ToHtml(Shortcuts, $"Con tus cambios · {DateTime.Now:d}"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Error, "Hoja de atajos", $"No se pudo escribir «{path}»: {ex.Message}");
            return;
        }

        OpenWithShell(path, "la hoja de atajos");
    }

    /// <summary>Ayuda › Informar de un fallo: abre %LOCALAPPDATA%\Unicomp\fallos, donde van los informes de CrashReporter.</summary>
    private void OpenCrashFolder()
    {
        string folder = CrashReporter.DefaultFolder;
        try
        {
            Directory.CreateDirectory(folder);
            using Process? _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Warning, "Informes de fallos", $"No se pudo abrir «{folder}»: {ex.Message}");
        }
    }

    /// <summary>Un archivo del repositorio subiendo desde la carpeta del exe (la app se publica en <c>dist\</c>).</summary>
    private static string? FindRepoFile(string relative)
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private void OpenWithShell(string path, string what)
    {
        try
        {
            using Process? _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Notify(NotificationSeverity.Warning, "No se pudo abrir " + what, $"«{path}»: {ex.Message}");
        }
    }
}
