// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>La API 3 de unicomp_occt.dll (ronda C3): trayectorias, hélices, barrido y recubrimiento, contra sus volúmenes analíticos.</summary>
public sealed class OcctAdvancedApiTests
{
    private static OcctKernel K => Kernel.Occt;

    private static Solid Square(Frame3d frame, double cx, double cy, double half, out int[] edges) =>
        K.Profile(frame, [new ProfileLoop([
            ProfileSegment.Line(cx - half, cy - half, cx + half, cy - half), ProfileSegment.Line(cx + half, cy - half, cx + half, cy + half),
            ProfileSegment.Line(cx + half, cy + half, cx - half, cy + half), ProfileSegment.Line(cx - half, cy + half, cx - half, cy - half)])], out edges);

    [OcctFact]
    public void Straight_sweep_is_a_prism_and_names_sides_and_caps()
    {
        using var profile = Square(Frame3d.XY, 0, 0, 5, out int[] edges);
        using var path = K.Path(Frame3d.XZ, [ProfileSegment.Line(0, 0, 0, 40)], out int[] pathEdges);
        Assert.Equal([1], pathEdges);
        var (shape, h) = K.Sweep(profile, path, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 1);
        using (shape)
        using (h)
        {
            Assert.Equal(100 * 40, K.MassProperties(shape).Volume, 6);
            Assert.All(edges, e => Assert.Single(K.Generated(h, profile, SubshapeKind.Edge, e, shape, SubshapeKind.Face)));
            Assert.Equal(0, K.Face(shape, K.Caps(h, shape, last: false).Single()).Centroid.Z, 6);
            Assert.Equal(40, K.Face(shape, K.Caps(h, shape, last: true).Single()).Centroid.Z, 6);
        }
    }

    [OcctFact]
    public void Sweep_along_a_bent_path_follows_pappus()
    {
        // Circunferencia de r 2 por una L con codo de radio 10: V = A · (largo de la trayectoria).
        using var profile = K.Profile(Frame3d.XY, [new ProfileLoop([ProfileSegment.Circle(0, 0, 2)])], out _);
        using var path = K.Path(Frame3d.XZ, [ProfileSegment.Line(0, 0, 0, 30), ProfileSegment.Arc(10, 40, 0, 30, 10, 30), ProfileSegment.Line(10, 40, 40, 40)], out _);
        var (shape, h) = K.Sweep(profile, path, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 1);
        using (shape)
        using (h)
            Assert.Equal(Math.PI * 4 * (30 + Math.PI * 10 / 2 + 30), K.MassProperties(shape).Volume, 2);
    }

    [OcctFact]
    public void Scaled_sweep_is_a_frustum()
    {
        using var profile = Square(Frame3d.XY, 0, 0, 10, out _);
        using var path = K.Path(Frame3d.XZ, [ProfileSegment.Line(0, 0, 0, 30)], out _);
        var (shape, h) = K.Sweep(profile, path, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 0.5);
        using (shape)
        using (h)
            Assert.Equal(30 / 3.0 * (400 + 100 + 200), K.MassProperties(shape).Volume, 1);
    }

    [OcctFact]
    public void Helical_sweep_is_a_spring_with_pappus_volume()
    {
        // Muelle: alambre de r 1 en el plano XZ a 10 del eje Z, paso 4 y 5 vueltas: V = π r² · 2π R · n.
        using var profile = K.Profile(Frame3d.XZ, [new ProfileLoop([ProfileSegment.Circle(10, 0, 1)])], out _);
        using var helix = K.Helix(default, new Point3d(0, 0, 1), new Point3d(10, 0, 0), 4, 20, 0, leftHanded: false);
        Assert.Equal(5, K.Count(helix, SubshapeKind.Edge));
        var (shape, h) = K.Sweep(profile, helix, SweepOrientation.FixedBinormal, new Point3d(0, 0, 1), SweepTransition.Transformed, 1);
        using (shape)
        using (h)
        {
            Assert.True(K.IsValid(shape));
            Assert.Equal(Math.PI * 1 * 2 * Math.PI * 10 * 5, K.MassProperties(shape).Volume, 0);
            var b = K.Bounds(shape);
            Assert.InRange(b.Max.Z, 20.9, 21.1);
        }
    }

    [OcctFact]
    public void A_helical_guide_twists_the_profile_and_a_closed_path_starts_at_it()
    {
        // API 4. Cuadrado de 10 por una recta de 30 con una guía en hélice de 1/8 de vuelta: se tuerce 45° y sigue siendo A · L.
        using var profile = Square(Frame3d.XY, 0, 0, 5, out _);
        using var path = K.Path(Frame3d.XZ, [ProfileSegment.Line(0, 0, 0, 30)], out _);
        using var guide = K.Helix(default, new Point3d(0, 0, 1), new Point3d(8, 0, 0), 240, 30, 0, leftHanded: false);
        var (shape, h) = K.Sweep(profile, path, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 1, guide);
        using (shape)
        using (h)
        {
            Assert.Equal(3000, K.MassProperties(shape).Volume, 0.5);
            Assert.Equal(PointState.Inside, K.Classify(shape, new Point3d(6.5, 0, 29.9)));
        }
        // Torsión y guía a la vez no.
        Assert.Throws<KernelException>(() => K.Sweep(profile, path, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 1, guide, SweepGuideContact.Orient, 1));

        // Trayectoria cerrada (circunferencia de r 10 en XY, vértice en +X) con el perfil en -Y: toro de Pappus, sin tapas.
        using var ring = K.Profile(Frame3d.YZ, [new ProfileLoop([ProfileSegment.Circle(-10, 0, 2)])], out _);
        using var circle = K.Path(Frame3d.XY, [ProfileSegment.Circle(0, 0, 10)], out _);
        var (torus, th) = K.Sweep(ring, circle, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 1);
        using (torus)
        using (th)
        {
            Assert.Equal(2 * Math.PI * Math.PI * 10 * 4, K.MassProperties(torus).Volume, 0.1);
            Assert.Empty(K.Caps(th, torus, last: false));
        }
        // Perfil que no está en el plano del principio de una trayectoria abierta: argumento no válido, con su motivo.
        using var far = K.Path(Frame3d.XZ, [ProfileSegment.Line(0, 5, 0, 30)], out _);
        var e = Assert.Throws<KernelException>(() => K.Sweep(profile, far, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 1));
        Assert.Equal(KernelStatus.InvalidArgument, e.Status);
        Assert.Contains("principio de la trayectoria", e.Detail, StringComparison.Ordinal);
    }

    [OcctFact]
    public void Helix_turns_the_right_way_and_tapers()
    {
        using var right = K.Helix(default, new Point3d(0, 0, 1), new Point3d(10, 0, 0), 4, 1, 0, leftHanded: false);
        using var left = K.Helix(default, new Point3d(0, 0, 1), new Point3d(10, 0, 0), 4, 1, 0, leftHanded: true);
        // Un cuarto de vuelta: a derechas sube girando hacia +Y; a izquierdas, hacia −Y.
        Assert.True(K.Bounds(right).Max.Y > 3);
        Assert.True(K.Bounds(left).Min.Y < -3);
        using var cone = K.Helix(default, new Point3d(0, 0, 1), new Point3d(10, 0, 0), 4, 20, 10 * Math.PI / 180, leftHanded: false);
        Assert.Equal(10 + 20 * Math.Tan(10 * Math.PI / 180), K.Bounds(cone).Max.X, 1);
    }

    [OcctFact]
    public void Loft_between_two_circles_is_a_cone_frustum()
    {
        using var a = K.Profile(Frame3d.XY, [new ProfileLoop([ProfileSegment.Circle(0, 0, 10)])], out int[] ea);
        using var b = K.Profile(Frame3d.XY with { Origin = new Point3d(0, 0, 30) }, [new ProfileLoop([ProfileSegment.Circle(0, 0, 5)])], out _);
        var (shape, h) = K.Loft([a, b], ruled: true);
        using (shape)
        using (h)
        {
            Assert.Equal(Math.PI * 30 / 3 * (100 + 50 + 25), K.MassProperties(shape).Volume, 1);
            Assert.NotEmpty(K.Generated(h, a, SubshapeKind.Edge, ea[0], shape, SubshapeKind.Face));
            Assert.Equal(0, K.Face(shape, K.Caps(h, shape, last: false).Single()).Centroid.Z, 6);
            Assert.Equal(30, K.Face(shape, K.Caps(h, shape, last: true).Single()).Centroid.Z, 6);
        }
    }

    [OcctFact]
    public void Loft_to_a_point_is_a_pyramid()
    {
        using var a = Square(Frame3d.XY, 0, 0, 10, out _);
        using var tip = K.Vertex(new Point3d(0, 0, 30));
        var (shape, h) = K.Loft([a, tip], ruled: true);
        using (shape)
        using (h)
            Assert.Equal(400 * 30 / 3.0, K.MassProperties(shape).Volume, 1);
    }

    [OcctFact]
    public void Bad_sweeps_and_lofts_are_errors_not_crashes()
    {
        using var profile = Square(Frame3d.XY, 0, 0, 5, out _);
        using var box = K.Box(default, 1, 1, 1);
        Assert.Throws<KernelException>(() => K.Sweep(profile, box, SweepOrientation.FollowPath, default, SweepTransition.Transformed, 1));
        Assert.Throws<KernelException>(() => K.Loft([profile], ruled: false));
        Assert.Throws<KernelException>(() => K.Helix(default, new Point3d(0, 0, 1), default, 1, 10, 0, false));
        Assert.Throws<KernelException>(() => K.Helix(default, new Point3d(0, 0, 1), new Point3d(1, 0, 0), 0, 10, 0, false));
        using var a = K.Box(default, 1, 1, 1);
        using var far = K.Box(new Point3d(50, 0, 0), 1, 1, 1);
        using var edges = K.Compound([K.Subshape(a, SubshapeKind.Edge, 1), K.Subshape(far, SubshapeKind.Edge, 1)]);
        Assert.Throws<KernelException>(() => K.Wire(edges));
    }
}
