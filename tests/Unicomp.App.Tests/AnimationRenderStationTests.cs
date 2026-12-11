// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Serialization;
using Rodaje.Core.Timing;
using Unicomp.App.Services.Animation;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests;

public class AnimationRenderStationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancelling_video_preserves_the_previous_output_and_removes_temporaries(bool gif)
    {
        string library = AnimationRenderLibrary.Directory;
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        session.Views.EditAnimation("Rango", model => model.Range = new(0, Time.TicksPerSecond));
        string folder = Path.Combine(Path.GetTempPath(), "uca3-cancelar-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string snapshot = Path.Combine(folder, "montaje.unicomp"), output = Path.Combine(folder, gif ? "video.gif" : "video.mp4");
            using (var stream = File.Create(snapshot)) UnicompFile.Save(stream, session.Views.Assembly, null);
            File.WriteAllText(output, "anterior");
            string previousTemporaryName = output + ".unicomp.tmp" + (gif ? ".gif" : ".mp4");
            File.WriteAllText(previousTemporaryName, "otro resultado terminado");
            using var stop = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => AnimationExporter.Export(new() { Snapshot = snapshot, Library = library,
                Output = output, Format = gif ? AnimationExportFormat.Gif : AnimationExportFormat.Mp4, Width = 320, Height = 180 }, _ => stop.Cancel(), stop.Token));
            Assert.Equal("anterior", File.ReadAllText(output));
            Assert.Equal("otro resultado terminado", File.ReadAllText(previousTemporaryName));
            Assert.Equal(3, Directory.GetFiles(folder).Length);
            Assert.Empty(Directory.GetDirectories(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Station_exports_png_mp4_and_an_editable_Rodaje_project_without_changing_the_assembly()
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        string library = AnimationRenderLibrary.Directory;
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        var guide = GuideJson.ReadFile(Path.Combine(root, "guias", "estacion-meteorologica.json"));
        GuideReplay.Run(session, guide);
        AnimationGenerator.FromGuide(session, guide);
        session.Views.Assembly.Animation!.Range = new(0, 2 * Time.TicksPerSecond);
        string before = AssemblyJson.Write(session.Views.Assembly);
        string folder = Path.Combine(Path.GetTempPath(), "uca3-estacion-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string snapshot = Path.Combine(folder, "montaje.unicomp");
            using (var stream = File.Create(snapshot)) UnicompFile.Save(stream, session.Views.Assembly, null);
            foreach (var format in new[] { AnimationExportFormat.Png, AnimationExportFormat.Mp4, AnimationExportFormat.Rodaje })
            {
                string output = format switch { AnimationExportFormat.Png => Path.Combine(folder, "png"), AnimationExportFormat.Mp4 => Path.Combine(folder, "video.mp4"), _ => Path.Combine(folder, "estacion.rodaje") };
                AnimationExporter.Export(new AnimationExportRequest { Snapshot = snapshot, Library = library, Output = output, Format = format }, null, CancellationToken.None);
            }
            Assert.Equal(60, Directory.GetFiles(Path.Combine(folder, "png"), "cuadro_*.png").Length);
            Assert.False(File.ReadAllBytes(Path.Combine(folder, "png", "cuadro_000001.png")).SequenceEqual(File.ReadAllBytes(Path.Combine(folder, "png", "cuadro_000060.png"))));
            using var probe = AnimationRenderTests.Probe(Path.Combine(folder, "video.mp4"));
            Assert.Equal("60", probe.RootElement.GetProperty("streams")[0].GetProperty("nb_read_frames").GetString());
            var project = ProjectSerializer.Deserialize(File.ReadAllText(Path.Combine(folder, "estacion.rodaje")));
            Assert.NotEmpty(project.Sequences[0].Markers);
            Assert.NotEmpty(project.Sequences[0].VideoTracks.Single(t => t.Name == "Rótulos").Clips);
            Assert.All(project.Media, m => Assert.True(File.Exists(m.ResolvePath(folder))));
            Assert.Equal(before, AssemblyJson.Write(session.Views.Assembly));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
