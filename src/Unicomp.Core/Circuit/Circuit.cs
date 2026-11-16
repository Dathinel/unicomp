using Unicomp.Core.Nets;

namespace Unicomp.Core.Circuit;

/// <summary>Pin de un componente instanciado: referencia (R1) y nombre del pin.</summary>
public readonly record struct PinRef(string Component, string Pin)
{
    public override string ToString() => $"{Component}.{Pin}";
}

/// <summary>Closed: estado de un interruptor o pulsador (lo alterna la UI con un clic). Notes: las del alumno sobre esta pieza. LegSpan: separación de patas en huecos (B9); null, la de la huella del catálogo. Position: cursor del potenciómetro 0..1 (C3); null, al medio. Signal: en una fuente, la forma de su primera salida (generador de señales); null, continua de Value. Stimulus: valor de la magnitud de un sensor (°C, lx, km/h…) en la unidad de su <c>electrical.sensor</c>; null, el valor por defecto del catálogo. Firmware: en un micro, la carpeta del sketch de Arduino que corre emulado (F1.7), o <c>codigo/…</c> si va dentro del montaje (F2.4); null, el micro queda inerte. Fqbn: la placa de Arduino con que se compila (F2.4); null, la que corresponde a la pieza del catálogo.</summary>
public sealed record ComponentInstance(string Reference, string DefinitionId, double? Value = null, bool Closed = false, string? Notes = null, int? LegSpan = null, double? Position = null, SignalSpec? Signal = null, double? Stimulus = null, string? Firmware = null, string? Fqbn = null);

/// <summary>Cable lógico pin a pin; en el 3D puede ser un puente por la protoboard.</summary>
public sealed record Wire(string Id, PinRef A, PinRef B, string? Color = null);

/// <summary>Fuente de verdad (D-001): componentes con sus pines, redes y cables lógicos.</summary>
public sealed class Circuit
{
    public string Name { get; set; } = "";
    public List<ComponentInstance> Components { get; init; } = [];
    public List<Wire> Wires { get; init; } = [];
    public int NextWireId { get; set; } = 1;

    /// <summary>Copia independiente: instancias y cables son inmutables, solo se copian las listas.</summary>
    public Circuit Copy() => new() { Name = Name, Components = [.. Components], Wires = [.. Wires], NextWireId = NextWireId };

    public ComponentInstance Component(string reference) =>
        Components.FirstOrDefault(c => c.Reference == reference) ?? throw new KeyNotFoundException($"No existe {reference}.");

    public string NewReference(string prefix)
    {
        var n = 1;
        while (Components.Any(c => c.Reference == prefix + n)) n++;
        return prefix + n;
    }

    public Wire Connect(PinRef a, PinRef b, string? color = null)
    {
        var wire = new Wire("w" + NextWireId++, a, b, color);
        Wires.Add(wire);
        return wire;
    }

    /// <summary>Quita el componente y sus cables.</summary>
    public void Remove(string reference)
    {
        Components.RemoveAll(c => c.Reference == reference);
        Wires.RemoveAll(w => w.A.Component == reference || w.B.Component == reference);
    }

    /// <summary>Redes por unión de cables; un pin sin cable no aparece.</summary>
    public IReadOnlyList<Net> Nets()
    {
        var uf = new UnionFind<PinRef>();
        foreach (var w in Wires) uf.Union(w.A, w.B);
        return uf.Groups().Select((g, i) => new Net(i + 1, g)).ToList();
    }

    public bool Connected(PinRef a, PinRef b) => Nets().Any(n => n.Pins.Contains(a) && n.Pins.Contains(b));
}
