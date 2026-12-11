// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>El kernel OCCT contra el cálculo a mano (diseno-cad.md C0.2): primitivas, booleanas, redondeo, chaflán, vaciado, revolución, masa, teselación y STEP.</summary>
public class OcctKernelTests
{
    private static OcctKernel K => Kernel.Occt;

    /// <summary>La arista vertical de la esquina (x, y) de una caja apoyada en z = 0 de altura <paramref name="height"/>.</summary>
    private static int VerticalEdge(Solid shape, double x, double y, double height) =>
        Assert.Single(K.Find(shape, SubshapeKind.Edge, new Bounds3d(new Point3d(x, y, 0), new Point3d(x, y, height))));

    private static void Near(double expected, double actual, double relative) =>
        Assert.True(Math.Abs(actual - expected) <= Math.Abs(expected) * relative, $"esperaba {expected:R}, salió {actual:R} (tolerancia {relative:P3})");

    [OcctFact]
    public void Version_EsOcct8()
    {
        Assert.StartsWith("OCCT 8.0.", K.Version, StringComparison.Ordinal);
    }

    [OcctFact]
    public void CuboDe10ConRedondeoDe1EnUnaArista_DaElVolumenDelDiseno()
    {
        using Solid cube = K.Box(new Point3d(0, 0, 0), 10, 10, 10);
        Assert.Equal(12, K.Count(cube, SubshapeKind.Edge));
        using Solid rounded = K.Fillet(cube, [VerticalEdge(cube, 10, 10, 10)], 1);

        // 1000 − (1 − π/4)·10 = 997,854 mm³ ± 0,01 % (diseno-cad.md C0.2).
        Near(1000 - (1 - Math.PI / 4) * 10, K.MassProperties(rounded).Volume, 1e-4);
        Assert.True(K.IsValid(rounded));
        Assert.Equal(7, K.Count(rounded, SubshapeKind.Face));
    }

    [OcctFact]
    public void CajaConAgujeroYRedondeos_VolumenMasaCentroYAreaComoAMano()
    {
        const double A = 40, B = 30, H = 10, Rh = 4, Rf = 2, Pla = 1.24;
        using Solid box = K.Box(new Point3d(0, 0, 0), A, B, H);
        using Solid drill = K.Cylinder(new Point3d(A / 2, B / 2, -1), new Point3d(0, 0, 1), Rh, H + 2);
        using Solid holed = K.Combine(BooleanOp.Cut, box, drill);
        int[] corners = [VerticalEdge(holed, 0, 0, H), VerticalEdge(holed, A, 0, H), VerticalEdge(holed, A, B, H), VerticalEdge(holed, 0, B, H)];
        using Solid part = K.Fillet(holed, corners, Rf);

        MassProperties m = K.MassProperties(part);
        double volume = A * B * H - Math.PI * Rh * Rh * H - 4 * (Rf * Rf - Math.PI * Rf * Rf / 4) * H;
        Near(volume, m.Volume, 1e-6);
        Near(volume / 1000 * Pla, m.Mass(Pla), 1e-6);
        Assert.Equal(A / 2, m.Center.X, 6);
        Assert.Equal(B / 2, m.Center.Y, 6);
        Assert.Equal(H / 2, m.Center.Z, 6);

        // Área: la caja, menos las dos bocas, más la pared del agujero; cada esquina cambia 2·Rf·H plano y dos esquinas
        // de Rf² − πRf²/4 en las tapas por un cuarto de cilindro de πRf/2·H.
        double area = 2 * (A * B + A * H + B * H) - 2 * Math.PI * Rh * Rh + 2 * Math.PI * Rh * H
            + 4 * (-2 * Rf * H - 2 * (Rf * Rf - Math.PI * Rf * Rf / 4) + Math.PI * Rf / 2 * H);
        Near(area, m.Area, 1e-6);

        Bounds3d bounds = K.Bounds(part);
        Assert.Equal(A, bounds.Size.X, 6);
        Assert.Equal(B, bounds.Size.Y, 6);
    }

    [OcctFact]
    public void CajaConAgujero_InerciaComoAMano()
    {
        // Prisma de 40×30×10 menos un cilindro pasante de r = 4 en el centro: Izz respecto al centro, por unidad de densidad.
        using Solid box = K.Box(new Point3d(0, 0, 0), 40, 30, 10);
        using Solid drill = K.Cylinder(new Point3d(20, 15, -1), new Point3d(0, 0, 1), 4, 12);
        using Solid holed = K.Combine(BooleanOp.Cut, box, drill);
        double mBox = 40 * 30 * 10, mHole = Math.PI * 16 * 10;
        double izz = mBox * (40 * 40 + 30 * 30) / 12 - mHole * 16 / 2;
        Near(izz, K.MassProperties(holed).Izz, 1e-6);
    }

    [OcctFact]
    public void Chaflan_Vaciado_ExtrusionYRevolucion()
    {
        using Solid cube = K.Box(new Point3d(0, 0, 0), 10, 10, 10);
        using Solid chamfered = K.Chamfer(cube, [VerticalEdge(cube, 0, 0, 10)], 1);
        Near(1000 - 0.5 * 10, K.MassProperties(chamfered).Volume, 1e-6);

        // Vaciado de un cubo de 20 sin la tapa de arriba, pared de 2: 20³ − 16·16·18.
        using Solid block = K.Box(new Point3d(0, 0, 0), 20, 20, 20);
        int top = Assert.Single(K.Find(block, SubshapeKind.Face, new Bounds3d(new Point3d(0, 0, 20), new Point3d(20, 20, 20))));
        using Solid cup = K.Shell(block, [top], 2);
        Near(8000 - 16 * 16 * 18, K.MassProperties(cup).Volume, 1e-6);
        Assert.True(K.IsValid(cup));

        // Perfil en L extruido 5: área 10·2 + 2·6 = 32.
        using Solid profile = K.PolygonFace([new(0, 0, 0), new(10, 0, 0), new(10, 2, 0), new(2, 2, 0), new(2, 8, 0), new(0, 8, 0)]);
        using Solid prism = K.Prism(profile, new Point3d(0, 0, 5));
        Near(32 * 5, K.MassProperties(prism).Volume, 1e-9);

        // Anillo: rectángulo de r 5..10 y z 0..4 revolucionado entera alrededor de Z.
        using Solid section = K.PolygonFace([new(5, 0, 0), new(10, 0, 0), new(10, 0, 4), new(5, 0, 4)]);
        using Solid ring = K.Revolve(section, new Point3d(0, 0, 0), new Point3d(0, 0, 1), 2 * Math.PI);
        Near(Math.PI * (100 - 25) * 4, K.MassProperties(ring).Volume, 1e-6);
    }

    [OcctFact]
    public void Teselacion_CerradaHaciaFueraYConCaras()
    {
        using Solid box = K.Box(new Point3d(0, 0, 0), 40, 30, 10);
        using Solid drill = K.Cylinder(new Point3d(20, 15, -1), new Point3d(0, 0, 1), 4, 12);
        using Solid part = K.Combine(BooleanOp.Cut, box, drill);
        SolidMesh mesh = K.Mesh(part, 0.01, 0.1);

        Assert.True(mesh.TriangleCount > 20);
        int faces = K.Count(part, SubshapeKind.Face);
        Assert.All(mesh.TriangleFaces, f => Assert.InRange(f, 1, faces));
        Assert.All(mesh.Indices, i => Assert.InRange(i, 0, mesh.VertexCount - 1));
        for (int v = 0; v < mesh.VertexCount; v++)
        {
            double n = Math.Sqrt(Math.Pow(mesh.Normals[3 * v], 2) + Math.Pow(mesh.Normals[3 * v + 1], 2) + Math.Pow(mesh.Normals[3 * v + 2], 2));
            Assert.Equal(1, n, 3);
        }

        // Volumen por el teorema de la divergencia: positivo y casi el exacto solo si los triángulos miran hacia fuera.
        double volume = 0;
        for (int t = 0; t < mesh.TriangleCount; t++)
        {
            System.Numerics.Vector3 P(int k) { int i = mesh.Indices[3 * t + k]; return new(mesh.Positions[3 * i], mesh.Positions[3 * i + 1], mesh.Positions[3 * i + 2]); }
            volume += System.Numerics.Vector3.Dot(P(0), System.Numerics.Vector3.Cross(P(1), P(2))) / 6.0;
        }
        Near(K.MassProperties(part).Volume, volume, 2e-3);
    }

    [OcctTheory]
    [InlineData(StepSchema.Ap214)]
    [InlineData(StepSchema.Ap242)]
    public void Step_IdaYVuelta_MismoVolumen(StepSchema schema)
    {
        // Carpeta con tildes y eñe: las rutas van en UTF-8 hasta OCCT.
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "año ñandú " + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, $"pieza-{schema}.step");
            using Solid box = K.Box(new Point3d(0, 0, 0), 40, 30, 10);
            using Solid drill = K.Cylinder(new Point3d(20, 15, -1), new Point3d(0, 0, 1), 4, 12);
            using Solid holed = K.Combine(BooleanOp.Cut, box, drill);
            using Solid part = K.Fillet(holed, [VerticalEdge(holed, 0, 0, 10)], 2);
            K.WriteStep(part, path, schema);

            string text = File.ReadAllText(path);
            Assert.Contains(schema == StepSchema.Ap242 ? "AP242" : "AUTOMOTIVE_DESIGN", text, StringComparison.OrdinalIgnoreCase);

            using Solid back = K.ReadStep(path);
            Assert.True(K.IsValid(back));
            Near(K.MassProperties(part).Volume, K.MassProperties(back).Volume, 1e-6);
            Assert.Equal(K.Count(part, SubshapeKind.Face), K.Count(back, SubshapeKind.Face));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [OcctFact]
    public void Copia_EsIndependienteYIgual()
    {
        using Solid cube = K.Box(new Point3d(1, 2, 3), 4, 5, 6);
        using Solid copy = K.Copy(cube);
        using Solid moved = K.Translate(copy, new Point3d(10, 0, 0));
        Assert.Equal(120, K.MassProperties(copy).Volume, 9);
        Assert.Equal(11, K.Bounds(moved).Min.X, 9);
        Assert.Equal(1, K.Bounds(cube).Min.X, 9);
    }
}
