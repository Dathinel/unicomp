// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.App.Services.Animation;

namespace Unicomp.App.Tests;

public sealed class AnimationRenderCleanupTests
{
    [Fact]
    public async Task Opening_returns_control_while_startup_retirement_is_blocked()
    {
        string folder = Folder();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var returned = new TaskCompletionSource<Task<AnimationRenderQueue>>(TaskCreationOptions.RunContinuationsAsynchronously);
        int caller = 0, writer = 0;
        Task? calling = null;
        try
        {
            var job = await Seed(folder);
            Persist(folder, job with { State = AnimationRenderState.Discarding });
            calling = Task.Factory.StartNew(() =>
            {
                caller = Environment.CurrentManagedThreadId;
                try
                {
                    returned.SetResult(AnimationRenderQueue.OpenAsync(folder, write: (path, bytes) =>
                    {
                        writer = Environment.CurrentManagedThreadId;
                        entered.Set();
                        Assert.True(release.Wait(TimeSpan.FromSeconds(20)));
                        AnimationPngSequence.AtomicWrite(path, bytes);
                    }));
                }
                catch (Exception ex) { returned.SetException(ex); }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            Assert.Same(returned.Task, await Task.WhenAny(returned.Task, Task.Delay(1000)));
            Assert.NotEqual(caller, writer);
            Assert.False((await returned.Task).IsCompleted);
        }
        finally
        {
            release.Set();
            if (calling is not null)
            {
                await calling;
                using var opened = await await returned.Task;
                Assert.Empty(opened.Jobs);
            }
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Unavailable_destination_keeps_ownership_until_it_returns()
    {
        string folder = Folder();
        try
        {
            var job = await Seed(folder);
            string destination = Path.GetDirectoryName(job.Request.Output)!;
            string staging = Stage(job);
            string absent = destination + "-desconectado";
            Directory.Move(destination, absent);
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                Assert.True(File.Exists(job.Request.PublicationJournal + ".staging"), "La ausencia del destino no acredita la limpieza.");
                Assert.Equal(AnimationRenderState.Paused, Assert.Single(queue.Jobs).State);
                Assert.True(Assert.Single(queue.Jobs).CleanupPending);
                Assert.Contains("pendiente de limpiar", Assert.Single(queue.Jobs).Error, StringComparison.OrdinalIgnoreCase);
            }
            Directory.Move(absent, destination);
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                Assert.False(Directory.Exists(staging));
                Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
                Assert.Null(Assert.Single(queue.Jobs).Error);
                Assert.False(Assert.Single(queue.Jobs).CleanupPending);
                Assert.True(File.Exists(job.Request.Snapshot));
            }
            using var again = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Equal(AnimationRenderState.Paused, Assert.Single(again.Jobs).State);
            Assert.Equal("ajeno", File.ReadAllText(Path.Combine(destination, "notas.txt")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Transient_cleanup_failure_can_resume_without_losing_the_snapshot(bool reopen)
    {
        string folder = Folder();
        AnimationRenderQueue? queue = null;
        try
        {
            var job = await Seed(folder);
            string staging = Stage(job);
            int rendered = 0;
            void Export(AnimationExportRequest request, Action<AnimationExportProgress>? progress, CancellationToken token)
            {
                Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(request.Snapshot));
                Assert.False(Directory.Exists(staging));
                rendered++;
            }
            using (var held = new FileStream(Path.Combine(staging, "partial.video"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                queue = await AnimationRenderQueue.OpenAsync(folder, Export);
                Assert.Equal(AnimationRenderState.Paused, Assert.Single(queue.Jobs).State);
                Assert.Contains("pendiente de limpiar", Assert.Single(queue.Jobs).Error, StringComparison.OrdinalIgnoreCase);
                await queue.StartAsync();
                Assert.Equal(0, rendered);
                Assert.Equal(AnimationRenderState.Paused, Assert.Single(queue.Jobs).State);
                Assert.True(File.Exists(job.Request.PublicationJournal + ".staging"));
                queue.Enqueue(new() { Output = Path.Combine(folder, "otro.gif") }, [4]);
                queue.Discard(queue.Jobs.Single(j => j.Id != job.Id).Id);
            }
            if (reopen)
            {
                queue.Dispose();
                await queue.Shutdown;
                queue = await AnimationRenderQueue.OpenAsync(folder, Export);
            }
            await queue.StartAsync();
            Assert.Equal(1, rendered);
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(queue.Jobs).State);
            Assert.Null(Assert.Single(queue.Jobs).Error);
            Assert.False(Assert.Single(queue.Jobs).CleanupPending);
            Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
        }
        finally
        {
            if (queue is not null) { queue.Dispose(); await queue.Shutdown; }
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Completed_job_remains_completed_until_locked_cleanup_can_finish()
    {
        string folder = Folder();
        try
        {
            var job = await Seed(folder);
            string staging = Stage(job);
            Persist(folder, job with { State = AnimationRenderState.Completed });
            File.WriteAllText(job.Request.Output, "publicado");
            using (var held = new FileStream(Path.Combine(staging, "partial.video"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                for (int opening = 0; opening < 2; opening++)
                {
                    using var queue = await AnimationRenderQueue.OpenAsync(folder);
                    Assert.Equal(AnimationRenderState.Completed, Assert.Single(queue.Jobs).State);
                    Assert.True(Assert.Single(queue.Jobs).CleanupPending);
                    Assert.True(File.Exists(job.Request.PublicationJournal + ".staging"));
                }
            }
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(reopened.Jobs).State);
            Assert.False(Assert.Single(reopened.Jobs).CleanupPending);
            Assert.False(Directory.Exists(staging));
            Assert.Equal("publicado", File.ReadAllText(job.Request.Output));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Discard_keeps_missing_destination_receipt_and_retries_on_opening()
    {
        string folder = Folder();
        try
        {
            var job = await Seed(folder);
            string destination = Path.GetDirectoryName(job.Request.Output)!;
            string staging;
            string absent = destination + "-desconectado";
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                staging = Stage(job);
                Directory.Move(destination, absent);
                queue.Discard(job.Id);
                Assert.Equal(AnimationRenderState.Discarding, Assert.Single(queue.Jobs).State);
                Assert.True(Assert.Single(queue.Jobs).CleanupPending);
            }
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                Assert.Equal(AnimationRenderState.Discarding, Assert.Single(queue.Jobs).State);
                Assert.True(File.Exists(job.Request.PublicationJournal + ".staging"));
                Assert.True(File.Exists(job.Request.Snapshot));
            }
            Directory.Move(absent, destination);
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Empty(reopened.Jobs);
            Assert.False(Directory.Exists(staging));
            Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
            Assert.False(File.Exists(job.Request.Snapshot));
            Assert.Equal("ajeno", File.ReadAllText(Path.Combine(destination, "notas.txt")));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Publication_cleanup_retries_without_exporting_the_published_video_again(bool reopen)
    {
        string folder = Folder();
        AnimationRenderQueue? queue = null;
        try
        {
            var job = await Seed(folder);
            string staging = Stage(job);
            string prepared = Path.Combine(staging, Path.GetFileName(job.Request.Output));
            File.WriteAllText(prepared, "publicado");
            AnimationPublication.Prepare(job.Request.PublicationJournal!, staging, AnimationPublication.Move(prepared, job.Request.Output));
            queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => Assert.Fail("No debe recodificar."));
            using (var held = new FileStream(Path.Combine(staging, "partial.video"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                await queue.StartAsync();
                Assert.Equal(AnimationRenderState.Paused, Assert.Single(queue.Jobs).State);
                Assert.True(Assert.Single(queue.Jobs).CleanupPending);
                Assert.True(File.Exists(job.Request.PublicationJournal));
                Assert.True(File.Exists(job.Request.PublicationJournal + ".staging"));
                Assert.Equal("publicado", File.ReadAllText(job.Request.Output));
            }
            if (reopen)
            {
                queue.Dispose();
                await queue.Shutdown;
                queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => Assert.Fail("No debe recodificar."));
                Assert.False(Assert.Single(queue.Jobs).CleanupPending);
                Assert.False(Directory.Exists(staging));
                Assert.True(File.Exists(job.Request.PublicationJournal));
            }
            await queue.StartAsync();
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(queue.Jobs).State);
            Assert.False(Assert.Single(queue.Jobs).CleanupPending);
            Assert.False(File.Exists(job.Request.PublicationJournal));
            Assert.False(Directory.Exists(staging));
        }
        finally
        {
            if (queue is not null) { queue.Dispose(); await queue.Shutdown; }
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Missing_staging_in_accessible_destination_is_already_clean()
    {
        string folder = Folder();
        try
        {
            var job = await Seed(folder);
            string staging = Stage(job);
            Directory.Delete(staging, true);
            for (int opening = 0; opening < 2; opening++)
            {
                using var queue = await AnimationRenderQueue.OpenAsync(folder);
                Assert.Equal(AnimationRenderState.Paused, Assert.Single(queue.Jobs).State);
                Assert.False(Assert.Single(queue.Jobs).CleanupPending);
                Assert.False(File.Exists(job.Request.PublicationJournal + ".staging"));
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Locked_orphan_cleanup_keeps_its_snapshot_for_the_next_opening()
    {
        string folder = Folder();
        try
        {
            var job = await Seed(folder);
            AnimationPngSequence.AtomicWrite(Path.Combine(folder, "cola.json"),
                JsonSerializer.SerializeToUtf8Bytes(new List<AnimationRenderEntry>(), AnimationQueueJson.Default.ListAnimationRenderEntry));
            File.WriteAllText(job.Request.PublicationJournal!, "{}");
            using (var held = new FileStream(job.Request.PublicationJournal!, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                using var queue = await AnimationRenderQueue.OpenAsync(folder);
                Assert.Empty(queue.Jobs);
                Assert.True(File.Exists(job.Request.Snapshot));
                Assert.True(File.Exists(job.Request.PublicationJournal));
            }
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Empty(reopened.Jobs);
            Assert.False(File.Exists(job.Request.Snapshot));
            Assert.False(File.Exists(job.Request.PublicationJournal));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Completing_keeps_success_when_the_publication_journal_is_locked()
    {
        string folder = Folder();
        FileStream? held = null;
        try
        {
            var job = await Seed(folder);
            using (var queue = await AnimationRenderQueue.OpenAsync(folder, (request, _, _) =>
            {
                File.WriteAllText(request.Output, "publicado");
                AnimationPublication.Prepare(request.PublicationJournal!, null);
                held = new FileStream(request.PublicationJournal!, FileMode.Open, FileAccess.Read, FileShare.None);
            }))
            {
                await queue.StartAsync();
                Assert.Equal(AnimationRenderState.Completed, Assert.Single(queue.Jobs).State);
                Assert.True(Assert.Single(queue.Jobs).CleanupPending);
                Assert.True(File.Exists(job.Request.PublicationJournal));
            }
            held!.Dispose();
            using var reopened = await AnimationRenderQueue.OpenAsync(folder);
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(reopened.Jobs).State);
            Assert.False(Assert.Single(reopened.Jobs).CleanupPending);
            Assert.False(File.Exists(job.Request.PublicationJournal));
            Assert.Equal("publicado", File.ReadAllText(job.Request.Output));
        }
        finally { held?.Dispose(); Directory.Delete(folder, true); }
    }

    private static async Task<AnimationRenderEntry> Seed(string folder)
    {
        string destination = Path.Combine(folder, "destino");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "notas.txt"), "ajeno");
        using var queue = await AnimationRenderQueue.OpenAsync(folder);
        queue.Enqueue(new() { Output = Path.Combine(destination, "result.gif"), Format = AnimationExportFormat.Gif }, [1, 2, 3]);
        var job = Assert.Single(queue.Jobs);
        Persist(folder, job with { State = AnimationRenderState.Rendering });
        return job;
    }

    private static void Persist(string folder, AnimationRenderEntry job) =>
        AnimationPngSequence.AtomicWrite(Path.Combine(folder, "cola.json"),
            JsonSerializer.SerializeToUtf8Bytes(new List<AnimationRenderEntry> { job }, AnimationQueueJson.Default.ListAnimationRenderEntry));

    private static string Stage(AnimationRenderEntry job)
    {
        string staging = AnimationPublication.CreateStaging(job.Request.PublicationJournal!, job.Request);
        File.WriteAllText(Path.Combine(staging, "partial.video"), "incompleto");
        return staging;
    }

    private static string Folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-cleanup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
