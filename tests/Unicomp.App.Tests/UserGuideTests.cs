using Rodaje.App.Tests.Support;
using Unicomp.App.Services;

namespace Unicomp.App.Tests;

public sealed class UserGuideTests
{
    [Fact]
    public void Find_prefers_the_copy_next_to_the_published_program()
    {
        using var dir = new TempDirectory();
        string exe = dir.File(@"dist\Unicomp");
        Directory.CreateDirectory(exe);
        string bundled = dir.File(@"dist\guia-de-usuario\README.md");
        Directory.CreateDirectory(Path.GetDirectoryName(bundled)!);
        File.WriteAllText(bundled, "guía");
        string repo = dir.File(@"docs\guia\README.md");
        Directory.CreateDirectory(Path.GetDirectoryName(repo)!);
        File.WriteAllText(repo, "guía del repo");

        Assert.Equal(Path.GetFullPath(bundled), UserGuide.Find(exe));
    }

    [Fact]
    public void Find_falls_back_to_the_repo_copy_walking_up_from_the_exe()
    {
        using var dir = new TempDirectory();
        string exe = dir.File(@"dist\Unicomp");
        Directory.CreateDirectory(exe);
        string repo = dir.File(@"docs\guia\README.md");
        Directory.CreateDirectory(Path.GetDirectoryName(repo)!);
        File.WriteAllText(repo, "guía del repo");

        Assert.Equal(repo, UserGuide.Find(exe));
    }

    [Fact]
    public void Find_returns_null_without_any_copy()
    {
        using var dir = new TempDirectory();
        string exe = dir.File(@"dist\Unicomp");
        Directory.CreateDirectory(exe);

        Assert.Null(UserGuide.Find(exe));
    }
}
