// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

public sealed class Resistor(int a, int b, double ohms) : Element(a, b)
{
    private double _ohms = ohms;
    public double Ohms { get => _ohms; set { _ohms = value; Invalidate(); } }
    /// <summary>Potencia nominal (W); 0 = sin límite.</summary>
    public double MaxWatts { get; init; }
    public bool Overloaded => MaxWatts > 0 && Power > MaxWatts;

    internal override void StampMatrix(Stamper s) => s.Conductance(Nodes[0], Nodes[1], 1 / Math.Max(_ohms, 1e-9));

    internal override void Accept(Stamper s)
    {
        double v = s.V(Nodes[0]) - s.V(Nodes[1]);
        Current = v / Math.Max(_ohms, 1e-9);
        Power = v * Current;
    }
}

/// <summary>Condensador por compañero de Norton (Euler hacia atrás o trapezoidal).</summary>
public sealed class Capacitor(int a, int b, double farads) : Element(a, b)
{
    private double _vPrev, _iPrev, _g;
    public double Farads { get; } = farads;

    private double Geq(Stamper s) => s.Method == IntegrationMethod.Trapezoidal ? 2 * Farads / s.Dt : Farads / s.Dt;

    internal override void StampMatrix(Stamper s)
    {
        _g = s.Mode == AnalysisMode.Transient ? Geq(s) : 0;
        s.Conductance(Nodes[0], Nodes[1], _g);
    }

    internal override void StampRhs(Stamper s)
    {
        if (s.Mode != AnalysisMode.Transient) return;
        double ieq = s.Method == IntegrationMethod.Trapezoidal ? -_g * _vPrev - _iPrev : -_g * _vPrev;
        s.CurrentFlow(Nodes[0], Nodes[1], ieq);
    }

    internal override void Accept(Stamper s)
    {
        double v = s.V(Nodes[0]) - s.V(Nodes[1]);
        // Punto de operación: queda cargado a su tensión de continua y sin corriente.
        if (s.Mode != AnalysisMode.Transient) { (_vPrev, _iPrev, Current, Power) = (v, 0, 0, 0); return; }
        double ieq = s.Method == IntegrationMethod.Trapezoidal ? -_g * _vPrev - _iPrev : -_g * _vPrev;
        Current = _g * v + ieq;
        Power = v * Current;
        _vPrev = v;
        _iPrev = Current;
    }
}

/// <summary>Bobina por compañero de Norton; en modo resistencia es un corto.</summary>
public sealed class Inductor(int a, int b, double henries) : Element(a, b)
{
    private double _vPrev, _iPrev, _g, _ieq;
    public double Henries { get; } = henries;

    internal override void StampMatrix(Stamper s)
    {
        _g = s.Mode != AnalysisMode.Transient ? 1e6
            : s.Method == IntegrationMethod.Trapezoidal ? s.Dt / (2 * Henries) : s.Dt / Henries;
        s.Conductance(Nodes[0], Nodes[1], _g);
    }

    internal override void StampRhs(Stamper s)
    {
        if (s.Mode != AnalysisMode.Transient) { _ieq = 0; return; }
        _ieq = s.Method == IntegrationMethod.Trapezoidal ? _iPrev + _g * _vPrev : _iPrev;
        s.CurrentFlow(Nodes[0], Nodes[1], _ieq);
    }

    internal override void Accept(Stamper s)
    {
        double v = s.V(Nodes[0]) - s.V(Nodes[1]);
        Current = _g * v + _ieq;
        Power = v * Current;
        // Punto de operación: lleva su corriente de continua y ninguna tensión.
        _vPrev = s.Mode == AnalysisMode.Transient ? v : 0;
        _iPrev = Current;
    }
}

/// <summary>Interruptor: 1 mΩ cerrado, 1 GΩ abierto.</summary>
public sealed class Switch(int a, int b, bool closed = false) : Element(a, b)
{
    internal const double ClosedConductance = 1e3, OpenConductance = 1e-9;
    private bool _closed = closed;
    public bool Closed { get => _closed; set { if (_closed != value) { _closed = value; Invalidate(); } } }

    internal override void StampMatrix(Stamper s) => s.Conductance(Nodes[0], Nodes[1], _closed ? ClosedConductance : OpenConductance);

    internal override void Accept(Stamper s)
    {
        double v = s.V(Nodes[0]) - s.V(Nodes[1]);
        Current = v * (_closed ? ClosedConductance : OpenConductance);
        Power = v * Current;
    }
}

/// <summary>Potenciómetro: dos resistencias A–Wiper y Wiper–B según Position (0 = cursor en A).</summary>
public sealed class Potentiometer(int a, int wiper, int b, double ohms, double position = 0.5) : Element(a, wiper, b)
{
    private double _position = Math.Clamp(position, 0, 1);
    public double Ohms { get; } = ohms;
    public double Position { get => _position; set { _position = Math.Clamp(value, 0, 1); Invalidate(); } }
    private double R1 => Math.Max(Ohms * _position, 1e-3);
    private double R2 => Math.Max(Ohms * (1 - _position), 1e-3);

    internal override void StampMatrix(Stamper s)
    {
        s.Conductance(Nodes[0], Nodes[1], 1 / R1);
        s.Conductance(Nodes[1], Nodes[2], 1 / R2);
    }

    internal override void Accept(Stamper s)
    {
        double v1 = s.V(Nodes[0]) - s.V(Nodes[1]), v2 = s.V(Nodes[1]) - s.V(Nodes[2]);
        Current = v1 / R1;
        Power = v1 * v1 / R1 + v2 * v2 / R2;
        _toB = v2 / R2;
    }

    private double _toB;

    internal override double?[] TerminalCurrents() => [Current, _toB - Current, -_toB];
}

/// <summary>Fusible: resistencia pequeña que se abre al superar su corriente nominal.</summary>
public sealed class Fuse(int a, int b, double ratedAmps, double ohms = 0.01) : Element(a, b)
{
    public double RatedAmps { get; } = ratedAmps;
    public bool Blown { get; private set; }
    private double G => Blown ? Switch.OpenConductance : 1 / ohms;

    internal override void StampMatrix(Stamper s) => s.Conductance(Nodes[0], Nodes[1], G);

    internal override void Accept(Stamper s)
    {
        double v = s.V(Nodes[0]) - s.V(Nodes[1]);
        Current = v * G;
        Power = v * Current;
        if (!Blown && Math.Abs(Current) > RatedAmps) { Blown = true; Invalidate(); }
    }

    public void Replace()
    {
        Blown = false;
        Invalidate();
    }
}
