// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.App.Services;

/// <summary>Dónde guarda Unicomp lo de la persona (ajustes, atajos, fallos) y cómo lo escribe sin dejar archivos a medias.</summary>
public static class AppDataPaths
{
    /// <summary>Variable que cambia la carpeta de datos (para pruebas o para llevar Unicomp en una memoria USB).</summary>
    public const string OverrideVariable = "UNICOMP_DATOS";

    /// <summary><c>%LOCALAPPDATA%\Unicomp</c>, o la carpeta de <see cref="OverrideVariable"/>.</summary>
    public static string Root =>
        Overridden
            ? Path.GetFullPath(Environment.GetEnvironmentVariable(OverrideVariable)!)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Unicomp");

    /// <summary>La carpeta de datos es la de <see cref="OverrideVariable"/> y no la de la persona: una ejecución de fondo solo deja informes en <c>fallos\</c> si es así.</summary>
    public static bool Overridden => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OverrideVariable));

    /// <summary>Paquetes instalados, propios e incluidos que usan el visor y el render fuera de línea.</summary>
    public static Rodaje.Packages.PackageLocations LibraryLocations(string libraryDirectory) =>
        Rodaje.Packages.PackageLocations.Under(Path.Combine(Root, "complementos"), [libraryDirectory]);

    /// <summary>Escribe a un temporal, lo lleva al disco y lo pone en su lugar: un apagón deja el archivo anterior o el nuevo, nunca uno cortado.</summary>
    public static void WriteAllTextAtomic(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        WriteAtomic(path, stream => stream.Write(new UTF8Encoding(false).GetBytes(text)));
    }

    /// <summary>Lo mismo con lo que <paramref name="write"/> escriba en el flujo (los zips del autoguardado).</summary>
    public static void WriteAtomic(string path, Action<Stream> write, Action<string>? validateWrite = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(write);
        path = Path.GetFullPath(path);
        validateWrite?.Invoke(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CleanOldTemporaries(path);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool created = false;
        bool promoting = false;
        try
        {
            validateWrite?.Invoke(path);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                created = true;
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            validateWrite?.Invoke(path);
            promoting = true;
            try { File.Move(temp, path, overwrite: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"No se pudo sustituir «{path}». La copia nueva se conserva en «{temp}».", ex);
            }
        }
        finally
        {
            if (created && !promoting) File.Delete(temp);
        }
    }

    private static void CleanOldTemporaries(string path)
    {
        string prefix = Path.GetFileName(path) + ".";
        var cutoff = DateTime.UtcNow.AddDays(-1);
        foreach (string file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, prefix + "*.tmp"))
        {
            string name = Path.GetFileName(file);
            if (name.Length != prefix.Length + 32 + 4 || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !Guid.TryParseExact(name.AsSpan(prefix.Length, 32), "N", out _)) continue;
            try
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) == 0 && File.GetLastWriteTimeUtc(file) < cutoff)
                    File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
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
