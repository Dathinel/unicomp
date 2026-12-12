// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.App.Tests.Theme;
using Unicomp.App.Views.Guide.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.App.Tests.Views;

public sealed class GuideInteractionTests
{
    private static EditorSession LedSession()
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        var session = new EditorSession(CatalogJson.ReadFile(Path.Combine(root, "tests", "Unicomp.Core.Tests", "Datos", "catalogo.json")));
        session.OpenGuide(GuideJson.ReadFile(Path.Combine(root, "guias", "led-basico.json")));
        session.Analysis.GetAwaiter().GetResult();
        return session;
    }

    [Fact]
    public async Task Guide_place_button_survives_hover_refresh_and_places_the_step_component()
    {
        var session = LedSession();
        var panel = new GuidePanelRefresh();
        Func<bool>? button = null;
        void Rebuild() => button = () => session.GuidePlace();
        panel.Refresh(session, Rebuild);
        var pressed = button;
        var hole = new Hole("c", 10);
        var ray = new Ray(session.Board.Position(hole).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);
        session.MoveCursor(ray);
        panel.Refresh(session, Rebuild);
        Assert.Same(pressed, button);
        Assert.True(button!());
        Assert.Equal(EditorMode.Place, session.Mode);
        Assert.Equal("Resistencia_1k", session.Placing);
        Assert.Equal(hole, session.Ghost!.Anchor);
        panel.Refresh(session, Rebuild);
        Assert.Same(pressed, button);
        session.Click(ray);
        await session.Analysis;
        Assert.Equal(EditorMode.Select, session.Mode);
        Assert.Equal("Resistencia_1k", session.Views.Circuit.Component(session.Selected!).DefinitionId);
        Assert.Equal(hole, session.Views.Layout.PlacementOf(session.Selected!)!.Anchor);
        Assert.True(session.GuideProgress!.Done[0]);
        Assert.True(session.GuideNext());
        panel.Refresh(session, Rebuild);
        Assert.NotSame(pressed, button);
    }

    [Theory]
    [InlineData(1.8f, false)]
    [InlineData(0.5f, false)]
    [InlineData(0.5f, true)]
    public void Guide_camera_zooms_to_frame_marks_with_margin(float aspect, bool orthographic)
    {
        var camera = new OrbitCamera { Orthographic = orthographic };
        Vec3[] marks = [new(-0.008f, 0, 0), new(0.008f, 0.004f, 0.01f)];
        GuideCamera.Show(camera, marks, aspect);
        Assert.InRange(camera.Distance, OrbitCamera.MinDistance, 0.25f);
        foreach (var mark in marks)
        {
            var clip = Vector4.Transform(new Vector4(mark, 1), camera.View * camera.Projection(aspect));
            Assert.InRange(clip.X / clip.W, -0.93f, 0.93f);
            Assert.InRange(clip.Y / clip.W, -0.93f, 0.93f);
            Assert.InRange(clip.Z / clip.W, 0, 1);
        }
    }

    [Fact]
    public void Guide_camera_keeps_a_closer_distance_and_handles_single_or_no_marks()
    {
        var camera = new OrbitCamera { Distance = OrbitCamera.MinDistance };
        GuideCamera.Show(camera, [new(-0.1f, 0, 0), new(0.1f, 0, 0)], 1);
        Assert.Equal(OrbitCamera.MinDistance, camera.Distance);
        camera.Distance = 0.3f;
        GuideCamera.Show(camera, [Vec3.UnitX], 1);
        // Un solo hueco: se acerca, pero con la placa de alrededor a la vista.
        Assert.InRange(camera.Distance, 0.04f, 0.12f);
        Assert.Equal(Vec3.UnitX, camera.Target);
        GuideCamera.Show(camera, [], 1);
        Assert.Equal(Vec3.UnitX, camera.Target);
    }
}
