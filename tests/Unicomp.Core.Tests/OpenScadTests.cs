// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>
/// C8.4: una pieza de un .scad recuerda sus fuentes y sus variables y cambia de medida al cambiarlas. Sin OpenSCAD instalado corre
/// contra el OpenSCAD falso (tests\Unicomp.FakeOpenScad: la misma línea de órdenes, una caja de L × W × H); con OpenSCAD real (en
/// Program Files o en el PATH), además, contra él.
/// </summary>
public class OpenScadTests
{
    /// <summary>El openscad.exe falso, compilado junto a las pruebas.</summary>
    internal static string Fake
    {
        get
        {
            var output = new DirectoryInfo(AppContext.BaseDirectory);
            string config = output.Parent!.Name;
            return Path.Combine(output.Parent!.Parent!.Parent!.Parent!.FullName, "Unicomp.FakeOpenScad", "bin", config, output.Name, OpenScad.Executable);
        }
    }

    private static string ChasisScad => Path.Combine(Coins.Root, "chasis_impreso", "chasis.scad");

    [Fact]
    public void ElFalsoEstaCompilado() => Assert.True(File.Exists(Fake), Fake);

    [Fact]
    public async Task PiezaDeUnScad_CambiaDeMedidaAlCambiarUnaVariable()
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-scad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "lib"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "lib", "comun.scad"), "module caja(l, w, h) cube([l, w, h]);\n");
            File.WriteAllText(Path.Combine(dir, "soporte.scad"), "include <lib/comun.scad>\n/* [Medidas] */\n// largo de la base\nL = 40; // [10:200]\nW = 20;\nH = 5;\ncaja(L, W, H);\n");
            var (files, main) = OpenScad.Collect(Path.Combine(dir, "soporte.scad"));
            Assert.Equal("soporte.scad", main);
            Assert.Equal(["lib/comun.scad", "soporte.scad"], files.Keys.Order(StringComparer.Ordinal));

            var parameters = ScadCustomizer.Parse(System.Text.Encoding.UTF8.GetString(files[main]));
            var l = parameters.Single(p => p.Name == "L");
            Assert.Equal(("largo de la base", "Medidas", 10.0, 200.0), (l.Description, l.Group, l.Min!.Value, l.Max!.Value));

            var model = new MechanicsModel();
            var (mesh, warnings) = await OpenScad.RenderAsync(Fake, files, main, new Dictionary<string, string>());
            Assert.Single(warnings);
            var part = OpenScad.Add(model, "soporte", mesh, files, main, new Dictionary<string, string>(), Path.Combine(dir, "soporte.scad"));
            Assert.Equal(40, model.MeshOf(part)!.Size.X, 3);
            Assert.Equal("mecanica/scad/I1/soporte.scad", part.Scad!.Main);

            var (literal, error) = ScadCustomizer.Literal(l, "62,5");
            Assert.Null(error);
            var values = new Dictionary<string, string> { ["L"] = literal! };
            var (files2, main2) = OpenScad.Sources(model, part.Scad);
            Assert.Equal(files.Keys.Order(StringComparer.Ordinal), files2.Keys.Order(StringComparer.Ordinal));
            var (bigger, _) = await OpenScad.RenderAsync(Fake, files2, main2, values);
            var changed = OpenScad.Replace(model, part.Id, bigger, values);
            Assert.Equal(62.5, model.MeshOf(changed)!.Size.X, 3);
            Assert.Equal("62.5", changed.Scad!.Values["L"]);
            Assert.NotEqual(part.MeshFile, changed.MeshFile);
            Assert.True(model.Meshes.ContainsKey(part.MeshFile!), "la malla anterior sigue para deshacer");

            var (_, outOfRange) = ScadCustomizer.Literal(l, "500");
            Assert.Contains("entre", outOfRange, StringComparison.Ordinal);

            // El .unicomp lleva las fuentes y los valores: se reabre y se vuelve a generar sin el .scad original.
            Directory.Delete(dir, true);
            var a = new Assembly();
            a.Mechanics.Parts.AddRange(model.Parts);
            foreach (var (k, v) in model.Meshes) a.Mechanics.Meshes[k] = v;
            foreach (var (k, v) in model.Files) a.Mechanics.Files[k] = v;
            using var stream = new MemoryStream();
            UnicompFile.Save(stream, a, null);
            stream.Position = 0;
            var back = UnicompFile.Load(stream).Mechanics;
            var reopened = back.Parts.Single();
            Assert.Equal("62.5", reopened.Scad!.Values["L"]);
            var (files3, main3) = OpenScad.Sources(back, reopened.Scad);
            var (again, _) = await OpenScad.RenderAsync(Fake, files3, main3, reopened.Scad.Values);
            Assert.Equal(62.5, again.Size.X, 3);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task ErrorDeOpenScad_SeDiceConSuMensaje()
    {
        var files = new Dictionary<string, byte[]> { ["mala.scad"] = "fallar = true;\n"u8.ToArray() };
        var e = await Assert.ThrowsAsync<InvalidDataException>(() => OpenScad.RenderAsync(Fake, files, "mala.scad", new Dictionary<string, string>()));
        Assert.Contains("ERROR: Parser error", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AsignacionQueNoEsLiteral_SeRechazaAntesDeCorrerOpenScad()
    {
        var files = new Dictionary<string, byte[]> { ["a.scad"] = "L = 1;\n"u8.ToArray() };
        await Assert.ThrowsAsync<ArgumentException>(() => OpenScad.RenderAsync(Fake, files, "a.scad", new Dictionary<string, string> { ["L"] = "1; echo(1)" }));
    }

    [Fact]
    public void StlEntreLasFuentesDelScad_SeGuardaComoFuenteYNoComoMalla()
    {
        // import("perfil.stl") dentro del .scad: el .stl va con las fuentes; no es la malla de ninguna pieza y no tiene por qué ser un STL válido.
        var cube = new PartMesh([0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 0, 0, 10, 10, 0, 10, 10, 10, 10, 0, 10, 10],
            [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7]);
        var files = new Dictionary<string, byte[]> { ["pieza.scad"] = "import(\"perfil.stl\");\n"u8.ToArray(), ["perfil.stl"] = [1, 2, 3] };
        var a = new Assembly();
        var part = OpenScad.Add(a.Mechanics, "pieza", cube, files, "pieza.scad", new Dictionary<string, string>(), "pieza.scad");
        using var stream = new MemoryStream();
        UnicompFile.Save(stream, a, null);
        stream.Position = 0;
        var back = UnicompFile.Load(stream).Mechanics;
        Assert.Equal([1, 2, 3], back.Files[part.Scad!.Files.Single(f => f.EndsWith(".stl", StringComparison.Ordinal))]);
        Assert.Equal([part.MeshFile!], back.Meshes.Keys);
    }

    [Fact]
    public void Buscar_UsaLaPreferenciaOLaCarpetaDeProgramas()
    {
        string dir = Path.GetDirectoryName(Fake)!;
        Assert.Equal(Fake, OpenScad.Find(dir, programFiles: "", path: ""));
        Assert.Null(OpenScad.Find(Path.Combine(dir, "no-esta"), programFiles: "", path: ""));
    }

    /// <summary>
    /// La pieza de las monedas (C8.4): el chasis impreso del carro, de chasis.scad. Sus variables salen como en el Customizer (la pieza y el
    /// ancho del carro, con su comentario) y al pasar W de 120 a 130 en el inspector la pieza cambia de medida. Con el OpenSCAD falso la
    /// forma es una caja L × W; con el real, la pieza de verdad (que tiene que crecer 10 mm de ancho).
    /// </summary>
    [CoinsFact]
    public async Task PiezaDeLasMonedas_ElChasisCambiaDeAnchoDesdeSusVariables()
    {
        Assert.True(File.Exists(ChasisScad), ChasisScad);
        var (files, main) = OpenScad.Collect(ChasisScad);
        var parameters = ScadCustomizer.Parse(System.Text.Encoding.UTF8.GetString(files[main]));
        var pieza = parameters.Single(p => p.Name == "pieza");
        Assert.Equal(("\"ensamble\"", "Seleccion"), (pieza.Value, pieza.Group));
        var w = parameters.Single(p => p.Name == "W");
        Assert.Equal("120", w.Value);
        Assert.Contains("ancho", w.Description, StringComparison.Ordinal);
        Assert.DoesNotContain(parameters, p => p.Name.StartsWith('$') || p.Name == "rem_agujero");

        string exe = OpenScad.Find() ?? Fake;
        var values = new Dictionary<string, string> { ["pieza"] = "\"chasis\"" };
        var (before, _) = await OpenScad.RenderAsync(exe, files, main, values, TimeSpan.FromMinutes(10));
        values["W"] = ScadCustomizer.Literal(w, "130").Literal!;
        var (after, _) = await OpenScad.RenderAsync(exe, files, main, values, TimeSpan.FromMinutes(10));
        var grown = new[] { after.Size.X - before.Size.X, after.Size.Y - before.Size.Y, after.Size.Z - before.Size.Z };
        Assert.Contains(grown, d => Math.Abs(d - 10) < 0.5);
    }
}
