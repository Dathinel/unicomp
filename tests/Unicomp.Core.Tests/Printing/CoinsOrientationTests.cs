// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Printing;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Printing;

/// <summary>
/// Ronda C7, «terminado cuando»: las piezas impresas de las monedas, cada una en su sitio del ensamble (así no se le regala el marco de
/// la cama), dan la orientación que eligió Daniel a mano (la de su malla en salida/stl: +z de la malla arriba) o el veredicto dice por
/// qué otra.
/// </summary>
public class CoinsOrientationTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly Lazy<Assembly> Shipped = new(() =>
    {
        using var s = File.OpenRead(Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", CoinsMechanics.File));
        return UnicompFile.Load(s);
    });

    [Fact]
    public void Coin_parts_get_the_orientation_Daniel_chose_or_say_why_not()
    {
        var m = Shipped.Value.Mechanics;
        // Las de la maqueta usan la convención de su proyecto (CONVENCIONES.md): voladizo de 50° desde la vertical, puentes de 12 mm y zonas de menos de 5 mm.
        var printer = m.Printer with { OverhangAngle = 50, MaxBridge = 12, ShortOverhang = 5 };
        var parts = m.Parts.Where(p => p.Kind == PartKind.Imported && p.Process == Process.Fdm).GroupBy(p => p.MeshFile).Select(g => g.First()).ToList();
        int agree = 0;
        var disagree = new List<string>();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var p in parts)
        {
            var bed = m.MeshOf(p)!;
            var q = Quaternion.Normalize(new Quaternion(p.Pose.Qx, p.Pose.Qy, p.Pose.Qz, p.Pose.Qw));
            var placed = bed.Transformed(Matrix4x4.CreateFromQuaternion(q));
            var hand = Vector3.Transform(Vector3.UnitZ, q);
            var r = AutoOrient.Run(placed, hand, printer, p.Print);
            Assert.NotEmpty(r.Best);
            Assert.False(string.IsNullOrWhiteSpace(r.Verdict));
            if (p.Name == "F3") Assert.True(r.CurrentIsBest, r.Verdict); // el nodo de la autoprueba
            if (r.CurrentIsBest) agree++;
            else
            {
                // El porqué tiene que ser una cifra (soporte, apoyo, altura, islas, vuelco o esfuerzos), no «puntúa algo mejor».
                Assert.StartsWith("Mejor «", r.Verdict, StringComparison.Ordinal);
                Assert.DoesNotContain("puntúa algo mejor", r.Verdict, StringComparison.Ordinal);
                disagree.Add(string.Create(CultureInfo.InvariantCulture, $"{p.Name}: {r.Verdict} [mano {r.Current.Score:0.###}: {string.Join("; ", r.Current.Reasons)}] [mejor {r.Best[0].Score:0.###}: {string.Join("; ", r.Best[0].Reasons)}]"));
            }
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{agree} de {parts.Count} como a mano en {clock.Elapsed.TotalSeconds:0.#} s"));
        foreach (var d in disagree) output.WriteLine(d);
        Assert.True(agree >= 0.9 * parts.Count, $"{agree} de {parts.Count}");
    }
}
