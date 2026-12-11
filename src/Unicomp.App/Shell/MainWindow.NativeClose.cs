// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Windowing;
using Rodaje.App.Services.Crashes;

namespace Unicomp.App.Shell;

internal sealed partial class MainWindow
{
    // args.Cancel se decide dentro del evento; la espera y la pregunta continúan sin bloquear la interfaz.
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        bool busy = _document?.Busy == true || Team.Busy;
        if (_allowClose || !HasChanges && !Canvas.Code.HasUnsaved && !busy) return;

        args.Cancel = true;
        UiTask.Run(ConfirmCloseAsync());
    }
}
