// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

/// <summary>Elemento compuesto de otros elementos cableados a nodos internos.</summary>
public abstract class Composite(params int[] nodes) : Element(nodes)
{
    private Element[] _parts = [];
    private int _branches;

    /// <summary>Crea las partes una vez conocidos los nodos internos (InternalStart, InternalStart+1, …).</summary>
    protected abstract Element[] CreateParts(int internalStart);

    /// <summary>Las partes creadas en Bind (vacío antes): las leen las pruebas y la instantánea de LEDs.</summary>
    public IReadOnlyList<Element> Parts => _parts;

    internal override int BranchCount => _branches;
    // Las partes no lineales (diodos del zener) marcan el conjunto: sin esto el circuito se resolvería como lineal.
    internal override bool IsNonlinear => _parts.Any(p => p.IsNonlinear);
    internal override bool Limited => _parts.Any(p => p.Limited);

    internal override void Bind(Simulator owner, int internalStart, int branchStart)
    {
        base.Bind(owner, internalStart, branchStart);
        _parts = CreateParts(internalStart);
        _branches = 0;
        foreach (var p in _parts)
        {
            p.Bind(owner, internalStart, branchStart + _branches);
            _branches += p.BranchCount;
        }
    }

    internal override void StampMatrix(Stamper s) { foreach (var p in _parts) p.StampMatrix(s); }
    internal override void StampRhs(Stamper s) { foreach (var p in _parts) p.StampRhs(s); }
    internal override void Accept(Stamper s) { foreach (var p in _parts) p.Accept(s); }

    /// <summary>Corrientes de terminal sumando las de las partes en cada nodo externo (las internas cierran entre sí). Un terminal
    /// que comparte nodo con otro o al que llega una parte que no sabe la suya queda null: no se puede saber por cuál entra.</summary>
    protected double?[] Gathered()
    {
        var amps = new double?[Nodes.Length];
        for (int k = 0; k < Nodes.Length; k++) amps[k] = Array.IndexOf(Nodes, Nodes[k]) == Array.LastIndexOf(Nodes, Nodes[k]) ? 0 : null;
        foreach (var part in _parts)
        {
            var terminals = part.TerminalCurrents();
            for (int i = 0; i < part.Nodes.Length; i++)
            {
                int k = Array.IndexOf(Nodes, part.Nodes[i]);
                if (k >= 0 && amps[k] is double a) amps[k] = terminals[i] is double t ? a + t : null;
            }
        }
        return amps;
    }
}

/// <summary>Conmutador: el común conecta con A en reposo y con B al cerrar.</summary>
public sealed class ChangeoverSwitch(int common, int a, int b, bool closed = false) : Composite(common, a, b)
{
    private bool _closed = closed;
    private Switch? _a, _b;

    public bool Closed
    {
        get => _closed;
        set
        {
            _closed = value;
            if (_a is not null) _a.Closed = !value;
            if (_b is not null) _b.Closed = value;
        }
    }

    protected override Element[] CreateParts(int internalStart)
    {
        _a = new Switch(Nodes[0], Nodes[1], !Closed);
        _b = new Switch(Nodes[0], Nodes[2], Closed);
        return [_a, _b];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = _a!.Current + _b!.Current;
        Power = _a.Power + _b.Power;
    }

    internal override double?[] TerminalCurrents() => [Current, -_a?.Current ?? 0, -_b?.Current ?? 0];
}

/// <summary>Relé: bobina R+L y contacto con histéresis; el NC opcional conmuta con la misma excitación.</summary>
public sealed class Relay(int coilA, int coilB, int contactA, int contactB, double coilOhms = 70, double coilHenries = 0.05, double pullInAmps = 0.04, bool normallyClosed = false, int contactNc = -1)
    : Composite(contactNc < 0 ? [coilA, coilB, contactA, contactB] : [coilA, coilB, contactA, contactB, contactNc])
{
    private Inductor? _coil;
    private Switch? _contact;
    private Switch? _contactNc;
    public bool Energized { get; private set; }
    public bool ContactClosed => _contact?.Closed ?? normallyClosed;

    internal override int InternalNodeCount => 1;

    protected override Element[] CreateParts(int internalStart)
    {
        _coil = new Inductor(internalStart, Nodes[1], coilHenries);
        _contact = new Switch(Nodes[2], Nodes[3], Energized != normallyClosed);
        if (contactNc >= 0)
        {
            _contactNc = new Switch(Nodes[2], Nodes[4], Energized == normallyClosed);
            return [new Resistor(Nodes[0], internalStart, coilOhms), _coil, _contact, _contactNc];
        }
        return [new Resistor(Nodes[0], internalStart, coilOhms), _coil, _contact];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = _coil!.Current;
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        double i = Math.Abs(Current);
        // Histéresis: suelta a la mitad de la corriente de atracción.
        bool energized = Energized ? i > pullInAmps / 2 : i >= pullInAmps;
        if (energized != Energized)
        {
            Energized = energized;
            _contact!.Closed = Energized != normallyClosed;
            if (_contactNc is not null) _contactNc.Closed = Energized == normallyClosed;
        }
    }

    internal override double?[] TerminalCurrents()
    {
        double no = _contact?.Current ?? 0, nc = _contactNc?.Current ?? 0;
        return Nodes.Length == 4 ? [Current, -Current, no, -no] : [Current, -Current, no + nc, -no, -nc];
    }
}

/// <summary>Zener completo: diodo directo A→K y rama inversa con fuente Vz−Vf; corriente terminal positiva K→A.</summary>
public sealed class Zener(int cathode, int anode, double volts) : Composite(cathode, anode)
{
    private Diode? _knee;
    private Diode? _forward;
    internal override int InternalNodeCount => 1;

    /// <summary>Corriente máxima en inversa del catálogo (potencia nominal / Vz); 0 = sin límite.</summary>
    public double MaxAmps { get; init; }
    public bool Overloaded => MaxAmps > 0 && Current > MaxAmps;

    protected override Element[] CreateParts(int internalStart)
    {
        _knee = new Diode(Nodes[0], internalStart);
        _forward = new Diode(Nodes[1], Nodes[0]);
        return [_knee, new VoltageSource(internalStart, Nodes[1], new Dc(Math.Max(volts - 0.7, 0))), _forward];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = _knee!.Current - _forward!.Current;
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }
}

/// <summary>Motor DC: R + L + fem (Ke·ω) con inercia J, rozamiento B y par de carga. En el punto de operación gira ya en su
/// régimen (ω = (Ke·I − carga)/B), no bloqueado: la fem es entonces Ke²/B en serie. Nodos: positivo, negativo.</summary>
public sealed class DcMotor(int positive, int negative, double ohms = 2, double henries = 1e-3, double ke = 0.01, double inertia = 1e-5, double friction = 1e-5)
    : Composite(positive, negative)
{
    private VoltageSource? _emf;
    private Dc _emfLevel = new(0);

    /// <summary>Velocidad angular (rad/s).</summary>
    public double Speed { get; private set; }
    /// <summary>La velocidad que impone la física (rad/s, §5.3): la fem sale de ella y el par (<see cref="Torque"/>) va al eje; null gira solo.</summary>
    public double? DrivenSpeed { get; set; }

    /// <summary>Par de carga (N·m), positivo frena.</summary>
    public double LoadTorque { get; set; }
    public double Torque => ke * Current;

    internal override int InternalNodeCount => 2;

    protected override Element[] CreateParts(int internalStart)
    {
        _emfLevel = new Dc(ke * Speed);
        _emf = new VoltageSource(internalStart + 1, Nodes[1], _emfLevel);
        return [new Resistor(Nodes[0], internalStart, ohms), new Inductor(internalStart, internalStart + 1, henries), _emf];
    }

    internal override void StampMatrix(Stamper s)
    {
        if (s.Mode == AnalysisMode.OperatingPoint && DrivenSpeed is null) _emfLevel.Level = -ke * LoadTorque / friction;
        base.StampMatrix(s);
        if (s.Mode == AnalysisMode.OperatingPoint && DrivenSpeed is null) s.Add(_emf!.Branch, _emf.Branch, -ke * ke / friction);
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = _emf!.Current;
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        if (DrivenSpeed is { } driven)
        {
            Speed = driven;
            _emfLevel.Level = ke * Speed;
            return;
        }
        if (s.Mode == AnalysisMode.OperatingPoint)
        {
            Speed = (Torque - LoadTorque) / friction;
            _emfLevel.Level = ke * Speed;
            return;
        }
        // shortcut: la mecánica va con Euler hacia atrás aunque el circuito use trapezoidal; cambiar si se ve rizado en ω.
        double dt = s.Dt;
        Speed = (Speed + dt / inertia * (Torque - LoadTorque)) / (1 + dt * friction / inertia);
        _emfLevel.Level = ke * Speed;
    }
}
