// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Autosave;
using Unicomp.App.Services.Documents;
using Unicomp.App.Views.Code;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Code;
using Unicomp.Core.Editor;

namespace Unicomp.App.Tests.Documents;

public sealed class DocumentSessionReview15Tests
{
    [Fact]
    public async Task N15_editar_el_primer_micro_mientras_se_guarda_el_segundo_no_descarta_sus_cambios()
    {
        using var dir = new TempDirectory();
        string p = dir.File("P.ino"), q = dir.File("Q.ino"), r = dir.File("R.ino");
        File.WriteAllText(p, "A");
        File.WriteAllText(q, "Q");
        File.WriteAllText(r, "R");
        var session = new DocumentSession(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));
        var first = CodeFile.Load(p);
        var view = new CodeView(session, first);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new CodeFile(q, new CodeDocument("Q"), write: (path, bytes) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("No se liberó la escritura.");
            File.WriteAllBytes(path, bytes);
        });
        view.AddMicro("U2", second);
        first.Document.Insert(1, "B");
        second.Document.Insert(1, "S");
        view.Link(r, refresh: false);
        view.Link(r, "U2");
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(first.Document.Modified);
            first.Document.Insert(2, "C");
        }
        finally { release.Set(); await view.FinishAsync(); }
        Assert.Same(first, view.Visible);
        Assert.Equal("ABC", view.Visible.Document.Text);
        Assert.True(view.HasUnsaved);
        Assert.Equal("AB", File.ReadAllText(p));
        Assert.NotNull(view.Hint);
        view.Refresh();
        await view.FinishAsync();
        Assert.Equal("ABC", File.ReadAllText(p));
        Assert.Equal("R", view.Visible.Document.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task N15_volver_al_sketch_no_muestra_texto_viejo_limpio(bool queued)
    {
        using var dir = new TempDirectory();
        string p = dir.File("P.ino"), q = dir.File("Q.ino");
        File.WriteAllText(p, "A");
        File.WriteAllText(q, "Q");
        var session = new DocumentSession(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var file = new CodeFile(p, new CodeDocument("A"), write: (path, bytes) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("No se liberó la escritura.");
            File.WriteAllBytes(path, bytes);
        });
        var view = new CodeView(session, file);
        file.Document.Insert(1, "B");
        var unblockQueue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task blocker = queued ? session.SaveCodeAsync(() => unblockQueue.Task) : Task.CompletedTask;
        try
        {
            view.Link(q);
            if (!queued) await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            view.Link(p);
            Assert.False(view.Syncing);
            Assert.Equal("AB", view.Visible.Document.Text);
            Assert.True(view.Visible.Document.Modified);
            Assert.True(session.Busy);
        }
        finally
        {
            release.Set();
            unblockQueue.TrySetResult();
            await blocker;
            await view.FinishAsync();
        }
        Assert.Equal("AB", File.ReadAllText(p));
        Assert.Equal("AB", view.Visible.Document.Text);
        Assert.False(view.Visible.Document.Modified);
        Assert.Same(file, view.Visible);
        Assert.False(session.Busy);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task N15_espera_el_guardado_y_solo_abre_el_ultimo_sketch(bool superseded)
    {
        using var dir = new TempDirectory();
        string p = dir.File("P.ino"), q = dir.File("Q.ino"), r = dir.File("R.ino");
        File.WriteAllText(p, "A");
        File.WriteAllText(q, "Q");
        File.WriteAllText(r, "R");
        var session = new DocumentSession(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));
        var file = CodeFile.Load(p);
        var view = new CodeView(session, file);
        file.Document.Insert(1, "B");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task blocker = session.SaveCodeAsync(() => release.Task);
        try
        {
            view.Link(q);
            if (superseded) view.Link(r);
            Assert.Same(file, view.Visible);
            Assert.False(view.Syncing);
            Assert.True(view.HasUnsaved);
        }
        finally
        {
            release.TrySetResult();
            await blocker;
            await view.FinishAsync();
        }
        Assert.Equal("AB", File.ReadAllText(p));
        Assert.Equal(superseded ? "R" : "Q", view.Visible.Document.Text);
        Assert.False(view.HasUnsaved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task N15_un_fallo_o_edicion_durante_el_guardado_conserva_el_documento_y_permite_reintentar(bool fail)
    {
        using var dir = new TempDirectory();
        string p = dir.File("P.ino"), q = dir.File("Q.ino");
        File.WriteAllText(p, "A");
        File.WriteAllText(q, "Q");
        var session = new DocumentSession(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool reject = fail;
        var file = new CodeFile(p, new CodeDocument("A"), write: (path, bytes) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("No se liberó la escritura.");
            if (reject) throw new IOException("Fallo controlado.");
            File.WriteAllBytes(path, bytes);
        });
        var view = new CodeView(session, file);
        file.Document.Insert(1, "B");
        view.Link(q);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (!fail) file.Document.Insert(2, "C");
        }
        finally
        {
            release.Set();
            if (fail) await Assert.ThrowsAsync<IOException>(view.FinishAsync);
            else await view.FinishAsync();
        }
        Assert.Same(file, view.Visible);
        Assert.True(view.HasUnsaved);
        Assert.False(view.Syncing);
        Assert.Equal(fail ? "A" : "AB", File.ReadAllText(p));
        if (!fail) Assert.NotNull(view.Hint);
        reject = false;
        view.ForgetCompletedTasks();
        view.Refresh();
        await view.FinishAsync();
        Assert.Equal(fail ? "AB" : "ABC", File.ReadAllText(p));
        Assert.Equal("Q", view.Visible.Document.Text);
        Assert.False(view.HasUnsaved);
    }
}
