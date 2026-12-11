// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Cad;

/// <summary>
/// C8.1 y C8.2: un NEMA 17 de fabricante (de prueba, Nema17Sample) entra como subensamble de piezas modeladas con su forma, nombres,
/// colores y sitio; sale otra vez a STEP con lo mismo y vuelve a entrar igual; el .unicomp lleva los cuerpos importados.
/// </summary>
public class StepExchangeTests
{
    private static OcctKernel K => Kernel.Occt;

    // El antivirus puede tener el archivo recién escrito abierto un momento: un temporal que no se borra no es un fallo.
    private static void Forget(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
    }

    private static string Temp(string ext) => Path.Combine(Path.GetTempPath(), $"unicomp-c8-{Guid.NewGuid():N}{ext}");

    private static PartResult Regenerate(MechanicsModel model, MechPart part) =>
        new PartRegenerator(K, new PartCache()).Regenerate(model.FindDefinition(part.DefinitionId)!, PartContext.For(model, part));

    private static (MechanicsModel Model, List<MechPart> Parts, StepImportPlan Plan) ImportNema(StepSchema schema = StepSchema.Ap214)
    {
        string path = Temp(".step");
        try
        {
            Nema17Sample.Write(K, path, schema);
            var plan = StepExchange.Read(K, path);
            var model = new MechanicsModel();
            var parts = StepExchange.Add(model, plan);
            return (model, parts, plan);
        }
        finally
        {
            Forget(path);
        }
    }

    [OcctFact]
    public void Nema17_EntraComoSubensambleDePiezasConNombreColorYVolumen()
    {
        var (model, parts, plan) = ImportNema();
        Assert.Equal(2, plan.Assemblies);
        Assert.Equal(["Tapa delantera", "Estator", "Tapa trasera", "Eje", "Conector JST-PH"], parts.Select(p => p.Name));
        Assert.All(parts, p => Assert.Equal(Nema17Sample.Name, p.Group));
        Assert.All(parts, p => Assert.Equal(PartKind.Modeled, p.Kind));
        Assert.All(parts, p => Assert.Equal(Process.Bought, p.Process));
        Assert.Equal(5, model.PartDefinitions.Count);
        Assert.Equal(5, model.Files.Count);
        Assert.Equal("#1E1E1E", model.FindDefinition(parts[1].DefinitionId)!.Appearance);
        Assert.Contains("Acero 1045", parts[3].Notes, StringComparison.Ordinal);
        foreach (var p in parts)
        {
            var r = Regenerate(model, p);
            Assert.Equal(FeatureStatus.Ok, Assert.Single(r.Features).Status);
            Assert.Equal(Nema17Sample.Volumes[p.Name], K.MassProperties(r.Body!.Shape).Volume, 4);
        }
        Assert.Contains("5 piezas distintas y 5 instancias en el subensamblaje «17HS4401 (modelo de prueba)»", StepExchange.Summary(plan, parts[0].Group), StringComparison.Ordinal);
    }

    [OcctFact]
    public void Nema17_ElResalteConservaSuColorDeCaraAunqueSeTaladreLaTapa()
    {
        var (model, parts, _) = ImportNema();
        var front = parts[0];
        var def = model.FindDefinition(front.DefinitionId)!;
        Assert.Contains("#D8D8DC", def.Features[0].Param("faceColors"), StringComparison.Ordinal);
        var builder = new PartRegenerator(K, new PartCache());
        var before = builder.Regenerate(def, PartContext.For(model, front)).Body!;
        Assert.Single(PartRegenerator.FaceColors(def, before), c => c == Nema17Sample.BossColor);

        // Una operación detrás del cuerpo importado: un vaciado no, un corte por un plano por debajo de la tapa no toca el resalte.
        def.Features.Add(new Feature("F2", FeatureKinds.Split) { Name = "Partir" }.With("keep", "above").With("offset", "36").WithRefs("plane", TopoRef.Origin("xy")));
        var after = builder.Regenerate(def, PartContext.For(model, front));
        Assert.All(after.Features, f => Assert.Equal(FeatureStatus.Ok, f.Status));
        Assert.Single(PartRegenerator.FaceColors(def, after.Body!), c => c == Nema17Sample.BossColor);
    }

    [OcctFact]
    public void PiezaSinUbicacionDelStep_QuedaEnSuSitioConYArriba()
    {
        // Una pieza a (10, 20, 30) en el STEP (z arriba) va en la escena a (10, 30, −20) (y arriba), sin giro.
        var pose = StepExchange.ModeledPose([1, 0, 0, 10, 0, 1, 0, 20, 0, 0, 1, 30]);
        Assert.Equal(10, pose.Position.X, 4);
        Assert.Equal(30, pose.Position.Y, 4);
        Assert.Equal(-20, pose.Position.Z, 4);
        Assert.Equal(1, Math.Abs(pose.Qw), 5);
        var back = StepExchange.ModeledLocation(pose);
        double[] expected = [1, 0, 0, 10, 0, 1, 0, 20, 0, 0, 1, 30];
        for (int i = 0; i < 12; i++) Assert.Equal(expected[i], back[i], 4);
    }

    [OcctFact]
    public void GiroDelStep_IdaYVuelta()
    {
        // 90° alrededor de x en el STEP y traslación: la ubicación sale igual al exportar.
        double[] location = [1, 0, 0, 5, 0, 0, -1, -7, 0, 1, 0, 12];
        var back = StepExchange.ModeledLocation(StepExchange.ModeledPose(location));
        for (int i = 0; i < 12; i++) Assert.Equal(location[i], back[i], 4);
    }

    [OcctTheory]
    [InlineData(StepSchema.Ap214)]
    [InlineData(StepSchema.Ap242)]
    public void Nema17_SaleOtraVezAStepYVuelveConLoMismo(StepSchema schema)
    {
        var (model, parts, _) = ImportNema();
        var results = parts.ToDictionary(p => p.Id, p => Regenerate(model, p));
        string path = Temp(".step");
        try
        {
            var report = StepExchange.Write(K, model, path, schema, "Montaje de prueba", p => results.GetValueOrDefault(p.Id), _ => null);
            Assert.Equal(5, report.Exact);
            Assert.Equal(0, report.Meshes);
            var again = StepExchange.Read(K, path);
            Assert.Equal(["Tapa delantera", "Estator", "Tapa trasera", "Eje", "Conector JST-PH"], again.Parts.Select(p => p.Name));
            // La raíz del STEP de salida es el montaje: al volver a entrar, ese es el nombre del subensamblaje.
            Assert.Equal("Montaje de prueba", again.Group);
            var model2 = new MechanicsModel();
            var parts2 = StepExchange.Add(model2, again);
            for (int i = 0; i < parts.Count; i++)
            {
                Assert.Equal(model.FindDefinition(parts[i].DefinitionId)!.Appearance, model2.FindDefinition(parts2[i].DefinitionId)!.Appearance);
                Assert.Equal(Nema17Sample.Volumes[parts[i].Name], K.MassProperties(Regenerate(model2, parts2[i]).Body!.Shape).Volume, 4);
                Assert.Equal(parts[i].Pose.Position.X, parts2[i].Pose.Position.X, 3);
                Assert.Equal(parts[i].Pose.Position.Y, parts2[i].Pose.Position.Y, 3);
                Assert.Equal(parts[i].Pose.Position.Z, parts2[i].Pose.Position.Z, 3);
            }
            Assert.Contains("#D8D8DC", model2.FindDefinition(parts2[0].DefinitionId)!.Features[0].Param("faceColors"), StringComparison.Ordinal);
            Assert.Contains("Aluminio 6061", parts2[0].Notes, StringComparison.Ordinal);
        }
        finally
        {
            Forget(path);
        }
    }

    [OcctFact]
    public void PiezaMovidaYConCopias_SaleEnSuSitioConCadaCopia()
    {
        var (model, parts, _) = ImportNema();
        var shaft = parts[3];
        int at = model.Parts.IndexOf(shaft);
        var moved = MechanicsMesh.PoseOf(100, 0, 0, (new System.Numerics.Vector3(0, 1, 0), 90));
        model.Parts[at] = shaft with { Pose = moved, Quantity = 2, Copies = [MechanicsMesh.PoseOf(200, 0, 0)] };
        var r = Regenerate(model, model.Parts[at]);
        string path = Temp(".step");
        try
        {
            StepExchange.Write(K, model, path, StepSchema.Ap214, "", p => p.Id == shaft.Id ? r : null, _ => null, only: new HashSet<string> { shaft.Id });
            var again = StepExchange.Read(K, path);
            var part = Assert.Single(again.Parts);
            Assert.Equal(2, part.Instances.Count);
            var poses = part.Instances.Select(StepExchange.ModeledPose).ToList();
            Assert.Equal(100, poses[0].Position.X, 3);
            Assert.Equal(200, poses[1].Position.X, 3);
            var q = new System.Numerics.Quaternion(poses[0].Qx, poses[0].Qy, poses[0].Qz, poses[0].Qw);
            Assert.Equal(1, Math.Abs(System.Numerics.Quaternion.Dot(q, new System.Numerics.Quaternion(moved.Qx, moved.Qy, moved.Qz, moved.Qw))), 4);
        }
        finally
        {
            Forget(path);
        }
    }

    [OcctFact]
    public void PiezaDeMalla_SaleFacetadaEnAp214YTeseladaEnAp242()
    {
        var model = new MechanicsModel();
        var cube = new PartMesh([0, 0, 0, 10, 0, 0, 10, 10, 0, 0, 10, 0, 0, 0, 10, 10, 0, 10, 10, 10, 10, 0, 10, 10],
            [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7]);
        var part = MechanicsImport.Add(model, MechanicsImport.Checked("Cubo impreso", cube));
        var mesh = MechanicsMesh.FromPartMesh(cube, new System.Numerics.Vector4(0.5f, 0.25f, 1, 1));
        foreach (var schema in new[] { StepSchema.Ap214, StepSchema.Ap242 })
        {
            string path = Temp(".step");
            try
            {
                var report = StepExchange.Write(K, model, path, schema, "Malla", _ => null, p => p.Id == part.Id ? mesh : null);
                Assert.Equal(1, report.Meshes);
                Assert.Contains(schema == StepSchema.Ap242 ? "teselados" : "facetadas", report.Notes[^1], StringComparison.Ordinal);
                using var tree = K.ReadStepTree(path);
                var node = tree.Nodes.Single(n => n.IsPart);
                Assert.Equal("Cubo impreso", node.PartName);
                Assert.Equal(0x8040FF, node.Color);
                if (schema == StepSchema.Ap214) Assert.Equal(1000, K.MassProperties(node.Shape!).Volume, 3);
                else Assert.Equal(12, K.Mesh(node.Shape!).TriangleCount);
            }
            finally
            {
                Forget(path);
            }
        }
    }

    [OcctFact]
    public void PiezaModeladaSinRegenerar_NoSaleYSeDice()
    {
        var (model, _, _) = ImportNema();
        string path = Temp(".step");
        var e = Assert.Throws<InvalidOperationException>(() => StepExchange.Write(K, model, path, StepSchema.Ap214, "", _ => null, _ => null));
        Assert.Contains("No hay piezas", e.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(path));
    }

    [OcctFact]
    public void Unicomp_GuardaYAbreLosCuerposImportados()
    {
        var (model, parts, _) = ImportNema();
        var a = new Assembly();
        a.Mechanics.Parts.AddRange(model.Parts);
        a.Mechanics.PartDefinitions.AddRange(model.PartDefinitions);
        foreach (var (k, v) in model.Files) a.Mechanics.Files[k] = v;
        a.Mechanics.Files["cad/importado/huerfano.brep"] = [1, 2, 3];
        using var stream = new MemoryStream();
        UnicompFile.Save(stream, a, null);
        stream.Position = 0;
        var back = UnicompFile.Load(stream);
        Assert.Equal(5, back.Mechanics.Files.Count);
        Assert.False(back.Mechanics.Files.ContainsKey("cad/importado/huerfano.brep"));
        var shaft = back.Mechanics.Parts.Single(p => p.Name == "Eje");
        Assert.Equal(Nema17Sample.Volumes["Eje"], K.MassProperties(Regenerate(back.Mechanics, shaft).Body!.Shape).Volume, 4);
    }

    [OcctFact]
    public void CuerpoImportadoSinSuArchivo_QuedaEnRojoConQueHacer()
    {
        var (model, parts, _) = ImportNema();
        model.Files.Clear();
        var r = Regenerate(model, parts[0]);
        var f = Assert.Single(r.Features);
        Assert.Equal(FeatureStatus.Error, f.Status);
        Assert.Contains("vuelva a importar el STEP", f.Message, StringComparison.Ordinal);
    }

    [OcctFact]
    public void StepEnMetros_EntraPasadoAMm()
    {
        // El mismo NEMA 17 con la unidad de longitud cambiada a metros: cada pieza tiene que entrar 1000 veces más grande (10⁹ en volumen).
        string mm = Temp(".step"), m = Temp(".step");
        try
        {
            Nema17Sample.Write(K, mm);
            string text = File.ReadAllText(mm);
            Assert.Contains("SI_UNIT(.MILLI.,.METRE.)", text, StringComparison.Ordinal);
            File.WriteAllText(m, text.Replace("SI_UNIT(.MILLI.,.METRE.)", "SI_UNIT($,.METRE.)", StringComparison.Ordinal));
            var plan = StepExchange.Read(K, m);
            var shaft = plan.Parts.Single(p => p.Name == "Eje");
            Assert.Equal(Nema17Sample.Volumes["Eje"] * 1e9, shaft.Volume, Nema17Sample.Volumes["Eje"] * 1e9 * 1e-6);
        }
        finally
        {
            Forget(mm);
            Forget(m);
        }
    }

    [Theory]
    [InlineData(new double[] { 1, 0, 0, 5, 0, 0, -1, 0, 0, 1, 0, 3 }, true)]   // 90° y traslación
    [InlineData(new double[] { -1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 }, false)]  // simetría
    [InlineData(new double[] { 2, 0, 0, 0, 0, 0.5, 0, 0, 0, 0, 1, 0 }, false)] // estirado con det 1
    [InlineData(new double[] { 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 }, false)]   // cizalla con det 1
    public void SoloGiroYTraslacion_SonRigidos(double[] matrix, bool rigid) => Assert.Equal(rigid, StepExchange.IsRigid(matrix));

    [OcctFact]
    public void RaizConUbicacion_SeRechaza()
    {
        using var cube = K.Box(default, 10, 10, 10);
        var e = Assert.Throws<ArgumentException>(() => K.WriteStepTree([new(-1, true, "Cubo", [1, 0, 0, 5, 0, 1, 0, 0, 0, 0, 1, 0]) { Shape = cube }], Temp(".step")));
        Assert.Contains("raíz", e.Message, StringComparison.Ordinal);
    }

    [OcctFact]
    public void ImportarDosVeces_DaDosSubensamblajes()
    {
        string path = Temp(".step");
        try
        {
            Nema17Sample.Write(K, path);
            var model = new MechanicsModel();
            StepExchange.Add(model, StepExchange.Read(K, path));
            var second = StepExchange.Add(model, StepExchange.Read(K, path));
            Assert.All(second, p => Assert.Equal(Nema17Sample.Name + " 2", p.Group));
            Assert.Equal(10, model.PartDefinitions.Select(d => d.Id).Distinct().Count());
            Assert.Equal(10, model.Files.Count);
        }
        finally
        {
            Forget(path);
        }
    }
}
