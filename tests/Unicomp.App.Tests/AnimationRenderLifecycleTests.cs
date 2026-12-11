// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Rodaje.Core.Timing;
using Unicomp.App.Services.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests;

public sealed class AnimationRenderLifecycleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Png_publication_recovery_repairs_missing_or_damaged_frames(bool missing)
    {
        string folder = Folder();
        try
        {
            var request = Request(folder, AnimationExportFormat.Png);
            AnimationRenderEntry job;
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                queue.Enqueue(request, Snapshot());
                job = Assert.Single(queue.Jobs);
                AnimationExporter.Export(job.Request, null, CancellationToken.None);
            }
            string frame = Path.Combine(request.Output, "cuadro_000001.png");
            byte[] expected = File.ReadAllBytes(frame);
            string intact = Path.Combine(request.Output, "cuadro_000002.png");
            DateTime stamp = File.GetLastWriteTimeUtc(intact);
            if (missing) File.Delete(frame); else File.WriteAllText(frame, "dañado");
            File.WriteAllText(Path.Combine(request.Output, "notas.txt"), "conservar");
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            await reopened.StartAsync();
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(reopened.Jobs).State);
            Assert.True(File.Exists(frame), "Debe reponer el cuadro perdido antes de completar.");
            Assert.Equal(expected, File.ReadAllBytes(frame));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(intact));
            Assert.Equal("conservar", File.ReadAllText(Path.Combine(request.Output, "notas.txt")));
            Assert.False(File.Exists(job.Request.PublicationJournal));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task Startup_cleans_a_video_interrupted_before_the_publication_journal(int format)
    {
        string folder = Folder();
        try
        {
            AnimationRenderEntry job;
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                queue.Enqueue(Request(folder, (AnimationExportFormat)format), [1]);
                job = Assert.Single(queue.Jobs);
            }
            string staging = Stage(folder, job);
            Assert.False(File.Exists(job.Request.PublicationJournal));
            string unrelated = Path.Combine(folder, ".unicomp-render-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(unrelated);
            File.WriteAllText(Path.Combine(unrelated, "user.mp4"), "ajeno");
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.False(Directory.Exists(staging));
            Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
            Assert.Equal("ajeno", File.ReadAllText(Path.Combine(unrelated, "user.mp4")));
            Assert.Single(reopened.Jobs);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Encoding_has_durable_staging_ownership_before_the_first_frame()
    {
        string folder = Folder();
        try
        {
            using var queue = await AnimationRenderQueue.OpenAsync(folder);
            queue.Enqueue(Request(folder, AnimationExportFormat.Gif), Snapshot());
            var job = Assert.Single(queue.Jobs);
            using var stop = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => AnimationExporter.Export(job.Request, _ =>
            {
                string receipt = job.Request.PublicationJournal + ".staging";
                Assert.True(File.Exists(receipt), "La propiedad debe persistirse antes de codificar.");
                Assert.True(Directory.Exists(File.ReadAllText(receipt)));
                stop.Cancel();
            }, stop.Token));
            Assert.Empty(Directory.GetDirectories(folder, ".unicomp-render-*"));
            Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Pause_and_close_do_not_wait_for_snapshot_or_retirement_io(bool close, bool retire)
    {
        string folder = Folder();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        bool block = false;
        var queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => { }, (path, bytes) =>
        {
            if (block) { entered.Set(); release.Wait(TimeSpan.FromSeconds(20)); }
            AnimationPngSequence.AtomicWrite(path, bytes);
        });
        try
        {
            queue.Enqueue(new(), [1]);
            if (retire) await queue.StartAsync();
            block = true;
            Task writing = Task.Factory.StartNew(() =>
            {
                if (retire) queue.RemoveFinished(); else queue.Enqueue(new(), [2]);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Task action = Task.Run(() => { if (close) queue.Dispose(); else queue.Cancel(); });
            try
            {
                Assert.Same(action, await Task.WhenAny(action, Task.Delay(1000)));
                if (close) Assert.False(queue.Shutdown.IsCompleted);
                Task view = Task.Run(() => Assert.Single(queue.Jobs));
                Assert.Same(view, await Task.WhenAny(view, Task.Delay(1000)));
                await view;
            }
            finally { release.Set(); await writing; await action; }
        }
        finally
        {
            release.Set(); queue.Dispose(); await queue.Shutdown;
            Directory.Delete(folder, true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Discard_removes_an_unrecoverable_job_and_only_its_owned_files(bool malformed)
    {
        string folder = Folder();
        try
        {
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                queue.Enqueue(Request(folder, AnimationExportFormat.Gif), [1]);
                var job = Assert.Single(queue.Jobs);
                string staging = Stage(folder, job);
                string source = Path.Combine(staging, Path.GetFileName(job.Request.Output));
                File.WriteAllText(source, "preparado");
                AnimationPublication.Prepare(job.Request.PublicationJournal!, staging, AnimationPublication.Move(source, job.Request.Output));
                if (malformed) File.WriteAllText(job.Request.PublicationJournal!, "{");
                else File.Delete(source);
                File.WriteAllText(job.Request.Output, "resultado anterior");
                await queue.StartAsync();
                Assert.Equal(AnimationRenderState.Failed, Assert.Single(queue.Jobs).State);
                queue.Discard(job.Id);
                Assert.Empty(queue.Jobs);
                Assert.False(File.Exists(job.Request.Snapshot));
                Assert.False(File.Exists(job.Request.PublicationJournal));
                Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
                Assert.False(Directory.Exists(staging));
                Assert.Equal("resultado anterior", File.ReadAllText(job.Request.Output));
            }
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Empty(reopened.Jobs);
            reopened.Enqueue(Request(folder, AnimationExportFormat.Gif), [2]);
            Assert.Single(reopened.Jobs);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Discard_is_resumed_on_startup_at_each_cleanup_boundary(int boundary)
    {
        string folder = Folder();
        try
        {
            AnimationRenderEntry job;
            string staging;
            bool failLastSave = false;
            int saves = 0;
            using (var queue = await AnimationRenderQueue.OpenAsync(folder, write: (path, bytes) =>
            {
                if (failLastSave && ++saves == 2) throw new IOException("Interrupción antes de confirmar la retirada");
                AnimationPngSequence.AtomicWrite(path, bytes);
            }))
            {
                queue.Enqueue(Request(folder, AnimationExportFormat.Gif), [1]);
                job = Assert.Single(queue.Jobs);
                staging = Stage(folder, job);
                File.WriteAllText(job.Request.PublicationJournal!, "{");
                File.WriteAllText(job.Request.Output, "publicado");
                using var held = boundary < 2 ? new FileStream(boundary == 0 ? Path.Combine(staging, "partial.video") : job.Request.Snapshot,
                    FileMode.Open, FileAccess.Read, FileShare.None) : null;
                failLastSave = boundary == 2;
                if (boundary == 2) Assert.Throws<IOException>(() => queue.Discard(job.Id));
                else
                {
                    queue.Discard(job.Id);
                    Assert.True(Assert.Single(queue.Jobs).CleanupPending);
                }
                Assert.Equal(AnimationRenderState.Discarding, Assert.Single(queue.Jobs).State);
            }
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Empty(reopened.Jobs);
            Assert.False(Directory.Exists(staging));
            Assert.False(File.Exists(job.Request.PublicationJournal));
            Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
            Assert.False(File.Exists(job.Request.Snapshot));
            Assert.Equal("publicado", File.ReadAllText(job.Request.Output));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Discard_rejects_a_job_still_using_its_snapshot()
    {
        string folder = Folder();
        using var entered = new ManualResetEventSlim();
        try
        {
            using var queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, token) =>
            {
                entered.Set();
                token.WaitHandle.WaitOne();
                token.ThrowIfCancellationRequested();
            });
            queue.Enqueue(Request(folder, AnimationExportFormat.Gif), [1]);
            var job = Assert.Single(queue.Jobs);
            Task running = queue.StartAsync();
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                Assert.Throws<InvalidOperationException>(() => queue.Discard(job.Id));
                Assert.True(File.Exists(job.Request.Snapshot));
            }
            finally { queue.Cancel(); await running; }
            queue.Discard(job.Id);
            Assert.Empty(queue.Jobs);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Invalid_staging_receipt_is_isolated_and_never_deletes_user_files()
    {
        string folder = Folder();
        try
        {
            AnimationRenderEntry job;
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                queue.Enqueue(Request(folder, AnimationExportFormat.Gif), [1]);
                job = Assert.Single(queue.Jobs);
            }
            string unrelated = Path.Combine(folder, "personal");
            Directory.CreateDirectory(unrelated);
            File.WriteAllText(Path.Combine(unrelated, "notas.txt"), "conservar");
            File.WriteAllText(job.Request.PublicationJournal + ".staging", unrelated);
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Equal(AnimationRenderState.Failed, Assert.Single(reopened.Jobs).State);
            reopened.Discard(job.Id);
            Assert.Empty(reopened.Jobs);
            Assert.Equal("conservar", File.ReadAllText(Path.Combine(unrelated, "notas.txt")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Failed_queue_save_does_not_publish_an_unpersisted_job()
    {
        string folder = Folder();
        try
        {
            using (var queue = await AnimationRenderQueue.OpenAsync(folder, write: (path, bytes) =>
            {
                if (Path.GetFileName(path) == "cola.json") throw new IOException("Disco lleno");
                AnimationPngSequence.AtomicWrite(path, bytes);
            }))
            {
                Assert.Throws<IOException>(() => queue.Enqueue(new(), [1]));
                Assert.Empty(queue.Jobs);
                Assert.Empty(Directory.GetFiles(folder, "*.unicomp"));
            }
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Empty(reopened.Jobs);
        }
        finally { Directory.Delete(folder, true); }
    }

    private static string Stage(string folder, AnimationRenderEntry job)
    {
        string staging = Path.Combine(folder, ".unicomp-render-" + Guid.NewGuid().ToString("N"));
        AnimationPngSequence.AtomicWrite(job.Request.PublicationJournal + ".staging", Encoding.UTF8.GetBytes(staging));
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "partial.video"), "incompleto");
        return staging;
    }

    private static AnimationExportRequest Request(string folder, AnimationExportFormat format) => new()
    {
        Output = Path.Combine(folder, format == AnimationExportFormat.Png ? "png" : "result.gif"),
        Format = format, Width = 32, Height = 32,
        Library = AnimationRenderLibrary.Directory,
    };

    private static byte[] Snapshot()
    {
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        session.Views.EditAnimation("Rango", model => model.Range = new(0, Time.TicksPerSecond / 5));
        using var stream = new MemoryStream();
        UnicompFile.Save(stream, session.Views.Assembly, null);
        return stream.ToArray();
    }

    private static string Folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-lifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
