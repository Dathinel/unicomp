// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Simulation;

/// <summary>Entradas de un microcontrolador: cada GPIO deja de ser un nodo al aire y carga su red con la resistencia de fuga
/// de una entrada CMOS (<c>inputOhms</c> del catálogo). No se emula el firmware: ningún pin excita. Simplificación: sin la
/// capacidad del pin ni la carga de muestreo del ADC. Nodos: masa, pines.</summary>
public sealed class McuInputs(int gnd, int[] pins, double ohms) : Element([gnd, .. pins])
{
    private readonly double[] _amps = new double[pins.Length + 1];

    internal override void StampMatrix(Stamper s)
    {
        for (int i = 1; i < Nodes.Length; i++) s.Conductance(Nodes[i], Nodes[0], 1 / ohms);
    }

    internal override void Accept(Stamper s)
    {
        _amps[0] = 0;
        for (int i = 1; i < Nodes.Length; i++)
        {
            _amps[i] = (s.V(Nodes[i]) - s.V(Nodes[0])) / ohms;
            _amps[0] -= _amps[i];
        }
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}

/// <summary>Lo que leería el firmware en una entrada analógica: Millivolts como analogReadMilliVolts y Counts como analogRead.
/// InRange: la tensión cae en la zona en que el ADC es exacto (0,15 a 2,45 V en el ESP32 con 11 dB).</summary>
public readonly record struct AdcReading(double Volts, int Millivolts, int Counts, bool InRange);

public static class McuAdc
{
    /// <summary>Conversión ideal y lineal de la tensión del pin (respecto a la masa del micro) con los parámetros del catálogo
    /// (<c>adcFullScale</c>, <c>adcBits</c>, <c>adcMin</c>, <c>adcMax</c>); null si la pieza no es un micro o el pin no es una entrada analógica.</summary>
    public static AdcReading? Read(ComponentDefinition micro, string pin, double volts)
    {
        ArgumentNullException.ThrowIfNull(micro);
        var e = micro.Electrical;
        if (e.Model != ElectricalModel.Microcontroller || micro.Pins.FirstOrDefault(p => p.Matches(pin)) is not { Adc: true }) return null;
        double full = e.Param("adcFullScale", 3.3), v = Math.Clamp(volts, 0, full);
        int max = (1 << (int)e.Param("adcBits", 12)) - 1;
        return new AdcReading(volts, (int)Math.Round(v * 1000), (int)Math.Round(v / full * max), volts >= e.Param("adcMin", 0) && volts <= e.Param("adcMax", full));
    }
}
