// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Documents;

/// <summary>Presupuesto compartido por guardar, descartar y vaciar las colas al cerrar; excluye los diálogos.</summary>
public sealed class CloseBudget(TimeSpan maximum, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long? _started;
    private TimeSpan _elapsed;

    public void Start() => _started ??= _clock.GetTimestamp();

    /// <summary>Un diálogo puede venir después del drenaje: conserva lo consumido sin contar la decisión humana.</summary>
    public void Pause()
    {
        if (_started is not { } started) return;
        _elapsed += _clock.GetElapsedTime(started);
        _started = null;
    }

    public TimeSpan Remaining
    {
        get
        {
            Start();
            var left = maximum - _elapsed - _clock.GetElapsedTime(_started!.Value);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }
}
