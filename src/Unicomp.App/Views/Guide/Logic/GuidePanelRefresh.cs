// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Editor;
using Unicomp.Core.Guides;

namespace Unicomp.App.Views.Guide.Logic;

/// <summary>Conserva los controles de la guía entre refrescos que no cambian su contenido.</summary>
public sealed class GuidePanelRefresh
{
    private sealed record Content(EditorSession? Session, object? Guide, int Step, object? Progress,
        int Electrical, int Visual, string Warnings, double? Reading);

    private Content? _content;

    public void Refresh(EditorSession? session, Action rebuild)
    {
        ArgumentNullException.ThrowIfNull(rebuild);
        var guide = session?.Guide;
        int step = session?.GuideStep ?? 0;
        string warnings = guide?.Steps[step].Kind == GuideStepKind.Check
            ? string.Join("\n", session!.Warnings.Select(w => w.ToString())) : "";
        double? reading = session is not null && session.GuideReadings.TryGetValue(step, out double value) ? value : null;
        var content = new Content(session, guide, step, session?.GuideProgress,
            session?.Views.ElectricalVersion ?? 0, session?.Views.VisualVersion ?? 0, warnings, reading);
        // Revision también cambia con el hover: no debe quitar el botón entre pulsar y soltar.
        if (content == _content) return;
        rebuild();
        _content = content;
    }
}
