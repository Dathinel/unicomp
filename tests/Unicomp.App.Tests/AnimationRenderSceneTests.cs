// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Gpu;
using Unicomp.App.Services.Animation;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Animation;

namespace Unicomp.App.Tests;

public class AnimationRenderSceneTests
{
    [Fact]
    public void A_hidden_component_does_not_leave_its_reference_label_in_the_export()
    {
        string library = AnimationRenderLibrary.Directory;
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var request = new AnimationExportRequest { Library = library, Camera = [0, 0.1f, 0.2f, 0, 0, 0, 0.8f] };
        byte[] Render()
        {
            using var scene = new AnimationRenderScene(session, renderer, request);
            byte[] result = [];
            renderer.RenderOffline(320, 180, 0, 1, _ => scene.Prepare(0), _ => scene.Draw(), (_, pixels) => result = pixels, CancellationToken.None);
            return result;
        }
        byte[] empty = Render();
        var definition = session.Views.Catalog.Components.First(c => c.IsFixedResistor && c.File is not null);
        string reference = session.Views.AddComponent(definition.Id, free3D: new Core.Geometry.Vector3(0, 0, 0));
        string uid = session.Views.Circuit.Component(reference).Uid;
        session.Views.EditAnimation("Ocultar", model => AnimationEdit.InsertKey(model, uid, AnimProperties.Visible, 0, 0, 0));
        Assert.Equal(empty, Render());
    }

    [Fact]
    public void Offline_scene_shows_the_recorded_board_LED()
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        string library = AnimationRenderLibrary.Directory;
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        GuideReplay.Run(session, GuideJson.ReadFile(Path.Combine(root, "guias", "estacion-meteorologica.json")));
        var snapshot = live.Advance(0.02);
        var references = session.Views.Circuit.Components.Where(c => session.Views.Catalog.Get(c.DefinitionId).Electrical.Mcu?.BuiltinLed is not null).Select(c => c.Reference).ToHashSet();
        Assert.NotEmpty(references);
        var instance = session.Instances().First(i => references.Contains(i.Reference));
        var glb = Core.Geometry.GlbReader.Read(Path.Combine(library, session.Views.Catalog.Get(instance.DefinitionId).File!));
        string? ledNode = global::Unicomp.App.Views.Canvas.Logic.DeviceScene.BoardLedNode(glb);
        Assert.NotNull(ledNode);
        var ledMesh = Core.Geometry.TriangleMesh.FromGlb(glb, n => n == ledNode);
        Assert.NotEmpty(ledMesh.Positions);
        var target = System.Numerics.Vector3.Transform((ledMesh.Min + ledMesh.Max) / 2, instance.World);
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var scene = new AnimationRenderScene(session, renderer, new() { Library = library,
            Camera = [target.X, target.Y + 0.025f, target.Z + 0.015f, target.X, target.Y, target.Z, 0.6f] });
        byte[] Render(bool on)
        {
            byte[] result = [];
            renderer.RenderOffline(640, 360, 0, 1, _ =>
            {
                var camera = scene.Prepare(0);
                live.Replay = snapshot with { BoardLeds = on ? references : new HashSet<string>() };
                return camera;
            }, _ => scene.Draw(), (_, pixels) => result = pixels, CancellationToken.None);
            return result;
        }
        byte[] off = Render(false), on = Render(true);
        Assert.False(off.SequenceEqual(on));
        Assert.Equal(on, Render(true));
    }
}
