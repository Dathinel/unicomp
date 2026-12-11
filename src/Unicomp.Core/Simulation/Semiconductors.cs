// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

public enum LedColor { Red, Yellow, Green, Blue, White }

/// <summary>Diodo de Shockley con exponencial limitada; <c>Led</c> fija Vf por color (o la dada) e I máxima.</summary>
public sealed class Diode(int anode, int cathode, double saturationAmps = 1e-14, double emission = 1) : Element(anode, cathode)
{
    private const double Vt = 25.85e-3;
    private double _ieq, _vLast;
    private bool _limited;
    internal override bool Limited => _limited;

    /// <summary>Tiempo simulado por encima de MaxAmps que quema el LED; los picos más cortos (inrush) se perdonan.</summary>
    public const double BurnSeconds = 1e-3;
    private double _overSeconds;

    public double SaturationAmps { get; } = saturationAmps;
    public double Emission { get; } = emission;
    /// <summary>Corriente máxima del catálogo (LED); 0 = sin límite.</summary>
    public double MaxAmps { get; init; }
    /// <summary>Tensión directa típica del catálogo (LED), para calcular la resistencia que le faltaba.</summary>
    public double ForwardVolts { get; init; }
    public bool Overloaded => !Burnt && MaxAmps > 0 && Current > MaxAmps;
    /// <summary>Quemado: circuito abierto hasta que se rearme el simulador (Reiniciar o una edición eléctrica).</summary>
    public bool Burnt { get; private set; }
    /// <summary>Corriente y tensión en el momento de quemarse.</summary>
    public double BurntAmps { get; private set; }
    public double BurntVolts { get; private set; }

    /// <summary>LED con la tensión directa típica de su color a 20 mA.</summary>
    public static Diode Led(int anode, int cathode, LedColor color, double maxAmps = 0.02)
    {
        double vf = color switch
        {
            LedColor.Red => 1.8,
            LedColor.Yellow => 2.0,
            LedColor.Green => 2.2,
            LedColor.Blue => 3.0,
            _ => 3.2,
        };
        return Led(anode, cathode, vf, maxAmps);
    }

    /// <summary>LED con la tensión directa dada a 20 mA.</summary>
    public static Diode Led(int anode, int cathode, double forwardVolts, double maxAmps = 0.02)
    {
        const double n = 2;
        return new Diode(anode, cathode, 0.02 / (Math.Exp(forwardVolts / (n * Vt)) - 1), n) { MaxAmps = maxAmps, ForwardVolts = forwardVolts };
    }

    internal override bool IsNonlinear => true;

    /// <summary>Corriente más allá de la cual la exponencial pasa a continuación lineal (nadie simula más; es solo la barrera anti-desbordamiento).</summary>
    private const double CurrentLimit = 1e6;

    /// <summary>Tope del exponente calculado desde la corriente máxima: Is·e^xMax = 1e6 A. Así un LED azul (Is ≈ 1e-27) tiene margen de sobra sobre su punto de trabajo (x ≈ 57) y un diodo normal queda casi como el 40 de antes (46).</summary>
    private double XMax => Math.Log(CurrentLimit / SaturationAmps);

    internal override void StampMatrix(Stamper s)
    {
        if (Burnt) { _ieq = 0; _limited = false; s.Conductance(Nodes[0], Nodes[1], Switch.OpenConductance); return; }
        double nvt = Emission * Vt;
        double vcrit = nvt * Math.Log(nvt / (Math.Sqrt(2) * SaturationAmps));
        double vActual = s.V(Nodes[0]) - s.V(Nodes[1]);
        double v = LimitJunction(vActual, _vLast, nvt, vcrit);
        _limited = v != vActual;
        _vLast = v;
        var (e, slope) = SafeExpWithSlope(v / nvt, XMax);
        double i = SaturationAmps * (e - 1);
        double g = SaturationAmps * slope / nvt;
        _ieq = StampLinearized(s, Nodes[0], Nodes[1], i, [(Nodes[0], Nodes[1], g, v)]);
    }

    internal override void StampRhs(Stamper s) => s.CurrentFlow(Nodes[0], Nodes[1], _ieq);

    internal override void Accept(Stamper s)
    {
        double v = s.V(Nodes[0]) - s.V(Nodes[1]);
        Current = Burnt ? v * Switch.OpenConductance : SaturationAmps * (SafeExp(v / (Emission * Vt), XMax) - 1);
        Power = v * Current;
        if (Burnt || MaxAmps <= 0) return;
        _overSeconds = Current > MaxAmps ? _overSeconds + s.Dt : 0;
        if (_overSeconds < BurnSeconds * (1 - 1e-9)) return;
        Burnt = true;
        BurntAmps = Current;
        BurntVolts = v;
        Invalidate();
    }
}

/// <summary>BJT por Ebers-Moll (modelo de transporte). Nodos: colector, base, emisor.</summary>
public sealed class Bjt(int collector, int bse, int emitter, bool pnp = false, double beta = 100) : Element(collector, bse, emitter)
{
    private const double Vt = 25.85e-3, Is = 1e-14, BetaR = 1;
    private static readonly double Vcrit = Vt * Math.Log(Vt / (Math.Sqrt(2) * Is));
    private readonly double _sign = pnp ? -1 : 1;
    private double _ieqC, _ieqB, _vbeLast, _vbcLast;
    private bool _limited;
    internal override bool Limited => _limited;
    public double Beta { get; } = beta;

    internal override bool IsNonlinear => true;

    /// <summary>Corrientes de colector y base y sus derivadas respecto a vbe y vbc.</summary>
    private (double Ic, double Ib, double IcBe, double IcBc, double IbBe, double IbBc) Model(double vbe, double vbc)
    {
        var (eF, sF) = SafeExpWithSlope(vbe / Vt);
        var (eR, sR) = SafeExpWithSlope(vbc / Vt);
        double iF = Is * (eF - 1), iR = Is * (eR - 1), gF = Is * sF / Vt, gR = Is * sR / Vt;
        return (iF - iR * (1 + 1 / BetaR), iF / Beta + iR / BetaR, gF, -gR * (1 + 1 / BetaR), gF / Beta, gR / BetaR);
    }

    internal override void StampMatrix(Stamper s)
    {
        int c = Nodes[0], b = Nodes[1], e = Nodes[2];
        double vbeActual = _sign * (s.V(b) - s.V(e)), vbcActual = _sign * (s.V(b) - s.V(c));
        double vbe = LimitJunction(vbeActual, _vbeLast, Vt, Vcrit);
        double vbc = LimitJunction(vbcActual, _vbcLast, Vt, Vcrit);
        _limited = vbe != vbeActual || vbc != vbcActual;
        (_vbeLast, _vbcLast) = (vbe, vbc);
        var (ic, ib, icBe, icBc, ibBe, ibBc) = Model(vbe, vbc);
        // Las derivadas van respecto a V(b)−V(e) y V(b)−V(c) reales; el signo de PNP se cancela en ellas.
        _ieqC = StampLinearized(s, c, e, _sign * ic, [(b, e, icBe, _sign * vbe), (b, c, icBc, _sign * vbc)]);
        _ieqB = StampLinearized(s, b, e, _sign * ib, [(b, e, ibBe, _sign * vbe), (b, c, ibBc, _sign * vbc)]);
    }

    internal override void StampRhs(Stamper s)
    {
        s.CurrentFlow(Nodes[0], Nodes[2], _ieqC);
        s.CurrentFlow(Nodes[1], Nodes[2], _ieqB);
    }

    public double BaseCurrent { get; private set; }

    internal override double?[] TerminalCurrents() => [Current, BaseCurrent, -(Current + BaseCurrent)];

    internal override void Accept(Stamper s)
    {
        int c = Nodes[0], b = Nodes[1], e = Nodes[2];
        var (ic, ib, _, _, _, _) = Model(_sign * (s.V(b) - s.V(e)), _sign * (s.V(b) - s.V(c)));
        Current = _sign * ic;
        BaseCurrent = _sign * ib;
        Power = (s.V(c) - s.V(e)) * Current + (s.V(b) - s.V(e)) * BaseCurrent;
    }
}

/// <summary>MOSFET nivel 1 (Shichman-Hodges). Nodos: drenador, puerta, fuente.</summary>
public sealed class Mosfet(int drain, int gate, int source, bool pChannel = false, double threshold = 2, double kp = 0.1, double lambda = 0.01) : Element(drain, gate, source)
{
    private readonly double _sign = pChannel ? -1 : 1;
    private double _ieq;

    internal override bool IsNonlinear => true;

    /// <summary>Corriente drenador-fuente y sus derivadas respecto a vgs y vds; con vds &lt; 0 se intercambian drenador y fuente.</summary>
    private (double I, double Gm, double Gds) Model(double vgs, double vds)
    {
        if (vds < 0)
        {
            var (i, gm, gds) = Model(vgs - vds, -vds);
            return (-i, -gm, gm + gds);
        }
        double vov = vgs - threshold;
        if (vov <= 0) return (0, 0, 0);
        double mod = 1 + lambda * vds;
        if (vds < vov)
        {
            double i = kp * (vov * vds - vds * vds / 2);
            return (i * mod, kp * vds * mod, kp * (vov - vds) * mod + i * lambda);
        }
        double sat = kp / 2 * vov * vov;
        return (sat * mod, kp * vov * mod, sat * lambda);
    }

    internal override void StampMatrix(Stamper s)
    {
        int d = Nodes[0], g = Nodes[1], src = Nodes[2];
        double vgs = _sign * (s.V(g) - s.V(src)), vds = _sign * (s.V(d) - s.V(src));
        var (i, gm, gds) = Model(vgs, vds);
        _ieq = StampLinearized(s, d, src, _sign * i, [(g, src, gm, _sign * vgs), (d, src, gds, _sign * vds)]);
    }

    internal override void StampRhs(Stamper s) => s.CurrentFlow(Nodes[0], Nodes[2], _ieq);

    internal override double?[] TerminalCurrents() => [Current, 0, -Current];

    internal override void Accept(Stamper s)
    {
        int d = Nodes[0], g = Nodes[1], src = Nodes[2];
        Current = _sign * Model(_sign * (s.V(g) - s.V(src)), _sign * (s.V(d) - s.V(src))).I;
        Power = (s.V(d) - s.V(src)) * Current;
    }
}
