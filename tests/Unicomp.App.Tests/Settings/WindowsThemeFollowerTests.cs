// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

    [Fact]
    public void El_contraste_alto_de_Windows_reaplica_con_cualquier_ajuste_y_Resolve_lo_deja_mandar()
    {
        var follower = new WindowsThemeFollower();
        follower.Applied(AppSettings.GraphiteTheme, windowsIsLight: false, windowsHighContrast: false);
        Assert.False(follower.ShouldReapply(AppSettings.GraphiteTheme, windowsIsLight: true, windowsHighContrast: false));

        // Windows activa el contraste alto: aunque no se siga a Windows, el tema aplicado deja de ser el que toca.
        Assert.True(follower.ShouldReapply(AppSettings.GraphiteTheme, windowsIsLight: false, windowsHighContrast: true));
        Assert.Same(Themes.HighContrast, Themes.Resolve(AppSettings.GraphiteTheme, windowsIsLight: false, windowsHighContrast: true));
        follower.Applied(AppSettings.GraphiteTheme, windowsIsLight: false, windowsHighContrast: true);
        Assert.False(follower.ShouldReapply(AppSettings.GraphiteTheme, windowsIsLight: false, windowsHighContrast: true));

        // Al quitarlo vuelve el del ajuste; con «Seguir a Windows» el modo claro sigue contando.
        Assert.True(follower.ShouldReapply(AppSettings.GraphiteTheme, windowsIsLight: false, windowsHighContrast: false));
        Assert.Same(Themes.Graphite, Themes.Resolve(AppSettings.GraphiteTheme, windowsIsLight: false, windowsHighContrast: false));
        follower.Applied(AppSettings.FollowWindowsTheme, windowsIsLight: true, windowsHighContrast: true);
        Assert.True(follower.ShouldReapply(AppSettings.FollowWindowsTheme, windowsIsLight: true, windowsHighContrast: false));
        Assert.Same(Themes.Light, Themes.Resolve(AppSettings.FollowWindowsTheme, windowsIsLight: true, windowsHighContrast: false));
        follower.Applied(AppSettings.FollowWindowsTheme, windowsIsLight: true, windowsHighContrast: false);
        Assert.True(follower.ShouldReapply(AppSettings.FollowWindowsTheme, windowsIsLight: false, windowsHighContrast: false));
    }
}
