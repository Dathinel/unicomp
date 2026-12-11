// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>
/// El cuerpo importado de un STEP (diseno-cad.md §7.1, C8.1): una operación sin historial cuya forma es un archivo del .unicomp
/// (<c>file</c>, con su SHA-256 en <c>sha</c> para la huella). Sus caras se llaman <c>imported:face:&lt;n&gt;</c> por su orden en el archivo,
/// que no cambia, así que lo que se le añade detrás (agujeros, cortes, relaciones) las sigue; <c>faceColors</c> guarda los colores de cara
/// del STEP (<see cref="FaceColorMap"/>).
/// </summary>
public sealed partial class PartRegenerator
{
    private static FeatureResult BuildImported(BuildContext c)
    {
        string file = c.F.Param("file") ?? throw new FeatureException("El cuerpo importado no dice de qué archivo sale.");
        if (c.Files is null || !c.Files.TryGetValue(file, out var data))
            throw new FeatureException($"Falta {file} en el montaje: vuelva a importar el STEP.");
        var shape = c.K.LoadBrep(data);
        int faces = c.K.Count(shape, SubshapeKind.Face);
        if (faces == 0)
        {
            shape.Dispose();
            throw new FeatureException("El cuerpo importado no tiene caras.");
        }
        var names = Enumerable.Range(1, faces).Select(i => new TopoName(c.F.Id, "face", i.ToString(CultureInfo.InvariantCulture))).ToArray();
        var tool = new NamedShape(shape, names);
        if (c.K.Count(shape, SubshapeKind.Solid) == 0) c.Notes.Add("El STEP trae superficies sin cerrar: se ve y se exporta, pero no tiene volumen ni admite booleanas.");
        var op = OpOf(c, "add");
        return c.Done(c.Body is null ? tool : Apply(c, op, tool), tool, op);
    }

    /// <summary>
    /// El color de cada cara del cuerpo (desde 1; −1 sin color propio): las que salen de un cuerpo importado con color en el STEP lo
    /// conservan aunque detrás se corte o se redondee la pieza.
    /// </summary>
    public static int[] FaceColors(PartDefinition part, NamedShape body)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(body);
        var maps = part.Features.Where(f => f.Kind == FeatureKinds.Imported && f.Param("faceColors") is { Length: > 0 })
            .ToDictionary(f => f.Id, f => FaceColorMap.Decode(f.Param("faceColors")!), StringComparer.Ordinal);
        var colors = new int[body.Names.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            var n = body.Names[i];
            colors[i] = n.Role == "face" && maps.TryGetValue(n.Feature, out var map) && int.TryParse(n.Entity, NumberStyles.None, CultureInfo.InvariantCulture, out int face)
                && map.TryGetValue(face, out int color) ? color : -1;
        }
        return colors;
    }
}

/// <summary>
/// Colores por cara en texto corto, agrupados por color y con rangos: <c>#202020:1-5,9;#C8C8C8:6-8</c> (caras desde 1). Un STEP de
/// fabricante puede traer cientos de caras con color; así cabe en una línea de montaje.json.
/// </summary>
public static class FaceColorMap
{
    public static string Encode(IReadOnlyList<int> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var sb = new StringBuilder();
        foreach (var group in Enumerable.Range(1, colors.Count).Where(i => colors[i - 1] >= 0).GroupBy(i => colors[i - 1]).OrderBy(g => g.Key))
        {
            if (sb.Length > 0) sb.Append(';');
            sb.Append(Hex(group.Key)).Append(':');
            var list = group.ToList();
            for (int k = 0; k < list.Count;)
            {
                int start = list[k], end = start;
                while (k + 1 < list.Count && list[k + 1] == end + 1) end = list[++k];
                k++;
                if (sb[^1] != ':') sb.Append(',');
                sb.Append(start.ToString(CultureInfo.InvariantCulture));
                if (end > start) sb.Append('-').Append(end.ToString(CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    /// <summary>Cara → color; lo que no se entiende se ignora (un archivo editado a mano no rompe la pieza).</summary>
    public static Dictionary<int, int> Decode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var map = new Dictionary<int, int>();
        foreach (string group in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = group.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0 || ParseHex(group[..colon]) is not { } color) continue;
            foreach (string range in group[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var ends = range.Split('-');
                if (!int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out int a)) continue;
                int b = ends.Length > 1 && int.TryParse(ends[1], NumberStyles.None, CultureInfo.InvariantCulture, out int e) ? e : a;
                for (int i = a; i <= Math.Min(b, a + 1_000_000); i++) map[i] = color;
            }
        }
        return map;
    }

    /// <summary>«#RRGGBB».</summary>
    public static string Hex(int color) => "#" + color.ToString("X6", CultureInfo.InvariantCulture);

    /// <summary>«#RRGGBB» (o sin #) a 0xRRGGBB; null si no es un color.</summary>
    public static int? ParseHex(string? text)
    {
        string t = (text ?? "").Trim().TrimStart('#');
        return t.Length == 6 && int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? v : null;
    }
}
