// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Autosave;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Views.Start.Logic;

/// <summary>Una entrada de «Recientes» en la página Inicio.</summary>
/// <param name="Exists">Si falta, la página la atenúa y el clic la quita de la lista.</param>
/// <param name="Recoverable">Cuándo se escribió una copia de autoguardado más nueva que el archivo, si la hay.</param>
/// <param name="Thumbnail">El PNG guardado dentro del <c>.unicomp</c>, si se pudo leer.</param>
public sealed record RecentEntry(string Path, string Name, bool Exists, DateTime? Recoverable, byte[]? Thumbnail);

/// <summary>Arma las entradas de la página Inicio desde los recientes de los ajustes, sin WinUI.</summary>
public static class RecentList
{
    public static IReadOnlyList<RecentEntry> Build(IEnumerable<string> paths, AutosaveStore autosave)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(autosave);
        return [.. paths.Select(path => new RecentEntry(path, Path.GetFileNameWithoutExtension(path), File.Exists(path) || UnicompFolder.IsProject(path), autosave.NewerCopy(path), ReadThumbnail(path)))];
    }

    private static byte[]? ReadThumbnail(string path)
    {
        try
        {
            if (Directory.Exists(path)) return UnicompFolder.ReadThumbnail(path);
            using var stream = File.OpenRead(path);
            return UnicompFile.ReadThumbnail(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }
}
