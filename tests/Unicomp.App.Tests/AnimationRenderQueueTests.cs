// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.App.Services.Animation;
using Unicomp.Core.Animation;

namespace Unicomp.App.Tests;

public class AnimationRenderQueueTests
{
    [Fact]
    public async Task Jobs_added_while_rendering_run_in_the_same_pass()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-cola-" + Guid.NewGuid().ToString("N"));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            int count = 0;
            using var queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, token) =>
            {
                if (Interlocked.Increment(ref count) == 1)
                {
                    entered.Set();
                    Assert.True(release.Wait(TimeSpan.FromSeconds(10), token));
                }
            });
            queue.Enqueue(new(), [1]);
            var running = queue.StartAsync();
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                queue.Enqueue(new(), [2]);
            }
            finally { release.Set(); }
            await running;
            Assert.Equal(2, count);
            Assert.All(queue.Jobs, j => Assert.Equal(AnimationRenderState.Completed, j.State));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task Queue_persists_pending_jobs_and_runs_them_in_order_after_reopening()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-cola-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                queue.Enqueue(new AnimationExportRequest { Output = Path.Combine(folder, "uno"), Library = folder }, [1]);
                queue.Enqueue(new AnimationExportRequest { Output = Path.Combine(folder, "dos"), Library = folder }, [2]);
            }
            var outputs = new List<string>();
            using var reopened = await AnimationRenderQueue.OpenAsync(folder, (job, _, _) => outputs.Add(Path.GetFileName(job.Output)));
            await reopened.StartAsync();
            Assert.Equal(new[] { "uno", "dos" }, outputs);
            Assert.All(reopened.Jobs, j => Assert.Equal(AnimationRenderState.Completed, j.State));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Cancel_keeps_finished_pngs_and_resume_renders_only_missing_frames()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-" + Guid.NewGuid().ToString("N"));
        try
        {
            var plan = new AnimationRenderPlan(new() { Range = new(0, Time.TicksPerSecond / 10) }, 2, 2);
            using var stop = new CancellationTokenSource();
            int rendered = 0;
            byte[] Render(long ticks)
            {
                if (++rendered == 2) stop.Cancel();
                return new byte[16];
            }
            Assert.Throws<OperationCanceledException>(() => AnimationPngSequence.Run(plan, folder, "huella", Render, stop.Token));
            Assert.Single(Directory.GetFiles(folder, "cuadro_*.png"));
            Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
            rendered = 0;
            AnimationPngSequence.Run(plan, folder, "huella", _ => { rendered++; return new byte[16]; }, CancellationToken.None);
            Assert.Equal(2, rendered);
            Assert.Equal(3, Directory.GetFiles(folder, "cuadro_*.png").Length);
            Assert.Throws<InvalidOperationException>(() => AnimationPngSequence.Run(plan, folder, "otro montaje", _ => new byte[16], CancellationToken.None));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public void Resume_repairs_a_damaged_frame_and_keeps_other_user_files()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-" + Guid.NewGuid().ToString("N"));
        try
        {
            var plan = new AnimationRenderPlan(new() { Range = new(0, Time.TicksPerSecond / 30) }, 2, 2);
            AnimationPngSequence.Run(plan, folder, "huella", _ => new byte[16], CancellationToken.None);
            string frame = Assert.Single(Directory.GetFiles(folder, "cuadro_*.png"));
            File.WriteAllText(frame, "dañado");
            File.WriteAllText(Path.Combine(folder, "notas.txt"), "conservar");
            int rendered = 0;
            AnimationPngSequence.Run(plan, folder, "huella", _ => { rendered++; return new byte[16]; }, CancellationToken.None);
            Assert.Equal(1, rendered);
            Assert.Equal("conservar", File.ReadAllText(Path.Combine(folder, "notas.txt")));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }
}
