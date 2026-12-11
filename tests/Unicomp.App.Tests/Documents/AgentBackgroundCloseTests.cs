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
using Unicomp.App.Shell;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;

namespace Unicomp.App.Tests.Documents;

[Collection("Agent environment")]
public sealed class AgentBackgroundCloseTests
{
    private static DocumentSession Create(TempDirectory dir) => new(new EditorSession(new ComponentCatalog(1, [])), new AutosaveStore(dir.File("autosave")));

    [Fact]
    public async Task Background_close_waits_for_save_even_when_autosave_is_current()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        doc.Editor.Views.EditCad("cambio", () => doc.Editor.Views.Assembly.Notes = "cambio");
        Assert.True(await doc.WriteAutosaveAsync());
        var window = new MainWindow(doc);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        string path = dir.File("proyecto.unicompdir");
        int validations = 0;
        var saving = doc.SaveAsync(path, doc.Editor.Views, () => Task.FromResult<byte[]?>(null), validateWrite: _ =>
        {
            if (Interlocked.Increment(ref validations) != 2) return;
            entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("No se liberó el guardado.");
        });
        Task? closing = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(await doc.WriteAutosaveAsync());
            closing = window.CloseInBackgroundAsync();
            Assert.False(closing.IsCompleted);
            Assert.False(window.Closed);
            await window.CloseInBackgroundAsync();
            Assert.False(window.Closed);
        }
        finally
        {
            release.Set();
            Assert.Equal(SaveOutcome.Saved, await saving);
            if (closing is not null) await closing;
        }
        Assert.True(window.Closed);
        Assert.False(doc.Busy);
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public async Task Background_close_timeout_logs_and_allows_a_later_signal()
    {
        using var dir = new TempDirectory();
        string? previous = Environment.GetEnvironmentVariable(AppDataPaths.OverrideVariable);
        Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, Path.GetDirectoryName(dir.File("cierre.log")));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(Create(dir));
        window.SetCloseWait(TimeSpan.FromMilliseconds(40));
        var work = window.QueueTeamWork(() => release.Task);
        try
        {
            await window.CloseInBackgroundAsync();
            Assert.False(window.Closed);
            Assert.Contains("cola de guardado", File.ReadAllText(dir.File("cierre.log")), StringComparison.Ordinal);
            release.SetResult();
            await work;
            await window.CloseInBackgroundAsync();
            Assert.True(window.Closed);
        }
        finally
        {
            release.TrySetResult();
            await work;
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, previous);
        }
    }

    [Fact]
    public async Task Background_close_budget_also_bounds_a_queued_autosave()
    {
        using var dir = new TempDirectory();
        string? previous = Environment.GetEnvironmentVariable(AppDataPaths.OverrideVariable);
        Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, Path.GetDirectoryName(dir.File("cierre.log")));
        var doc = Create(dir);
        doc.Editor.Views.EditCad("cambio", () => doc.Editor.Views.Assembly.Notes = "cambio");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = doc.SaveCodeAsync(() => release.Task);
        var window = new MainWindow(doc);
        window.SetCloseWait(TimeSpan.FromMilliseconds(40));
        try
        {
            await window.CloseInBackgroundAsync();
            Assert.False(window.Closed);
            Assert.True(doc.Busy);
            Assert.Contains("autoguardado no terminó", File.ReadAllText(dir.File("cierre.log")), StringComparison.Ordinal);
        }
        finally
        {
            release.TrySetResult();
            await work;
            Assert.True(await doc.DrainAsync(TimeSpan.FromSeconds(5)));
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, previous);
        }
        await window.CloseInBackgroundAsync();
        Assert.True(window.Closed);
    }

    [Fact]
    public async Task Background_close_logs_autosave_failure_and_still_drains()
    {
        using var dir = new TempDirectory();
        string? previous = Environment.GetEnvironmentVariable(AppDataPaths.OverrideVariable);
        Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, Path.GetDirectoryName(dir.File("cierre.log")));
        var doc = Create(dir);
        doc.Editor.Views.EditCad("cambio", () => doc.Editor.Views.Assembly.Notes = "cambio");
        File.WriteAllText(dir.File("autosave"), "impide crear la carpeta de autoguardado");
        var window = new MainWindow(doc);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = window.QueueTeamWork(() => release.Task);
        Task? closing = null;
        try
        {
            closing = window.CloseInBackgroundAsync();
            Assert.False(window.Closed);
            release.SetResult();
            await Task.WhenAll(work, closing);
            Assert.True(window.Closed);
            Assert.Contains("No se pudo autoguardar", File.ReadAllText(dir.File("cierre.log")), StringComparison.Ordinal);
        }
        finally
        {
            release.TrySetResult();
            await work;
            if (closing is not null) await closing;
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, previous);
        }
    }
}
