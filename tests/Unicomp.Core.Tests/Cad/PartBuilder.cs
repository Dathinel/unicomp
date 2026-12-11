// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>Piezas de prueba escritas por código: bocetos con geometría fija y operaciones con sus parámetros.</summary>
internal sealed class PartBuilder
{
    private int _sketches;

    public PartDefinition Part { get; } = new() { Id = "PD1", Name = "Prueba" };

    public PartCache Cache { get; } = new();

    public PartContext Context { get; set; } = new([]);

    public PartRegenerator Regenerator => new(Kernel.Occt, Cache);

    public PartResult Regenerate() => Regenerator.Regenerate(Part, Context);

    /// <summary>Regenera y exige que no haya nada en rojo.</summary>
    public PartResult Ok()
    {
        var r = Regenerate();
        var bad = r.Features.Where(f => f.Status is FeatureStatus.Error or FeatureStatus.Blocked).Select(f => $"{f.FeatureId}: {f.Message}").ToList();
        Assert.True(bad.Count == 0, string.Join("; ", bad));
        Assert.NotNull(r.Body);
        return r;
    }

    public string Add(string kind, params (string Key, string Value)[] ps) => Add(new Feature("", kind), ps);

    public string Add(Feature f, params (string Key, string Value)[] ps)
    {
        string id = Part.NewFeatureId();
        var p = new Dictionary<string, string>(f.Params, StringComparer.Ordinal);
        foreach (var (k, v) in ps) p[k] = v;
        Part.Insert(f with { Id = id, Name = f.Name.Length > 0 ? f.Name : Part.NewFeatureName(f.Kind), Params = p });
        return id;
    }

    public Feature this[string id]
    {
        get => Part.Find(id)!;
        set => Part.Features[Part.IndexOf(id)] = value;
    }

    /// <summary>Un boceto en el plano (por defecto XY) con lo que dibuje <paramref name="draw"/>; devuelve el id de la operación.</summary>
    public string Sketch(Action<SketchDraw> draw, TopoRef? plane = null)
    {
        _sketches++;
        var sketch = new Sketch { Id = "S" + _sketches.ToString(CultureInfo.InvariantCulture), Name = "Boceto " + _sketches.ToString(CultureInfo.InvariantCulture) };
        draw(new SketchDraw(sketch));
        return Add(new Feature("", FeatureKinds.Sketch) { Sketch = sketch }.WithRefs("plane", plane ?? TopoRef.Origin("xy")));
    }

    public string Extrude(string sketch, double distance, params (string Key, string Value)[] ps) =>
        Add(FeatureKinds.Extrude, [("sketch", sketch), ("distance", distance.ToString(CultureInfo.InvariantCulture)), .. ps]);

    public void Refs(string id, string key, params TopoRef[] refs) => this[id] = this[id].WithRefs(key, refs);

    public void Set(string id, string key, string value) => this[id] = this[id].With(key, value);

    public static double Volume(PartResult r) => Kernel.Occt.MassProperties(r.Body!.Shape).Volume;

    /// <summary>Las caras del cuerpo con ese papel (y entidad, si se da).</summary>
    public static int[] FacesOf(PartResult r, string role, string? entity = null) =>
        [.. Enumerable.Range(1, r.Body!.Names.Length).Where(i => r.Body.Names[i - 1].Role == role && (entity is null || r.Body.Names[i - 1].Entity == entity))];

    public TopoRef FaceRef(PartResult r, int face) => Regenerator.FaceRef(r.Body!, face);

    public TopoRef EdgeRef(PartResult r, int edge) => Regenerator.EdgeRef(r.Body!, edge);

    /// <summary>La arista entre las dos caras nombradas (por su papel y entidad).</summary>
    public static int EdgeBetween(PartResult r, int faceA, int faceB)
    {
        var k = Kernel.Occt;
        var a = k.Adjacent(r.Body!.Shape, SubshapeKind.Face, faceA, SubshapeKind.Edge);
        var b = k.Adjacent(r.Body!.Shape, SubshapeKind.Face, faceB, SubshapeKind.Edge);
        return a.Intersect(b).Single();
    }
}

/// <summary>Dibuja en un boceto: puntos, líneas, rectángulos, polígonos, circunferencias y arcos (sin restricciones: la geometría queda donde se pone).</summary>
internal sealed class SketchDraw(Sketch s)
{
    public Sketch Sketch => s;

    public string Point(double x, double y, string? owner = null, bool construction = false)
    {
        string id = s.NewId("P");
        s.Entities.Add(new SketchEntity(id, SketchEntityKind.Point) { X = x, Y = y, Owner = owner, Construction = construction });
        return id;
    }

    public string Line(double x1, double y1, double x2, double y2, bool construction = false)
    {
        string id = s.NewId("L");
        s.Entities.Add(new SketchEntity(id, SketchEntityKind.Line) { Construction = construction });
        string a = Point(x1, y1, id, construction), b = Point(x2, y2, id, construction);
        int i = s.Entities.FindIndex(e => e.Id == id);
        s.Entities[i] = s.Entities[i] with { A = a, B = b };
        return id;
    }

    public List<string> Polygon(params (double X, double Y)[] pts) =>
        [.. pts.Select((p, i) => Line(p.X, p.Y, pts[(i + 1) % pts.Length].X, pts[(i + 1) % pts.Length].Y))];

    public List<string> Rect(double x, double y, double w, double h) => Polygon((x, y), (x + w, y), (x + w, y + h), (x, y + h));

    /// <summary>Polígono regular de <paramref name="n"/> lados inscrito en <paramref name="r"/>.</summary>
    public List<string> Regular(double cx, double cy, double r, int n) =>
        Polygon([.. Enumerable.Range(0, n).Select(k => (cx + r * Math.Cos(2 * Math.PI * k / n), cy + r * Math.Sin(2 * Math.PI * k / n)))]);

    public string Circle(double cx, double cy, double r)
    {
        string id = s.NewId("C");
        s.Entities.Add(new SketchEntity(id, SketchEntityKind.Circle) { Radius = r });
        string c = Point(cx, cy, id);
        int i = s.Entities.FindIndex(e => e.Id == id);
        s.Entities[i] = s.Entities[i] with { A = c };
        return id;
    }

    /// <summary>Arco antihorario de centro (cx, cy) entre los ángulos a0 y a1 (grados).</summary>
    public string Arc(double cx, double cy, double r, double a0, double a1)
    {
        string id = s.NewId("A");
        s.Entities.Add(new SketchEntity(id, SketchEntityKind.Arc));
        string c = Point(cx, cy, id);
        string b = Point(cx + r * Math.Cos(a0 * Math.PI / 180), cy + r * Math.Sin(a0 * Math.PI / 180), id);
        string e = Point(cx + r * Math.Cos(a1 * Math.PI / 180), cy + r * Math.Sin(a1 * Math.PI / 180), id);
        int i = s.Entities.FindIndex(x => x.Id == id);
        s.Entities[i] = s.Entities[i] with { A = c, B = b, C = e };
        return id;
    }
}
