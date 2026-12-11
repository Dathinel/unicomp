// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Sync;

namespace Unicomp.Core.Physics;

/// <summary>Lo que el reloj de la física avanza: un mundo de física a paso fijo (<see cref="PhysicsScene"/>).</summary>
public interface IPhysicsStepper
{
    /// <summary>Un paso de <paramref name="seconds"/> (siempre el mismo: el del reloj).</summary>
    void Advance(double seconds);

    /// <summary>Vuelve al estado de partida (al rearmar la simulación).</summary>
    void Restart();

    /// <summary>El circuito simulado con el que se acoplan los actuadores y sensores (§5.3); null sin circuito. Cambia al rearmarlo.</summary>
    void Couple(CircuitSimulation? circuit) { }

    /// <summary>El MNA va a dar un paso de <paramref name="dt"/> desde <paramref name="time"/> (s): lo que la física fechó dentro entra ahora.</summary>
    void BeforeCircuitStep(double time, double dt) { }
}

/// <summary>
/// El reloj de la física colgado del reloj virtual de la cosimulación (diseno-micros-fisica.md §5.5): el mundo hace sus pasos en el
/// orden «física (1 ms) → MNA (10 × 100 µs) → micros». Antes de cada paso del MNA, <see cref="BeforeWorldStep"/> da los pasos de
/// física que empiezan en ese instante o antes; así el MNA y los micros ven las posiciones del principio de su milisegundo, la
/// física va 1 ms por delante y nada depende del reloj de pared. Todo en ns enteros: sin deriva.
/// </summary>
public sealed class PhysicsClock(IPhysicsStepper stepper, ulong stepNs = PhysicsClock.DefaultStepNs)
{
    public const ulong DefaultStepNs = 1_000_000;

    public IPhysicsStepper Stepper { get; } = stepper;

    public ulong StepNs { get; } = stepNs > 0 ? stepNs : throw new ArgumentOutOfRangeException(nameof(stepNs));

    /// <summary>El instante virtual (ns) que lleva el MNA según el reloj.</summary>
    public ulong NowNs { get; private set; }

    /// <summary>Dónde empieza el próximo paso de física.</summary>
    public ulong NextNs { get; private set; }

    public long Steps { get; private set; }

    private CircuitSimulation? _coupled;
    private bool _isCoupled;

    /// <summary>
    /// El MNA de <paramref name="circuit"/> va a avanzar <paramref name="dtNs"/> desde <see cref="NowNs"/>: primero la física que toca.
    /// Si el circuito es otro (se rearmó), los actuadores y sensores se acoplan antes al nuevo.
    /// </summary>
    public void BeforeWorldStep(ulong dtNs, CircuitSimulation? circuit = null)
    {
        if (!_isCoupled || !ReferenceEquals(circuit, _coupled))
        {
            (_coupled, _isCoupled) = (circuit, true);
            Stepper.Couple(circuit);
        }
        while (NextNs <= NowNs)
        {
            Stepper.Advance(StepNs * 1e-9);
            NextNs += StepNs;
            Steps++;
        }
        Stepper.BeforeCircuitStep(NowNs * 1e-9, dtNs * 1e-9);
        NowNs += dtNs;
    }

    /// <summary>Se descuelga de la simulación: los dispositivos sueltan el circuito (el motor DC vuelve a girar solo, el Hall a su estímulo).</summary>
    public void Detach()
    {
        if (_isCoupled && _coupled is not null) Stepper.Couple(null);
        (_coupled, _isCoupled) = (null, false);
    }

    /// <summary>Al rearmar: el reloj y la física vuelven a 0.</summary>
    public void Restart()
    {
        NowNs = NextNs = 0;
        Steps = 0;
        (_coupled, _isCoupled) = (null, false);
        Stepper.Restart();
    }
}
