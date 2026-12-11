// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests.Views;

public sealed class TeamGitThreadTests
{
    [Fact]
    public void Correction5_git_preparation_that_writes_disk_uses_the_document_write_queue()
    {
        string source = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Views", "Team", "TeamView.Git.cs"));
        Assert.DoesNotContain("await MergeReadAsync", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ApplyProposal(proposal)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("PrepareSave(", source, StringComparison.Ordinal);
        // Solo como respaldo del texto en caché (documento recién recuperado, sin historial): nunca la serialización directa.
        Assert.DoesNotContain("= views.Snapshot", source, StringComparison.Ordinal);
        Assert.Contains("views.CachedSnapshot ?? (DocumentHasChanges?.Invoke() == true ? views.Snapshot : null)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Correction3_merge_awaits_E1_flush_and_document_queue()
    {
        string source = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Views", "Team", "TeamView.Git.cs"));
        Assert.DoesNotContain("FlushCode?.Invoke()", source, StringComparison.Ordinal);
        Assert.Contains("await FlushCodeAsync()", source, StringComparison.Ordinal);
        Assert.Contains("MergeWriteAsync", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Correction3_disk_reads_and_choices_run_off_UI()
    {
        string source = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Views", "Team", "TeamView.Git.cs"));
        Assert.Contains("await Task.Run(() => resolve(choice))", source, StringComparison.Ordinal);
        Assert.DoesNotContain("using var disk = UnicompFolder.OpenAsZip(folder);", source, StringComparison.Ordinal);
    }

    [Fact]
    public void Correction3_report_defers_optional_authorship()
    {
        string source = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Shell", "MainWindow.Report.cs"));
        Assert.DoesNotContain("ProjectTeam.Authorship(teamFolder)", source, StringComparison.Ordinal);
        Assert.Contains("AuthorshipLoader", source, StringComparison.Ordinal);
    }

    // WinUI no se carga en estas pruebas: se vigilan los accesos que no pueden cruzar a Task.Run.
    [Theory]
    [InlineData("git.Send(note.Text)")]
    [InlineData("git.CreateBranch(branch.Text)")]
    [InlineData("NewGitMerge(git)")]
    public void Worker_callbacks_do_not_read_controls_or_construct_mergers_from_the_live_session(string unsafeAccess)
    {
        string source = File.ReadAllText(Path.Combine(NoLooseColorsTest.AppDirectory(), "Views", "Team", "TeamView.Git.cs"));
        Assert.DoesNotContain(unsafeAccess, source, StringComparison.Ordinal);
    }
}
