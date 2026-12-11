// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Las tramas CSV que un firmware imprime por serie tras su línea de encabezado (la estación: <c>t_ms,T_C,…,f_Hz</c> y una línea
/// por segundo), y las líneas de comentario (<c># …</c>). Lo usan la prueba con el firmware real y la autoprueba (F1.8); el
/// trazador de F2 leerá lo mismo.
/// </summary>
public sealed class SerialFrames
{
    private SerialFrames(IReadOnlyList<string> fields, IReadOnlyList<IReadOnlyDictionary<string, double>> frames, IReadOnlyList<string> comments)
    {
        Fields = fields;
        Frames = frames;
        Comments = comments;
    }

    /// <summary>Los nombres de las columnas (el último encabezado visto; vacío si no hubo).</summary>
    public IReadOnlyList<string> Fields { get; }

    /// <summary>Cada trama completa tras el encabezado, por nombre de columna (NaN si el firmware imprimió <c>nan</c>).</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, double>> Frames { get; }

    /// <summary>Las líneas que empiezan por <c>#</c>, sin él.</summary>
    public IReadOnlyList<string> Comments { get; }

    /// <summary>Lee el texto del monitor; una línea a medias al final no cuenta.</summary>
    public static SerialFrames Parse(string text, string firstField = "t_ms")
    {
        ArgumentNullException.ThrowIfNull(text);
        var fields = new List<string>();
        var frames = new List<IReadOnlyDictionary<string, double>>();
        var comments = new List<string>();
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length - 1; i++)
        {
            string line = lines[i].TrimEnd('\r').Trim();
            if (line.StartsWith('#'))
            {
                comments.Add(line[1..].Trim());
                continue;
            }

            string[] cells = line.Split(',');
            if (cells[0] == firstField)
            {
                fields = [.. cells.Select(c => c.Trim())];
                continue;
            }

            if (fields.Count == 0 || cells.Length != fields.Count) continue;
            var frame = new Dictionary<string, double>(StringComparer.Ordinal);
            bool ok = true;
            for (int c = 0; c < cells.Length && ok; c++)
            {
                string cell = cells[c].Trim();
                if (string.Equals(cell, "nan", StringComparison.OrdinalIgnoreCase) || string.Equals(cell, "-nan", StringComparison.OrdinalIgnoreCase)) frame[fields[c]] = double.NaN;
                else if (double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) frame[fields[c]] = v;
                else ok = false;
            }

            if (ok) frames.Add(frame);
        }

        return new SerialFrames(fields, frames, comments);
    }
}
