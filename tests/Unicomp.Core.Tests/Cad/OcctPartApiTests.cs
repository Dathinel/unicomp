// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>La API 2 de unicomp_occt.dll (ronda C2): historial, perfiles, consultas y caché BRep, y que lo dañado vuelva como error, nunca como caída.</summary>
public sealed class OcctPartApiTests
{
    private static OcctKernel K => Kernel.Occt;

    [OcctFact]
    public void Prism_history_names_sides_and_caps()
    {
        using var profile = K.Profile(Frame3d.XY, [new ProfileLoop([ProfileSegment.Line(0, 0, 10, 0), ProfileSegment.Line(10, 0, 10, 5), ProfileSegment.Line(10, 5, 0, 5), ProfileSegment.Line(0, 5, 0, 0)])], out int[] edges);
        Assert.All(edges, e => Assert.InRange(e, 1, 4));
        Assert.Equal(4, edges.Distinct().Count());
        var (shape, history) = K.PrismTracked(profile, new Point3d(0, 0, 3));
        using (shape)
        using (history)
        {
            Assert.Equal(150, K.MassProperties(shape).Volume, 9);
            var side = K.Generated(history, profile, SubshapeKind.Edge, edges[0], shape, SubshapeKind.Face).Single();
            Assert.Equal(-1, K.Face(shape, side).Normal.Y, 9);
            Assert.Equal(-1, K.Face(shape, K.Caps(history, shape, last: false).Single()).Normal.Z, 9);
            Assert.Equal(3, K.Face(shape, K.Caps(history, shape, last: true).Single()).Centroid.Z, 9);
        }
    }

    [OcctFact]
    public void Boolean_history_keeps_modifies_and_deletes()
    {
        using var box = K.Box(default, 10, 10, 10);
        using var tool = K.Box(new Point3d(5, -1, 5), 10, 12, 10);
        var (cut, h) = K.CombineTracked(BooleanOp.Cut, box, tool);
        using (cut)
        using (h)
        {
            int top = K.Find(box, SubshapeKind.Face, new Bounds3d(new Point3d(0, 0, 10), new Point3d(10, 10, 10)))[0];
            int right = K.Find(box, SubshapeKind.Face, new Bounds3d(new Point3d(10, 0, 0), new Point3d(10, 10, 10)))[0];
            int left = K.Find(box, SubshapeKind.Face, new Bounds3d(new Point3d(0, 0, 0), new Point3d(0, 10, 10)))[0];
            Assert.Equal(HistoryRelation.Kept, K.Modified(h, box, SubshapeKind.Face, left, cut, out var same));
            Assert.Single(same);
            Assert.Equal(HistoryRelation.Modified, K.Modified(h, box, SubshapeKind.Face, top, cut, out var smaller));
            Assert.Equal(50, K.Face(cut, smaller.Single()).Area, 9);
            Assert.Equal(HistoryRelation.Modified, K.Modified(h, box, SubshapeKind.Face, right, cut, out var lower));
            Assert.Equal(50, K.Face(cut, lower.Single()).Area, 9);
        }
    }

    [OcctFact]
    public void Brep_round_trip_keeps_face_order()
    {
        using var box = K.Box(default, 10, 20, 30);
        using var back = K.LoadBrep(K.SaveBrep(box));
        Assert.Equal(K.MassProperties(box).Volume, K.MassProperties(back).Volume, 9);
        for (int i = 1; i <= 6; i++) Assert.Equal(K.Face(box, i).Centroid, K.Face(back, i).Centroid);
    }

    [OcctFact]
    public void Damaged_inputs_come_back_as_errors()
    {
        using var box = K.Box(default, 10, 10, 10);
        Assert.Throws<KernelException>(() => K.Profile(Frame3d.XY, [new ProfileLoop([ProfileSegment.Line(0, 0, 10, 0), ProfileSegment.Line(10, 0, 5, 5)])], out _));
        Assert.Throws<KernelException>(() => K.Profile(Frame3d.XY, [new ProfileLoop([ProfileSegment.Circle(0, 0, double.NaN)])], out _));
        Assert.Throws<KernelException>(() => K.Profile(new Frame3d(default, default, new Point3d(0, 0, 1)), [new ProfileLoop([ProfileSegment.Circle(0, 0, 1)])], out _));
        Assert.Throws<KernelException>(() => K.Face(box, 99));
        Assert.Throws<KernelException>(() => K.Edge(box, 0));
        Assert.Throws<KernelException>(() => K.Ray(box, new Point3d(double.NaN, 0, 0), new Point3d(1, 0, 0)));
        Assert.Throws<KernelException>(() => K.Draft(box, [1], new Point3d(0, 0, 1), 2, default, new Point3d(0, 0, 1)));
        Assert.Throws<KernelException>(() => K.ShellTracked(box, [1], 0, [], []));
        Assert.Throws<KernelException>(() => K.ChamferTracked(box, [1], (ChamferMode)7, 1, 1));
        Assert.Throws<KernelException>(() => K.LoadBrep("basura"u8));
        Assert.Throws<KernelException>(() => K.Section(box, new Point3d(0, 0, 50), new Point3d(0, 0, 1)));
        Assert.Throws<KernelException>(() => K.HalfSpace(default, default));
        // Y después el kernel sigue funcionando.
        Assert.Equal(1000, K.MassProperties(box).Volume, 9);
    }

    [OcctFact]
    public void Ray_classify_and_distance()
    {
        using var box = K.Box(default, 10, 10, 10);
        var hits = K.Ray(box, new Point3d(5, 5, -5), new Point3d(0, 0, 1));
        Assert.Equal([5.0, 15.0], hits.Select(h => Math.Round(h.T, 9)));
        Assert.Equal(PointState.Inside, K.Classify(box, new Point3d(5, 5, 5)));
        Assert.Equal(PointState.Outside, K.Classify(box, new Point3d(15, 5, 5)));
        Assert.Equal(PointState.OnBoundary, K.Classify(box, new Point3d(10, 5, 5)));
        using var other = K.Box(new Point3d(13, 0, 0), 1, 1, 1);
        Assert.Equal(3, K.Distance(box, SubshapeKind.Solid, 0, other, SubshapeKind.Solid, 0).Distance, 9);
    }
}
