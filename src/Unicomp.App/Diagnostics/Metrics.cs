// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Unicomp.App.Diagnostics;

/// <summary>Marcas del arranque (D5): cuándo llegó cada hito desde el inicio del proceso. Versión recortada de Rodaje.App/Diagnostics/Metrics.cs — Unicomp solo necesita los hitos.</summary>
internal sealed class Metrics
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, double> _milestonesMs = [];
    private readonly List<string> _notes = [];

    /// <summary>Cuándo arrancó el proceso según Windows; las marcas se miden desde ahí.</summary>
    public DateTime ProcessStartUtc { get; } = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    /// <summary>Anota una marca de arranque (solo la primera vez con cada nombre).</summary>
    public void Milestone(string name)
    {
        double ms = (DateTime.UtcNow - ProcessStartUtc).TotalMilliseconds;
        lock (_lock)
        {
            _milestonesMs.TryAdd(name, ms);
        }
    }

    public void Note(string text)
    {
        lock (_lock)
        {
            _notes.Add(text);
        }
    }

    /// <summary>Una línea «arranque.&lt;nombre&gt;_ms: N» por marca, en orden de tiempo, más las notas.</summary>
    public string Report()
    {
        var sb = new StringBuilder();
        CultureInfo c = CultureInfo.InvariantCulture;
        lock (_lock)
        {
            foreach ((string name, double ms) in _milestonesMs.OrderBy(m => m.Value))
            {
                sb.AppendLine(c, $"arranque.{name}_ms: {ms:0}");
            }

            foreach (string note in _notes)
            {
                sb.AppendLine(c, $"nota: {note}");
            }
        }

        return sb.ToString();
    }
}
