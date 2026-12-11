// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Crashes;

namespace Unicomp.App.Tests.Crashes;

public class CrashReporterTests
{
    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public void Reports_at_the_same_instant_have_distinct_paths_and_contents()
    {
        using var dir = new TempDirectory();
        var reporter = new CrashReporter(dir.Path, "0.1.0", new FixedTimeProvider());

        string? first = reporter.Write("primero");
        string? second = reporter.Write("segundo");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first, second);
        Assert.Equal(2, Directory.GetFiles(dir.Path, "*.txt").Length);
        Assert.Contains("primero", File.ReadAllText(first), StringComparison.Ordinal);
        Assert.Contains("segundo", File.ReadAllText(second), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void Concurrent_reporters_at_the_same_instant_keep_complete_reports()
    {
        using var dir = new TempDirectory();
        string?[] paths = new string?[CrashReporter.KeepReports];
        Parallel.For(0, paths.Length, i =>
            paths[i] = new CrashReporter(dir.Path, "0.1.0", new FixedTimeProvider()).Write($"fallo {i}"));

        Assert.Equal(paths.Length, paths.Distinct().Count());
        for (int i = 0; i < paths.Length; i++)
        {
            Assert.NotNull(paths[i]);
            Assert.Contains($"fallo {i}\n", File.ReadAllText(paths[i]!), StringComparison.Ordinal);
        }

        Assert.Equal(CrashReporter.KeepReports, Directory.GetFiles(dir.Path, "*.txt").Length);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void Trimming_preserves_the_current_report_even_if_the_clock_moves_backwards()
    {
        using var dir = new TempDirectory();
        for (int i = 0; i < CrashReporter.KeepReports; i++)
        {
            File.WriteAllText(dir.File($"2099-01-01_00-00-{i:00}-000.txt"), "futuro");
        }

        string? path = new CrashReporter(dir.Path, "0.1.0", new FixedTimeProvider()).Write("actual");

        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        Assert.Equal(CrashReporter.KeepReports, Directory.GetFiles(dir.Path, "*.txt").Length);
    }

    [Fact]
    public void Write_leaves_a_report_with_version_and_details()
    {
        using var dir = new TempDirectory();
        var reporter = new CrashReporter(Path.Combine(dir.Path, CrashReporter.FolderName), "0.1.0");

        string? path = reporter.Write("System.InvalidOperationException: falló\n   at Unicomp.App.X()");

        Assert.NotNull(path);
        string text = File.ReadAllText(path);
        Assert.StartsWith("Unicomp 0.1.0", text, StringComparison.Ordinal);
        Assert.Contains("at Unicomp.App.X()", text, StringComparison.Ordinal);
        Assert.Contains(UnexpectedErrorNotice.ReportsFolder.Split('\\')[^1], path, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(reporter.Folder, "*.tmp"));
    }

    [Fact]
    public void Keeps_only_the_newest_reports()
    {
        using var dir = new TempDirectory();
        var reporter = new CrashReporter(dir.Path, "0.1.0");
        for (int i = 0; i < CrashReporter.KeepReports + 5; i++)
        {
            File.WriteAllText(dir.File($"2000-01-01_00-00-{i:00}-000.txt"), "viejo");
        }

        string? newest = reporter.Write("nuevo");

        string[] left = Directory.GetFiles(dir.Path, "*.txt");
        Assert.Equal(CrashReporter.KeepReports, left.Length);
        Assert.Contains(newest, left);
        Assert.DoesNotContain(dir.File("2000-01-01_00-00-00-000.txt"), left);
    }

    [Fact]
    public void Cannot_write_returns_null_without_throwing()
    {
        using var dir = new TempDirectory();
        string blocker = dir.File("archivo");
        File.WriteAllText(blocker, "no es una carpeta");

        Assert.Null(new CrashReporter(blocker, "0.1.0").Write("x"));
    }

    [Fact]
    public void Notice_names_the_report_or_the_folder_and_never_the_technical_message()
    {
        Assert.Contains(UnexpectedErrorNotice.ReportsFolder, UnexpectedErrorNotice.Describe(null), StringComparison.Ordinal);
        Assert.Contains(UnexpectedErrorNotice.ReportsFolder, UnexpectedErrorNotice.Describe(" "), StringComparison.Ordinal);
        Assert.Contains(@"C:\x\fallos\1.txt", UnexpectedErrorNotice.Describe(@"C:\x\fallos\1.txt"), StringComparison.Ordinal);
        Assert.DoesNotContain("Rodaje", UnexpectedErrorNotice.Describe(null), StringComparison.Ordinal);
    }
}
