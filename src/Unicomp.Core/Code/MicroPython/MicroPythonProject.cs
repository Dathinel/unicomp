namespace Unicomp.Core.Code.MicroPython;

/// <summary>Los programas de MicroPython de un micro: una carpeta con <c>main.py</c> (y lo que importe) en vez de un sketch de Arduino.</summary>
public static class MicroPythonProject
{
    public const string MainFile = "main.py";

    /// <summary>Una carpeta con al menos un <c>.py</c> y ningún <c>.ino</c> es un programa de MicroPython.</summary>
    public static bool IsProject(string? folder) =>
        folder is { Length: > 0 } && Directory.Exists(folder)
        && Directory.EnumerateFiles(folder, "*.py", SearchOption.TopDirectoryOnly).Any()
        && !Directory.EnumerateFiles(folder, "*.ino", SearchOption.TopDirectoryOnly).Any();

    /// <summary>Un <c>main.py</c> de partida: parpadea el LED de la placa (G2) y dice por el REPL que corre.</summary>
    public static string Template =>
        "from machine import Pin\nimport time\n\nled = Pin(2, Pin.OUT)\nprint('Hola desde MicroPython')\nwhile True:\n    led.value(not led.value())\n    time.sleep_ms(500)\n";

    /// <summary>Crea la carpeta con su <c>main.py</c> si no existe; devuelve la carpeta.</summary>
    public static string Create(string folder)
    {
        Directory.CreateDirectory(folder);
        string main = Path.Combine(folder, MainFile);
        if (!File.Exists(main)) File.WriteAllText(main, Template, new System.Text.UTF8Encoding(false));
        return folder;
    }
}
