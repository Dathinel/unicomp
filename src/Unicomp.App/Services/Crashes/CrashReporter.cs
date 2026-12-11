// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.App.Services.Crashes;

/// <summary>
/// Escribe los informes de fallo en <c>%LOCALAPPDATA%\Unicomp\fallos\&lt;fecha&gt;.txt</c> con la versión y la pila, y
/// conserva los <see cref="KeepReports"/> más nuevos. Sin WinUI, para poder probarlo. Nunca lanza: si no puede
/// escribir, devuelve <c>null</c>.
/// </summary>
public sealed class CrashReporter(string folder, string version, TimeProvider? timeProvider = null)
{
    private static readonly object WriteGate = new();
    public const string FolderName = "fallos";

    public const int KeepReports = 30;

    public static string DefaultFolder => Path.Combine(AppDataPaths.Root, FolderName);

    public string Folder { get; } = Path.GetFullPath(folder);

    public string Version { get; } = string.IsNullOrWhiteSpace(version) ? "?" : version;

    /// <summary>Escribe un informe con <paramref name="details"/> (pila o mensaje); la ruta donde quedó, o <c>null</c>.</summary>
    public string? Write(string? details)
    {
        lock (WriteGate)
        {
            return WriteReport(details);
        }
    }

    private string? WriteReport(string? details)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            DateTime now = (timeProvider ?? TimeProvider.System).GetLocalNow().DateTime;
            string path = Path.Combine(Folder, now.ToString("yyyy-MM-dd_HH-mm-ss-fff", CultureInfo.InvariantCulture) + $"_{Guid.NewGuid():N}.txt");
            AppDataPaths.WriteAllTextAtomic(path, $"Unicomp {Version}\n{now:O}\n\n{details ?? "(sin detalles)"}\n");
            foreach (string old in Directory.GetFiles(Folder, "*.txt").Where(p => p != path)
                .OrderDescending(StringComparer.Ordinal).Skip(KeepReports - 1))
            {
                File.Delete(old);
            }

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
