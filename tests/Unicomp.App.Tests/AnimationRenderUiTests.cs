using Unicomp.App.Tests.Theme;

namespace Unicomp.App.Tests;

public class AnimationRenderUiTests
{
    [Fact]
    public void Timeline_exposes_export_queue_and_optional_explode_paths()
    {
        string root = NoLooseColorsTest.RepositoryRoot();
        string timeline = File.ReadAllText(Path.Combine(root, "src", "Unicomp.App", "Views", "Timeline", "TimelineView.xaml"));
        Assert.Contains("anim.render", timeline, StringComparison.Ordinal);
        Assert.Contains("anim.renderQueue", timeline, StringComparison.Ordinal);
        Assert.Contains("anim.trails", timeline, StringComparison.Ordinal);
        var actions = Services.Shortcuts.ShortcutCatalog.CreateRegistry().Actions;
        foreach (string id in new[] { "anim.render", "anim.renderQueue", "anim.trails" }) Assert.Contains(actions, a => a.Id == id);
        string shell = File.ReadAllText(Path.Combine(root, "src", "Unicomp.App", "Shell", "MainWindow.Timeline.cs"));
        Assert.Contains("ExecuteRender(id)", shell, StringComparison.Ordinal);
    }
}
