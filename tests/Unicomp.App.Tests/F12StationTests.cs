// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.App.Services.Animation;
using Unicomp.App.Tests.Theme;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests;

public class F12StationTests
{
    [AgxFact]
    public void La_estacion_se_ensambla_en_diez_segundos_de_MP4_real()
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        var guide = GuideJson.ReadFile(Path.Combine(root, "guias", "estacion-meteorologica.json"));
        GuideReplay.Run(session, guide);
        var generated = AnimationGenerator.FromGuide(session, guide);
        Assert.True(generated.Targets > 0);
        AnimationGenerator.FromGuide(session, guide, 10.0 / (generated.Targets + 1));
        session.Views.Assembly.Animation!.Range = new(0, 10 * Time.TicksPerSecond);
        string before = AssemblyJson.Write(session.Views.Assembly);
        string folder = Path.Combine(Path.GetTempPath(), "ucf12-video-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try
        {
            string snapshot = Path.Combine(folder, "estacion.unicomp"), video = Path.Combine(folder, "montaje-10s.mp4");
            using (var stream = File.Create(snapshot)) UnicompFile.Save(stream, session.Views.Assembly, null);
            AnimationExporter.Export(new() { Snapshot = snapshot, Library = AnimationRenderLibrary.Directory, Output = video, Format = AnimationExportFormat.Mp4, Width = 320, Height = 180 }, null, CancellationToken.None);
            using var probe = AnimationRenderTests.Probe(video);
            var info = probe.RootElement.GetProperty("streams")[0];
            Assert.Equal("300", info.GetProperty("nb_read_frames").GetString());
            Assert.Equal("30/1", info.GetProperty("r_frame_rate").GetString());
            Assert.Equal(before, AssemblyJson.Write(session.Views.Assembly));
            if (Environment.GetEnvironmentVariable("UNICOMP_F12_EVIDENCE") is { Length: > 0 } evidence)
            { Directory.CreateDirectory(evidence); File.Copy(video, Path.Combine(evidence, "montaje-10s.mp4"), true); }
        }
        finally { Directory.Delete(folder, true); }
    }
}
