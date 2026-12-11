// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>Prueba que compara con ngspice: si no está en la máquina, xUnit la da por omitida al descubrirla (no por superada).</summary>
public sealed class NgspiceFactAttribute : FactAttribute
{
    public NgspiceFactAttribute() => Skip = NgspiceBench.Missing;
}

/// <summary>Lo mismo para una teoría (omitida cuenta una sola vez). Con <see cref="Macromodel"/> pide además el macromodelo del LM358 en la carpeta de modelos.</summary>
public sealed class NgspiceTheoryAttribute : TheoryAttribute
{
    public NgspiceTheoryAttribute() => Skip = NgspiceBench.Missing;

    public bool Macromodel
    {
        get;
        set
        {
            field = value;
            if (value && !NgspiceBench.HasLm358) Skip ??= $"no hay LM358*.lib en {NgspiceBench.Models} (UNICOMP_SPICE_MODELOS)";
        }
    }
}
