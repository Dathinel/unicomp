using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Crashes;

namespace Unicomp.App.Tests.Crashes;

public class CrashReporterTests
{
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
