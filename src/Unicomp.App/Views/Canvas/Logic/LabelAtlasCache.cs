// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>Celdas por uso reciente. Las que ya se usan en este cuadro no se desalojan mientras se preparan sus vértices.</summary>
internal sealed class LabelAtlasCache(int capacity)
{
    private readonly Dictionary<string, int> _cells = new(StringComparer.Ordinal);
    private readonly string?[] _keys = new string?[capacity];
    private readonly long[] _used = new long[capacity];
    private readonly bool[] _pinned = new bool[capacity];
    private long _clock;

    public void BeginFrame() => Array.Clear(_pinned);

    public bool TryFind(string key, out int index) => _cells.TryGetValue(key, out index);

    public bool TryCell(string key, out int index, out bool rasterize)
    {
        rasterize = !_cells.TryGetValue(key, out index);
        if (rasterize)
        {
            index = -1;
            for (int i = 0; i < _keys.Length; i++)
                if (!_pinned[i] && (index < 0 || _used[i] < _used[index])) index = i;
            if (index < 0) return false;
            if (_keys[index] is { } old) _cells.Remove(old);
            _cells[key] = index;
            _keys[index] = key;
        }
        _used[index] = ++_clock;
        _pinned[index] = true;
        return true;
    }
}
