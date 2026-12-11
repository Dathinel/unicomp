// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Shell;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Documents;

public sealed class DocumentSessionDialogTests
{
    [Fact]
    public async Task N6_la_discrepancia_espera_el_dialogo_anterior_sin_perder_la_decision()
    {
        var first = new ContentDialog { XamlRoot = new XamlRoot() };
        var showing = DialogGate.ShowAsync(first);
        var opening = ProjectMismatchDialog.ShowAsync(new XamlRoot(), new ProjectMismatchException(["circuito.json"]), () => true);
        bool waited = !opening.IsCompleted;
        first.Finish(ContentDialogResult.None);
        await showing;
        // Deja avanzar la continuación que presenta la pregunta pendiente.
        for (int i = 0; i < 100 && ContentDialog.Active is null && !opening.IsCompleted; i++) await Task.Delay(10);
        ContentDialog.Active?.Finish(ContentDialogResult.Primary);
        bool accepted = await opening;
        Assert.True(waited);
        Assert.True(accepted);
        Assert.False(DialogGate.IsOpen);
    }

    [Fact]
    public async Task N6_una_peticion_invalidada_mientras_espera_no_muestra_otro_dialogo()
    {
        var first = new ContentDialog { XamlRoot = new XamlRoot() };
        var showing = DialogGate.ShowAsync(first);
        bool current = true;
        var opening = ProjectMismatchDialog.ShowAsync(new XamlRoot(), new ProjectMismatchException(["circuito.json"]), () => current);
        current = false;
        first.Finish(ContentDialogResult.None);
        await showing;
        Assert.False(await opening);
        Assert.Null(ContentDialog.Active);
        Assert.False(DialogGate.IsOpen);
    }
}
