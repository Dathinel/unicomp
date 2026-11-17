namespace Unicomp.Core.Physics;

/// <summary>Lo que el reloj de la física avanza: un mundo de física a paso fijo (<see cref="PhysicsScene"/>).</summary>
public interface IPhysicsStepper
{
    /// <summary>Un paso de <paramref name="seconds"/> (siempre el mismo: el del reloj).</summary>
    void Advance(double seconds);

    /// <summary>Vuelve al estado de partida (al rearmar la simulación).</summary>
    void Restart();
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

    /// <summary>El MNA va a avanzar <paramref name="dtNs"/> desde <see cref="NowNs"/>: primero la física que toca.</summary>
    public void BeforeWorldStep(ulong dtNs)
    {
        while (NextNs <= NowNs)
        {
            Stepper.Advance(StepNs * 1e-9);
            NextNs += StepNs;
            Steps++;
        }
        NowNs += dtNs;
    }

    /// <summary>Al rearmar: el reloj y la física vuelven a 0.</summary>
    public void Restart()
    {
        NowNs = NextNs = 0;
        Steps = 0;
        Stepper.Restart();
    }
}
