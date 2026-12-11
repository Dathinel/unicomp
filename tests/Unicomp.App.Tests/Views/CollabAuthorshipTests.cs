// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using Rodaje.App.Tests.Support;
using Unicomp.App.Views.Report.Logic;
using Unicomp.Core.Collab;
using Unicomp.Core.Report;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Views;

public sealed class CollabAuthorshipTests
{
    [Theory]
    [InlineData(false, "missing")]
    [InlineData(true, "missing")]
    [InlineData(false, "zip")]
    [InlineData(true, "zip")]
    [InlineData(false, "index")]
    [InlineData(true, "index")]
    public async Task Broken_history_is_only_read_when_requested_and_does_not_block_the_report(bool enabled, string corruption)
    {
        using var dir = new TempDirectory();
        string folder = dir.File("informe.unicompdir");
        UnicompFolder.Save(folder, new Assembly(), null);
        var version = ProjectHistory.Create(folder, [1, 2, 3], "Incompleta", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now);
        if (corruption == "missing") File.Delete(Path.Combine(folder, ProjectHistory.Folder, version.File));
        if (corruption == "index") File.WriteAllText(Path.Combine(folder, ProjectHistory.Folder, "versiones.json"), "{");
        int reads = 0;
        var loader = new AuthorshipLoader(() => { reads++; return ProjectTeam.Authorship(folder); });
        var model = new ReportModel { Title = "Informe conservado", Authorship = await loader.LoadAsync(enabled) };
        Assert.Equal(enabled ? 1 : 0, reads);
        Assert.Equal(enabled, loader.Error is not null);
        Assert.Null(model.Authorship);
        Assert.Contains("Informe conservado", ReportWriter.ToHtml(model));
        using var stream = new MemoryStream(DocxReportWriter.ToDocx(model));
        using var zip = new ZipArchive(stream);
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        Assert.Contains("INFORME CONSERVADO", reader.ReadToEnd());
    }

    [Fact]
    public async Task Loading_authorship_yields_while_history_is_read()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loader = new AuthorshipLoader(() =>
        {
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            return new ReportTable(["Parte"], [["Caja"]]);
        });
        var loading = loader.LoadAsync(true);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(loading.IsCompleted);
        }
        finally { release.Set(); }
        Assert.Equal("Caja", (await loading)!.Rows[0][0]);
    }
}
