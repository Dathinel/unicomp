// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services;

/// <summary>Dónde está la guía de usuario: la copia que viaja con el programa publicado o la del repositorio.</summary>
public static class UserGuide
{
    /// <summary><c>guia-de-usuario\README.md</c> junto a la carpeta del exe (<c>dist\guia-de-usuario</c>, que copia app.ps1, como dist\guias).</summary>
    public static string BundledReadme(string exeDirectory) =>
        Path.GetFullPath(Path.Combine(exeDirectory, "..", "guia-de-usuario", "README.md"));

    /// <summary>La guía que se puede abrir: primero la que viaja con el programa, luego <c>docs\guia\README.md</c> subiendo desde el exe.</summary>
    public static string? Find(string exeDirectory)
    {
        string bundled = BundledReadme(exeDirectory);
        if (File.Exists(bundled))
        {
            return bundled;
        }

        for (DirectoryInfo? dir = new(Path.GetFullPath(exeDirectory)); dir is not null; dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, @"docs\guia\README.md");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
