// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>
/// Un NEMA 17 de prueba como lo daría un fabricante (17HS4401: 42,3 × 42,3 × 40 mm, resalte de Ø22 × 2, eje de Ø5 × 24 con plano,
/// agujeros M3 a 31 mm): un STEP con subensamblaje, nombres, colores de pieza y de cara y material, escrito por XCAF. Sirve a las
/// pruebas y a la autoprueba de C8.1 mientras no haya un STEP real de fabricante en el equipo (docs\pruebas-a-mano.md).
/// </summary>
public static class Nema17Sample
{
    public const string Name = "17HS4401 (modelo de prueba)";
    public const double Side = 42.3, CapHeight = 8, StatorHeight = 24, Length = 2 * CapHeight + StatorHeight;
    public const double BossDiameter = 22, BossHeight = 2, ShaftDiameter = 5, ShaftLength = 24, FlatDepth = 0.5, FlatLength = 15;
    public const double HoleSpacing = 31, HoleDiameter = 2.5, HoleDepth = 4.5, Chamfer = 4;
    public const int Aluminium = 0xB4B4B8, BossColor = 0xD8D8DC, Black = 0x1E1E1E, Steel = 0xC0C0C4, White = 0xF0F0EC;

    /// <summary>El volumen exacto de cada pieza, por su nombre (para comprobar la ida y vuelta).</summary>
    public static IReadOnlyDictionary<string, double> Volumes { get; } = new Dictionary<string, double>(StringComparer.Ordinal)
    {
        ["Tapa delantera"] = Prism(CapHeight) + Math.PI * BossDiameter * BossDiameter / 4 * BossHeight - 4 * Math.PI * HoleDiameter * HoleDiameter / 4 * HoleDepth,
        ["Estator"] = Prism(StatorHeight),
        ["Tapa trasera"] = Prism(CapHeight),
        ["Eje"] = Math.PI * ShaftDiameter * ShaftDiameter / 4 * ShaftLength - Segment() * FlatLength,
        ["Conector JST-PH"] = 16 * 6 * 6,
    };

    // Sección cuadrada con las cuatro esquinas achaflanadas a 45°.
    private static double Prism(double h) => (Side * Side - 2 * Chamfer * Chamfer) * h;

    // Segmento circular que quita el plano del eje.
    private static double Segment()
    {
        double r = ShaftDiameter / 2, d = r - FlatDepth, a = 2 * Math.Acos(d / r);
        return r * r / 2 * (a - Math.Sin(a));
    }

    public static void Write(ISolidKernel k, string path, StepSchema schema = StepSchema.Ap214)
    {
        ArgumentNullException.ThrowIfNull(k);
        var shapes = new List<Solid>();
        Solid Keep(Solid s)
        {
            shapes.Add(s);
            return s;
        }
        try
        {
            Solid Block(double z0, double h)
            {
                var box = Keep(k.Box(new Point3d(-Side / 2, -Side / 2, z0), Side, Side, h));
                var edges = Enumerable.Range(1, k.Count(box, SubshapeKind.Edge)).Where(e => k.Edge(box, e) is var info && Math.Abs(info.Start.X - info.End.X) < 1e-9 && Math.Abs(info.Start.Y - info.End.Y) < 1e-9).ToArray();
                var (chamfered, history) = k.ChamferTracked(box, edges, ChamferMode.Distance, Chamfer, 0);
                history.Dispose();
                return Keep(chamfered);
            }
            var rear = Block(0, CapHeight);
            var stator = Block(CapHeight, StatorHeight);
            var front = Block(CapHeight + StatorHeight, CapHeight);
            front = Keep(k.Combine(BooleanOp.Fuse, front, Keep(k.Cylinder(new Point3d(0, 0, Length), new Point3d(0, 0, 1), BossDiameter / 2, BossHeight))));
            foreach (var (x, y) in new[] { (1, 1), (-1, 1), (-1, -1), (1, -1) })
                front = Keep(k.Combine(BooleanOp.Cut, front, Keep(k.Cylinder(new Point3d(x * HoleSpacing / 2, y * HoleSpacing / 2, Length - HoleDepth), new Point3d(0, 0, 1), HoleDiameter / 2, HoleDepth + 1))));
            var shaft = Keep(k.Cylinder(new Point3d(0, 0, Length + BossHeight), new Point3d(0, 0, 1), ShaftDiameter / 2, ShaftLength));
            double flatZ = Length + BossHeight + ShaftLength - FlatLength;
            shaft = Keep(k.Combine(BooleanOp.Cut, shaft, Keep(k.Box(new Point3d(ShaftDiameter / 2 - FlatDepth, -ShaftDiameter, flatZ), ShaftDiameter, 2 * ShaftDiameter, FlatLength + 1))));
            var plug = Keep(k.Box(new Point3d(-8, Side / 2, 2), 16, 6, 6));

            // La cara del resalte (la de arriba, a la altura del resalte) va más clara, como el mecanizado de un motor real.
            var bossTop = k.Find(front, SubshapeKind.Face, new Bounds3d(new Point3d(-12, -12, Length + BossHeight), new Point3d(12, 12, Length + BossHeight)));
            var frontColors = Enumerable.Repeat(-1, k.Count(front, SubshapeKind.Face)).ToArray();
            foreach (int f in bossTop) frontColors[f - 1] = BossColor;

            k.WriteStepTree(
            [
                new(-1, false, Name, StepNode.Identity),
                new(0, false, "Carcasa", StepNode.Identity),
                new(1, true, "Tapa delantera", StepNode.Identity) { Shape = front, Color = Aluminium, FaceColors = frontColors, Material = "Aluminio 6061", Density = 2.7 },
                new(1, true, "Estator", StepNode.Identity) { Shape = stator, Color = Black, Material = "Acero al silicio", Density = 7.65 },
                new(1, true, "Tapa trasera", StepNode.Identity) { Shape = rear, Color = Aluminium, Material = "Aluminio 6061", Density = 2.7 },
                new(0, true, "Eje", StepNode.Identity) { Shape = shaft, Color = Steel, Material = "Acero 1045", Density = 7.85 },
                new(0, true, "Conector JST-PH", StepNode.Identity) { Shape = plug, Color = White, Material = "PA66", Density = 1.14 },
            ], path, schema);
        }
        finally
        {
            foreach (var s in shapes) s.Dispose();
        }
    }
}
