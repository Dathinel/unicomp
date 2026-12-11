// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

public sealed partial class PartRegenerator
{
    /// <summary>
    /// Holgura (diseno-cad.md §9, C7): aparta las caras elegidas «amount» mm (por defecto «holgura_ajuste», la de la impresora calibrada):
    /// positivo quita material detrás de la cara (un agujero crece, un eje adelgaza, una pared retrocede), negativo lo añade. Las
    /// planas se desplazan con una extrusión de la propia cara; las cilíndricas, con un cilindro o un tubo coaxial del largo de la cara.
    /// </summary>
    private static FeatureResult BuildClearance(BuildContext c)
    {
        var on = c.RequireBody("La holgura");
        int[] faces = [.. c.F.RefList("faces").SelectMany(r => c.Faces(r, on)).Distinct().Order()];
        if (faces.Length == 0) throw new FeatureException("Elija las caras que se apartan.");
        double amount = c.Length("amount", "holgura_ajuste");
        if (Math.Abs(amount) > 5) throw new FeatureException("La holgura tiene que estar entre −5 y 5 mm.");
        if (Math.Abs(amount) < 1e-9) return c.Done(on);
        c.Notes.Add($"Holgura de {BuildContext.Mm(amount)} en {faces.Length} cara{(faces.Length == 1 ? "" : "s")}");
        var tools = new List<Solid>();
        try
        {
            foreach (int face in faces)
            {
                var info = c.K.Face(on.Shape, face);
                switch (info.Type)
                {
                    case SurfaceType.Plane:
                    {
                        using var f = c.K.Subshape(on.Shape, SubshapeKind.Face, face);
                        // Hacia dentro del material (contra la normal) si se quita; hacia fuera si se añade.
                        tools.Add(c.K.Prism(f, Vec.Scale(info.Normal, -amount)));
                        break;
                    }
                    case SurfaceType.Cylinder:
                        tools.Add(CylinderTool(c, on, face, info, amount));
                        break;
                    default:
                        throw new FeatureException("La holgura mueve caras planas o cilíndricas; esa cara es de otro tipo.");
                }
            }

            var all = tools.Count == 1 ? c.K.Copy(tools[0]) : c.K.Compound(tools);
            var tool = new NamedShape(all, [.. Enumerable.Range(1, c.K.Count(all, SubshapeKind.Face)).Select(i => new TopoName(c.F.Id, "clearance", null, i))]);
            return c.Done(c.Combine(amount > 0 ? BooleanOp.Cut : BooleanOp.Fuse, on, tool));
        }
        finally
        {
            foreach (var t in tools) t.Dispose();
        }
    }

    /// <summary>
    /// Un agujero (el material queda fuera del cilindro) crece con un cilindro de r + δ o se cierra con un tubo de r − |δ| a r; un eje
    /// adelgaza con un tubo de r − δ a r + 1 o engorda con un cilindro de r + |δ|. Del largo de la cara a lo largo de su eje.
    /// </summary>
    private static Solid CylinderTool(BuildContext c, NamedShape on, int face, FaceInfo info, double amount)
    {
        var axis = Vec.Normalize(info.AxisDirection);
        // Dónde empieza y acaba la cara a lo largo del eje, por sus aristas (como la rosca): vale con el eje inclinado.
        double lo = double.MaxValue, hi = double.MinValue;
        foreach (int e in c.K.Adjacent(on.Shape, SubshapeKind.Face, face, SubshapeKind.Edge))
        {
            var edge = c.K.Edge(on.Shape, e);
            foreach (var p in edge.Type == CurveType.Circle ? [edge.Center] : new[] { edge.Start, edge.End, edge.Mid })
            {
                double t = Vec.Dot(Vec.Sub(p, info.AxisPoint), axis);
                lo = Math.Min(lo, t);
                hi = Math.Max(hi, t);
            }
        }
        if (hi - lo < 1e-6) throw new FeatureException("La cara cilíndrica no tiene largo.");

        var basePoint = Vec.Add(info.AxisPoint, Vec.Scale(axis, lo));
        double length = hi - lo, r = info.Radius;
        // Un agujero tiene el material por fuera del radio: se mira a media altura, hacia el centro de la cara (en una cara entera
        // cae en el eje y vale cualquier dirección perpendicular).
        var mid = Vec.Add(basePoint, Vec.Scale(axis, length / 2));
        var radial = Vec.Sub(info.Centroid, mid);
        radial = Vec.Sub(radial, Vec.Scale(axis, Vec.Dot(radial, axis)));
        if (Vec.Length(radial) < 1e-6 * Math.Max(r, 1)) radial = Vec.Cross(axis, Math.Abs(axis.X) < 0.9 ? new Point3d(1, 0, 0) : new Point3d(0, 1, 0));
        radial = Vec.Normalize(radial);
        bool hole = c.K.Classify(on.Shape, Vec.Add(mid, Vec.Scale(radial, r + 0.02))) == PointState.Inside;
        // El tubo de un eje da toda la vuelta: si hay material más allá del radio en otra dirección, la cara es un trozo (un redondeo
        // convexo) y el tubo le abriría una ranura a la pieza.
        // shortcut: en un agujero no se comprueba (un redondeo cóncavo pierde o gana una astilla de δ en las caras vecinas); si molesta, recortar la herramienta al sector de la cara.
        if (!hole)
        {
            var side = Vec.Normalize(Vec.Cross(axis, radial));
            for (int k = 1; k < 8; k++)
            {
                double th = k * Math.PI / 4;
                var probe = Vec.Add(mid, Vec.Scale(Vec.Add(Vec.Scale(radial, Math.Cos(th)), Vec.Scale(side, Math.Sin(th))), r + 0.5));
                if (c.K.Classify(on.Shape, probe) == PointState.Inside)
                    throw new FeatureException("La holgura en una cara cilíndrica convexa pide la cara entera de un eje; esa es un trozo (un redondeo): use la holgura en las caras planas vecinas.");
            }
        }
        if (hole ? amount > 0 : amount < 0) return c.K.Cylinder(basePoint, axis, r + Math.Abs(amount), length);
        double inner = r - Math.Abs(amount), outer = hole ? r : r + 1;
        if (inner <= 0.01) throw new FeatureException($"La holgura ({BuildContext.Mm(amount)}) es mayor que el radio de la cara ({BuildContext.Mm(r)}).");
        using var big = c.K.Cylinder(basePoint, axis, outer, length);
        using var small = c.K.Cylinder(Vec.Add(basePoint, Vec.Scale(axis, -0.01)), axis, inner, length + 0.02);
        return c.K.Combine(BooleanOp.Cut, big, small);
    }
}
