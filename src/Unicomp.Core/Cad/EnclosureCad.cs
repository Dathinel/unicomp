// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>Convierte el plan en operaciones ordinarias: planos, bocetos, extrusiones y vaciado.</summary>
public static class EnclosureCad
{
    public static PartDefinition Create(EnclosureSpec spec, EnclosurePlan plan)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(plan);
        var part = new PartDefinition { Name = "Caja para el montaje", Enclosure = spec };
        double x = spec.Interior.Min.X * 1000.0 - spec.Wall;
        double y = -spec.Interior.Max.Z * 1000.0 - spec.Wall;
        double z = spec.Interior.Min.Y * 1000.0 - spec.Wall;
        double w = (spec.Interior.Max.X - spec.Interior.Min.X) * 1000.0 + 2 * spec.Wall;
        double h = (spec.Interior.Max.Z - spec.Interior.Min.Z) * 1000.0 + 2 * spec.Wall;
        double depth = (spec.Interior.Max.Y - spec.Interior.Min.Y) * 1000.0 + spec.Wall;
        string profile = Profile(part, new(x, y, z), new(0, 0, 1), w, h, 0, null, corner: true);
        string solid = Add(part, new Feature("", FeatureKinds.Extrude).With("sketch", profile).With("distance", N(depth)), "Exterior");
        Add(part, new Feature("", FeatureKinds.Shell).With("thickness", N(spec.Wall))
            .WithRefs("faces", new TopoRef { Feature = solid, Role = "cap-end" }), "Vaciado de la caja");
        string lid = Profile(part, new(x, y, z + depth + spec.Clearance), new(0, 0, 1), w, h, 0, null, corner: true);
        Add(part, new Feature("", FeatureKinds.Extrude).With("sketch", lid).With("distance", N(spec.Wall)).With("op", "newBody"), "Tapa");
        foreach (var operation in plan.Operations) Append(part, operation, spec);
        return part;
    }

    public static PartDefinition Refresh(PartDefinition part, EnclosurePlan? plan)
    {
        ArgumentNullException.ThrowIfNull(part);
        var copy = part.Clone();
        for (int i = 0; i < copy.Features.Count; i++)
        {
            var f = copy.Features[i];
            if (f.Origin is not { } origin) continue;
            var op = plan?.Operations.FirstOrDefault(o => o.Origin == origin);
            string? error = op?.Error ?? (op is null ? $"El origen {origin} desapareció o falta validar la electrónica." : null);
            f = f.With("originError", error ?? "");
            if (op is not null && part.Enclosure is { } spec && f.Kind == FeatureKinds.Extrude)
            {
                bool bore = op.Kind == "mount" && f.Param("op") == "cut";
                var (at, direction, diameter, distance) = Geometry(op, spec, bore);
                f = f.With("distance", N(distance));
                if (copy.Find(f.Param("sketch")) is { Sketch: { } sketch } profile
                    && copy.Find(profile.Ref("plane")?.Feature) is { } plane)
                {
                    var frame = Frame3d.Stable(at, direction) with { Origin = at };
                    Point3d[] points = [at, frame.At(1, 0), frame.At(0, 1)];
                    var refs = plane.RefList("points");
                    for (int p = 0; p < Math.Min(refs.Count, points.Length); p++)
                        if (copy.Find(refs[p].Feature) is { } point)
                            copy.Features[copy.IndexOf(point.Id)] = point.With("x", N(points[p].X))
                                .With("y", N(points[p].Y)).With("z", N(points[p].Z));
                    var updated = ProfileSketch(sketch.Id, op.Width, op.Height, diameter);
                    updated.Name = sketch.Name;
                    copy.Features[copy.IndexOf(profile.Id)] = profile with { Sketch = updated };
                }
            }
            copy.Features[i] = f;
        }
        return copy;
    }

    private static void Append(PartDefinition part, EnclosureOperation op, EnclosureSpec spec)
    {
        bool mount = op.Kind == "mount";
        var (at, direction, diameter, distance) = Geometry(op, spec);
        string profile = Profile(part, at, direction, op.Width, op.Height, diameter, op.Origin);
        var feature = new Feature("", FeatureKinds.Extrude) { Origin = op.Origin };
        feature = feature.With("sketch", profile).With("distance", N(distance));
        if (!mount) feature = feature.With("op", "cut").With("reverse", "true");
        if (op.Error is { } error) feature = feature.With("originError", error);
        Add(part, feature, (mount ? "Torre " : "Abertura ") + op.Origin);
        if (mount)
        {
            string bore = Profile(part, at, direction, 0, 0, op.Diameter, op.Origin);
            Add(part, (new Feature("", FeatureKinds.Extrude) { Origin = op.Origin }).With("sketch", bore)
                .With("distance", N(Geometry(op, spec, bore: true).Distance)).With("op", "cut"), "Taladro " + op.Origin);
        }
    }

    private static (Point3d At, Point3d Direction, double Diameter, double Distance) Geometry(
        EnclosureOperation op, EnclosureSpec spec, bool bore = false)
    {
        bool mount = op.Kind == "mount";
        var direction = mount ? new Point3d(0, 0, 1) : Unit(op.Direction);
        double clearance = !mount && direction.Z > 1 - 1e-9 ? spec.Clearance : 0;
        var at = mount ? op.Position with { Z = spec.Interior.Min.Y * 1000.0 - .05 }
            : Plus(op.Position, Times(direction, spec.Wall + clearance + .1));
        return (at, direction, mount && !bore ? op.Width : op.Diameter,
            mount ? Math.Max(3, op.Height) + (bore ? .2 : 0) : 2 * spec.Wall + clearance + .2);
    }

    private static string Profile(PartDefinition part, Point3d at, Point3d normal, double width, double height,
        double diameter, string? origin, bool corner = false)
    {
        var frame = Frame3d.Stable(at, normal) with { Origin = at };
        string Point(Point3d p) => Add(part, (new Feature("", FeatureKinds.Point) { Origin = origin })
            .With("x", N(p.X)).With("y", N(p.Y)).With("z", N(p.Z)), "Referencia de la caja");
        string a = Point(at), b = Point(frame.At(1, 0)), c = Point(frame.At(0, 1));
        string plane = Add(part, (new Feature("", FeatureKinds.Plane) { Origin = origin }).With("mode", "threePoints")
            .WithRefs("points", TopoRef.OfFeature(a, "point"), TopoRef.OfFeature(b, "point"), TopoRef.OfFeature(c, "point")), "Plano de la caja");
        var sketch = ProfileSketch("S" + part.Features.Count.ToString(CultureInfo.InvariantCulture), width, height, diameter, corner);
        return Add(part, new Feature("", FeatureKinds.Sketch) { Origin = origin, Sketch = sketch, Refs = new Dictionary<string, IReadOnlyList<TopoRef>> { ["plane"] = [TopoRef.OfFeature(plane, "plane")] } }, "Perfil de la caja");
    }

    private static Sketch ProfileSketch(string sketchId, double width, double height, double diameter, bool corner = false)
    {
        var sketch = new Sketch { Id = sketchId, Name = "Perfil de la caja" };
        string Pt(double px, double py, string owner)
        {
            string id = sketch.NewId("P");
            sketch.Entities.Add(new(id, SketchEntityKind.Point) { X = px, Y = py, Owner = owner });
            return id;
        }
        if (diameter > 0)
        {
            string id = sketch.NewId("C"), center = Pt(0, 0, id);
            sketch.Entities.Add(new(id, SketchEntityKind.Circle) { A = center, Radius = diameter / 2 });
        }
        else
        {
            double left = corner ? 0 : -width / 2, bottom = corner ? 0 : -height / 2;
            (double X, double Y)[] points = [(left, bottom), (left + width, bottom), (left + width, bottom + height), (left, bottom + height)];
            for (int i = 0; i < 4; i++)
            {
                string id = sketch.NewId("L");
                var p = points[i]; var q = points[(i + 1) % 4];
                string pId = Pt(p.X, p.Y, id), qId = Pt(q.X, q.Y, id);
                sketch.Entities.Add(new(id, SketchEntityKind.Line) { A = pId, B = qId });
            }
        }
        return sketch;
    }

    private static string Add(PartDefinition part, Feature feature, string name)
    {
        string id = part.NewFeatureId();
        part.Features.Add(feature with { Id = id, Name = name });
        return id;
    }

    private static Point3d Unit(Point3d p)
    {
        double length = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
        return length > 1e-9 ? Times(p, 1 / length) : new(0, 0, 1);
    }
    private static Point3d Plus(Point3d a, Point3d b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    private static Point3d Times(Point3d p, double t) => new(p.X * t, p.Y * t, p.Z * t);
    private static string N(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
