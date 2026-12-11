// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Services;
using Unicomp.App.Services.Autosave;
using Unicomp.App.Services.Documents;
using Unicomp.Core.Agent;
using Unicomp.Core.Catalog;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Documents;

/// <summary>Revisión 0+A (P1) y estructura de la revisión B: el documento sin WinUI, con el guardado serializado que comprueba el montaje tras cada espera.</summary>
public sealed class DocumentSessionTests
{
    private static DocumentSession Create(TempDirectory dir)
    {
        var down = new Vector3(0, -1, 0);
        var resistor = new ComponentDefinition("r330", "Resistencia 330", "basicos", "R",
            [new PinDefinition("1", PinKind.Leg, new Vector3(0, 0, 0), down), new PinDefinition("2", PinKind.Leg, new Vector3(0, 0, 0), down)],
            new(ElectricalModel.Resistor, 330), new(SymbolKind.Resistor));
        return new DocumentSession(new EditorSession(new ComponentCatalog(1, [resistor])), new AutosaveStore(dir.File("autoguardado")));
    }

    private static Task<byte[]?> NoThumbnail() => Task.FromResult<byte[]?>(null);

    [Fact]
    public async Task Agent_project_save_round_trips_textures_and_refuses_a_texture_junction()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("texturas.unicompdir"), file = dir.File("original.unicomp"), back = dir.File("vuelta.unicomp");
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==");
        byte[] hdr = [.. System.Text.Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"), 0, 128, 0, 129];
        doc.Editor.Views.EditCad("texturas", () =>
        {
            var a = doc.Editor.Views.Assembly;
            a.Mechanics.PartDefinitions.Add(new() { Id = "pieza", Surface = new Core.Meshes.PbrSurface { ColorTexture = png }.Intern(a.Mechanics.Files) });
            a.Lighting = new Core.Meshes.SceneLighting { Hdri = hdr }.Intern(a.Mechanics.Files);
        });
        var dispatcher = new AgentDispatcher(new AgentHost
        {
            Session = () => doc.Editor, Policy = new AgentPolicy([Path.GetDirectoryName(file)!]),
            DocumentPath = () => doc.Path, AuthorizeAsync = (_, _) => Task.FromResult(true),
            SaveAsync = async (target, validateWrite) => { await doc.SaveAsync(target!, doc.Editor.Views, NoThumbnail, validateWrite: validateWrite); },
        }, doc.Editor.Views.Catalog);
        async Task<System.Text.Json.JsonElement> Save(string target)
        {
            string args = "{\"path\":\"" + target.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"}";
            string response = await dispatcher.ExecuteAsync(AgentStdio.Request("project.save", args, false), "prueba");
            using var json = System.Text.Json.JsonDocument.Parse(response); return json.RootElement.Clone();
        }
        Assert.True((await Save(file)).GetProperty("ok").GetBoolean());
        doc.Open(file);
        Assert.True((await Save(folder)).GetProperty("ok").GetBoolean());
        doc.Open(folder);
        Assert.True((await Save(back)).GetProperty("ok").GetBoolean());
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(back));
        Assert.Equal(2, UnicompFolder.Load(folder).Mechanics.Files.Count);
        string link = Path.Combine(folder, "texturas"), outside = dir.File("fuera");
        Directory.Move(link, outside);
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit(); Assert.Equal(0, process.ExitCode);
        try
        {
            var response = await Save(folder);
            Assert.False(response.GetProperty("ok").GetBoolean());
            Assert.Equal("path_not_allowed", response.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal(2, Directory.GetFiles(outside).Length);
        }
        finally { Directory.Delete(link); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Atomic_serializer_failure_removes_the_temporary(bool existing)
    {
        using var dir = new TempDirectory();
        string path = dir.File("montaje.unicomp");
        if (existing) File.WriteAllText(path, "anterior");
        Assert.Throws<IOException>(() => AppDataPaths.WriteAtomic(path, stream =>
        {
            stream.Write("incompleto"u8);
            throw new IOException("Fallo al serializar.");
        }));
        if (existing) Assert.Equal("anterior", File.ReadAllText(path));
        else Assert.False(File.Exists(path));
        Assert.Equal(existing ? [path] : [], Directory.GetFiles(System.IO.Path.GetDirectoryName(path)!));
    }

    [Fact]
    public async Task Atomic_save_failure_preserves_the_previous_file_and_the_complete_temporary()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string path = dir.File("anterior.unicomp");
        await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail);
        byte[] previous = File.ReadAllBytes(path);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            await Assert.ThrowsAsync<IOException>(() => doc.SaveAsync(path, doc.Editor.Views, NoThumbnail));
        }
        Assert.Equal(previous, File.ReadAllBytes(path));
        Assert.True(doc.HasChanges);
        string temporary = Assert.Single(Directory.GetFiles(System.IO.Path.GetDirectoryName(path)!, "*.tmp"));
        using var saved = File.OpenRead(temporary);
        var restored = new EditorSession(doc.Editor.Views.Catalog);
        restored.Load(saved);
        Assert.Single(restored.Views.Assembly.Circuit.Components);
    }

    [Theory]
    [InlineData(".unicomp")]
    [InlineData(".unicompdir")]
    public async Task Agent_save_rechecks_the_path_after_waiting_for_the_thumbnail(string extension)
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string root = Directory.CreateDirectory(dir.File("permitida")).FullName;
        string folder = Directory.CreateDirectory(System.IO.Path.Combine(root, "proyecto")).FullName;
        string outside = Directory.CreateDirectory(dir.File("fuera")).FullName;
        string path = System.IO.Path.Combine(folder, "montaje" + extension);
        var policy = new AgentPolicy([root]);
        Task<byte[]?> Thumbnail()
        {
            Directory.Delete(folder);
            using var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                $"/c mklink /J \"{folder}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            link.WaitForExit();
            Assert.Equal(0, link.ExitCode);
            return NoThumbnail();
        }
        var dispatcher = new AgentDispatcher(new AgentHost
        {
            Session = () => doc.Editor,
            Policy = policy,
            SaveAsync = async (target, validateWrite) => { await doc.SaveAsync(target!, doc.Editor.Views, Thumbnail, validateWrite: validateWrite); },
        }, doc.Editor.Views.Catalog);
        try
        {
            string args = "{\"path\":\"" + path.Replace("\\", "\\\\", StringComparison.Ordinal) + "\"}";
            string response = await dispatcher.ExecuteAsync(AgentStdio.Request("project.save", args, false), "prueba");
            using var json = System.Text.Json.JsonDocument.Parse(response);
            Assert.False(json.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("path_not_allowed", json.RootElement.GetProperty("error").GetProperty("code").GetString());
            Assert.Null(doc.Path);
            Assert.Empty(Directory.GetFileSystemEntries(outside));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Correction6_error_after_disk_write_blocks_every_save(bool applyFails)
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string path = dir.File("recibido.unicomp");
        await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail);
        var received = Create(dir);
        received.Editor.Views.AddComponent("r330", new Point2(10, 10));
        await Assert.ThrowsAsync<IOException>(() => doc.MergeWriteAsync(doc.Generation, () => true, () =>
        {
            using var stream = File.Create(path);
            received.Editor.Save(stream, null);
            if (!applyFails) throw new IOException("Fallo después de tocar el árbol");
        }, () => throw new IOException("Fallo al aplicar")));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.Equal(SaveOutcome.Blocked, await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail));
        Assert.Equal(SaveOutcome.Blocked, await doc.SaveAsync(dir.File("otro.unicomp"), doc.Editor.Views, NoThumbnail));
        Assert.False(await doc.WriteAutosaveAsync());
        bool codeWritten = false;
        await Assert.ThrowsAsync<IOException>(() => doc.SaveCodeAsync(() => { codeWritten = true; return Task.CompletedTask; }));
        Assert.False(codeWritten);
        Assert.True(await doc.OpenAsync(path));
        Assert.Equal(received.Editor.Views.Circuit.Components[0].Uid, doc.Editor.Views.Circuit.Components[0].Uid);
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail));
    }

    [Fact]
    public async Task Correction6_write_and_preparation_release_the_UI()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        var before = SynchronizationContext.Current;
        var ui = new UiQueue();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            bool responsive = false;
            using var pulse = new ManualResetEventSlim();
            var task = doc.MergeWriteAsync(doc.Generation, () => true, () =>
            {
                ui.Post(_ => { responsive = true; pulse.Set(); }, null);
                Assert.NotSame(ui, SynchronizationContext.Current);
                Assert.True(pulse.Wait(TimeSpan.FromSeconds(5)));
            }, () => Assert.Same(ui, SynchronizationContext.Current));
            ui.RunUntil(task);
            Assert.True(await task);
            Assert.True(responsive);
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    [Fact]
    public async Task Correction6_pending_review_and_failed_reload_never_unlock_saving()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("pendiente.unicompdir");
        await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
        using (var zip = UnicompFolder.OpenAsZip(folder))
            ProjectHistory.Create(folder, zip.ToArray(), "Antes de unir", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now);
        Assert.True(await doc.MergePrepareAsync(doc.Generation, () => true, () =>
        {
            Assert.True(doc.DiskStale);
            File.WriteAllText(System.IO.Path.Combine(folder, "circuito.json"), "No es JSON");
        }, () => { }));
        Assert.True(doc.DiskStale);
        Assert.True(await doc.MergeReadAsync(doc.Generation, () => true, () => { }, () => { }));
        await Assert.ThrowsAsync<InvalidDataException>(() => doc.OpenAsync(folder, acceptDisk: true));
        Assert.True(doc.DiskStale);
        Assert.Equal(SaveOutcome.Blocked, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        Assert.True(await doc.RestoreBeforeMergeAsync());
        Assert.False(doc.DiskStale);
        Assert.Empty(UnicompFolder.Load(folder).Circuit.Components);
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
    }

    [Fact]
    public async Task Correction6_save_queued_before_a_failing_write_is_also_blocked()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string path = dir.File("montaje.unicomp");
        await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = doc.SaveCodeAsync(() => release.Task);
        var merge = doc.MergeWriteAsync(doc.Generation, () => true, () => throw new IOException("fallo"), () => { });
        var save = doc.SaveAsync(path, doc.Editor.Views, NoThumbnail);
        release.SetResult();
        await first;
        await Assert.ThrowsAsync<IOException>(() => merge);
        Assert.Equal(SaveOutcome.Blocked, await save);
        Assert.True(doc.DiskStale);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Correction3_merge_waits_for_code_and_rejects_newer_document(bool replace)
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = doc.SaveCodeAsync(() => release.Task);
        bool wrote = false, applied = false;
        var merge = doc.MergeWriteAsync(doc.Generation, () => true, () => wrote = true, () => applied = true);
        Assert.True(doc.Busy);
        Assert.False(merge.IsCompleted);
        if (replace) doc.Replace(BreadboardKind.Points400);
        else doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        release.SetResult();
        await blocked;
        Assert.False(await merge);
        Assert.False(wrote);
        Assert.False(applied);
    }

    [Fact]
    public async Task Correction4_edit_while_merge_is_prepared_requires_another_review()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        bool applied = false;
        var merge = doc.MergeReadAsync(doc.Generation, () => true, () =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        }, () => applied = true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(merge.IsCompleted);
            Assert.True(doc.Busy);
            doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        }
        finally { release.Set(); }
        Assert.False(await merge);
        Assert.False(applied);
        Assert.Single(doc.Editor.Views.Circuit.Components);
        Assert.True(doc.HasChanges);
    }

    [Fact]
    public async Task Correction6_real_accept_with_concurrent_edit_requires_reload()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("union.unicompdir");
        UnicompFolder.Save(folder, doc.Editor.Views.Assembly, null);
        File.AppendAllText(Path.Combine(folder, ".gitignore"), ".unicomp-union/\n");
        doc.Open(folder);
        var git = new ProjectGit(folder);
        void Commit(string note)
        {
            git.Run("add", "--all").RequireSuccess();
            git.Run("commit", "-m", note).RequireSuccess();
        }
        git.Run("init", "-b", "main").RequireSuccess();
        git.Run("config", "user.name", "Ana").RequireSuccess();
        git.Run("config", "user.email", "prueba@example.invalid").RequireSuccess();
        git.Run("config", "commit.gpgsign", "false").RequireSuccess();
        Commit("Base");
        git.Run("switch", "-c", "otra").RequireSuccess();
        var remote = Create(dir);
        remote.Editor.Views.AddComponent("r330", new Point2(10, 10));
        UnicompFolder.Save(folder, remote.Editor.Views.Assembly, null);
        Commit("Resistencia recibida");
        git.Run("switch", "main").RequireSuccess();
        File.WriteAllText(Path.Combine(folder, "notas.txt"), "Trabajo local");
        Commit("Nota local");
        git.Run("merge", "--no-commit", "--no-ff", "otra").RequireSuccess();
        var merger = new GitMerge(git, doc.Editor.Views.Catalog);
        var proposal = merger.Resume();
        Assert.True(proposal.CanAccept);
        var before = SynchronizationContext.Current;
        var ui = new UiQueue();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            Task<SaveOutcome>? saving = null;
            using var edited = new ManualResetEventSlim();
            bool applied = false;
            var merge = doc.MergeWriteAsync(doc.Generation, () => true, () =>
            {
                Assert.NotSame(ui, SynchronizationContext.Current);
                ui.Post(_ =>
                {
                    Assert.True(doc.DiskStale);
                    doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
                    saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
                    edited.Set();
                }, null);
                Assert.True(edited.Wait(TimeSpan.FromSeconds(10)));
                merger.Accept(proposal);
            }, () => applied = true);
            ui.RunUntil(merge);
            Assert.False(await merge);
            Assert.False(applied);
            Assert.NotNull(saving);
            Assert.Equal(SaveOutcome.Blocked, await saving);
            Assert.True(doc.DiskStale);
            var reload = doc.OpenAsync(folder, acceptDisk: true);
            ui.RunUntil(reload);
            Assert.True(await reload);
            Assert.False(doc.DiskStale);
            Assert.Single(doc.Editor.Views.Circuit.Components);
            doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
            saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
            ui.RunUntil(saving);
            Assert.Equal(SaveOutcome.Saved, await saving);
            Assert.Equal(2, UnicompFolder.Load(folder).Circuit.Components.Count);
            Assert.False(merger.HasPending);
            Assert.Empty(git.Run("diff", "--name-only", "--diff-filter=U").Text);
            Assert.NotEmpty(git.Run("config", "--get", "unicomp.reviewedTree").Text);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
            foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task Correction6_real_pull_with_concurrent_edit_cannot_save_stale_memory()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("pull.unicompdir");
        UnicompFolder.Save(folder, doc.Editor.Views.Assembly, null);
        File.AppendAllText(Path.Combine(folder, ".gitignore"), ".unicomp-union/\n");
        var git = new ProjectGit(folder);
        git.Run("init", "-b", "main").RequireSuccess();
        git.Run("config", "user.name", "Ana").RequireSuccess();
        git.Run("config", "user.email", "prueba@example.invalid").RequireSuccess();
        git.Run("config", "commit.gpgsign", "false").RequireSuccess();
        git.Run("add", "--all").RequireSuccess();
        git.Run("commit", "-m", "Base").RequireSuccess();
        string remoteFolder = dir.File("remoto");
        git.Run("clone", "--", folder, remoteFolder).RequireSuccess();
        var remote = new ProjectGit(remoteFolder);
        remote.Run("config", "user.name", "Luis").RequireSuccess();
        remote.Run("config", "user.email", "prueba@example.invalid").RequireSuccess();
        remote.Run("config", "commit.gpgsign", "false").RequireSuccess();
        var received = Create(dir);
        received.Editor.Views.AddComponent("r330", new Point2(10, 10));
        UnicompFolder.Save(remoteFolder, received.Editor.Views.Assembly, null);
        remote.Run("add", "--all").RequireSuccess();
        remote.Run("commit", "-m", "Componente recibido").RequireSuccess();
        git.Run("remote", "add", "origin", remoteFolder).RequireSuccess();
        doc.Open(folder);
        var merger = new GitMerge(git, doc.Editor.Views.Catalog);
        ProjectMerge? proposal = null;
        var before = SynchronizationContext.Current;
        var ui = new UiQueue();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            Task<SaveOutcome>? saving = null;
            using var edited = new ManualResetEventSlim();
            bool applied = false;
            var pull = doc.MergeWriteAsync(doc.Generation, () => true, () =>
            {
                ui.Post(_ =>
                {
                    Assert.True(doc.DiskStale);
                    doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
                    saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
                    edited.Set();
                }, null);
                Assert.True(edited.Wait(TimeSpan.FromSeconds(10)));
                proposal = merger.Pull();
            }, () => applied = true);
            ui.RunUntil(pull);
            Assert.False(await pull);
            Assert.False(applied);
            Assert.NotNull(saving);
            Assert.Equal(SaveOutcome.Blocked, await saving);
            var reload = doc.OpenAsync(folder, acceptDisk: true);
            ui.RunUntil(reload);
            Assert.True(await reload);
            Assert.Single(doc.Editor.Views.Circuit.Components);
            doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
            saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
            ui.RunUntil(saving);
            Assert.Equal(SaveOutcome.Saved, await saving);
            var review = merger.Resume();
            Assert.True(review.CanAccept);
            merger.Accept(review);
            Assert.Equal(2, UnicompFolder.Load(folder).Circuit.Components.Count);
            Assert.Equal(2, doc.Editor.Views.Circuit.Components.Count);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
            foreach (string file in Directory.EnumerateFiles(dir.File(""), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task Correction6_save_waits_for_successful_disk_reload()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string path = dir.File("montaje.unicomp");
        await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail);
        var received = Create(dir);
        received.Editor.Views.AddComponent("r330", new Point2(10, 10));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var merge = doc.MergeWriteAsync(doc.Generation, () => true, () =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            using var stream = File.Create(path);
            received.Editor.Save(stream, null);
        }, () => { });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(SaveOutcome.Blocked, await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail));
        }
        finally { release.Set(); }
        Assert.True(await merge);
        Assert.False(doc.DiskStale);
        Assert.Single(doc.Editor.Views.Circuit.Components);
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(path, doc.Editor.Views, NoThumbnail));
        using var saved = File.OpenRead(path);
        Assert.Single(UnicompFile.Load(saved).Circuit.Components);
    }

    [Fact]
    public async Task N10_el_cierre_con_montaje_incluye_la_escritura_del_codigo_en_su_tope()
    {
        using var dir = new TempDirectory();
        using var release = new ManualResetEventSlim();
        var doc = Create(dir);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var code = new Unicomp.App.Views.Code.Logic.CodeFile(dir.File("enlazado.ino"), new Unicomp.Core.Code.CodeDocument(),
            write: (_, _) => { entered.SetResult(); release.Wait(TimeSpan.FromSeconds(5)); });
        string path = dir.File("montaje.unicomp");
        int pending = 0;
        var closing = DocumentSavePipeline.RunAsync(
            () => doc.SaveAsync(path, doc.Editor.Views, NoThumbnail, prepare: code.SaveAsync),
            new CloseBudget(TimeSpan.FromMilliseconds(50)), () => pending++, e => Assert.Fail(e.Message));
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Null(await closing.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(1, pending);
            Assert.True(doc.Busy);
            Assert.False(File.Exists(path));
        }
        finally
        {
            release.Set();
            Assert.True(await doc.DrainAsync(TimeSpan.FromSeconds(5)));
        }
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task N10_guardar_como_reserva_el_destino_mientras_el_codigo_esta_pendiente()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string old = dir.File("antes.unicomp"), target = dir.File("despues.unicomp");
        await doc.SaveAsync(old, doc.Editor.Views, NoThumbnail);
        var code = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var savingAs = doc.SaveAsync(target, doc.Editor.Views, NoThumbnail, prepare: () => code.Task);
        Assert.Equal(target, doc.Path);
        var savingAgain = doc.SaveAsync(doc.Path!, doc.Editor.Views, NoThumbnail);
        code.SetResult();
        Assert.Equal(SaveOutcome.Saved, await savingAs);
        Assert.Equal(SaveOutcome.Saved, await savingAgain);
        Assert.Equal(target, doc.Path);
        Assert.True(File.Exists(target));
    }

    [Fact]
    public async Task N10_nuevo_durante_la_consulta_del_candado_invalida_el_guardado()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string path = dir.File("anterior.unicomp");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saving = doc.SaveAsync(path, doc.Editor.Views, NoThumbnail, allowedAsync: () =>
        {
            entered.SetResult();
            return allowed.Task;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        doc.Replace(BreadboardKind.Points400);
        allowed.SetResult(true);
        Assert.Equal(SaveOutcome.Superseded, await saving);
        Assert.False(File.Exists(path));
        Assert.Null(doc.Path);
    }

    private static int ComponentsIn(string path)
    {
        using var stream = File.OpenRead(path);
        return UnicompFile.Load(stream).Circuit.Components.Count;
    }

    [Fact]
    public async Task Save_does_not_write_the_new_assembly_over_the_old_path_when_new_finishes_meanwhile()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.True(doc.HasChanges);
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Assert.Equal(a, doc.Path);
        Assert.Equal("a.unicomp", doc.Name);
        Assert.False(doc.HasChanges);

        // Guardar espera la miniatura; entre medias termina Nuevo: el montaje vacío no pisa a.unicomp.
        var thumbnail = new TaskCompletionSource<byte[]?>();
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        var saving = doc.SaveAsync(a, doc.Editor.Views, () => thumbnail.Task);
        doc.Replace(BreadboardKind.Points400);
        thumbnail.SetResult(null);
        Assert.Equal(SaveOutcome.Superseded, await saving);
        Assert.Equal(1, ComponentsIn(a));
        Assert.Null(doc.Path);
        Assert.False(doc.HasChanges);

        // Y un guardado pedido con un montaje que ya no es el abierto tampoco escribe.
        var old = doc.Editor.Views;
        doc.Replace(BreadboardKind.Points830);
        Assert.Equal(SaveOutcome.Superseded, await doc.SaveAsync(a, old, NoThumbnail));
        Assert.Equal(1, ComponentsIn(a));
    }

    [Fact]
    public async Task Saves_run_one_at_a_time()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp");
        var first = new TaskCompletionSource<byte[]?>();
        bool secondAsked = false;
        var saving = doc.SaveAsync(a, doc.Editor.Views, () => first.Task);
        var second = doc.SaveAsync(a, doc.Editor.Views, () => { secondAsked = true; return NoThumbnail(); });
        await Task.Yield();
        Assert.False(secondAsked);
        first.SetResult(null);
        Assert.Equal(SaveOutcome.Saved, await saving);
        Assert.Equal(SaveOutcome.Saved, await second);
        Assert.True(secondAsked);
        Assert.Equal(0, ComponentsIn(a));
    }

    [Fact]
    public async Task Autosave_copies_only_new_changes_and_recovery_needs_the_same_document()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        Assert.False(await doc.WriteAutosaveAsync());
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.True(await doc.WriteAutosaveAsync());
        Assert.False(await doc.WriteAutosaveAsync());
        Assert.NotNull(doc.RecoverableCopy());

        // Nuevo después de la oferta: Recuperar ya no es para este montaje; ofrecida otra vez, sí.
        doc.Replace(BreadboardKind.Points830);
        Assert.False(doc.Recover(null));
        Assert.Empty(doc.Editor.Views.Circuit.Components);
        Assert.NotNull(doc.RecoverableCopy());
        Assert.True(doc.Recover(null));
        Assert.Single(doc.Editor.Views.Circuit.Components);
        Assert.True(doc.HasChanges);

        // Guardar borra la copia; «No guardar» también.
        string a = dir.File("a.unicomp");
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Assert.Null(doc.RecoverableCopy());
        Assert.False(await doc.WriteAutosaveAsync());
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.True(await doc.WriteAutosaveAsync());
        await doc.DiscardChanges();
        Assert.Null(doc.RecoverableCopy());
    }

    /// <summary>Ronda E0: el proyecto en carpeta se guarda, se abre (por la carpeta o por su unicomp.json), sale en Recientes con su miniatura y el autoguardado lo compara con su último archivo.</summary>
    [Fact]
    public async Task A_folder_project_saves_reopens_and_autosaves_like_a_file()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("grupo" + UnicompFolder.Extension);
        string r = doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        string uid = doc.Editor.Views.Circuit.Component(r).Uid;
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==");
        doc.Editor.Views.EditCad("textura", () => doc.Editor.Views.Assembly.Mechanics.PartDefinitions.Add(new()
            { Id = "pieza", Surface = new Core.Meshes.PbrSurface { ColorTexture = png }.Intern(doc.Editor.Views.Assembly.Mechanics.Files) }));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, () => Task.FromResult<byte[]?>([1, 2, 3])));
        Assert.True(File.Exists(Path.Combine(folder, "circuito.json")));
        Assert.Equal("grupo.unicompdir", doc.Name);

        var other = Create(dir);
        other.Open(Path.Combine(folder, UnicompFolder.IndexFile));
        Assert.Equal(Path.GetFullPath(folder), other.Path);
        Assert.Equal(uid, other.Editor.Views.Circuit.Component(r).Uid);
        var reopened = other.Editor.Views.Assembly;
        Assert.Equal(png, reopened.Mechanics.PartDefinitions[0].Surface!.Resolve(reopened.Mechanics.Files).ColorTexture);
        Assert.Single(Directory.GetFiles(Path.Combine(folder, "texturas")));
        Assert.False(other.HasChanges);

        var recent = Unicomp.App.Views.Start.Logic.RecentList.Build([folder], other.Autosave);
        Assert.True(recent[0].Exists);
        Assert.Equal([1, 2, 3], recent[0].Thumbnail);
        Assert.Null(recent[0].Recoverable);

        // Una copia de autoguardado más nueva que el último archivo del proyecto se ofrece; una más vieja, no.
        other.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.True(await other.WriteAutosaveAsync());
        using (var stream = File.OpenRead(other.Autosave.PathFor(other.Path)))
        {
            var autosaved = UnicompFile.Load(stream);
            Assert.Equal(png, autosaved.Mechanics.PartDefinitions[0].Surface!.Resolve(autosaved.Mechanics.Files).ColorTexture);
        }
        File.SetLastWriteTime(other.Autosave.PathFor(other.Path), DateTime.Now.AddMinutes(5));
        Assert.NotNull(other.Autosave.NewerCopy(other.Path));
        File.SetLastWriteTime(other.Autosave.PathFor(other.Path), DateTime.Now.AddDays(-5));
        Assert.Null(other.Autosave.NewerCopy(other.Path));
    }

    /// <summary>Revisión ucreve1d de E1: guardar en una carpeta que otra instancia está guardando espera fuera del hilo que llama (la interfaz).</summary>
    [Fact]
    public async Task Saving_to_a_folder_that_another_instance_is_saving_waits_off_the_calling_thread()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("p" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Task<SaveOutcome> saving;
        using (new FileStream(Path.Combine(folder, ".unicomp-guardar.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
            Assert.False(saving.IsCompleted);
            await Task.Delay(300);
            Assert.False(saving.IsCompleted);
        }
        Assert.Equal(SaveOutcome.Saved, await saving);
        Assert.Equal(2, UnicompFolder.Load(folder).Circuit.Components.Count);
    }

    private static FileStream HoldSaves(string folder) =>
        new(Path.Combine(folder, ".unicomp-guardar.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    /// <summary>Quinta revisión (M5): «Guardar como» a B en vuelo y luego «Guardar»: los dos van a B y el documento queda en B.</summary>
    [Fact]
    public async Task Save_after_a_save_as_still_in_flight_goes_to_the_new_folder()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a" + UnicompFolder.Extension), b = dir.File("b" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Directory.CreateDirectory(b);
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Task<SaveOutcome> first, second;
        using (HoldSaves(b))
        {
            // El arnés no tiene el hilo único de WinUI: no dejar que PrepareSave enumere el circuito mientras lo editamos.
            var thumbnail = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
            first = doc.SaveAsync(b, doc.Editor.Views, () => thumbnail.Task);
            doc.Editor.Views.AddComponent("r330", new Point2(30, 10));
            second = doc.SaveAsync(doc.Path!, doc.Editor.Views, NoThumbnail);
            thumbnail.SetResult(null);
            await Task.Delay(200);
        }
        await Task.WhenAll(first, second);
        Assert.Equal(b, doc.Path);
        Assert.Equal(3, UnicompFolder.Load(b).Circuit.Components.Count);
        Assert.Single(UnicompFolder.Load(a).Circuit.Components);
    }

    /// <summary>Quinta revisión (M2): abrir una carpeta mientras otro proceso tiene el cerrojo de guardar (sin estar guardando) no espera.</summary>
    [Fact]
    public async Task Opening_a_folder_whose_save_lock_is_held_does_not_wait()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("p" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        var other = Create(dir);
        using (HoldSaves(folder))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            other.Open(folder);
            Assert.True(clock.ElapsedMilliseconds < 1000, $"tardó {clock.ElapsedMilliseconds} ms");
        }
        Assert.Single(other.Editor.Views.Circuit.Components);
    }

    /// <summary>Quinta revisión (M1 y M4): cerrar espera al guardado en vuelo, y «No guardar» va detrás de él en la misma cola.</summary>
    [Fact]
    public async Task Closing_and_discarding_wait_for_the_save_in_flight()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("p" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Task<SaveOutcome> saving;
        Task discarding;
        using (HoldSaves(folder))
        {
            saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
            discarding = doc.DiscardChanges();
            Assert.True(doc.Busy);
            Assert.False(await doc.DrainAsync(TimeSpan.FromMilliseconds(300)));
            Assert.False(discarding.IsCompleted);
        }
        Assert.True(await doc.DrainAsync(TimeSpan.FromSeconds(10)));
        Assert.True(saving.IsCompletedSuccessfully && discarding.IsCompletedSuccessfully);
        Assert.Equal(2, UnicompFolder.Load(folder).Circuit.Components.Count);
        Assert.False(doc.Busy);
    }

    /// <summary>La cola de escritura: en orden, sin descartar nada, y lo igual que aún no terminó no se repite (el doble clic).</summary>
    [Fact]
    public async Task The_serial_work_runs_in_order_and_does_not_repeat_a_pending_job()
    {
        var work = new SerialWork();
        var order = new List<string>();
        var gate = new TaskCompletionSource();
        var first = work.Enqueue(async () => { await gate.Task; order.Add("uno"); });
        var twice = work.Enqueue(() => { order.Add("dos"); return Task.CompletedTask; }, "comentar|hola");
        var again = work.Enqueue(() => { order.Add("dos otra vez"); return Task.CompletedTask; }, "comentar|hola");
        var other = work.Enqueue(() => { order.Add("tres"); return Task.CompletedTask; }, "comentar|adiós");
        Assert.Same(twice, again);
        gate.SetResult();
        await Task.WhenAll(first, twice, other);
        Assert.Equal(["uno", "dos", "tres"], order);
        // Un trabajo que falla no para a los de detrás.
        var failing = work.Enqueue(() => Task.FromException(new IOException("ocupado")));
        var after = work.Enqueue(() => { order.Add("cuatro"); return Task.CompletedTask; });
        await Assert.ThrowsAsync<IOException>(() => failing);
        await after;
        Assert.Equal("cuatro", order[^1]);
    }

    /// <summary>Sexta revisión (5): un «Guardar como» que acaba bloqueado deja el documento donde estaba.</summary>
    [Fact]
    public async Task A_save_as_that_ends_blocked_leaves_the_document_where_it_was()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp"), b = dir.File("b.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.Equal(SaveOutcome.Blocked, await doc.SaveAsync(b, doc.Editor.Views, NoThumbnail, allowed: () => false));
        Assert.Equal(a, doc.Path);
        Assert.False(File.Exists(b));
    }

    /// <summary>Sexta revisión (6): tras «No guardar», un tic del autoguardado (en el cierre) no deja copia que recuperar.</summary>
    [Fact]
    public async Task An_autosave_tick_after_discarding_writes_no_copy()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        await doc.DiscardChanges();
        Assert.False(await doc.WriteAutosaveAsync());
        Assert.Null(doc.RecoverableCopy());
    }

    /// <summary>Sexta revisión (7): dos aperturas seguidas: gana la última elegida, no la que acaba antes.</summary>
    [Fact]
    public async Task Of_two_opens_in_a_row_the_last_chosen_wins()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string slow = dir.File("lento" + UnicompFolder.Extension), quick = dir.File("rapido.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(slow, doc.Editor.Views, NoThumbnail));
        doc.Replace(BreadboardKind.Points830);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(quick, doc.Editor.Views, NoThumbnail));
        // La carpeta lenta tiene su índice a medio llegar (otra instancia guardando): su lectura tarda.
        string index = Path.Combine(slow, UnicompFolder.IndexFile);
        string good = File.ReadAllText(index);
        File.WriteAllText(index, good.Replace("\"huellas\": {", "\"huellas\": {\n    \"falta.json\": \"0\",", StringComparison.Ordinal));
        var first = doc.OpenAsync(slow);
        var second = doc.OpenAsync(quick);
        await Task.Delay(300);
        File.WriteAllText(index, good);
        await Task.WhenAll(first, second);
        Assert.Equal(quick, doc.Path);
        Assert.Single(doc.Editor.Views.Circuit.Components);
    }

    /// <summary>Deja el índice de una carpeta sin cuadrar un rato: abrirla espera (otra instancia «guardando») hasta que se arregla.</summary>
    private static async Task SlowFolderAsync(string folder, Func<Task> meanwhile)
    {
        string index = Path.Combine(folder, UnicompFolder.IndexFile);
        string good = File.ReadAllText(index);
        File.WriteAllText(index, good.Replace("\"huellas\": {", "\"huellas\": {\n    \"falta.json\": \"0\",", StringComparison.Ordinal));
        try
        {
            await meanwhile();
        }
        finally
        {
            File.WriteAllText(index, good);
        }
    }

    /// <summary>Revisión de ChatGPT (4): un «Guardar como» encolado tras una apertura queda superado y no cambia la ruta del documento abierto.</summary>
    [Fact]
    public async Task A_superseded_save_as_does_not_change_the_path_of_the_document_opened_meanwhile()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp"), b = dir.File("b" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(b, doc.Editor.Views, NoThumbnail));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Task opening = Task.CompletedTask;
        Task<SaveOutcome> saving = Task.FromResult(SaveOutcome.Saved);
        await SlowFolderAsync(b, async () =>
        {
            opening = doc.OpenAsync(b);
            saving = doc.SaveAsync(b, doc.Editor.Views, NoThumbnail);
            await Task.Delay(300);
        });
        await opening;
        Assert.Equal(SaveOutcome.Superseded, await saving);
        Assert.Equal(b, doc.Path);
    }

    /// <summary>Revisión de ChatGPT (5): un Guardar en A que acaba después de pedir «Guardar como» B no devuelve la ruta a A.</summary>
    [Fact]
    public async Task An_earlier_save_finishing_late_does_not_undo_a_later_save_as()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a" + UnicompFolder.Extension), b = dir.File("b" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Directory.CreateDirectory(b);
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        var holdA = HoldSaves(a);
        var holdB = HoldSaves(b);
        var first = doc.SaveAsync(a, doc.Editor.Views, NoThumbnail);
        var second = doc.SaveAsync(b, doc.Editor.Views, NoThumbnail);
        holdA.Dispose();
        await first;
        Assert.Equal(b, doc.Path);
        holdB.Dispose();
        await second;
        Assert.Equal(b, doc.Path);
    }

    /// <summary>Revisión de ChatGPT (6): una apertura que aún esperaba no pisa el documento nuevo (Nuevo) ni lo editado en él.</summary>
    [Fact]
    public async Task An_open_still_waiting_does_not_wipe_a_new_document()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string slow = dir.File("lento" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(slow, doc.Editor.Views, NoThumbnail));
        Task opening = Task.CompletedTask;
        await SlowFolderAsync(slow, async () =>
        {
            opening = doc.OpenAsync(slow);
            await Task.Delay(100);
            doc.Replace(BreadboardKind.Points830);
            doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
            await Task.Delay(200);
        });
        await opening;
        Assert.Null(doc.Path);
        Assert.Single(doc.Editor.Views.Circuit.Components);
    }

    /// <summary>
    /// Revisión de ChatGPT (9): una copia de la versión 1 en vuelo, se edita a la 2 y «No guardar»: al acabar la copia no devuelve la
    /// marca a la 1, y el tic siguiente no escribe la copia descartada. Corre como en la ventana, con las continuaciones en una cola.
    /// </summary>
    [Fact]
    public void An_autosave_in_flight_does_not_undo_the_mark_of_discarding()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string copy = doc.Autosave.PathFor(null);
        var before = SynchronizationContext.Current;
        var ui = new UiQueue();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
            var copying = doc.WriteAutosaveAsync();
            // Hasta que la copia está escrita: su continuación (poner la marca) queda en la cola, sin correr.
            ui.RunWhile(() => !File.Exists(copy));
            doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
            var discarding = doc.DiscardChanges();
            ui.RunUntil(Task.WhenAll(copying, discarding));
            Assert.False(File.Exists(copy));
            var tick = doc.WriteAutosaveAsync();
            ui.RunUntil(tick);
            Assert.False(File.Exists(copy));
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    [Fact]
    public async Task N1_una_discrepancia_invalidada_no_llega_al_dialogo()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("viejo" + UnicompFolder.Extension);
        UnicompFolder.Save(folder, new Assembly(), null);
        string circuit = Path.Combine(folder, "circuito.json");
        File.AppendAllText(circuit, " ");
        var opening = doc.OpenAsync(folder);
        await Task.Delay(150);
        Assert.False(opening.IsCompleted);
        doc.Replace(BreadboardKind.Points400);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.False(await opening);
        Assert.Null(doc.Path);
        Assert.Single(doc.Editor.Views.Circuit.Components);
        Assert.True(doc.HasChanges);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task N1_la_respuesta_no_revive_una_apertura_que_quedo_atras(bool anotherOpen)
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("viejo" + UnicompFolder.Extension);
        UnicompFolder.Save(folder, new Assembly(), null);
        File.AppendAllText(Path.Combine(folder, "circuito.json"), " ");
        var shown = new TaskCompletionSource();
        var answer = new TaskCompletionSource<bool>();
        Func<bool>? stillCurrent = null;
        var opening = doc.OpenWithConfirmationAsync(folder, (_, current) =>
        {
            stillCurrent = current;
            shown.SetResult();
            return answer.Task;
        });
        await shown.Task.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.True(stillCurrent!());
        string? expectedPath = null;
        if (anotherOpen)
        {
            expectedPath = dir.File("otro.unicomp");
            using (var stream = File.Create(expectedPath)) UnicompFile.Save(stream, new Assembly(), null);
            Assert.True(await doc.OpenAsync(expectedPath));
        }
        else doc.Replace(BreadboardKind.Points400);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.False(stillCurrent());
        answer.SetResult(true);
        Assert.False(await opening);
        Assert.Equal(expectedPath, doc.Path);
        Assert.Single(doc.Editor.Views.Circuit.Components);
        Assert.True(doc.HasChanges);
    }

    [Fact]
    public async Task N1_confirmar_la_peticion_vigente_si_abre_el_proyecto()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("confirmado" + UnicompFolder.Extension);
        UnicompFolder.Save(folder, new Assembly(), null);
        File.AppendAllText(Path.Combine(folder, "circuito.json"), " ");
        int questions = 0;
        Assert.True(await doc.OpenWithConfirmationAsync(folder, (mismatch, current) =>
        {
            questions++;
            Assert.Contains("circuito.json", mismatch.Files);
            Assert.True(current());
            return Task.FromResult(true);
        }));
        Assert.Equal(1, questions);
        Assert.Equal(folder, doc.Path);
    }

    // La cola de la interfaz: lo que se publica espera a que la prueba lo corra.
    internal sealed class UiQueue : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Run, object? State)> _posts = [];

        public override void Post(SendOrPostCallback d, object? state) => _posts.Add((d, state));

        public void RunWhile(Func<bool> condition)
        {
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (condition() && DateTime.UtcNow < limit)
            {
                if (_posts.TryTake(out var post)) post.Run(post.State);
                else Thread.Sleep(5);
            }
        }

        public void RunUntil(Task task)
        {
            RunWhile(() => !task.IsCompleted);
            Assert.True(task.IsCompleted);
        }
    }

    /// <summary>Revisión de c71c118 (7): recargar tras Git es otro montaje en memoria: la generación sube.</summary>
    [Fact]
    public async Task Review7_reload_after_git_is_a_new_generation()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("unido.unicompdir");
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        int generation = doc.Generation;
        Assert.True(await doc.MergeWriteAsync(generation, () => true, () => { }, () => { }));
        Assert.NotEqual(generation, doc.Generation);
    }
}
