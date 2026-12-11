// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Mechanics;

internal sealed partial class PartView
{
    private CancellationTokenSource? _blenderStop;
    private string? _blenderPartId;

    private CancellationTokenSource BeginBlenderEdit(string partId)
    {
        if (_blenderStop is not null) throw new InvalidOperationException("Ya hay una edición en Blender abierta.");
        _blenderPartId = partId;
        return _blenderStop = new CancellationTokenSource();
    }

    internal void CancelBlenderIfPartChanged(string? partId)
    {
        if (_blenderPartId != partId) _blenderStop?.Cancel();
    }

    public void Dispose()
    {
        _blenderStop?.Cancel();
        _cyclesStop?.Cancel();
        _cyclesStop?.Dispose();
        _cyclesStop = null;
        _previewTimer?.Stop();
    }
}
