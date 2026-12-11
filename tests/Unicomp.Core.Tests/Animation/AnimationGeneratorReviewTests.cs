// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.Core.Animation;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests.Animation;

/// <summary>Revisión ucreva2 de A2 (Devin, 22-nov): lo de las animaciones generadas (M4, M5, B6 y B15), cada caso visto fallar antes del arreglo.</summary>
public class AnimationGeneratorReviewTests
{
    private const long S = Time.TicksPerSecond;

    [Fact]
    public void The_turntable_gives_the_students_camera_back_to_their_marker_when_it_is_redone()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.Views.AddComponent("resistencia_330", free3D: new GVec(0, 0, 0));
        string mine = "";
        s.Views.EditAnimation("mi cámara", m =>
        {
            mine = AnimationEdit.AddCamera(m, "Mía").Id;
            AnimationEdit.BindCamera(m, 0, mine);
        });
        AnimationGenerator.Turntable(s, s.SceneBounds());
        Assert.NotEqual(mine, s.Views.Assembly.Animation!.Markers.Single(m => m.Time == 0).CameraId);
        // Rehacerlo dos veces no pierde de quién era el marcador (antes, la segunda vez ya no lo sabía).
        AnimationGenerator.Turntable(s, s.SceneBounds());
        AnimationGenerator.Turntable(s, s.SceneBounds());
        var model = s.Views.Assembly.Animation!;
        Assert.Equal(mine, model.Generated.Single().Params["previousCamera"]);
        Assert.Equal("Mía", model.Markers.Single(m => m.Time == 0).Name);
    }

    [Fact]
    public void Turning_the_guide_camera_by_hand_is_a_retouch_that_regenerating_reports()
    {
        var s = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var live = s.Live;
        var guide = GuideJson.ReadFile(Path.Combine(StudentTestSupport.Root, "guias", "estacion-meteorologica.json"));
        GuideReplay.Run(s, guide);
        AnimationGenerator.FromGuide(s, guide, 1);
        var model = s.Views.Assembly.Animation!;
        var camera = model.Cameras.Single(c => c.Name == "Guía").Id;
        var key = AnimationEdit.Keys(model).First(k => k.Target == camera && k.Property == AnimProperties.Rotation);
        s.Views.EditAnimation("girar la cámara", m => AnimationEdit.SetValue(m, key, 0.3));
        Assert.True(AnimationGenerator.FromGuide(s, guide, 1).Overwrote);
    }

    [Fact]
    public void A_connect_step_written_with_a_pin_alias_finds_its_wire()
    {
        var s = new EditorSession(StudentTestSupport.ExportedCatalog());
        string u = s.Views.AddComponent("ESP32_DevKit_30P", free3D: new GVec(-0.1f, 0, 0));
        // El cable guarda el nombre del catálogo (G12); la guía escribe el alias (GPIO12).
        s.Views.Connect3D(Terminal.Of(new PinRef(u, "G12")), Terminal.Of(new Hole("a", 10)), "rojo");
        var guide = new Guide
        {
            Title = "alias",
            Steps =
            [
                new GuideStep(GuideStepKind.Place, "Coloca el ESP32.", Reference: u, DefinitionId: "ESP32_DevKit_30P"),
                new GuideStep(GuideStepKind.Connect, "Cable de GPIO12 a a10.", From: $"{u}.GPIO12", To: "a10"),
            ],
        };
        var result = AnimationGenerator.FromGuide(s, guide);
        Assert.Equal(2, result.Targets);
        Assert.DoesNotContain("no están", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_part_id_with_a_comma_is_redone_and_not_piled_up()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.Views.EditMechanics("piezas", m =>
        {
            m.Parts.Add(new MechPart("BASE", "Base", PartKind.Imported));
            m.Parts.Add(new MechPart("Tapa,2", "Tapa", PartKind.Imported, new Pose(new GVec(0, 10, 0))));
        });
        AnimationGenerator.Explode(s, [new ExplodeStep("X1", ["Tapa,2"], new Point3d(0, 1, 0), 30)]);
        // Rehacer con otros pasos quita lo de antes: con la lista partida por la coma, «Tapa,2» se quedaba con sus claves viejas.
        AnimationGenerator.Explode(s, [new ExplodeStep("X1", ["BASE"], new Point3d(0, -1, 0), 30)]);
        Assert.Null(AnimationEdit.ActionOf(s.Views.Assembly.Animation!, "Tapa,2"));
    }
}
