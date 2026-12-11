// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

/// <summary>Fuente de tensión entre Positive y Negative; su corriente es una incógnita de rama.</summary>
public class VoltageSource(int positive, int negative, Waveform waveform) : Element(positive, negative)
{
    public Waveform Waveform { get; set; } = waveform;
    internal override int BranchCount => 1;
    internal int Branch => BranchStart;

    /// <summary>Con el circuito apagado la fuente se quita (rama abierta); el amperímetro sigue en corto.</summary>
    protected virtual bool OpensWhenOff => true;

    internal override void StampMatrix(Stamper s)
    {
        if (s.Mode == AnalysisMode.Resistance && OpensWhenOff && !s.ShortSources) s.Add(Branch, Branch, 1);
        else s.BranchVoltage(Branch, Nodes[0], Nodes[1]);
    }

    internal override void StampRhs(Stamper s)
    {
        if (s.Mode != AnalysisMode.Resistance) s.BranchRhs(Branch, Waveform.Value(s.Time));
    }

    internal override void Accept(Stamper s)
    {
        Current = s.Unknown(Branch);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }
}

/// <summary>Amperímetro: fuente de 0 V en serie; lee la corriente de A a B.</summary>
public sealed class Ammeter(int a, int b) : VoltageSource(a, b, new Dc(0))
{
    protected override bool OpensWhenOff => false;
}

/// <summary>Fuente de corriente que sale de From y entra en To.</summary>
public sealed class CurrentSource(int from, int to, Waveform waveform) : Element(from, to)
{
    public Waveform Waveform { get; set; } = waveform;

    internal override void StampMatrix(Stamper s) { }

    internal override void StampRhs(Stamper s)
    {
        if (s.Mode != AnalysisMode.Resistance) s.CurrentFlow(Nodes[0], Nodes[1], Waveform.Value(s.Time));
    }

    internal override void Accept(Stamper s)
    {
        Current = Waveform.Value(s.Time);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }
}

/// <summary>Fuente de tensión controlada por tensión: V(a,b) = Gain·V(p,q).</summary>
public sealed class Vcvs(int a, int b, int p, int q, double gain) : Element(a, b, p, q)
{
    public double Gain { get; set; } = gain;
    internal override int BranchCount => 1;

    internal override void StampMatrix(Stamper s)
    {
        s.BranchVoltage(BranchStart, Nodes[0], Nodes[1]);
        s.Add(BranchStart, Stamper.Index(Nodes[2]), -Gain);
        s.Add(BranchStart, Stamper.Index(Nodes[3]), Gain);
    }

    internal override void Accept(Stamper s)
    {
        Current = s.Unknown(BranchStart);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }

    internal override double?[] TerminalCurrents() => [Current, -Current, 0, 0];
}

/// <summary>Fuente de corriente controlada por tensión: I(a→b) = Gm·V(p,q).</summary>
public sealed class Vccs(int a, int b, int p, int q, double transconductance) : Element(a, b, p, q)
{
    public double Transconductance { get; set; } = transconductance;

    internal override void StampMatrix(Stamper s) => s.Transconductance(Nodes[0], Nodes[1], Nodes[2], Nodes[3], Transconductance);

    internal override void Accept(Stamper s)
    {
        Current = Transconductance * (s.V(Nodes[2]) - s.V(Nodes[3]));
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }

    internal override double?[] TerminalCurrents() => [Current, -Current, 0, 0];
}

/// <summary>Fuente de corriente controlada por la corriente de una fuente de tensión (o amperímetro): I(a→b) = Gain·I(control).</summary>
public sealed class Cccs(int a, int b, VoltageSource control, double gain) : Element(a, b)
{
    public double Gain { get; set; } = gain;

    internal override void StampMatrix(Stamper s)
    {
        s.Add(Stamper.Index(Nodes[0]), control.Branch, Gain);
        s.Add(Stamper.Index(Nodes[1]), control.Branch, -Gain);
    }

    internal override void Accept(Stamper s)
    {
        Current = Gain * s.Unknown(control.Branch);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }
}

/// <summary>Fuente de tensión controlada por corriente: V(a,b) = Transresistance·I(control).</summary>
public sealed class Ccvs(int a, int b, VoltageSource control, double transresistance) : Element(a, b)
{
    public double Transresistance { get; set; } = transresistance;
    internal override int BranchCount => 1;

    internal override void StampMatrix(Stamper s)
    {
        s.BranchVoltage(BranchStart, Nodes[0], Nodes[1]);
        s.Add(BranchStart, control.Branch, -Transresistance);
    }

    internal override void Accept(Stamper s)
    {
        Current = s.Unknown(BranchStart);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }
}
