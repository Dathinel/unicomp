// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Mechanics;

/// <summary>Lo que trajo un archivo: cada objeto con su malla, y si se reparó con Manifold.</summary>
public sealed record ImportedObject(string Name, PartMesh Mesh, bool Repaired);

/// <summary>
/// Importar STL y 3MF (de OpenSCAD, Blender o cualquier CAD) a piezas <see cref="PartKind.Imported"/> dentro del .unicomp
/// (diseno-mecanica.md §2.2 y ronda M2.1): la malla se funde, se comprueba que sea estanca y, si no lo es, se repara con Manifold.
/// </summary>
public static class MechanicsImport
{
    /// <summary>
    /// Lee un .stl (un objeto con el nombre del archivo), un .3mf (un objeto por item del build, ya en la cama), un .obj (uno por objeto) o
    /// un .glb (un objeto: todas sus mallas, de metros e y arriba a mm; así entran las piezas de la biblioteca, como las carcasas de los sensores).
    /// </summary>
    public static List<ImportedObject> Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string ext = Path.GetExtension(path).ToLowerInvariant();
        List<(string Name, PartMesh Mesh)> raw = ext switch
        {
            ".stl" => [(Path.GetFileNameWithoutExtension(path), PartMesh.FromStl(File.ReadAllBytes(path)))],
            ".3mf" => ReadThreeMf(path),
            ".obj" => ObjFile.Read(File.ReadAllText(path), Path.GetFileNameWithoutExtension(path)),
            ".glb" => [(Path.GetFileNameWithoutExtension(path), FromGlb(Geometry.GlbReader.Read(path)))],
            _ => throw new InvalidDataException($"«{Path.GetFileName(path)}»: aquí se importan STL, 3MF, OBJ y GLB (STEP y .scad van por Archivo › Importar)."),
        };
        return [.. raw.Select(r => Checked(r.Name, r.Mesh))];
    }

    /// <summary>Todas las mallas de un GLB en una (en mm, el y arriba de glTF se queda: es el de Mecánica).</summary>
    public static PartMesh FromGlb(Geometry.GlbModel glb)
    {
        var mesh = Geometry.TriangleMesh.FromGlb(glb);
        var soup = new float[mesh.Indices.Count * 3];
        for (int i = 0; i < mesh.Indices.Count; i++)
        {
            var p = mesh.Positions[(int)mesh.Indices[i]] * 1000;
            (soup[3 * i], soup[3 * i + 1], soup[3 * i + 2]) = (p.X, p.Y, p.Z);
        }
        return PartMesh.FromSoup(soup);
    }

    private static List<(string, PartMesh)> ReadThreeMf(string path)
    {
        using var s = File.OpenRead(path);
        return [.. ThreeMf.Read(s).Select(o => (o.Name, o.Mesh))];
    }

    /// <summary>La malla tal cual si ya es estanca; si no, la que da Manifold al repararla (si está y la acepta).</summary>
    public static ImportedObject Checked(string name, PartMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.IsClosed) return new ImportedObject(name, mesh, false);
        var repaired = mesh.RepairedByManifold(out _);
        return repaired.IsClosed ? new ImportedObject(name, repaired, true) : new ImportedObject(name, mesh, false);
    }

    /// <summary>
    /// Agrega la pieza al modelo con su malla (mecanica/&lt;Id&gt;.stl) y la devuelve. Por defecto se imprime en PLA con 4 perímetros, capa de
    /// 0,2 y 20 % de relleno, construyendo en +z de la malla (como venía en la cama).
    /// </summary>
    public static MechPart Add(MechanicsModel model, ImportedObject obj, string group = "", string materialId = "pla-fdm", PrintSettings? print = null, Pose pose = default, int quantity = 1)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(obj);
        int n = 1;
        // Tampoco un id cuya malla sigue en el diccionario (de un import deshecho o de una pieza borrada): el deshacer la volvería a enseñar.
        while (model.Parts.Any(p => p.Id == $"I{n}") || model.Meshes.ContainsKey($"{Serialization.UnicompFile.MeshFolder}I{n}.stl")) n++;
        string id = $"I{n}", file = $"{Serialization.UnicompFile.MeshFolder}{id}.stl";
        model.Meshes[file] = obj.Mesh;
        var part = new MechPart(id, obj.Name, PartKind.Imported, pose.Qw == 0 && pose.Qx == 0 && pose.Qy == 0 && pose.Qz == 0 ? pose with { Qw = 1 } : pose)
        {
            Group = group,
            Quantity = quantity,
            MaterialId = materialId,
            Process = Process.Fdm,
            MeshFile = file,
            Print = print ?? PrintSettings.Default,
        };
        model.Parts.Add(part);
        return part;
    }
}
