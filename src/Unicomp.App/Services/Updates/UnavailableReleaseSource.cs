// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Updates;

namespace Unicomp.App.Services.Updates;

/// <summary>
/// Unicomp todavía no tiene repositorio público (no se sube hasta estar terminada, decisiones del proyecto), así que no
/// hay release que consultar: <see cref="UpdateChecker"/> lo trata como «no se pudo comprobar». Al publicar se cambia
/// por una fuente real de GitHub (<c>releases/latest</c> de <c>Dathinel/unicomp</c>, mismo patrón que la de Rodaje).
/// </summary>
public sealed class UnavailableReleaseSource : IReleaseSource
{
    public Task<string> GetLatestReleaseJsonAsync(CancellationToken cancellationToken) =>
        Task.FromException<string>(new InvalidOperationException("Unicomp aún no tiene repositorio público: no hay releases que consultar."));
}
