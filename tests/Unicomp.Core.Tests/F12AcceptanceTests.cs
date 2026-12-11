// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Rodaje.Packages;
using Unicomp.Core.Cad;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class F12AcceptanceTests
{
    [Cad.OcctFact]
    public async Task Carcasa_nueva_CAD_detalle_PBR_catalogo_y_reapertura_editable()
    {
        var b = new Cad.PartBuilder(); b.Part.Name = "Carcasa de sensor F12"; b.Part.MaterialId = "pla-fdm";
        b.Extrude(b.Sketch(s => s.Rect(0, 0, 40, 30)), 18);
        var solid = b.Ok();
        string shell = b.Add(FeatureKinds.Shell, ("thickness", "2"));
        b.Refs(shell, "faces", b.FaceRef(solid, Cad.PartBuilder.FacesOf(solid, "cap-end")[0]));
        solid = b.Ok();
        Assert.InRange(Cad.PartBuilder.Volume(solid), 6500, 7000);
        var detail = EditMesh.Cube(2).Extrude(1, 1).Inset(1, .2f);
        detail = detail.Transform(Enumerable.Range(0, detail.Vertices.Count), Matrix4x4.CreateTranslation(5, 5, 19));
        b.Part.Detail = MeshDetail.FromMesh(detail);
        b.Part.Detail.Modifiers.Add(new(MeshModifierKind.LinearArray, 5, 5));
        b.Part.Surface = new() { Name = "PLA rojo", BaseColor = [.8f, .02f, .01f, 1], Roughness = .65f };
        string folder = Path.Combine(Path.GetTempPath(), "ucf12-carcasa-" + Guid.NewGuid().ToString("N"));
        try
        {
            var locations = PackageLocations.Under(folder);
            Assert.Empty(LibrarySet.Load(locations).Catalog.Components);
            var mesh = Cad.Kernel.Occt.Mesh(solid.Body!.Shape);
            string saved = OwnParts.Save(locations.Own, "carcasa-sensor-f12", b.Part, mesh, Cad.Kernel.Occt.SaveBrep(solid.Body.Shape),
                Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aJ6kAAAAASUVORK5CYII="));
            var library = LibrarySet.Load(locations); Assert.Empty(library.Errors);
            var component = Assert.Single(library.Catalog.Components); Assert.Equal(PackageOrigin.Own, component.Source!.Origin);
            var glb = GlbReader.Read(component.File!);
            Assert.Equal(.65f, glb.Materials[0].Roughness);
            Assert.True(glb.Meshes[0].Primitives[0].Indices.Length > mesh.Indices.Length);
            var reopened = AssemblyJson.Read(File.ReadAllText(Path.Combine(saved, "pieza.json"))).Mechanics.PartDefinitions[0];
            Assert.Equal(5, reopened.Detail!.Modifiers[0].Count);
            var regenerated = new PartRegenerator(Cad.Kernel.Occt, new PartCache()).Regenerate(reopened, new([]));
            Assert.False(regenerated.Blocks);
            Assert.Equal(Cad.PartBuilder.Volume(solid), Cad.PartBuilder.Volume(regenerated), 5);
            string? blender = BlenderBridge.Find();
            string render = Path.Combine(folder, "carcasa-cycles.png");
            if (blender is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                var image = await BlenderBridge.RenderAsync(blender, component.File!, render, 640, 480, null, timeout.Token);
                Assert.True(image.Rendered, image.Message);
                Assert.True(new FileInfo(render).Length > 1000);
            }
            if (Environment.GetEnvironmentVariable("UNICOMP_F12_EVIDENCE") is { Length: > 0 } evidence)
            {
                Directory.CreateDirectory(evidence);
                File.Copy(Path.Combine(saved, "modelo.glb"), Path.Combine(evidence, "carcasa-sensor.glb"), true);
                File.Copy(Path.Combine(saved, "pieza.json"), Path.Combine(evidence, "pieza.json"), true);
                if (File.Exists(render)) File.Copy(render, Path.Combine(evidence, "carcasa-cycles.png"), true);
            }
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
