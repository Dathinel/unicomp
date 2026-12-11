// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

/// <summary>
/// Nivel 1 contra casos de libro (diseno-mecanica.md §5.1, tolerancia 0,5 %): Gere para vigas, torsión y Euler; Roark para la placa;
/// ISO 898-1 para el M8; SKF para el 608; y los números de la estación (CALCULOS.md §6.2 y mecanica.py).
/// </summary>
public class StrengthBookTests
{
    private static void Near(double expected, double actual, double rel = 0.005) =>
        Assert.True(Math.Abs(actual - expected) <= rel * Math.Abs(expected), $"{actual} contra {expected}");

    [Fact]
    public void Cantilever_with_tip_load()
    {
        // Gere: acero E = 200 GPa, 1 kN en la punta de 2 m, I = 8·10⁶ mm⁴: M = 2 kN·m y δ = PL³/3EI = 1,667 mm.
        var (m, d) = Formulas.CantileverTipLoad(1000, 2000, 200_000, 8e6);
        Near(2e6, m);
        Near(1.6667, d);
    }

    [Fact]
    public void Simply_supported_central_and_uniform()
    {
        var (m, d) = Formulas.SimpleCentral(1000, 2000, 200_000, 8e6);
        Near(5e5, m);
        Near(1000 * 8e9 / (48 * 200_000 * 8e6), d);
        // w = 5 N/mm en 4 m, EI = 1,6·10¹²: M = wL²/8 = 10 kN·m y δ = 5wL⁴/384EI = 10,417 mm.
        var (mu, du) = Formulas.SimpleUniform(5, 4000, 200_000, 8e6);
        Near(1e7, mu);
        Near(10.4167, du);
    }

    [Fact]
    public void Two_span_continuous_beam_center_reaction_is_5wl_over_4()
    {
        var (end, center) = Formulas.TwoSpanUniformReactions(2, 1000);
        Near(1250 * 2, center);
        Near(750, end);
        Near(2 * 2000, 2 * end + center);
    }

    [Theory]
    [InlineData(2.0)]
    [InlineData(1.0)]
    [InlineData(0.7)]
    [InlineData(0.5)]
    public void Euler_with_the_four_end_conditions(double k)
    {
        // Varilla de acero Ø 10 de 1 m: I = π·10⁴/64 = 490,87 mm⁴.
        double i = Math.PI * 1e4 / 64;
        Near(Math.PI * Math.PI * 200_000 * i / Math.Pow(k * 1000, 2), Formulas.EulerLoad(200_000, i, k, 1000));
        Near(Formulas.EulerLoad(200_000, i, 1, 1000) / (k * k), Formulas.EulerLoad(200_000, i, k, 1000));
    }

    [Fact]
    public void Johnson_takes_over_for_a_short_column()
    {
        var s = SectionProperties.Rod(10);
        double pcrShort = Formulas.CriticalLoad(200_000, 250, s.A, s.I, 1, 50);
        Assert.True(pcrShort < s.A * 250 && pcrShort > 0.9 * s.A * 250);
        Near(Formulas.EulerLoad(200_000, s.I, 1, 1000), Formulas.CriticalLoad(200_000, 250, s.A, s.I, 1, 1000));
    }

    [Fact]
    public void Torsion_of_solid_shaft_and_tube()
    {
        // Eje Ø 50, T = 1 kN·m: τ = 16T/πd³ = 40,74 MPa; θ en 1 m con G = 80 GPa = 0,02037 rad.
        var rod = SectionProperties.Rod(50);
        var (tau, theta) = Formulas.Torsion(1e6, 25, rod.J, 80_000, 1000);
        Near(16e6 / (Math.PI * 125_000), tau);
        Near(0.020372, theta);
        // Tubo 60 × 5: J = π(60⁴ − 50⁴)/32.
        var tube = SectionProperties.Tube(60, 5);
        Near(Math.PI * (Math.Pow(60, 4) - Math.Pow(50, 4)) / 32, tube.J);
    }

    [Fact]
    public void Square_plate_simply_supported_roark()
    {
        // q = 0,01 MPa, b = 200, t = 5, E = 3300 (acrílico): α = 0,0444 y β = 0,2874 (ν = 0,3).
        var (w, s) = Formulas.SquarePlateSimplySupported(0.01, 200, 3300, 5);
        Near(0.0444 * 0.01 * 1.6e9 / (3300 * 125), w);
        Near(0.2874 * 0.01 * 40_000 / 25, s);
    }

    [Fact]
    public void M8_class_8_8_proof_load_is_the_table()
    {
        var c = MechanicsLibraryTests.Commercials();
        var m8 = c.Thread("M8");
        // Tensión de prueba de la 8.8 (580 MPa) por As = 36,6 mm² = 21,2 kN.
        Near(21_200, 580 * m8.StressArea);
        Near(m8.ProofLoad88, 580 * m8.StressArea);
    }

    [Fact]
    public void Bearing_608_with_p0_equal_c0_has_s0_one()
    {
        var b = MechanicsLibraryTests.Commercials().Bearings.Single(x => x.Designation == "608-2Z");
        var (s0, l10) = Formulas.BallBearing(b.C, b.C0, 1370, b.C);
        Near(1, s0);
        Near(1, l10);
        Assert.Equal(38_000, b.LimitingSpeed);
    }

    [Fact]
    public void Anemometer_rpm_at_150_kmh_is_the_2274_of_calculos()
    {
        // CALCULOS.md §6.2: 2274 r/min con K = 2,5 y 1895 con K = 3 (r = 0,07 m).
        Near(2274, Formulas.CupAnemometerRpm(150 / 3.6, 0.07, 2.5), 0.001);
        Near(1895, Formulas.CupAnemometerRpm(150 / 3.6, 0.07, 3), 0.001);
    }

    [Fact]
    public void Wind_force_in_bogota()
    {
        // ½ · 0,95 · (150/3,6)² · 1,2 · 0,01 m² = 9,90 N.
        Near(9.8958, Formulas.WindForce(150 / 3.6, 1.2, 10_000));
    }

    [Fact]
    public void Pvc_mast_section()
    {
        // ½" RDE 13,5: Ø 21,34 con pared 1,58: I = π(21,34⁴ − 18,18⁴)/64 = 4818 mm⁴.
        var s = SectionProperties.Tube(21.34, 1.58);
        Near(Math.PI * (Math.Pow(21.34, 4) - Math.Pow(18.18, 4)) / 64, s.I);
        Near(s.I / 10.67, s.Z);
    }

    [Fact]
    public void Bearing_pressure_edge_tear_and_bolt_shear()
    {
        Near(1000.0 / (8 * 3), Formulas.BearingPressure(1000, 8, 3));
        Near(1000.0 / (2 * 10 * 3), Formulas.EdgeTear(1000, 10, 3));
        Near(1000 / (2 * 36.6), Formulas.BoltShear(1000, 2, 36.6));
    }

    [Fact]
    public void Station_check_values_follow_by_hand()
    {
        // C1 de la estación en MDF a mano: cargas V1–V3 por encima de las escuadras (60 mm).
        var a = StationMechanics.Mdf();
        var results = new StrengthChecks(a.Mechanics, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run();
        var z = StationMechanics.Heights(3, 3);
        double q = 0.5 * 0.95 * Math.Pow(150 / 3.6, 2) * 1e-6;
        double cup = Math.PI * 400, cone = (90 + 76) / 2.0 * 50 + 90 * 3, dome = Math.PI * 200;
        double domeY = z["difusor"] + 3 + 4 * 20 / (3 * Math.PI);
        double m = q * (2.2 * cup * (z["pincho"] - 60) + 1.2 * cone * (z["disco_abajo"] - 60) + 1.2 * dome * (domeY - 60));
        var c1 = results.Single(r => r.Id == "C1");
        Near(m / SectionProperties.Tube(21.34, 1.58).Z, c1.Stress);
        Near(45 / c1.Stress, c1.Fs);
        // C6: 608 a 2274 r/min contra su límite de 38 000.
        var c6 = results.Single(r => r.Id == "C6");
        Near(38_000 / 2273.64, c6.Fs, 0.001);
    }

    [Fact]
    public void Spanish_numbers_do_not_need_a_system_culture()
    {
        // El exe AOT corre sin ICU: «es-CO» no existe y GetCultureInfo lanzaba al abrir la pestaña Mecánica.
        Assert.Equal("", SpanishNumbers.Culture.Name);
        Assert.Equal("3,3", 3.3.ToString("0.##", SpanishNumbers.Culture));
    }
}
