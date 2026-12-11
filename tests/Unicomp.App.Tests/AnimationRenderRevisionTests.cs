// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.App.Gpu;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Serialization;
using Unicomp.App.Services.Animation;
using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests;

public sealed class AnimationRenderRevisionTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Rodaje_publication_recovers_at_each_boundary(int boundary)
    {
        string folder = Folder();
        try
        {
            string output = Path.Combine(folder, "project.rodaje"), staging = Path.Combine(folder, ".unicomp-render-" + Guid.NewGuid().ToString("N"));
            string journal;
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                queue.Enqueue(new() { Output = output, Format = AnimationExportFormat.Rodaje }, [1]);
                journal = queue.Jobs[0].Request.PublicationJournal!;
            }
            Directory.CreateDirectory(Path.Combine(staging, "video"));
            File.WriteAllText(Path.Combine(staging, "video", "shot.mp4"), "video completo");
            File.WriteAllText(Path.Combine(staging, "project.rodaje"), "proyecto completo");
            AnimationPublication.Prepare(journal, staging,
                AnimationPublication.Move(Path.Combine(staging, "video"), Path.Combine(folder, "video"), true),
                AnimationPublication.Move(Path.Combine(staging, "project.rodaje"), output));
            if (boundary >= 1) Directory.Move(Path.Combine(staging, "video"), Path.Combine(folder, "video"));
            if (boundary >= 2) File.Move(Path.Combine(staging, "project.rodaje"), output);
            if (boundary >= 3) AnimationPublication.Recover(journal);
            string queuePath = Path.Combine(folder, "cola.json");
            File.WriteAllText(queuePath, File.ReadAllText(queuePath).Replace("\"State\": 0", "\"State\": 1", StringComparison.Ordinal));
            using var reopened = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => throw new InvalidOperationException("No recodificar"));
            await reopened.StartAsync();
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(reopened.Jobs).State);
            Assert.Equal("video completo", File.ReadAllText(Path.Combine(folder, "video", "shot.mp4")));
            Assert.Equal("proyecto completo", File.ReadAllText(output));
            Assert.False(Directory.Exists(staging));
            Assert.False(File.Exists(journal));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Snapshot_writer_runs_off_the_calling_thread_and_persists_before_completion()
    {
        string folder = Folder();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            using var queue = await AnimationRenderQueue.OpenAsync(folder);
            int caller = Environment.CurrentManagedThreadId, writer = caller;
            Task adding = queue.EnqueueAsync(new(), stream =>
            {
                writer = Environment.CurrentManagedThreadId;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(10));
                stream.WriteByte(42);
            });
            try
            {
                Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
                Assert.NotEqual(caller, writer);
                Assert.False(adding.IsCompleted);
                Assert.Empty(queue.Jobs);
            }
            finally { release.Set(); await adding; }
            Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(Assert.Single(queue.Jobs).Request.Snapshot));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Retiring_terminal_jobs_removes_snapshots_and_restores_capacity_after_reopening()
    {
        string folder = Folder();
        try
        {
            using (var queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => { }))
            {
                // El límite se ejercita sin generar 1000 renders ni llenar el disco de vídeo.
                for (int i = 0; i < 1000; i++) queue.Enqueue(new(), [1]);
                await queue.StartAsync();
                queue.RemoveFinished();
                Assert.Empty(queue.Jobs);
                Assert.Empty(Directory.GetFiles(folder, "*.unicomp"));
            }
            using var reopened = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => { });
            reopened.Enqueue(new(), [2]);
            await reopened.StartAsync();
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(reopened.Jobs).State);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public unsafe void Partial_asset_upload_releases_already_created_gpu_buffers()
    {
        string library = Library();
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        var allocated = new List<GpuMesh>();
        int calls = 0;
        GpuMesh Upload(TriangleMesh mesh)
        {
            if (++calls == 3) throw new InvalidOperationException("GPU simulada sin memoria");
            var result = renderer.Upload(mesh);
            allocated.Add(result);
            return result;
        }
        using var scene = new AnimationRenderScene(session, renderer, new() { Library = library }, upload: Upload);
        Assert.Throws<InvalidOperationException>(() => scene.Get("Servo_SG90"));
        Assert.Equal(2, allocated.Count);
        Assert.All(allocated, mesh => { Assert.True(mesh.Vertices == null); Assert.True(mesh.Indices == null); });
        Assert.NotNull(scene.Get("Servo_SG90"));
    }

    [Fact]
    public unsafe void Partial_trail_constructor_releases_already_created_gpu_buffers()
    {
        string library = Library();
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        session.Views.EditAnimation("Trayectorias", model =>
        {
            model.Generated.Add(new() { Kind = GeneratedKind.Explode, Params = new() { ["targets"] = "a\nb" } });
            foreach (string target in new[] { "a", "b" })
            {
                AnimationEdit.InsertKey(model, target, AnimProperties.Location, 0, 0, 0);
                AnimationEdit.InsertKey(model, target, AnimProperties.Location, 0, Rodaje.Core.Timing.Time.TicksPerSecond, 20);
            }
        });
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        GpuMesh? first = null;
        GpuMesh Upload(TriangleMesh mesh)
        {
            if (first is not null) throw new InvalidOperationException("Segunda trayectoria");
            return first = renderer.Upload(mesh);
        }
        Assert.Throws<InvalidOperationException>(() => new AnimationRenderScene(session, renderer, new() { Library = library, Trails = true }, upload: Upload));
        Assert.NotNull(first);
        Assert.True(first.Vertices == null);
        Assert.True(first.Indices == null);
    }

    [Fact]
    public async Task Scene_waits_for_pending_analysis_and_can_cancel_that_wait()
    {
        string library = Library();
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        await session.Analysis;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        session.Analyzed += () => { entered.Set(); release.Wait(TimeSpan.FromSeconds(10)); };
        using var snapshot = new MemoryStream();
        UnicompFile.Save(snapshot, session.Views.Assembly, null);
        snapshot.Position = 0;
        session.Load(snapshot);
        Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
        using var stop = new CancellationTokenSource();
        try
        {
            await Task.Run(() =>
            {
                using var gpu = GpuDevice.Create();
                using var renderer = new SceneRenderer(gpu);
                stop.Cancel();
                Assert.ThrowsAny<OperationCanceledException>(() => new AnimationRenderScene(session, renderer, new() { Library = library }, cancellationToken: stop.Token));
                Assert.Throws<OperationCanceledException>(() => session.Part.Regenerate(new(), cancellationToken: stop.Token));
            });
        }
        finally { release.Set(); await session.Analysis; }
    }

    private static string Library() => AnimationRenderLibrary.Directory;

    [Fact]
    public void Recorded_warning_icons_remain_visible_with_frozen_static_analysis()
    {
        string library = Library();
        var session = new EditorSession(AnimationRenderLibrary.Load());
        using var live = session.Live;
        using var gpu = GpuDevice.Create();
        using var renderer = new SceneRenderer(gpu);
        // La escena fija los avisos del circuito vacío; el aviso posterior solo procede de la toma.
        using var scene = new AnimationRenderScene(session, renderer, new() { Library = library,
            Camera = [0, 0.08f, 0.15f, 0, 0, 0, 0.8f] });
        string definition = session.Views.Catalog.Components.First(c => c.IsFixedResistor && c.File is not null).Id;
        string reference = session.Views.AddComponent(definition, free3D: new Core.Geometry.Vector3(0, 0, 0));
        var snapshot = live.Advance(0.01);
        byte[] Render(bool warning)
        {
            byte[] result = [];
            renderer.RenderOffline(320, 180, 0, 1, _ =>
            {
                var camera = scene.Prepare(0);
                live.Replay = snapshot with { Warnings = warning
                    ? [new Core.Warnings.CircuitWarning("GRABADO", reference, "Aviso de la toma", Core.Warnings.Severity.Warning)] : [] };
                return camera;
            }, _ => scene.Draw(), (_, pixels) => result = pixels, CancellationToken.None);
            return result;
        }
        byte[] off = Render(false), on = Render(true);
        Assert.False(off.SequenceEqual(on));
        Assert.Equal(on, Render(true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Damaged_job_is_failed_and_does_not_block_next_job(int error)
    {
        string folder = Folder();
        try
        {
            using var queue = await AnimationRenderQueue.OpenAsync(folder, (r, _, _) =>
            {
                if (r.Output == "bad") throw error switch
                {
                    0 => new InvalidDataException("toma"),
                    1 => new JsonException("datos"),
                    _ => new Unicomp.Core.Cad.Kernel.KernelException("CAD"),
                };
            });
            queue.Enqueue(new() { Output = "bad" }, [1]);
            queue.Enqueue(new() { Output = "good" }, [2]);
            await queue.StartAsync();
            Assert.Equal(AnimationRenderState.Failed, queue.Jobs[0].State);
            Assert.NotEmpty(queue.Jobs[0].Error!);
            Assert.Equal(AnimationRenderState.Completed, queue.Jobs[1].State);
            await queue.StartAsync();
            Assert.Equal(AnimationRenderState.Completed, queue.Jobs[1].State);
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Published_job_is_reconciled_without_exporting_again()
    {
        string folder = Folder();
        try
        {
            string id;
            string output = Path.Combine(folder, "finished.gif");
            using (var queue = await AnimationRenderQueue.OpenAsync(folder))
            {
                queue.Enqueue(new() { Output = output, Format = AnimationExportFormat.Gif }, [1]);
                id = queue.Jobs[0].Id;
            }
            File.WriteAllText(output, "finished");
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(output)));
            string stage = Path.Combine(folder, "stage.gif");
            string journal = "{\"Moves\":[{\"Source\":" + JsonSerializer.Serialize(stage) + ",\"Target\":" + JsonSerializer.Serialize(output) + ",\"Hash\":\"" + hash + "\",\"Directory\":false}],\"Confirmed\":false}";
            File.WriteAllText(Path.Combine(folder, id + ".publication.json"), journal);
            using var reopened = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => throw new InvalidOperationException("No debe recodificar"));
            await reopened.StartAsync();
            Assert.Equal(AnimationRenderState.Completed, Assert.Single(reopened.Jobs).State);
            Assert.Equal("finished", File.ReadAllText(output));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Pause_does_not_wait_for_cancellation_callbacks()
    {
        string folder = Folder();
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            using var queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, token) =>
            {
                using var registration = token.Register(() => release.Wait(TimeSpan.FromSeconds(10)));
                ready.Set();
                token.WaitHandle.WaitOne();
                token.ThrowIfCancellationRequested();
            });
            queue.Enqueue(new(), [1]);
            var running = queue.StartAsync();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            var cancel = Task.Run(queue.Cancel);
            try { Assert.Same(cancel, await Task.WhenAny(cancel, Task.Delay(500))); }
            finally { release.Set(); await cancel; await running; }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public async Task Close_does_not_wait_for_an_uncooperative_renderer()
    {
        string folder = Folder();
        using var ready = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        try
        {
            var queue = await AnimationRenderQueue.OpenAsync(folder, (_, _, _) => { ready.Set(); release.Wait(TimeSpan.FromSeconds(10), CancellationToken.None); });
            queue.Enqueue(new(), [1]);
            var running = queue.StartAsync();
            Assert.True(ready.Wait(TimeSpan.FromSeconds(10)));
            var close = Task.Run(queue.Dispose);
            try { Assert.Same(close, await Task.WhenAny(close, Task.Delay(1000))); }
            finally { release.Set(); await running; await close; await queue.Shutdown; }
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Atomic_write_preserves_an_unrelated_tmp_file()
    {
        string folder = Folder();
        try
        {
            string output = Path.Combine(folder, "result.png");
            File.WriteAllText(output + ".tmp", "ajeno");
            AnimationPngSequence.AtomicWrite(output, [1, 2, 3]);
            Assert.True(File.Exists(output + ".tmp"));
            Assert.Equal("ajeno", File.ReadAllText(output + ".tmp"));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Partial_scene_construction_has_an_exception_cleanup_boundary()
    {
        string source = Source("Services/Animation/AnimationRenderScene.cs");
        Assert.Contains("catch", source, StringComparison.Ordinal);
        Assert.Contains("Dispose();", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Ui_captures_then_enqueues_the_prepared_snapshot_asynchronously()
    {
        string source = Source("Shell/MainWindow.AnimationRender.cs");
        Assert.Contains("UnicompFile.Prepare(", source, StringComparison.Ordinal);
        Assert.Contains("await queue.EnqueueAsync(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("UnicompFile.Save(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Offline_scene_waits_for_analysis_and_freezes_warning_icons()
    {
        string source = Source("Services/Animation/AnimationRenderScene.cs");
        Assert.Contains("session.Analysis.WaitAsync(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("_session.WarningIcons()", Source("Services/Animation/AnimationRenderScene.Details.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void Queue_exposes_retirement_of_terminal_jobs_in_the_dialog()
    {
        Assert.Contains("RemoveFinished", Source("Services/Animation/AnimationRenderQueue.cs"), StringComparison.Ordinal);
        Assert.Contains("RemoveFinished", Source("Shell/MainWindow.AnimationRender.cs"), StringComparison.Ordinal);
    }

    private static string Folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uca3-revision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
    private static string Source(string path) => File.ReadAllText(Path.Combine(NoLooseColorsTest.RepositoryRoot(), "src/Unicomp.App", path));

    [Fact]
    public void Malformed_publication_journal_is_not_a_completed_job()
    {
        string folder = Folder();
        try
        {
            string path = Path.Combine(folder, "journal.json");
            File.WriteAllText(path, "{}");
            Assert.Throws<JsonException>(() => AnimationPublication.Recover(path));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void Publication_journal_cannot_delete_an_unrelated_staging_folder()
    {
        string folder = Folder();
        try
        {
            string path = Path.Combine(folder, "journal.json"), unrelated = Path.Combine(folder, "keep");
            Directory.CreateDirectory(unrelated);
            File.WriteAllText(Path.Combine(unrelated, "notes.txt"), "conservar");
            AnimationPublication.Prepare(path, unrelated);
            Assert.Throws<InvalidDataException>(() => AnimationPublication.Recover(path));
            Assert.Equal("conservar", File.ReadAllText(Path.Combine(unrelated, "notes.txt")));
        }
        finally { Directory.Delete(folder, true); }
    }
}
