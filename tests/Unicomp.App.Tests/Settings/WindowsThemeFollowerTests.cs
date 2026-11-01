using Unicomp.App.Services.Settings;

namespace Unicomp.App.Tests.Settings;

public sealed class WindowsThemeFollowerTests
{
    [Fact]
    public void Solo_reaplica_si_sigue_a_Windows_y_el_modo_cambio()
    {
        var follower = new WindowsThemeFollower();
        follower.Applied(AppSettings.FollowWindowsTheme, windowsIsLight: false);
        Assert.False(follower.ShouldReapply(AppSettings.FollowWindowsTheme, windowsIsLight: false));
        Assert.True(follower.ShouldReapply(AppSettings.FollowWindowsTheme, windowsIsLight: true));
        Assert.False(follower.ShouldReapply(AppSettings.LightTheme, windowsIsLight: true));

        // Acaban de elegir «Seguir a Windows» en Preferencias: lo último aplicado fue Grafito, así que toca aplicar.
        follower.Applied(AppSettings.GraphiteTheme, windowsIsLight: true);
        Assert.True(follower.ShouldReapply(AppSettings.FollowWindowsTheme, windowsIsLight: true));
    }
}
