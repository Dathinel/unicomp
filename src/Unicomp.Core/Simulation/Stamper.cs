// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Simulation;

public enum IntegrationMethod { BackwardEuler, Trapezoidal }

/// <summary>Modo del análisis: transitorio normal, circuito apagado para medir resistencia, o punto de operación en continua (C abiertos, L en corto, fuentes encendidas).</summary>
public enum AnalysisMode { Transient, Resistance, OperatingPoint }

/// <summary>Acceso de los elementos a la matriz MNA, al vector de términos y a la estimación actual de incógnitas.</summary>
public sealed class Stamper
{
    internal double[] Matrix = [];
    internal double[] Rhs = [];
    internal double[] X = [];
    internal int Size;

    public double Dt { get; internal set; }
    public double Time { get; internal set; }
    public IntegrationMethod Method { get; internal set; }
    public AnalysisMode Mode { get; internal set; }

    /// <summary>En el óhmetro, las fuentes de tensión en corto (resistencia de pequeña señal hasta la masa de alterna) en vez de quitadas.</summary>
    public bool ShortSources { get; internal set; }

    /// <summary>Tensión del nodo en la estimación actual (0 es tierra).</summary>
    public double V(int node) => node == 0 ? 0 : X[node - 1];

    /// <summary>Valor de una incógnita cualquiera (tensión de nodo o corriente de rama).</summary>
    public double Unknown(int index) => X[index];

    // Con la LU dispersa: qué posiciones de la matriz se han sellado alguna vez (el patrón) y cuántas veces creció (cada LU rehace su orden al verlo cambiar).
    internal bool[]? Mask;
    internal List<int> Pattern = [];
    internal int PatternVersion;

    public void Add(int row, int col, double value)
    {
        if (row < 0 || col < 0) return;
        int i = row * Size + col;
        Matrix[i] += value;
        if (Mask is { } mask && !mask[i])
        {
            mask[i] = true;
            Pattern.Add(i);
            PatternVersion++;
        }
    }

    /// <summary>A cero antes de sellar: toda la matriz en densa, solo el patrón en dispersa.</summary>
    internal void ClearMatrix()
    {
        if (Mask is null)
        {
            Array.Clear(Matrix);
            return;
        }
        var m = Matrix;
        foreach (int i in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Pattern)) m[i] = 0;
    }

    public void AddRhs(int row, double value)
    {
        if (row >= 0) Rhs[row] += value;
    }

    public static int Index(int node) => node - 1;

    /// <summary>Conductancia g entre a y b.</summary>
    public void Conductance(int a, int b, double g)
    {
        int i = a - 1, j = b - 1;
        Add(i, i, g);
        Add(j, j, g);
        Add(i, j, -g);
        Add(j, i, -g);
    }

    /// <summary>Corriente que sale de a y entra en b = g·(V(p) − V(q)).</summary>
    public void Transconductance(int a, int b, int p, int q, double g)
    {
        int ia = a - 1, ib = b - 1, ip = p - 1, iq = q - 1;
        Add(ia, ip, g);
        Add(ia, iq, -g);
        Add(ib, ip, -g);
        Add(ib, iq, g);
    }

    /// <summary>Fuente de corriente i que sale de a y entra en b.</summary>
    public void CurrentFlow(int a, int b, double i)
    {
        AddRhs(a - 1, -i);
        AddRhs(b - 1, i);
    }

    /// <summary>Rama k con restricción de tensión V(a) − V(b) = e (el valor e va en <see cref="BranchRhs"/>).</summary>
    public void BranchVoltage(int k, int a, int b)
    {
        int ia = a - 1, ib = b - 1;
        Add(ia, k, 1);
        Add(ib, k, -1);
        Add(k, ia, 1);
        Add(k, ib, -1);
    }

    public void BranchRhs(int k, double e) => AddRhs(k, e);
}
