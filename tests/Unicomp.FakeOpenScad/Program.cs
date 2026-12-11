// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// openscad [--version] [-o salida] [-D nombre=valor]... archivo.scad
// La caja mide L (o largo) × W (o ancho) × H (o alto), 10 si no están; «fallar = true» imita un error de OpenSCAD.
if (args.Contains("--version"))
{
    Console.Error.WriteLine("OpenSCAD version 2021.01 (falso de Unicomp)");
    return 0;
}

string? output = null, input = null;
var defines = new List<(string Name, string Value)>();
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "-o" && i + 1 < args.Length) output = args[++i];
    else if (args[i] == "-D" && i + 1 < args.Length)
    {
        string d = args[++i];
        int eq = d.IndexOf('=', StringComparison.Ordinal);
        if (eq <= 0) { Console.Error.WriteLine($"ERROR: -D sin «=»: {d}"); return 1; }
        defines.Add((d[..eq].Trim(), d[(eq + 1)..].Trim()));
    }
    else if (!args[i].StartsWith('-')) input = args[i];
}

if (input is null || !File.Exists(input)) { Console.Error.WriteLine($"ERROR: Can't open input file '{input}'!"); return 1; }
if (output is null) { Console.Error.WriteLine("ERROR: falta -o"); return 1; }

var values = new Dictionary<string, string>(StringComparer.Ordinal);
foreach (Match m in Regex.Matches(File.ReadAllText(input), @"^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*([^;]+);", RegexOptions.Multiline))
    values.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim());
foreach (var (key, value) in defines) values[key] = value;

if (values.TryGetValue("fallar", out string? fail) && fail == "true")
{
    Console.Error.WriteLine("ERROR: Parser error in file \"" + input + "\", line 1: syntax error");
    return 1;
}

double Size(params string[] names)
{
    foreach (string n in names)
        if (values.TryGetValue(n, out string? v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0) return d;
    return 10;
}

double x = Size("L", "largo"), y = Size("W", "ancho"), z = Size("H", "alto");
string name = values.TryGetValue("pieza", out string? p) ? p.Trim('"') : "caja";
Console.Error.WriteLine($"ECHO: \"{name}\", {x.ToString(CultureInfo.InvariantCulture)}, {y.ToString(CultureInfo.InvariantCulture)}, {z.ToString(CultureInfo.InvariantCulture)}");
Console.Error.WriteLine("WARNING: OpenSCAD falso: se dibuja una caja.");

double[][] v =
[
    [0, 0, 0], [x, 0, 0], [x, y, 0], [0, y, 0], [0, 0, z], [x, 0, z], [x, y, z], [0, y, z],
];
int[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
var sb = new StringBuilder("solid " + name + "\n");
for (int k = 0; k < t.Length; k += 3)
{
    sb.Append("facet normal 0 0 0\nouter loop\n");
    for (int j = 0; j < 3; j++) sb.Append(CultureInfo.InvariantCulture, $"vertex {v[t[k + j]][0]} {v[t[k + j]][1]} {v[t[k + j]][2]}\n");
    sb.Append("endloop\nendfacet\n");
}
sb.Append("endsolid ").Append(name).Append('\n');
File.WriteAllText(output, sb.ToString());
return 0;
