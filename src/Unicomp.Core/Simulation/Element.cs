// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

/// <summary>Elemento del circuito: aporta sus sellos a la matriz MNA y guarda su propio estado entre pasos.</summary>
public abstract class Element
{
    public string Name { get; init; } = "";

    /// <summary>Nodos externos del elemento, en el orden que define cada tipo (0 es tierra).</summary>
    public int[] Nodes { get; }

    internal Simulator? Owner;
    internal int BranchStart;
    internal int InternalStart;

    protected Element(params int[] nodes) => Nodes = nodes;

    internal virtual int BranchCount => 0;
    internal virtual int InternalNodeCount => 0;
    internal virtual bool IsNonlinear => false;

    /// <summary>Verdadero mientras el elemento haya recortado su tensión de unión: la iteración no puede darse por convergida.</summary>
    internal virtual bool Limited => false;

    internal virtual void Bind(Simulator owner, int internalStart, int branchStart)
    {
        Owner = owner;
        InternalStart = internalStart;
        BranchStart = branchStart;
    }

    /// <summary>Sellos que dependen de la estructura o de la estimación de Newton (nunca escriben el vector de términos).</summary>
    internal abstract void StampMatrix(Stamper s);

    /// <summary>Sellos del vector de términos (fuentes y compañeros de C y L).</summary>
    internal virtual void StampRhs(Stamper s) { }

    /// <summary>Fin del paso aceptado: actualizar estado con la solución.</summary>
    internal virtual void Accept(Stamper s) { }

    /// <summary>Corriente de la rama (A): positiva cuando entra por el primer nodo y sale por el segundo.</summary>
    public double Current { get; protected set; }

    /// <summary>Corriente (A) que entra al elemento por cada uno de sus nodos, en el orden de <see cref="Nodes"/>; null donde el tipo no la sabe.</summary>
    internal virtual double?[] TerminalCurrents() => Nodes.Length == 2 ? [Current, -Current] : new double?[Nodes.Length];

    /// <summary>Las corrientes de terminal que un elemento apuntó al aceptar el paso, como las pide <see cref="TerminalCurrents"/>.</summary>
    protected static double?[] Known(double[] amps) => Array.ConvertAll(amps, a => (double?)a);

    /// <summary>Potencia consumida (W); negativa si el elemento la entrega.</summary>
    public double Power { get; protected set; }

    /// <summary>Marca la matriz como cambiada (interruptores, potenciómetro, fusible...).</summary>
    protected void Invalidate()
    {
        if (Owner is null) return;
        Owner.MatrixDirty = true;
        Owner.StateVersion++;
    }

    /// <summary>Exponencial con continuación lineal más allá de <paramref name="xMax"/> para que Newton no desborde. El umbral lo fija quien llama a partir de la corriente máxima (ver <see cref="Diode"/>): un tope absoluto en el exponente es injusto para un <c>Is</c> minúsculo, cuyo punto de trabajo puede estar más arriba.</summary>
    protected static double SafeExp(double x, double xMax = 40) => x > xMax ? Math.Exp(xMax) * (1 + x - xMax) : Math.Exp(x);

    /// <summary>Exponencial limitada y su derivada.</summary>
    protected static (double Value, double Slope) SafeExpWithSlope(double x, double xMax = 40)
    {
        if (x > xMax)
        {
            double anchor = Math.Exp(xMax);
            return (anchor * (1 + x - xMax), anchor);
        }
        double e = Math.Exp(x);
        return (e, e);
    }

    /// <summary>Sello de una corriente no lineal i (de a a b) linealizada en torno a las tensiones v de cada par: i ≈ i0 + Σ g·(V(p) − V(q) − v).</summary>
    protected static double StampLinearized(Stamper s, int a, int b, double i, ReadOnlySpan<(int P, int Q, double G, double V)> partials)
    {
        double ieq = i;
        foreach (var (p, q, g, v) in partials)
        {
            s.Transconductance(a, b, p, q, g);
            ieq -= g * v;
        }
        return ieq;
    }

    /// <summary>Limita el salto de tensión de una unión PN entre iteraciones de Newton (misma idea que pnjlim de SPICE).</summary>
    protected static double LimitJunction(double vnew, double vold, double vt, double vcrit)
    {
        if (vnew <= vcrit || Math.Abs(vnew - vold) <= 2 * vt) return vnew;
        if (vold <= 0) return vt * Math.Log(vnew / vt);
        double arg = 1 + (vnew - vold) / vt;
        return arg > 0 ? vold + vt * Math.Log(arg) : vcrit;
    }
}
