// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics;

/// <summary>Propiedades de una sección en mm: área, segundo momento, módulo resistente (I/c), momento polar y radio exterior.</summary>
public readonly record struct SectionProperties(double A, double I, double Z, double J, double C)
{
    public static SectionProperties Rod(double d) => Tube(d, d / 2);

    /// <summary>Tubo de diámetro exterior D y pared e (e = D/2 es macizo).</summary>
    public static SectionProperties Tube(double d, double wall)
    {
        double di = Math.Max(0, d - 2 * wall);
        double a = Math.PI / 4 * (d * d - di * di), i = Math.PI / 64 * (Math.Pow(d, 4) - Math.Pow(di, 4));
        return new SectionProperties(a, i, i / (d / 2), 2 * i, d / 2);
    }

    public static SectionProperties Rect(double b, double h) => new(b * h, b * h * h * h / 12, b * h * h / 6, b * h * (b * b + h * h) / 12, h / 2);

    public static SectionProperties Of(StockSection s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return s.Shape switch
        {
            SectionShape.Tube => Tube(s.D, s.Wall),
            SectionShape.Rod => Rod(s.D),
            SectionShape.Rect => Rect(s.B, s.H),
            _ => RectTube(s.B, s.H, s.Wall),
        };
    }

    private static SectionProperties RectTube(double b, double h, double t)
    {
        double bi = Math.Max(0, b - 2 * t), hi = Math.Max(0, h - 2 * t);
        double i = (b * h * h * h - bi * hi * hi * hi) / 12;
        return new SectionProperties(b * h - bi * hi, i, i / (h / 2), 0, h / 2);
    }
}

/// <summary>
/// Fórmulas del nivel 1 (diseno-mecanica.md §5.1). Unidades coherentes: N, mm y MPa (N/mm²); viento en m/s y Pa.
/// Cada una con su caso de libro en <c>StrengthBookTests</c>.
/// </summary>
public static class Formulas
{
    /// <summary>Densidad del aire en Bogotá (2600 m), kg/m³.</summary>
    public const double AirDensityBogota = 0.95;

    public const double Gravity = 9.80665;

    /// <summary>F = ½ρv²·Cd·A, con A en mm² y el resultado en N.</summary>
    public static double WindForce(double speed, double cd, double areaMm2, double rho = AirDensityBogota) => 0.5 * rho * speed * speed * cd * areaMm2 * 1e-6;

    public static double Stress(double force, double area) => force / area;

    public static double AxialElongation(double force, double length, double e, double area) => force * length / (e * area);

    /// <summary>Voladizo con carga P en la punta: momento en el empotramiento y flecha PL³/3EI.</summary>
    public static (double M, double Deflection) CantileverTipLoad(double p, double l, double e, double i) => (p * l, p * l * l * l / (3 * e * i));

    /// <summary>Voladizo con carga repartida w (N/mm): M = wL²/2 y flecha wL⁴/8EI.</summary>
    public static (double M, double Deflection) CantileverUniform(double w, double l, double e, double i) => (w * l * l / 2, w * Math.Pow(l, 4) / (8 * e * i));

    /// <summary>Flecha en la punta de un voladizo de largo L por una carga P a una distancia a del empotramiento: P a²(3L − a)/6EI.</summary>
    public static double CantileverPointDeflection(double p, double a, double l, double e, double i) => p * a * a * (3 * l - a) / (6 * e * i);

    /// <summary>Apoyada con carga central: M = PL/4 y flecha PL³/48EI.</summary>
    public static (double M, double Deflection) SimpleCentral(double p, double l, double e, double i) => (p * l / 4, p * l * l * l / (48 * e * i));

    /// <summary>Apoyada con carga repartida: M = wL²/8 y flecha 5wL⁴/384EI.</summary>
    public static (double M, double Deflection) SimpleUniform(double w, double l, double e, double i) => (w * l * l / 8, 5 * w * Math.Pow(l, 4) / (384 * e * i));

    /// <summary>Viga continua de dos tramos iguales con carga repartida (tres momentos): reacciones en los extremos 3wL/8 y en el centro 5wL/4.</summary>
    public static (double End, double Center) TwoSpanUniformReactions(double w, double l) => (3 * w * l / 8, 5 * w * l / 4);

    public static double BendingStress(double m, double z) => m / z;

    /// <summary>Euler: Pcr = π²EI/(KL)²; K = 2 libre en la punta, 1 articulada, 0,7 empotrada-articulada, 0,5 empotrada.</summary>
    public static double EulerLoad(double e, double i, double k, double l) => Math.PI * Math.PI * e * i / Math.Pow(k * l, 2);

    /// <summary>Columna corta (Johnson) si KL/r es menor que la esbeltez de transición √(2π²E/Sy); si no, Euler.</summary>
    public static double CriticalLoad(double e, double sy, double a, double i, double k, double l)
    {
        double r = Math.Sqrt(i / a), slender = k * l / r, transition = Math.Sqrt(2 * Math.PI * Math.PI * e / sy);
        return slender >= transition ? EulerLoad(e, i, k, l) : a * (sy - sy * sy / (4 * Math.PI * Math.PI * e) * slender * slender);
    }

    /// <summary>Torsión de eje redondo o tubo: τ = T·r/J y θ = TL/(GJ) en radianes.</summary>
    public static (double Tau, double Theta) Torsion(double torque, double r, double j, double g, double l) => (torque * r / j, torque * l / (g * j));

    /// <summary>Placa cuadrada apoyada en los cuatro bordes con presión q (Roark, a/b = 1, ν = 0,3): w = 0,0444·q·b⁴/(E t³) y σ = 0,2874·q·b²/t².</summary>
    public static (double Deflection, double Stress) SquarePlateSimplySupported(double q, double b, double e, double t) =>
        (0.0444 * q * Math.Pow(b, 4) / (e * t * t * t), 0.2874 * q * b * b / (t * t));

    /// <summary>Aplastamiento en agujero: σb = F/(d·t).</summary>
    public static double BearingPressure(double f, double d, double t) => f / (d * t);

    /// <summary>Desgarre al borde: τ = F/(2·e·t).</summary>
    public static double EdgeTear(double f, double edge, double t) => f / (2 * edge * t);

    /// <summary>Cortante en tornillos: τ = F/(n·As).</summary>
    public static double BoltShear(double f, int n, double stressArea) => f / (n * stressArea);

    /// <summary>Rodamiento: factor estático s0 = C0/P0 y vida L10 = (C/P)³ en millones de vueltas.</summary>
    public static (double S0, double L10) BallBearing(double c, double c0, double p0, double p) => (c0 / p0, Math.Pow(c / p, 3));

    /// <summary>Vida en horas a n r/min.</summary>
    public static double LifeHours(double l10, double rpm) => l10 * 1e6 / (60 * rpm);

    /// <summary>Anemómetro de cazoletas: r/min = 60·v/(2π·r·K), con v en m/s, r en m y K el factor del anemómetro (CALCULOS.md §6.2).</summary>
    public static double CupAnemometerRpm(double speed, double radius, double k) => 60 * speed / (2 * Math.PI * radius * k);

    public static double KmhToMs(double kmh) => kmh / 3.6;

    /// <summary>Campo en el eje de un imán cilíndrico de radio R y largo L a z de su cara (mm), en T: Br/2·[(z+L)/√(R²+(z+L)²) − z/√(R²+z²)] (§4).</summary>
    public static double DiscMagnetField(double br, double radius, double length, double z) =>
        br / 2 * ((z + length) / Math.Sqrt(radius * radius + (z + length) * (z + length)) - z / Math.Sqrt(radius * radius + z * z));

    /// <summary>
    /// Área a cortante del remache impreso de las monedas (comun.scad): vástago Ø d con caras planas a ±flat/2 y la ranura de ancho slot que
    /// lo cruza: π(d/2)² − 2·(segmentos de las caras) − slot·flat. Con Ø 4, 3,2 y 1,2 da 7,42 mm² (esfuerzos.py, A_REM_CORTE).
    /// </summary>
    public static double RivetShearArea(double d = 4, double flat = 3.2, double slot = 1.2)
    {
        double r = d / 2, half = flat / 2;
        double segment = r * r * Math.Acos(half / r) - half * Math.Sqrt(r * r - half * half);
        return Math.PI * r * r - 2 * segment - slot * flat;
    }

    /// <summary>Área de arranque de la uña (comun.scad): π·d·uña·0,6 (la uña no rodea todo el vástago); 3,39 mm² con Ø 4 y 0,45.</summary>
    public static double RivetClawArea(double d = 4, double claw = 0.45) => Math.PI * d * claw * 0.6;

    /// <summary>
    /// Resultante sobre cada rodillo de una banda en lazo (esfuerzos.py, banda()): con rodillos del mismo radio cada tramo es paralelo a la
    /// recta entre centros y el rodillo recibe T por ramal, en la bisectriz: R = T·(u hacia el anterior + u hacia el siguiente).
    /// Los centros van en el orden del lazo, en un plano (x, y).
    /// </summary>
    public static (double X, double Y)[] BeltResultants(IReadOnlyList<(double X, double Y)> rollers, double tension)
    {
        ArgumentNullException.ThrowIfNull(rollers);
        int n = rollers.Count;
        var r = new (double, double)[n];
        for (int i = 0; i < n; i++)
        {
            var (px, py) = rollers[(i - 1 + n) % n];
            var (cx, cy) = rollers[i];
            var (nx, ny) = rollers[(i + 1) % n];
            double ax = px - cx, ay = py - cy, bx = nx - cx, by = ny - cy, la = Math.Sqrt(ax * ax + ay * ay), lb = Math.Sqrt(bx * bx + by * by);
            r[i] = (tension * (ax / la + bx / lb), tension * (ay / la + by / lb));
        }

        return r;
    }
}
