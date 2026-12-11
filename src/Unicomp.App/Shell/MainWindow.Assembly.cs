// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Shell;

/// <summary>Las acciones del ensamblaje en la pestaña Mecánica (diseno-cad.md §8.2, ronda C4): J relación, I interferencias, Ctrl+Mayús+E explosionar.</summary>
internal sealed partial class MainWindow
{
    /// <summary>true si la acción era del ensamblaje y ya se hizo.</summary>
    private bool ExecuteAssembly(string id)
    {
        if (Canvas.View != CanvasView.Mechanics || Canvas.PartOpen || Canvas.SketchOpen) return false;
        var view = Canvas.Mechanics;
        switch (id)
        {
            case "assembly.mate": view.ArmMatePick(); return true;
            case "assembly.propose": view.ProposeMates(); return true;
            case "assembly.motion": UiTask.Run(view.RunStudyAsync()); return true;
            case "assembly.interference": UiTask.Run(view.CheckInterferenceAsync()); return true;
            case "assembly.autoExplode": view.AutoExplode(); return true;
            case "assembly.explode": view.ToggleExplode(); return true;
            case "assembly.femPick": view.ArmFemPick(); return true;
            case "assembly.femRun": UiTask.Run(view.RunFemAsync()); return true;
            case "mode.cancel" when view.PickingFem:
                view.CancelFemPick();
                Hint("Elección de la cara cancelada.");
                return true;
            case "mode.cancel" when view.PickingMate:
                view.CancelMatePick();
                Hint("Relación cancelada.");
                return true;
            default: return false;
        }
    }
}
