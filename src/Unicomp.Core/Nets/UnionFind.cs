// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Nets;

internal sealed class UnionFind<T> where T : notnull
{
    private readonly Dictionary<T, T> _parent = [];
    private readonly List<T> _order = [];

    public T Find(T x)
    {
        if (!_parent.TryGetValue(x, out var p)) { _parent[x] = x; _order.Add(x); return x; }
        if (p.Equals(x)) return x;
        var root = Find(p);
        _parent[x] = root;
        return root;
    }

    public void Union(T a, T b)
    {
        var (ra, rb) = (Find(a), Find(b));
        if (!ra.Equals(rb)) _parent[rb] = ra;
    }

    public bool Same(T a, T b) => Find(a).Equals(Find(b));

    /// <summary>Grupos en orden de primera aparición.</summary>
    public List<List<T>> Groups()
    {
        var groups = new Dictionary<T, List<T>>();
        var result = new List<List<T>>();
        foreach (var x in _order)
        {
            var r = Find(x);
            if (!groups.TryGetValue(r, out var g)) { g = []; groups[r] = g; result.Add(g); }
            g.Add(x);
        }
        return result;
    }
}
