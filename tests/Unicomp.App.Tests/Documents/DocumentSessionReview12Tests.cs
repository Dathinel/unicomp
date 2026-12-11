// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Autosave;
using Unicomp.App.Services.Documents;
using Unicomp.App.Shell;
using Unicomp.App.Tests.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Code;
using Unicomp.Core.Editor;

namespace Unicomp.App.Tests.Documents;

public sealed class DocumentSessionReview12Tests
{
    [Fact]
    public async Task N12_deshacer_durante_la_escritura_conserva_la_diferencia_con_el_disco()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        byte[] written = [];
        var document = new CodeDocument("A");
        document.Insert(1, "B");
        var file = new CodeFile("enlazado.ino", document, write: (_, bytes) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("No se liberó el escritor de prueba.");
            written = bytes;
        });
        var saving = file.SaveAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            document.Undo(out _);
        }
        finally { release.Set(); await saving; }
        Assert.Equal("AB", Encoding.UTF8.GetString(written));
        Assert.Equal("A", document.Text);
        Assert.True(document.Modified);
        document.Redo(out _);
        Assert.False(document.Modified);
        document.Undo(out _);
        await file.SaveAsync();
        Assert.Equal("A", Encoding.UTF8.GetString(written));
        Assert.False(document.Modified);
    }

    [Fact]
    public void N13_el_cierre_nativo_consulta_el_codigo_sin_guardar()
    {
        using var dir = new TempDirectory();
        var session = new DocumentSession(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));
        var window = new MainWindow(session, unsaved: true);
        Assert.True(window.NativeCloseCancelled());
        Assert.Equal(1, window.Confirmations);
        Assert.False(new MainWindow(session).NativeCloseCancelled());
        Assert.False(new MainWindow(session, unsaved: true, allowClose: true).NativeCloseCancelled());
        Assert.Contains("Canvas.Code.SaveSession = _document", Source("Shell/MainWindow.xaml.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public void N14_no_queda_una_entrada_sincrona_para_guardar_codigo()
    {
        Assert.DoesNotContain("public void Save()", Source("Views/Code/Logic/CodeFile.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("SaveFiles(", Source("Views/Code/CodeView.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain(".SaveAll()", Source("Shell/MainWindow.Actions.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain(".SaveAll()", Source("Shell/MainWindow.Team.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("_savingCode", Source("Views/Code/CodeView.cs"), StringComparison.Ordinal);
        Assert.DoesNotContain("_writeGate", Source("Views/Code/Logic/CodeFile.cs"), StringComparison.Ordinal);
        Assert.Contains("prepare: Canvas.Code.PrepareSave()", Source("Shell/MainWindow.Files.cs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task N13_N14_codigo_montaje_y_otro_codigo_comparten_orden_ocupacion_y_drenaje()
    {
        using var dir = new TempDirectory();
        var session = new DocumentSession(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        var document = new CodeDocument("A");
        document.Insert(1, "B");
        var file = new CodeFile(dir.File("enlazado.ino"), document, write: (_, bytes) =>
        {
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("No se liberó el escritor de prueba.");
            order.Add(Encoding.UTF8.GetString(bytes));
        });
        Task first = session.SaveCodeAsync(file.SaveAsync);
        Task? montage = null, second = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            document.Undo(out _);
            Assert.False(document.Modified); // La antigua marca limpia no permite cerrar: la sesión sigue ocupada.
            Assert.False(session.HasChanges);
            Assert.True(session.Busy);
            montage = session.SaveAsync(dir.File("montaje.unicomp"), session.Editor.Views, () =>
            {
                order.Add("montaje");
                return Task.FromResult<byte[]?>(null);
            });
            second = session.SaveCodeAsync(async () =>
            {
                if (document.Modified) await file.SaveAsync();
            });
            Assert.False(second.IsCompleted);
            Assert.False(await session.DrainAsync(TimeSpan.FromMilliseconds(30)));
            Assert.True(session.Busy);
            var window = new MainWindow(session);
            Assert.True(window.NativeCloseCancelled());
            Assert.Equal(1, window.Confirmations);
            Assert.Empty(order);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(first, montage ?? Task.CompletedTask, second ?? Task.CompletedTask);
        }
        Assert.Equal(["AB", "montaje", "A"], order);
        Assert.False(document.Modified);
        Assert.True(await session.DrainAsync(TimeSpan.FromSeconds(1)));
        Assert.False(session.Busy);
        Assert.True(File.Exists(dir.File("montaje.unicomp")));
    }

    [Fact]
    public async Task N14_un_segundo_guardado_no_impide_el_aviso_ni_pierde_el_fallo_tardio()
    {
        using var dir = new TempDirectory();
        var session = new DocumentSession(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var error = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        int notices = 0;
        var failure = new IOException("Fallo tardío controlado.");
        var closing = DocumentSavePipeline.RunAsync(async () =>
        {
            await session.SaveCodeAsync(async () =>
            {
                entered.SetResult();
                await release.Task;
                throw failure;
            });
            return SaveOutcome.Saved;
        }, new CloseBudget(TimeSpan.FromMilliseconds(50)), () => notices++, e => error.SetResult(e));
        Task? second = null;
        bool retried = false;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            second = session.SaveCodeAsync(() => { retried = true; return Task.CompletedTask; });
            Assert.Null(await closing.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, notices);
            Assert.False(retried);
            Assert.True(session.Busy);
        }
        finally
        {
            release.TrySetResult();
            await closing;
            if (second is not null) await second;
        }
        Assert.Same(failure, await error.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(retried);
        Assert.False(session.Busy);
    }

    private static string Source(string path) => File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), path));
}
