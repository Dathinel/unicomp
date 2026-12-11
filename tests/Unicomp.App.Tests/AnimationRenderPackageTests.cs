// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Rodaje.Packages;
using Unicomp.App.Gpu;
using Unicomp.App.Services;
using Unicomp.App.Services.Animation;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests;

[CollectionDefinition("Animation library environment", DisableParallelization = true)]
public sealed class AnimationLibraryEnvironment;

[Collection("Animation library environment")]
public sealed class AnimationRenderPackageTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Export_restores_models_from_installed_and_own_packages_and_detects_package_changes(bool own)
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-paquetes-" + Guid.NewGuid().ToString("N"));
        string? previous = Environment.GetEnvironmentVariable(AppDataPaths.OverrideVariable);
        Directory.CreateDirectory(folder);
        try
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, folder);
            string bundled = Path.Combine(folder, "biblioteca");
            Directory.CreateDirectory(bundled);
            var locations = PackageLocations.Under(Path.Combine(folder, "complementos"), [bundled]);
            string source = Path.Combine(AnimationRenderLibrary.Directory, "unicomp-basicos");
            string target = Path.Combine(own ? locations.Own : locations.Packages, "unicomp-basicos");
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
            var library = LibrarySet.Load(locations);
            Assert.Empty(library.Errors);
            var definition = library.Catalog.Get("Resistencia_4k7");
            Assert.Equal(own ? PackageOrigin.Own : PackageOrigin.Installed, definition.Source!.Origin);
            var session = new EditorSession(library.Catalog);
            using var live = session.Live;
            session.Views.AddComponent(definition.Id, free3D: new Core.Geometry.Vector3(0, 0, 0));
            session.Views.EditAnimation("Rango", model => model.Range = new(0, Time.TicksPerSecond / 30));
            string snapshot = Path.Combine(folder, "montaje.unicomp");
            using (var stream = File.Create(snapshot)) UnicompFile.Save(stream, session.Views.Assembly, null);
            using (var stream = File.OpenRead(snapshot)) session.Load(stream);
            Assert.Equal(definition.File, session.Views.Catalog.Get(definition.Id).File);
            Assert.NotNull(session.Views.Catalog.Get(definition.Id).ModelSha256);
            string output = Path.Combine(folder, "png");
            var request = new AnimationExportRequest { Snapshot = snapshot, Library = bundled, Output = output,
                Width = 64, Height = 64, Camera = [0, 0.02f, 0.03f, 0, 0, 0, 0.8f] };
            AnimationExporter.Export(request, null, CancellationToken.None);
            Assert.Single(Directory.GetFiles(output, "cuadro_*.png"));
            AnimationExporter.Export(request, _ => Assert.Fail("El cuadro completo no debe renderizarse otra vez."), CancellationToken.None);
            File.AppendAllText(Path.Combine(target, "catalogo.json"), "\n");
            Assert.Throws<InvalidOperationException>(() => AnimationExporter.Export(request, null, CancellationToken.None));
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, previous);
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void Mechanical_scene_loads_tables_from_bundled_packages()
    {
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        using var scene = new AnimationRenderScene(session, renderer,
            new() { Library = AnimationRenderLibrary.Directory, Mechanics = true });
        int frames = 0;
        renderer.RenderOffline(32, 32, 0, 1, _ => scene.Prepare(0), _ => scene.Draw(),
            (_, _) => frames++, CancellationToken.None);
        Assert.Equal(1, frames);
    }
}
