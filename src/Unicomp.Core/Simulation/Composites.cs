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
}

/// <summary>Relé: bobina R+L entre CoilA y CoilB; contacto entre ContactA y ContactB que cierra al llegar a la corriente de atracción.</summary>
public sealed class Relay(int coilA, int coilB, int contactA, int contactB, double coilOhms = 70, double coilHenries = 0.05, double pullInAmps = 0.04, bool normallyClosed = false)
    : Composite(coilA, coilB, contactA, contactB)
{
    private Inductor? _coil;
    private Switch? _contact;
    public bool Energized { get; private set; }
    public bool ContactClosed => _contact?.Closed ?? normallyClosed;

    internal override int InternalNodeCount => 1;

    protected override Element[] CreateParts(int internalStart)
    {
        _coil = new Inductor(internalStart, Nodes[1], coilHenries);
        _contact = new Switch(Nodes[2], Nodes[3], Energized != normallyClosed);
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
        }
    }
}

/// <summary>Rama inversa del zener: diodo en serie con una fuente Vz−Vf entre cátodo y ánodo. Conduce cuando K−A supera Vz (M9); el paso directo lo da el diodo normal que acompaña.</summary>
public sealed class Zener(int cathode, int anode, double volts) : Composite(cathode, anode)
{
    private Diode? _knee;
    internal override int InternalNodeCount => 1;

    /// <summary>Corriente máxima en inversa del catálogo (potencia nominal / Vz); 0 = sin límite.</summary>
    public double MaxAmps { get; init; }
    public bool Overloaded => MaxAmps > 0 && Current > MaxAmps;

    protected override Element[] CreateParts(int internalStart)
    {
        _knee = new Diode(Nodes[0], internalStart);
        return [_knee, new VoltageSource(internalStart, Nodes[1], new Dc(Math.Max(volts - 0.7, 0)))];
    }

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = _knee!.Current;
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
    }
}

/// <summary>Motor DC: R + L + fem (Ke·ω) con inercia J, rozamiento B y par de carga. Nodos: positivo, negativo.</summary>
public sealed class DcMotor(int positive, int negative, double ohms = 2, double henries = 1e-3, double ke = 0.01, double inertia = 1e-5, double friction = 1e-5)
    : Composite(positive, negative)
{
    private VoltageSource? _emf;
    private Dc _emfLevel = new(0);

    /// <summary>Velocidad angular (rad/s).</summary>
    public double Speed { get; private set; }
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

    internal override void Accept(Stamper s)
    {
        base.Accept(s);
        Current = _emf!.Current;
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        // shortcut: la mecánica va con Euler hacia atrás aunque el circuito use trapezoidal; cambiar si se ve rizado en ω.
        double dt = s.Dt;
        Speed = (Speed + dt / inertia * (Torque - LoadTorque)) / (1 + dt * friction / inertia);
        _emfLevel.Level = ke * Speed;
    }
}
