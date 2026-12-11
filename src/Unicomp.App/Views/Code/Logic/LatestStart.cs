// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Code.Logic;

/// <summary>
/// Una puesta en marcha que la siguiente deja sin efecto: <see cref="Begin"/> cancela la anterior. Con el servidor de lenguaje, ir y
/// volver de micro o de placa mientras arrancaba dejaba dos para la misma clave y el segundo pisaba al primero sin cerrarlo (modo
/// caos, semilla 102: 21 arduino-language-server a la vez).
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Cada testigo se suelta en Cancel, al cancelarlo.")]
public sealed class LatestStart
{
    private CancellationTokenSource? _current;

    /// <summary>Cancela la que estuviera en marcha y da el testigo de la nueva.</summary>
    public CancellationToken Begin()
    {
        Cancel();
        _current = new CancellationTokenSource();
        return _current.Token;
    }

    public void Cancel()
    {
        if (_current is not { } current) return;
        _current = null;
        current.Cancel();
        current.Dispose();
    }
}
