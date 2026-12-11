// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;

namespace Unicomp.Core.Nets;

/// <summary>Terminal físico: un pin de componente o un hueco de la protoboard.</summary>
public readonly record struct Terminal(PinRef? Pin, Hole? Hole)
{
    public static Terminal Of(PinRef pin) => new(pin, null);
    public static Terminal Of(Hole hole) => new(null, hole);
    public override string ToString() => Pin?.ToString() ?? Hole?.ToString() ?? "?";
}

/// <summary>Pines clavados en huecos + cables físicos (hueco-hueco, pin-hueco o pin-pin, como un Dupont en un header hembra) → redes. Con <paramref name="identity"/>, un pin nombrado por un alias es el mismo que por su nombre.</summary>
public sealed class NetBuilder(BoardSet? board, PinIdentity? identity = null)
{
    private readonly UnionFind<string> _uf = new();
    private readonly Dictionary<string, PinRef> _pins = [];
    // Pines por raíz de red, montado una vez al primer PinsOf: antes cada consulta recorría todos los pines (1 ms con 30 cables, C1).
    private Dictionary<string, List<PinRef>>? _byRoot;

    private string Key(Terminal t)
    {
        if (t.Pin is { } named)
        {
            var p = identity?.Of(named) ?? named;
            var key = p.ToString();
            // Un pin nuevo aún no está unido a nada: va a su raíz en el índice sin tirarlo (tirarlo en cada consulta era cuadrático:
            // la tabla de conexiones de 1500 piezas tardaba más de 100 s, modo caos, semilla 102).
            if (_pins.TryAdd(key, p) && _byRoot is not null)
            {
                var root = _uf.Find(key);
                if (_byRoot.TryGetValue(root, out var list)) list.Add(p); else _byRoot[root] = [p];
            }
            return key;
        }
        var h = t.Hole!.Value;
        if (board is null) throw new InvalidOperationException("No hay protoboard para el hueco " + h);
        // Un hueco fuera de placa (montaje escrito a mano) no toca ninguna red: red propia, no un fallo.
        return board.IsValid(h) ? "net" + board.NetOf(h) : "bad" + h;
    }

    public void Plug(PinRef pin, Hole hole) { _uf.Union(Key(Terminal.Of(pin)), Key(Terminal.Of(hole))); _byRoot = null; }

    public void Wire(Terminal a, Terminal b) { _uf.Union(Key(a), Key(b)); _byRoot = null; }

    public bool Connected(PinRef a, PinRef b) => Connected(Terminal.Of(a), Terminal.Of(b));

    /// <summary>Pin o hueco: dos huecos de la misma tira lo están siempre.</summary>
    public bool Connected(Terminal a, Terminal b) => _uf.Same(Key(a), Key(b));

    /// <summary>Pines que comparten red con el terminal (ninguno si el hueco está libre).</summary>
    public IEnumerable<PinRef> PinsOf(Terminal t)
    {
        var key = Key(t);
        _byRoot ??= _pins.GroupBy(kv => _uf.Find(kv.Key)).ToDictionary(g => g.Key, g => g.Select(kv => kv.Value).ToList());
        return _byRoot.TryGetValue(_uf.Find(key), out var pins) ? pins : [];
    }

    /// <summary>Redes con al menos un pin; un pin aislado queda como red de uno.</summary>
    public IReadOnlyList<Net> Build() =>
        _uf.Groups()
           .Select(g => g.Where(_pins.ContainsKey).Select(k => _pins[k]).ToList())
           .Where(g => g.Count > 0)
           .Select((g, i) => new Net(i + 1, g))
           .ToList();
}
