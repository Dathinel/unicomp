using System.Text;

namespace Unicomp.App.Services;

/// <summary>Dónde guarda Unicomp lo de la persona (ajustes, atajos, fallos) y cómo lo escribe sin dejar archivos a medias.</summary>
public static class AppDataPaths
{
    /// <summary>Variable que cambia la carpeta de datos (para pruebas o para llevar Unicomp en una memoria USB).</summary>
    public const string OverrideVariable = "UNICOMP_DATOS";

    /// <summary><c>%LOCALAPPDATA%\Unicomp</c>, o la carpeta de <see cref="OverrideVariable"/>.</summary>
    public static string Root =>
        Environment.GetEnvironmentVariable(OverrideVariable) is { } custom && !string.IsNullOrWhiteSpace(custom)
            ? Path.GetFullPath(custom)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Unicomp");

    /// <summary>Escribe a un temporal, lo lleva al disco y lo pone en su lugar: un apagón deja el archivo anterior o el nuevo, nunca uno cortado.</summary>
    public static void WriteAllTextAtomic(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        WriteAtomic(path, stream => stream.Write(new UTF8Encoding(false).GetBytes(text)));
    }

    /// <summary>Lo mismo con lo que <paramref name="write"/> escriba en el flujo (los zips del autoguardado).</summary>
    public static void WriteAtomic(string path, Action<Stream> write)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(write);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            write(stream);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Aparta un archivo que no se pudo leer (con el sufijo dado) para no pisarlo al guardar; devuelve dónde quedó.</summary>
    public static string? SetAside(string path, string suffix)
    {
        string aside = Path.ChangeExtension(path, null) + suffix + Path.GetExtension(path);
        try
        {
            File.Move(path, aside, overwrite: true);
            return aside;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
