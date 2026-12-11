// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Text;
using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Mechanics;

/// <summary>
/// Wavefront OBJ (diseno-cad.md §7, C8.4). Leer: un objeto por cada <c>o</c> (o <c>g</c>, si no hay <c>o</c>), con caras de cualquier número
/// de lados (abanico), índices negativos y <c>v/vt/vn</c>; en mm, como venga. Escribir: el montaje con y arriba en mm, un objeto por pieza
/// con su material en un .mtl al lado (color difuso), como lo abren Blender, MeshLab o Windows.
/// </summary>
public static class ObjFile
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static List<(string Name, PartMesh Mesh)> Read(string text, string fallbackName)
    {
        ArgumentNullException.ThrowIfNull(text);
        var vertices = new List<float>();
        var objects = new List<(string Name, List<float> Soup)>();
        List<float>? current = null;
        bool sawObject = false;
        int line = 0;
        foreach (string raw in text.Split('\n'))
        {
            line++;
            string l = raw.Trim();
            int hash = l.IndexOf('#', StringComparison.Ordinal);
            if (hash >= 0) l = l[..hash].Trim();
            if (l.Length == 0) continue;
            var parts = l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            switch (parts[0])
            {
                case "v":
                    if (parts.Length < 4) throw new InvalidDataException($"Línea {line}: un vértice necesita x, y y z.");
                    for (int i = 1; i <= 3; i++) vertices.Add(Number(parts[i], line));
                    break;
                case "o":
                case "g" when !sawObject:
                    sawObject |= parts[0] == "o";
                    string name = parts.Length > 1 ? string.Join(' ', parts.Skip(1)) : fallbackName;
                    // Un «g» o un «o» repetido sigue en el objeto que ya tiene ese nombre.
                    int at = objects.FindIndex(o => o.Name == name);
                    if (at < 0) objects.Add((name, current = []));
                    else current = objects[at].Soup;
                    break;
                case "f":
                    if (parts.Length < 4) throw new InvalidDataException($"Línea {line}: una cara necesita al menos tres vértices.");
                    if (current is null) objects.Add((fallbackName, current = []));
                    int count = vertices.Count / 3;
                    var idx = parts.Skip(1).Select(p => Index(p, count, line)).ToArray();
                    for (int k = 1; k + 1 < idx.Length; k++)
                        foreach (int v in (int[])[idx[0], idx[k], idx[k + 1]])
                            current.AddRange([vertices[3 * v], vertices[3 * v + 1], vertices[3 * v + 2]]);
                    break;
            }
        }
        var result = objects.Where(o => o.Soup.Count > 0).Select(o => (o.Name, PartMesh.FromSoup(o.Soup.ToArray()))).ToList();
        if (result.Count == 0) throw new InvalidDataException("El OBJ no tiene caras.");
        return result;
    }

    private static float Number(string text, int line) =>
        float.TryParse(text, NumberStyles.Float, Inv, out float v) && float.IsFinite(v) ? v : throw new InvalidDataException($"Línea {line}: «{text}» no es un número.");

    private static int Index(string token, int count, int line)
    {
        string first = token.Split('/')[0];
        if (!int.TryParse(first, NumberStyles.AllowLeadingSign, Inv, out int i) || i == 0) throw new InvalidDataException($"Línea {line}: «{token}» no es un vértice.");
        int at = i > 0 ? i - 1 : count + i;
        if (at < 0 || at >= count) throw new InvalidDataException($"Línea {line}: el vértice {i} no existe (hay {count}).");
        return at;
    }

    /// <summary>Una pieza para escribir: su nombre, su malla del visor (metros), dónde está (mundo de la escena) y su color.</summary>
    public sealed record Item(string Name, TriangleMesh Mesh, Matrix4x4 World);

    /// <summary>Escribe <paramref name="objPath"/> y su .mtl al lado; devuelve cuántos triángulos salieron.</summary>
    public static int Write(string objPath, IReadOnlyList<Item> items, string title = "Unicomp")
    {
        ArgumentNullException.ThrowIfNull(objPath);
        ArgumentNullException.ThrowIfNull(items);
        string mtlPath = Path.ChangeExtension(objPath, ".mtl");
        var obj = new StringBuilder();
        var mtl = new StringBuilder();
        var materials = new Dictionary<Vector4, string>();
        obj.Append("# ").Append(title).Append(" — exportado por Unicomp (mm, y arriba)\n");
        obj.Append("mtllib ").Append(Path.GetFileName(mtlPath)).Append('\n');
        int baseIndex = 1, triangles = 0;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            string name = Safe(item.Name);
            for (int k = 2; !names.Add(name); k++) name = $"{Safe(item.Name)}_{k.ToString(Inv)}";
            var color = item.Mesh.Colors.Count > 0 ? item.Mesh.Colors[0] : Vector4.One;
            if (!materials.TryGetValue(color, out string? mat))
            {
                materials[color] = mat = "m" + materials.Count.ToString(Inv);
                mtl.Append(Inv, $"newmtl {mat}\nKd {color.X:0.####} {color.Y:0.####} {color.Z:0.####}\nKa 0 0 0\nKs 0.1 0.1 0.1\nNs 20\nd 1\nillum 2\n\n");
            }
            obj.Append("o ").Append(name).Append("\nusemtl ").Append(mat).Append('\n');
            var normal = Matrix4x4.Invert(item.World, out var inv) ? Matrix4x4.Transpose(inv) : Matrix4x4.Identity;
            foreach (var p in item.Mesh.Positions)
            {
                var w = Vec3.Transform(p, item.World) * 1000f;
                obj.Append(Inv, $"v {w.X:0.####} {w.Y:0.####} {w.Z:0.####}\n");
            }
            // Una normal por vértice o ninguna: con otra cuenta, «f a//a» apuntaría a normales que no están.
            bool withNormals = item.Mesh.Normals.Count == item.Mesh.Positions.Count;
            if (withNormals)
                foreach (var n in item.Mesh.Normals)
                {
                    var t = Vec3.TransformNormal(n, normal);
                    var w = t.LengthSquared() > 1e-20f ? Vec3.Normalize(t) : Vec3.Zero;
                    obj.Append(Inv, $"vn {w.X:0.####} {w.Y:0.####} {w.Z:0.####}\n");
                }
            for (int i = 0; i + 2 < item.Mesh.Indices.Count; i += 3)
            {
                long a = baseIndex + item.Mesh.Indices[i], b = baseIndex + item.Mesh.Indices[i + 1], c = baseIndex + item.Mesh.Indices[i + 2];
                if (withNormals) obj.Append(Inv, $"f {a}//{a} {b}//{b} {c}//{c}\n");
                else obj.Append(Inv, $"f {a} {b} {c}\n");
                triangles++;
            }
            baseIndex += item.Mesh.Positions.Count;
        }
        File.WriteAllText(objPath, obj.ToString(), new UTF8Encoding(false));
        File.WriteAllText(mtlPath, mtl.ToString(), new UTF8Encoding(false));
        return triangles;
    }

    // Los nombres de OBJ no llevan espacios en muchos lectores.
    private static string Safe(string name) => name.Trim().Length == 0 ? "pieza" : string.Join('_', name.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
