// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Radio;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>Las tramas de radio que llegan al micro por W2M (layout 1.3) con el anillo corto de sitio.</summary>
public class CosimRadioTests
{
    [Fact]
    public void Una_rafaga_de_tramas_grandes_en_un_paso_espera_al_siguiente_en_vez_de_dejar_al_micro_en_rojo()
    {
        using var rig = new CosimRig(new LambdaFirmware(), net: true);
        // 60 tramas de 1518 B en un solo paso: 91 KB en un anillo de 64 KB, y el corte de cuanto solo reserva sitio para los pines.
        for (int i = 0; i < 60; i++) rig.Port.Net.Add(new McuNetFrame(0, -60, new byte[1518]));
        rig.Run(0.005);
        Assert.Empty(rig.Coordinator.Faults);
        Assert.Null(rig.Engine.Fault);
        Assert.Empty(rig.Port.Net);
        rig.Run(0.005);
        Assert.Empty(rig.Coordinator.Faults);
    }
}
