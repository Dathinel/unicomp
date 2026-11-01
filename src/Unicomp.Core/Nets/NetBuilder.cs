using Unicomp.Core.Circuit;

namespace Unicomp.Core.Nets;

/// <summary>Terminal físico: un pin de componente o un hueco de la protoboard.</summary>
public readonly record struct Terminal(PinRef? Pin, Hole? Hole)
{
    public static Terminal Of(PinRef pin) => new(pin, null);
    public static Terminal Of(Hole hole) => new(null, hole);
    public override string ToString() => Pin?.ToString() ?? Hole?.ToString() ?? "?";
}

/// <summary>Pines clavados en huecos + cables físicos (hueco-hueco, pin-hueco o pin-pin, como un Dupont en un header hembra) → redes.</summary>
public sealed class NetBuilder(Breadboard? board)
{
    private readonly UnionFind<string> _uf = new();
    private readonly Dictionary<string, PinRef> _pins = [];

    private string Key(Terminal t)
    {
        if (t.Pin is { } p) { _pins[p.ToString()] = p; return p.ToString(); }
        var h = t.Hole!.Value;
        if (board is null) throw new InvalidOperationException("No hay protoboard para el hueco " + h);
        return "net" + board.NetOf(h);
    }

    public void Plug(PinRef pin, Hole hole) => _uf.Union(Key(Terminal.Of(pin)), Key(Terminal.Of(hole)));

    public void Wire(Terminal a, Terminal b) => _uf.Union(Key(a), Key(b));

    public bool Connected(PinRef a, PinRef b) => _uf.Same(Key(Terminal.Of(a)), Key(Terminal.Of(b)));

    /// <summary>Pines que comparten red con el terminal (ninguno si el hueco está libre).</summary>
    public IEnumerable<PinRef> PinsOf(Terminal t)
    {
        var key = Key(t);
        return _pins.Values.Where(p => _uf.Same(key, p.ToString())).ToList();
    }

    /// <summary>Redes con al menos un pin; un pin aislado queda como red de uno.</summary>
    public IReadOnlyList<Net> Build() =>
        _uf.Groups()
           .Select(g => g.Where(_pins.ContainsKey).Select(k => _pins[k]).ToList())
           .Where(g => g.Count > 0)
           .Select((g, i) => new Net(i + 1, g))
           .ToList();
}
