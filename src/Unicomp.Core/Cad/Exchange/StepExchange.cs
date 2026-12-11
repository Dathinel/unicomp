// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Cad;

/// <summary>Una pieza distinta de un STEP: su forma (BRep de OCCT), su color y los de sus caras, su material y dónde está cada instancia (mm, z arriba).</summary>
public sealed record StepImportPart(string Name, byte[] Brep, int Color, string FaceColors, string Material, double Density, int Solids, double Volume)
{
    public List<double[]> Instances { get; } = [];
}

/// <summary>Lo que se va a añadir al montaje desde un STEP: se prepara fuera del hilo de la interfaz y se añade en un paso de deshacer.</summary>
public sealed record StepImportPlan(string FileName, string Group, IReadOnlyList<StepImportPart> Parts, int Assemblies, IReadOnlyList<string> Notes)
{
    public int Instances => Parts.Sum(p => p.Instances.Count);
}

/// <summary>Lo que dejó una exportación a STEP.</summary>
public sealed record StepExportReport(int Instances, int Exact, int Meshes, IReadOnlyList<string> Notes);

/// <summary>
/// STEP de entrada y de salida con ensamblaje, nombres, colores y materiales (diseno-cad.md §7, rondas C8.1 y C8.2), por el XCAF de OCCT.
/// El CAD trabaja con z arriba y la escena de Unicomp con y arriba: una pieza modelada se ve con (x, y, z) → (x, z, −y) y luego su Pose,
/// así que la ubicación L de un STEP y la Pose cumplen Pose = C·L·C⁻¹. Una pieza que no es modelada (lámina, comercial, malla
/// importada) ya está en el marco de la escena: su ubicación es C⁻¹·Pose.
/// </summary>
public static class StepExchange
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    // --- Importar ---

    /// <summary>Lee el STEP y prepara sus piezas (cada una distinta una vez, con todas sus instancias en el marco del archivo).</summary>
    public static StepImportPlan Read(ISolidKernel kernel, string path)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(path);
        using var tree = kernel.ReadStepTree(path);
        var nodes = tree.Nodes;
        var notes = new List<string>();
        var world = new double[nodes.Count][];
        var byPrototype = new Dictionary<int, StepImportPart>();
        var parts = new List<StepImportPart>();
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i];
            world[i] = n.Parent < 0 ? [.. n.Matrix12] : Compose(world[n.Parent], [.. n.Matrix12]);
            if (!n.IsPart) continue;
            if (!byPrototype.TryGetValue(n.Prototype, out var part))
            {
                var proto = nodes[n.Prototype];
                var shape = proto.Shape ?? throw new KernelException(KernelStatus.InvalidResult, $"La pieza «{Name(n, parts.Count + 1)}» del STEP no trae forma.", "");
                int solids = kernel.Count(shape, SubshapeKind.Solid);
                double volume = solids > 0 ? kernel.MassProperties(shape).Volume : 0;
                string faces = proto.FaceColors is { } fc ? FaceColorMap.Encode(fc) : "";
                part = new StepImportPart(Name(n, parts.Count + 1), kernel.SaveBrep(shape), n.Color, faces, proto.Material, proto.Density, solids, volume);
                byPrototype[n.Prototype] = part;
                parts.Add(part);
                if (solids == 0) notes.Add($"«{part.Name}» trae solo superficies (sin volumen).");
            }
            if (!IsRigid(world[i]))
            {
                notes.Add($"Una instancia de «{part.Name}» viene con simetría o escala: se omitió (Unicomp coloca las piezas con giro y traslación).");
                continue;
            }
            part.Instances.Add(world[i]);
        }
        int assemblies = nodes.Count(n => !n.IsPart);
        var roots = nodes.Where(n => n.Parent < 0).ToList();
        string file = System.IO.Path.GetFileNameWithoutExtension(path);
        string group = roots.Count == 1 && !roots[0].IsPart && Clean(roots[0].PartName) is { Length: > 0 } rootName ? rootName : file;
        if (parts.Count == 0) throw new KernelException(KernelStatus.InvalidResult, $"{System.IO.Path.GetFileName(path)} no tiene piezas.", "");
        return new StepImportPlan(System.IO.Path.GetFileName(path), group, parts, assemblies, notes);
    }

    private static string Name(StepNode n, int ordinal) =>
        Clean(n.PartName) is { Length: > 0 } p ? p : Clean(n.Name) is { Length: > 0 } i ? i : "Pieza " + ordinal.ToString(CultureInfo.InvariantCulture);

    /// <summary>Los nombres que OCCT inventa (NAUO1, «=>[0:1:1:2]», SOLID) no dicen nada: se tratan como vacíos.</summary>
    private static string Clean(string name)
    {
        string t = name.Trim();
        return t.StartsWith("NAUO", StringComparison.OrdinalIgnoreCase) || t.StartsWith("=>", StringComparison.Ordinal) || t is "SOLID" or "Open CASCADE STEP translator" ? "" : t;
    }

    /// <summary>
    /// Añade al montaje una pieza modelada por cada pieza distinta (su árbol empieza por el cuerpo importado) y una instancia con sus
    /// copias, todas en un grupo (un subensamblaje rígido, como en SolidWorks). Devuelve las piezas nuevas.
    /// </summary>
    public static List<MechPart> Add(MechanicsModel model, StepImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(plan);
        string group = plan.Group;
        for (int k = 2; model.Parts.Any(p => p.Group == group); k++) group = $"{plan.Group} {k.ToString(CultureInfo.InvariantCulture)}";
        var added = new List<MechPart>();
        foreach (var part in plan.Parts.Where(p => p.Instances.Count > 0))
        {
            var def = new PartDefinition { Id = model.NewDefinitionId(), Name = part.Name, Process = Process.Bought, Appearance = part.Color >= 0 ? FaceColorMap.Hex(part.Color) : "" };
            string file = $"{UnicompFile.ImportedFolder}{def.Id}.brep";
            for (int k = 2; model.Files.ContainsKey(file); k++) file = $"{UnicompFile.ImportedFolder}{def.Id}-{k.ToString(CultureInfo.InvariantCulture)}.brep";
            model.Files[file] = part.Brep;
            var feature = new Feature("F1", FeatureKinds.Imported) { Name = "Cuerpo importado" }
                .With("file", file).With("sha", Convert.ToHexStringLower(SHA256.HashData(part.Brep))).With("source", plan.FileName);
            if (part.FaceColors.Length > 0) feature = feature.With("faceColors", part.FaceColors);
            // El material del STEP no es uno de la biblioteca: se guarda tal cual para volver a escribirlo al exportar.
            if (part.Material.Length > 0) feature = feature.With("material", part.Material).With("density", part.Density.ToString("R", CultureInfo.InvariantCulture));
            def.Features.Add(feature);
            model.PartDefinitions.Add(def);
            int n = 1;
            while (model.Parts.Any(p => p.Id == "M" + n.ToString(CultureInfo.InvariantCulture))) n++;
            var poses = part.Instances.Select(ModeledPose).ToList();
            string notes = part.Material.Length > 0
                ? string.Create(Es, $"Del STEP {plan.FileName}; material del archivo: {part.Material}{(part.Density > 0 ? $" ({part.Density:0.###})" : "")}.")
                : $"Del STEP {plan.FileName}.";
            var mech = new MechPart("M" + n.ToString(CultureInfo.InvariantCulture), part.Name, PartKind.Modeled, poses[0])
            {
                DefinitionId = def.Id, Group = group, Quantity = poses.Count, Copies = poses.Count > 1 ? poses.Skip(1).ToList() : null,
                Process = Process.Bought, Notes = notes,
            };
            model.Parts.Add(mech);
            added.Add(mech);
        }
        return added;
    }

    /// <summary>«4 piezas distintas, 7 instancias en «NEMA 17»…» para la barra de estado.</summary>
    public static string Summary(StepImportPlan plan, string group)
    {
        ArgumentNullException.ThrowIfNull(plan);
        int distinct = plan.Parts.Count(p => p.Instances.Count > 0);
        string text = $"{plan.FileName}: {distinct} pieza{(distinct == 1 ? "" : "s")} distinta{(distinct == 1 ? "" : "s")} y {plan.Instances} instancia{(plan.Instances == 1 ? "" : "s")} en el subensamblaje «{group}» (se mueve en bloque)";
        if (plan.Assemblies > 1) text += $", aplanado de {plan.Assemblies} subensamblajes";
        return text + "." + (plan.Notes.Count > 0 ? " " + string.Join(" ", plan.Notes) : "");
    }

    // --- Exportar ---

    /// <summary>
    /// Escribe las piezas del montaje (todas, o las de <paramref name="only"/>) en un STEP: un subensamblaje por grupo, cada pieza con su
    /// nombre, color (y los de sus caras importadas) y material. Las modeladas van con su B-rep exacto; las demás con su malla: facetada
    /// en AP214 (vale en cualquier CAD, pesa) y teselada en AP242. Las modeladas sin resultado al día no se escriben y se dicen.
    /// </summary>
    public static StepExportReport Write(ISolidKernel kernel, MechanicsModel model, string path, StepSchema schema, string title,
        Func<MechPart, PartResult?> modeled, Func<MechPart, TriangleMesh?> meshOf, MaterialLibrary? materials = null, IReadOnlySet<string>? only = null)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(modeled);
        ArgumentNullException.ThrowIfNull(meshOf);
        var nodes = new List<StepNode> { new(-1, false, title.Length > 0 ? title : "Montaje", StepNode.Identity) };
        var groups = new Dictionary<string, int>(StringComparer.Ordinal);
        var meshShapes = new Dictionary<TriangleMesh, Solid>(ReferenceEqualityComparer.Instance);
        var notes = new List<string>();
        int exact = 0, meshes = 0;
        try
        {
            foreach (var p in model.Parts.Where(p => only is null || only.Contains(p.Id)))
            {
                Solid? shape = null;
                IReadOnlyList<int>? faceColors = null;
                int color = -1;
                bool isModeled = p.Kind == PartKind.Modeled;
                if (isModeled)
                {
                    var def = model.FindDefinition(p.DefinitionId);
                    var body = modeled(p)?.Body;
                    if (def is null || body is null)
                    {
                        notes.Add($"«{p.Name}» no está regenerada: no se exportó.");
                        continue;
                    }
                    shape = body.Shape;
                    var fc = PartRegenerator.FaceColors(def, body);
                    if (fc.Any(c => c >= 0)) faceColors = fc;
                    color = FaceColorMap.ParseHex(def.Appearance) ?? -1;
                    exact++;
                }
                else if (meshOf(p) is { Indices.Count: > 0 } mesh)
                {
                    if (!meshShapes.TryGetValue(mesh, out shape))
                    {
                        var (xyz, tris) = Welded(mesh);
                        meshShapes[mesh] = shape = kernel.MeshShape(xyz, tris, tessellated: schema == StepSchema.Ap242);
                    }
                    color = Rgb(mesh.Colors.Count > 0 ? mesh.Colors[0] : Vector4.One);
                    meshes++;
                }
                else
                {
                    notes.Add($"«{p.Name}» no tiene forma: no se exportó.");
                    continue;
                }
                int parent = 0;
                if (p.Group.Length > 0 && !groups.TryGetValue(p.Group, out parent))
                {
                    groups[p.Group] = parent = nodes.Count;
                    nodes.Add(new StepNode(0, false, p.Group, StepNode.Identity));
                }
                var material = p.MaterialId is { } m ? materials?.Find(m) : null;
                var imported = isModeled ? model.FindDefinition(p.DefinitionId)?.Features.FirstOrDefault(f => f.Kind == FeatureKinds.Imported && f.Param("material") is { Length: > 0 }) : null;
                string materialName = material?.Name ?? imported?.Param("material") ?? "";
                double density = material is not null ? material.Density / 1000
                    : double.TryParse(imported?.Param("density"), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
                foreach (var pose in (p.Copies ?? []).Prepend(p.Pose).Take(Math.Max(1, p.Quantity)))
                    nodes.Add(new StepNode(parent, true, p.Name, isModeled ? ModeledLocation(pose) : SceneLocation(pose))
                    {
                        Shape = shape, Color = color, FaceColors = faceColors, Material = materialName, Density = density,
                    });
            }
            if (nodes.Count == 1) throw new InvalidOperationException("No hay piezas con forma que exportar.");
            kernel.WriteStepTree(nodes, path, schema);
        }
        finally
        {
            foreach (var s in meshShapes.Values) s.Dispose();
        }
        if (meshes > 0)
            notes.Add(schema == StepSchema.Ap242
                ? $"{meshes} pieza{(meshes == 1 ? "" : "s")} sin B-rep (láminas, comerciales o mallas) van como triángulos teselados de AP242."
                : $"{meshes} pieza{(meshes == 1 ? "" : "s")} sin B-rep (láminas, comerciales o mallas) van facetadas (un plano por triángulo).");
        return new StepExportReport(nodes.Count(n => n.IsPart), exact, meshes, notes);
    }

    /// <summary>La malla del visor (metros, triángulos sueltos) en mm con los vértices soldados, para que el sólido facetado cierre.</summary>
    private static (double[] Xyz, int[] Triangles) Welded(TriangleMesh mesh)
    {
        var index = new Dictionary<(long, long, long), int>();
        var xyz = new List<double>();
        var tris = new List<int>(mesh.Indices.Count);
        Span<int> t = stackalloc int[3];
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            for (int k = 0; k < 3; k++)
            {
                var v = mesh.Positions[(int)mesh.Indices[i + k]] * 1000f;
                var key = ((long)Math.Round(v.X * 1e4), (long)Math.Round(v.Y * 1e4), (long)Math.Round(v.Z * 1e4));
                if (!index.TryGetValue(key, out int at))
                {
                    index[key] = at = xyz.Count / 3;
                    xyz.AddRange([v.X, v.Y, v.Z]);
                }
                t[k] = at;
            }
            // Un triángulo que al soldar queda con dos vértices iguales no tiene cara: fuera (la cara teselada de AP242 no lo filtra).
            if (t[0] != t[1] && t[1] != t[2] && t[0] != t[2]) tris.AddRange([t[0], t[1], t[2]]);
        }
        return ([.. xyz], [.. tris]);
    }

    private static int Rgb(Vector4 c)
    {
        static int Channel(float v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return (Channel(c.X) << 16) | (Channel(c.Y) << 8) | Channel(c.Z);
    }

    // --- Marcos ---

    /// <summary>Composición de dos matrices 3×4 por filas: primero <paramref name="local"/>, luego <paramref name="parent"/>.</summary>
    public static double[] Compose(double[] parent, double[] local)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(local);
        var r = new double[12];
        for (int i = 0; i < 3; i++)
        {
            for (int j = 0; j < 3; j++) r[4 * i + j] = parent[4 * i] * local[j] + parent[4 * i + 1] * local[4 + j] + parent[4 * i + 2] * local[8 + j];
            r[4 * i + 3] = parent[4 * i] * local[3] + parent[4 * i + 1] * local[7] + parent[4 * i + 2] * local[11] + parent[4 * i + 3];
        }
        return r;
    }

    /// <summary>Giro y traslación sin más: R·Rᵀ = I y det R = +1 (det 1 solo dejaría pasar una cizalla o un estirado que conserva el volumen).</summary>
    internal static bool IsRigid(double[] m)
    {
        for (int i = 0; i < 3; i++)
            for (int j = 0; j < 3; j++)
            {
                double dot = m[4 * i] * m[4 * j] + m[4 * i + 1] * m[4 * j + 1] + m[4 * i + 2] * m[4 * j + 2];
                if (Math.Abs(dot - (i == j ? 1 : 0)) > 1e-6) return false;
            }
        double det = m[0] * (m[5] * m[10] - m[6] * m[9]) - m[1] * (m[4] * m[10] - m[6] * m[8]) + m[2] * (m[4] * m[9] - m[5] * m[8]);
        return det > 0;
    }

    // C: (x, y, z) del CAD → (x, z, −y) de la escena.
    private static readonly double[] C = [1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0];
    private static readonly double[] CInverse = [1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0];

    /// <summary>La Pose (escena, y arriba) de una pieza modelada que el STEP pone en <paramref name="location"/> (CAD, z arriba).</summary>
    public static Pose ModeledPose(double[] location) => ToPose(Compose(Compose(C, location), CInverse));

    /// <summary>La ubicación en el STEP (z arriba) de una pieza modelada con esa Pose: C⁻¹·Pose·C.</summary>
    public static double[] ModeledLocation(Pose pose) => Compose(Compose(CInverse, FromPose(pose)), C);

    /// <summary>La ubicación en el STEP de una pieza cuya malla ya está en el marco de la escena: C⁻¹·Pose.</summary>
    public static double[] SceneLocation(Pose pose) => Compose(CInverse, FromPose(pose));

    private static Pose ToPose(double[] m)
    {
        // System.Numerics usa vectores fila: la fila i de la matriz es la imagen del eje i (la traspuesta de la de columnas).
        var rot = new Matrix4x4((float)m[0], (float)m[4], (float)m[8], 0, (float)m[1], (float)m[5], (float)m[9], 0, (float)m[2], (float)m[6], (float)m[10], 0, 0, 0, 0, 1);
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rot));
        return new Pose(new Geometry.Vector3((float)m[3], (float)m[7], (float)m[11]), q.X, q.Y, q.Z, q.W);
    }

    private static double[] FromPose(Pose pose)
    {
        var q = new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        q = q.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(q);
        var r = Matrix4x4.CreateFromQuaternion(q);
        return [r.M11, r.M21, r.M31, pose.Position.X, r.M12, r.M22, r.M32, pose.Position.Y, r.M13, r.M23, r.M33, pose.Position.Z];
    }
}
