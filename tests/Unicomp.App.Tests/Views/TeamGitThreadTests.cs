using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests.Views;

public sealed class TeamGitThreadTests
{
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
