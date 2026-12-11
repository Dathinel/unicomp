// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Cad;

/// <summary>Modelos de §6.3 y §6.4: W, m² y m para calor; N y mm para esfuerzos (MPa).</summary>
public static class EnclosurePhysics
{
    public sealed record Heat(double Power, double Rise, double Temperature);

    /// <summary>Potencia del último paso MNA aceptado: solo consumos dentro de la caja; las fuentes no se cuentan dos veces.</summary>
    public static Heat FromSimulation(EnclosureSpec spec, Simulation.Simulator simulation, double ambient, double ventArea = 0)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(simulation);
        if (!double.IsFinite(ambient) || ambient <= -273.15) throw new ArgumentOutOfRangeException(nameof(ambient));
        Nonnegative(ventArea);
        if (!simulation.Converged) throw new InvalidOperationException("La simulación no converge: no se puede estimar el calor.");
        var size = spec.Interior.Max - spec.Interior.Min;
        Positive(size.X); Positive(size.Y); Positive(size.Z);
        Positive(spec.Wall);
        var powers = simulation.Elements.Where(e => spec.Components.Contains(e.Name, StringComparer.Ordinal)).Select(e => e.Power).ToArray();
        if (powers.Any(p => !double.IsFinite(p))) throw new InvalidOperationException("Falta una potencia finita en la simulación.");
        double power = powers.Sum(p => Math.Max(0, p));
        double x = size.X + 2 * spec.Wall / 1000, y = size.Y + 2 * spec.Wall / 1000, z = size.Z + 2 * spec.Wall / 1000;
        double area = 2 * (x * y + x * z + y * z);
        double rise = ventArea > 0 ? WallsAndVentsRise(power, area, ventArea, size.Y, ambient) : ClosedRise(power, area);
        return new(power, rise, ambient + rise);
    }

    /// <summary>Paredes y rejillas en paralelo: h A dT + C dT^(3/2) = P, por bisección (la suma crece con dT).</summary>
    public static double WallsAndVentsRise(double power, double wallArea, double ventArea, double height, double ambient, double convection = 5)
    {
        double hi = Math.Min(ClosedRise(power, wallArea, convection), VentedRise(power, ventArea, height, ambient)), lo = 0;
        double draft = 1.2 * 1005 * 0.65 * ventArea * Math.Sqrt(2 * 9.81 * height / (ambient + 273.15));
        for (int i = 0; i < 100 && hi - lo > 1e-12; i++)
        {
            double mid = (lo + hi) / 2;
            if (convection * wallArea * mid + draft * Math.Pow(mid, 1.5) < power) lo = mid; else hi = mid;
        }
        return (lo + hi) / 2;
    }

    public static double ClosedRise(double power, double area, double convection = 5)
    {
        Nonnegative(power); Positive(area); Positive(convection);
        return power / (convection * area);
    }

    public static double VentedRise(double power, double area, double height, double ambient)
    {
        Nonnegative(power); Positive(area); Positive(height);
        if (!double.IsFinite(ambient) || ambient <= -273.15) throw new ArgumentOutOfRangeException(nameof(ambient));
        // P = rho cp Cd A sqrt(2 g H / T) deltaT^(3/2).
        return Math.Pow(power / (1.2 * 1005 * 0.65 * area * Math.Sqrt(2 * 9.81 * height / (ambient + 273.15))), 2.0 / 3);
    }

    public static double ScrewStress(double force, double diameter, double engagement)
    {
        Nonnegative(force); Positive(diameter); Positive(engagement);
        return force / (Math.PI * diameter * engagement);
    }

    public static double HookStrain(double thickness, double deflection, double length)
    {
        Positive(thickness); Nonnegative(deflection); Positive(length);
        return 1.5 * thickness * deflection / (length * length);
    }

    public static double CableDiameter(IReadOnlyList<double> diameters)
    {
        ArgumentNullException.ThrowIfNull(diameters);
        if (diameters.Count == 0) throw new ArgumentException("El haz necesita al menos un cable.", nameof(diameters));
        foreach (double d in diameters) Positive(d);
        return 1 + 1.15 * Math.Sqrt(diameters.Sum(d => d * d));
    }

    private static void Positive(double value)
    {
        if (!double.IsFinite(value) || value <= 0) throw new ArgumentOutOfRangeException(nameof(value), "La medida debe ser finita y positiva.");
    }

    private static void Nonnegative(double value)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value), "El valor debe ser finito y no negativo.");
    }
}
