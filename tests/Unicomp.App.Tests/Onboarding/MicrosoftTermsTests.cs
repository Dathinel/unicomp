// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Onboarding;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Tests.Onboarding;

public class MicrosoftTermsTests
{
    [Theory]
    [InlineData(null, false, true)]
    [InlineData("", false, true)]
    [InlineData("windowsappsdk-2.5.0", false, true)]
    [InlineData(MicrosoftTerms.CurrentVersion, false, false)]
    [InlineData(null, true, false)]
    [InlineData("windowsappsdk-2.5.0", true, false)]
    [InlineData(MicrosoftTerms.CurrentVersion, true, false)]
    public void Only_interactive_sessions_without_current_terms_ask(string? accepted, bool automated, bool expected)
    {
        var settings = new AppSettings { AcceptedMicrosoftTermsVersion = accepted };

        Assert.Equal(expected, MicrosoftTerms.ShouldAsk(settings, automated));
        Assert.Equal(accepted, settings.AcceptedMicrosoftTermsVersion);
    }

    [Fact]
    public void Old_json_without_the_field_still_requires_acceptance()
    {
        AppSettings settings = JsonSerializer.Deserialize("""{"version":0,"tutorialSeen":true}""", SettingsJsonContext.Default.AppSettings)!;
        settings.Normalize();

        Assert.Null(settings.AcceptedMicrosoftTermsVersion);
        Assert.True(MicrosoftTerms.ShouldAsk(settings, automated: false));
        Assert.True(settings.TutorialSeen);
    }

    [Fact]
    public void Acceptance_round_trips_through_settings_and_clone()
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        var settings = new SettingsStore(path);
        Assert.Null(settings.Load());

        Assert.Null(MicrosoftTerms.Accept(settings));

        var loaded = new SettingsStore(path);
        Assert.Null(loaded.Load());
        Assert.Equal(MicrosoftTerms.CurrentVersion, loaded.Current.AcceptedMicrosoftTermsVersion);
        Assert.False(MicrosoftTerms.ShouldAsk(loaded.Current, automated: false));
        Assert.Equal(MicrosoftTerms.CurrentVersion, loaded.Current.Clone().AcceptedMicrosoftTermsVersion);
        Assert.Contains("\"acceptedMicrosoftTermsVersion\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Failed_save_accepts_for_this_session_but_not_the_next()
    {
        using var dir = new TempDirectory();
        string parent = dir.File("blocked");
        File.WriteAllText(parent, "No es una carpeta.");
        string path = Path.Combine(parent, SettingsStore.FileName);
        var settings = new SettingsStore(path);
        Assert.Null(settings.Load());

        Assert.NotNull(MicrosoftTerms.Accept(settings));

        Assert.False(MicrosoftTerms.ShouldAsk(settings.Current, automated: false));
        var nextSession = new SettingsStore(path);
        Assert.Null(nextSession.Load());
        Assert.True(MicrosoftTerms.ShouldAsk(nextSession.Current, automated: false));
        Assert.False(File.Exists(path));
    }
}
