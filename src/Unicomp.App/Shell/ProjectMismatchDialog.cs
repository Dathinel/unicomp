// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Shell;

/// <summary>La confirmación de una apertura con huellas pendientes; siempre pertenece a la petición que la originó.</summary>
internal static class ProjectMismatchDialog
{
    public static async Task<bool> ShowAsync(XamlRoot root, ProjectMismatchException mismatch, Func<bool> current)
    {
        if (!current()) return false;
        var ask = new ContentDialog
        {
            XamlRoot = root,
            Title = "El proyecto no cuadra con su índice",
            Content = $"No cuadran o no están inventariados: {string.Join(", ", mismatch.Files)}." + "\n\nSi otro equipo lo está guardando o sincronizando, espera y vuelve a abrirlo. Si se unieron ramas de Git o lo tocaste a mano, puedes abrir lo que hay en disco (al guardar se rehace el índice).",
            PrimaryButtonText = "Abrir lo que hay en disco",
            CloseButtonText = "Esperar",
            DefaultButton = ContentDialogButton.Close,
        };
        return await DialogGate.ShowWhenAvailableAsync(ask, current) == ContentDialogResult.Primary && current();
    }
}
