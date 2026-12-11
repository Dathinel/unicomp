// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Warnings;

public enum Severity { Info, Warning, Error }

/// <summary>Aviso sobre un error típico de montaje: código, componente, texto de una línea en español y severidad.</summary>
public sealed record CircuitWarning(string Code, string ComponentId, string Message, Severity Severity, string? PinId = null);
