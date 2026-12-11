// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Cosim;

/// <summary>
/// Un micro del montaje como esclavo SPI de otro (o de sí mismo, con otro de sus SPI): el maestro, al mandar cada byte por la llamada de
/// SPI, lo cambia por el que el esclavo tenía en su FIFO de envío. Los pines son números de la frontera; −1 si no hay ninguno en modo esclavo.
/// </summary>
public interface ISpiTarget
{
    /// <summary>Su CS (CSn del SPI en modo esclavo).</summary>
    int CsGpio { get; }

    int SckGpio { get; }

    /// <summary>Por donde le llega el dato del maestro (su RX).</summary>
    int RxGpio { get; }

    /// <summary>Por donde contesta (su TX); null en <see cref="Exchange"/> si tiene la salida apagada.</summary>
    int TxGpio { get; }

    /// <summary>Los pines que pueden ser su CS (para que el maestro avise de sus flancos por llamadas).</summary>
    IReadOnlyList<int> CsCandidates { get; }

    /// <summary>Un byte del maestro con su CS bajo: devuelve el que saca el esclavo (0xFF si no contesta).</summary>
    byte Exchange(byte fromMaster);
}
