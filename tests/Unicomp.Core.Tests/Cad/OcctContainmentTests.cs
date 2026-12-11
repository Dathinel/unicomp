// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>Las pruebas que ocupan 8 núcleos corren solas: en paralelo, falseaban las de rendimiento (BenchmarkTests).</summary>
[CollectionDefinition("Kernel en 8 hilos", DisableParallelization = true)]
public sealed class KernelStressGroup;

/// <summary>Contención de fallos (diseno-cad.md C0.3) e hilos (C0.4): nada de lo que pase dentro de OCCT tumba el proceso.</summary>
[Collection("Kernel en 8 hilos")]
public class OcctContainmentTests
{
    private static OcctKernel K => Kernel.Occt;

    [OcctFact]
    public void OperacionImposible_DevuelveErrorYElKernelSigue()
    {
        using Solid cube = K.Box(new Point3d(0, 0, 0), 10, 10, 10);
        int[] all = Enumerable.Range(1, K.Count(cube, SubshapeKind.Edge)).ToArray();

        // Un radio de 6 en todas las aristas de un cubo de 10 no cabe (máximo 5).
        var e = Assert.Throws<KernelException>(() => K.Fillet(cube, all, 6));
        Assert.True(e.Status is KernelStatus.OperationFailed or KernelStatus.InvalidResult, e.Status.ToString());
        Assert.StartsWith("No se pudo redondear con radio 6 mm", e.Message, StringComparison.Ordinal);

        // El kernel sigue respondiendo y la entrada no cambió.
        Assert.Equal(1000, K.MassProperties(cube).Volume, 6);
        using Solid ok = K.Fillet(cube, all, 1);
        Assert.True(K.IsValid(ok));
    }

    [OcctFact]
    public void ArgumentosMalos_DanInvalidArgumentConMensaje()
    {
        Assert.Equal(KernelStatus.InvalidArgument, Assert.Throws<KernelException>(() => K.Box(new Point3d(0, 0, 0), -1, 10, 10)).Status);
        Assert.Equal(KernelStatus.InvalidArgument, Assert.Throws<KernelException>(() => K.Box(new Point3d(0, 0, 0), double.NaN, 10, 10)).Status);
        using Solid cube = K.Box(new Point3d(0, 0, 0), 10, 10, 10);
        var e = Assert.Throws<KernelException>(() => K.Fillet(cube, [13], 1));
        Assert.Equal(KernelStatus.InvalidArgument, e.Status);
        Assert.Equal("índice de arista fuera de rango", e.Detail);
        // Antes desbordaba la pila dentro de OCCT y tumbaba el proceso: se rechaza en la frontera.
        using Solid triangle = K.PolygonFace([new(0, 0, 0), new(4, 0, 0), new(4, 3, 0)]);
        Assert.Equal(KernelStatus.InvalidArgument, Assert.Throws<KernelException>(() => K.Prism(triangle, new Point3d(double.NaN, 0, 1))).Status);
        Assert.Equal(KernelStatus.InvalidArgument, Assert.Throws<KernelException>(() => K.Prism(triangle, new Point3d(0, 0, double.PositiveInfinity))).Status);
        Assert.Equal(KernelStatus.InvalidArgument, Assert.Throws<KernelException>(() => K.Translate(cube, new Point3d(1e12, 0, 0))).Status);
        Assert.Equal(KernelStatus.IoError, Assert.Throws<KernelException>(() => K.ReadStep(Path.Combine(Path.GetTempPath(), "no-existe-" + Guid.NewGuid() + ".step"))).Status);
    }

    [OcctFact]
    public void AccesoIndebidoDentroDeLaDll_SeContieneComoCrash()
    {
        var e = Assert.Throws<KernelException>(OcctKernel.DebugCrash);
        Assert.Equal(KernelStatus.Crash, e.Status);
        Assert.Contains("0xC0000005", e.Detail, StringComparison.Ordinal);
        Assert.Contains("guardar y reiniciar", e.Message, StringComparison.Ordinal);
        using Solid cube = K.Box(new Point3d(0, 0, 0), 2, 2, 2);
        Assert.Equal(8, K.MassProperties(cube).Volume, 9);
    }

    [OcctFact]
    public void MilEntradasDanadasODegeneradas_NingunaTumbaElProceso()
    {
        var random = new Random(20261115);
        double Any() => random.Next(8) switch
        {
            0 => 0,
            1 => -random.NextDouble() * 10,
            2 => double.NaN,
            3 => double.PositiveInfinity,
            4 => 1e-12,
            5 => 1e12,
            _ => random.NextDouble() * 20,
        };
        Point3d P() => new(Any(), Any(), Any());
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "danados-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        using Solid cube = K.Box(new Point3d(0, 0, 0), 10, 10, 10);
        using Solid face = K.PolygonFace([new(0, 0, 0), new(4, 0, 0), new(4, 3, 0)]);
        int ok = 0, failed = 0;
        var statuses = new Dictionary<KernelStatus, int>();
        try
        {
            for (int i = 0; i < 1000; i++)
            {
                try
                {
                    Solid? made = (i % 12) switch
                    {
                        0 => K.Box(P(), Any(), Any(), Any()),
                        1 => K.Cylinder(P(), P(), Any(), Any()),
                        2 => K.Sphere(P(), Any()),
                        3 => K.PolygonFace(Enumerable.Range(0, random.Next(0, 6)).Select(_ => random.Next(3) == 0 ? new Point3d(1, 1, 0) : P()).ToArray()),
                        4 => K.Fillet(cube, Enumerable.Range(0, random.Next(0, 5)).Select(_ => random.Next(-2, 15)).ToArray(), Any()),
                        5 => K.Chamfer(cube, Enumerable.Range(0, random.Next(0, 5)).Select(_ => random.Next(-2, 15)).ToArray(), Any()),
                        6 => K.Shell(cube, Enumerable.Range(0, random.Next(0, 7)).Select(_ => random.Next(-1, 8)).ToArray(), Any()),
                        7 => Combine(random, cube),
                        8 => K.Prism(random.Next(2) == 0 ? face : cube, P()),
                        9 => K.Revolve(face, P(), P(), Any()),
                        10 => K.Translate(cube, P()),
                        _ => K.ReadStep(Garbage(random, folder, i)),
                    };
                    if (made is not null)
                    {
                        _ = K.MassProperties(made);
                        made.Dispose();
                    }
                    ok++;
                }
                catch (KernelException e)
                {
                    failed++;
                    statuses[e.Status] = statuses.GetValueOrDefault(e.Status) + 1;
                    Assert.False(string.IsNullOrWhiteSpace(e.Message));
                }
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        Assert.Equal(1000, ok + failed);
        Assert.True(failed > 300, $"solo {failed} fallaron: las entradas no son lo bastante malas");
        Assert.True(ok > 100, $"solo {ok} salieron bien");
        Assert.Equal(1000, K.MassProperties(cube).Volume, 6);
    }

    private static Solid? Combine(Random random, Solid cube)
    {
        // Booleanas con caras coincidentes, tangentes, dentro, fuera y degeneradas.
        double[] offsets = [0, 10, 5, 1e-9, -10, 20];
        using Solid other = K.Box(new Point3d(offsets[random.Next(offsets.Length)], offsets[random.Next(offsets.Length)], 0), 10, 10, offsets[random.Next(1, 4)]);
        return K.Combine((BooleanOp)random.Next(3), cube, other);
    }

    private static string Garbage(Random random, string folder, int i)
    {
        string path = Path.Combine(folder, $"{i}.step");
        string head = "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION((''),'2;1');\nENDSEC;\nDATA;\n";
        switch (random.Next(4))
        {
            case 0:
                byte[] bytes = new byte[random.Next(0, 4096)];
                random.NextBytes(bytes);
                File.WriteAllBytes(path, bytes);
                break;
            case 1:
                File.WriteAllText(path, head);
                break;
            case 2:
                File.WriteAllText(path, head + "#1=MANIFOLD_SOLID_BREP('',#2);\n#2=CLOSED_SHELL('',(#3,#99));\n#3=ADVANCED_FACE('',(#1),#2,.T.);\nENDSEC;\nEND-ISO-10303-21;\n");
                break;
            default:
                File.WriteAllText(path, head + string.Concat(Enumerable.Range(1, 50).Select(n => $"#{n}=CARTESIAN_POINT('',(#{(n * 7) % 51},{random.NextDouble()},1.E400));\n")) + "ENDSEC;\nEND-ISO-10303-21;\n");
                break;
        }
        return path;
    }

    [OcctFact]
    public void OchoHilosDiezMilOperaciones_SinCarreras()
    {
        // Una «regeneración»: caja, cilindro, resta, redondeo y masa (5 operaciones); 2000 regeneraciones en 8 hilos.
        static (double Volume, double Area, int Faces) Regenerate(int variant)
        {
            double width = 30 + variant % 5;
            using Solid box = K.Box(new Point3d(0, 0, 0), width, 20, 10);
            using Solid drill = K.Cylinder(new Point3d(width / 2, 10, -1), new Point3d(0, 0, 1), 3 + variant % 3, 12);
            using Solid holed = K.Combine(BooleanOp.Cut, box, drill);
            int edge = Assert.Single(K.Find(holed, SubshapeKind.Edge, new Bounds3d(new Point3d(0, 0, 0), new Point3d(0, 0, 10))));
            using Solid part = K.Fillet(holed, [edge], 1.5);
            MassProperties m = K.MassProperties(part);
            return (m.Volume, m.Area, K.Count(part, SubshapeKind.Face));
        }

        var reference = Enumerable.Range(0, 15).ToDictionary(v => v, Regenerate);
        var mismatches = new ConcurrentBag<string>();
        var failures = new ConcurrentBag<Exception>();
        Thread[] threads = Enumerable.Range(0, 8).Select(t => new Thread(() =>
        {
            try
            {
                for (int i = t; i < 2000; i += 8)
                {
                    var got = Regenerate(i % 15);
                    if (got != reference[i % 15]) mismatches.Add($"{i}: {got} ≠ {reference[i % 15]}");
                }
            }
            catch (Exception e) when (e is KernelException or Xunit.Sdk.XunitException)
            {
                failures.Add(e);
            }
        })).ToArray();
        foreach (Thread thread in threads) thread.Start();
        foreach (Thread thread in threads) thread.Join();
        Assert.Empty(failures);
        Assert.Empty(mismatches);
    }
}
