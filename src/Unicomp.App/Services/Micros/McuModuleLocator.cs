namespace Unicomp.App.Services.Micros;

/// <summary>
/// Dónde está el módulo del ESP32 (diseno-micros-fisica.md §2.4.6, «Dónde está el módulo»): la carpeta de Preferencias ›
/// Micros y física si contiene el exe; si no, <c>%UNICOMP_ENTORNO%\qemu-esp32\modulo\</c>; si no, <c>.entorno\qemu-esp32\modulo\</c>
/// del árbol de desarrollo buscado hacia arriba desde el exe. El <c>.paquete</c> de módulo irá primero cuando exista (sesión de Rodaje).
/// </summary>
public static class McuModuleLocator
{
    public const string Esp32Exe = "unicomp-mcu-esp32.exe";

    /// <summary>La carpeta del módulo dentro de un <c>.entorno</c>.</summary>
    public static readonly string EntornoSubfolder = Path.Combine("qemu-esp32", "modulo");

    /// <summary>La ruta del exe, o null si no está en ningún sitio.</summary>
    public static string? FindEsp32(string? preferencesFolder, string? entorno = null, string? startFolder = null)
    {
        foreach (string folder in Candidates(preferencesFolder, entorno ?? Environment.GetEnvironmentVariable("UNICOMP_ENTORNO"), startFolder ?? AppContext.BaseDirectory))
        {
            string exe = Path.Combine(folder, Esp32Exe);
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    /// <summary>Las carpetas en el orden en que se miran.</summary>
    public static IEnumerable<string> Candidates(string? preferencesFolder, string? entorno, string startFolder)
    {
        if (!string.IsNullOrWhiteSpace(preferencesFolder)) yield return preferencesFolder.Trim();
        if (!string.IsNullOrWhiteSpace(entorno)) yield return Path.Combine(entorno.Trim(), EntornoSubfolder);
        for (var dir = new DirectoryInfo(startFolder); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, ".entorno", EntornoSubfolder);
            if (Directory.Exists(candidate)) yield return candidate;
        }
    }
}
