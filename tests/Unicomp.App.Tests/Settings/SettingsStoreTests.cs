// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Services;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Tests.Settings;

public class SettingsStoreTests
{
    /// <summary>Lo que tardó cada fase de las operaciones largas se guarda en los ajustes y alimenta el historial de la barra de progreso.</summary>
    [Fact]
    public void Phase_durations_round_trip_and_feed_the_history()
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        var store = new SettingsStore(path);
        var history = new Unicomp.Core.Progress.PhaseHistory(store.Current.PhaseDurations);
        history.Record("compilar.enlazar", 4.5);
        history.Record("compilar.enlazar", 5.5);
        store.Save();
        var loaded = new SettingsStore(path);
        Assert.Null(loaded.Load());
        Assert.Equal(5.0, new Unicomp.Core.Progress.PhaseHistory(loaded.Current.PhaseDurations).Expected("compilar.enlazar"));
    }

    [Fact]
    public void Save_and_load_round_trips_everything()
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        var store = new SettingsStore(path);
        AppSettings s = store.Current;
        s.WindowWidth = 1600;
        s.WindowHeight = 1000;
        s.WindowX = -8;
        s.WindowY = 12.5;
        s.WindowMaximized = true;
        s.CatalogWidth = 310;
        s.BenchShare = 0.4;
        s.BenchCollapsed = false;
        s.RightPanelTab = "guia";
        s.DefaultView = CanvasView.Split;
        s.Sections["favoritos"] = false;
        s.Favorites.Add("led_5mm_rojo");
        s.LastOpenFolder = @"D:\Montajes con espacios\ñ";
        s.Theme = AppSettings.LightTheme;
        s.AccentColor = "#3daa6b";
        s.UiScale = 125;
        s.Layers["avisos"] = false;
        s.OpenBenchOnMeasure = false;
        s.SimulationSpeed = 0.1;
        s.LastUpdateCheck = new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero);
        s.StudentName = "Ana";
        s.AddRecentFile(@"C:\a.unicomp");
        store.Save();

        var loaded = new SettingsStore(path);
        Assert.Null(loaded.Load());
        AppSettings l = loaded.Current;
        Assert.Equal((1600, 1000, -8, 12.5, true), (l.WindowWidth, l.WindowHeight, l.WindowX, l.WindowY, l.WindowMaximized));
        Assert.Equal((310, 0.4, false, "guia", CanvasView.Split), (l.CatalogWidth, l.BenchShare, l.BenchCollapsed, l.RightPanelTab, l.DefaultView));
        Assert.False(l.Sections["favoritos"]);
        Assert.Equal(["led_5mm_rojo"], l.Favorites);
        Assert.Equal(@"D:\Montajes con espacios\ñ", l.LastOpenFolder);
        Assert.Equal((AppSettings.LightTheme, "#3DAA6B", 125), (l.Theme, l.AccentColor, l.UiScale));
        Assert.False(l.Layers["avisos"]);
        Assert.False(l.OpenBenchOnMeasure);
        Assert.Equal(0.1, l.SimulationSpeed);
        Assert.Equal(s.LastUpdateCheck, l.LastUpdateCheck);
        Assert.Equal("Ana", l.StudentName);
        Assert.Equal([@"C:\a.unicomp"], l.RecentFiles);
        Assert.Contains("\"Split\"", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_file_gives_factory_defaults()
    {
        using var dir = new TempDirectory();
        var store = new SettingsStore(dir.File(SettingsStore.FileName));
        Assert.Null(store.Load());
        AppSettings s = store.Current;
        Assert.Equal((0d, 0d, (double?)null, false), (s.WindowWidth, s.WindowHeight, s.WindowX, s.WindowMaximized));
        Assert.Equal((280d, 320d, 0.25, true), (s.CatalogWidth, s.RightPanelWidth, s.BenchShare, s.BenchCollapsed));
        Assert.Equal((AppSettings.GraphiteTheme, (string?)null, 100), (s.Theme, s.AccentColor, s.UiScale));
        Assert.Equal((2, true, true, true), (s.AutosaveMinutes, s.CheckForUpdates, s.ShowStartPage, s.HintsEnabled));
        Assert.Equal(AppSettings.CurrentVersion, s.Version);
    }

    [Fact]
    public void Older_file_with_unknown_fields_migrates_to_current_version()
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        File.WriteAllText(path, """{ "version": 0, "catalogWidth": 350, "ajusteViejo": true, "sections": null, "favorites": null }""");
        var store = new SettingsStore(path);

        Assert.Null(store.Load());

        Assert.Equal(AppSettings.CurrentVersion, store.Current.Version);
        Assert.Equal(350, store.Current.CatalogWidth);
        Assert.Empty(store.Current.Sections);
        Assert.Empty(store.Current.Favorites);
        store.Save();
        Assert.DoesNotContain("ajusteViejo", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void Nonsense_values_are_clamped()
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        File.WriteAllText(path, """
            { "catalogWidth": 5, "rightPanelWidth": 99999, "benchShare": -3, "windowWidth": 10, "windowX": 1e9,
              "uiScale": 97, "theme": "Morado", "accentColor": "verde", "simulationSpeed": 500, "autosaveMinutes": 0,
              "simulationStepMicros": -1, "lastOpenFolder": "relativa\\carpeta", "recentFiles": ["", "  ", "x.unicomp", "X.UNICOMP"],
              "rightPanelTab": " ", "defaultBoard": "" }
            """);
        var store = new SettingsStore(path);

        Assert.Null(store.Load());

        AppSettings s = store.Current;
        Assert.Equal((200d, 700d, 0.1, 800d), (s.CatalogWidth, s.RightPanelWidth, s.BenchShare, s.WindowWidth));
        Assert.Equal(20000, s.WindowX);
        Assert.Equal((100, AppSettings.GraphiteTheme, (string?)null), (s.UiScale, s.Theme, s.AccentColor));
        Assert.Equal((100d, 1, 1), (s.SimulationSpeed, s.AutosaveMinutes, s.SimulationStepMicros));
        Assert.Null(s.LastOpenFolder);
        Assert.Equal(["x.unicomp"], s.RecentFiles);
        Assert.Equal(("inspector", "Protoboard_830"), (s.RightPanelTab, s.DefaultBoard));
    }

    [Theory]
    [InlineData("no es json")]
    [InlineData("""{ "defaultView": "Cubista" }""")]
    public void Damaged_file_is_set_aside_and_defaults_are_used(string content)
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        File.WriteAllText(path, content);
        var store = new SettingsStore(path);

        string? warning = store.Load();

        Assert.NotNull(warning);
        Assert.Contains("dañado", warning, StringComparison.Ordinal);
        Assert.True(File.Exists(dir.File("ajustes.dañado.json")));
        Assert.False(File.Exists(path));
        Assert.Equal(CanvasView.Assembly, store.Current.DefaultView);
        store.Save();
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Second_load_returns_the_same_warning()
    {
        // Program.Main y App.OnLaunched llaman Load() las dos: el aviso de archivo dañado debe sobrevivir a la segunda.
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        File.WriteAllText(path, "no es json");
        var store = new SettingsStore(path);
        string? warning = store.Load();
        Assert.NotNull(warning);
        Assert.Equal(warning, store.Load());
    }

    [Fact]
    public void SaveIfChanged_only_writes_when_something_changed()
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        var store = new SettingsStore(path);
        Assert.Null(store.Load());

        Assert.True(store.SaveIfChanged());
        Assert.False(store.SaveIfChanged());
        store.Current.CatalogWidth = 400;
        Assert.True(store.SaveIfChanged());
        Assert.False(store.SaveIfChanged());

        var reloaded = new SettingsStore(path);
        Assert.Null(reloaded.Load());
        Assert.Equal(400, reloaded.Current.CatalogWidth);
        Assert.False(reloaded.SaveIfChanged());
    }

    [Fact]
    public void Atomic_write_leaves_no_temporaries()
    {
        using var dir = new TempDirectory();
        string path = dir.File("sub carpeta/x.json");
        AppDataPaths.WriteAllTextAtomic(path, "uno");
        AppDataPaths.WriteAllTextAtomic(path, "dos ñ");
        Assert.Equal("dos ñ", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Recent_files_and_components_have_no_repeats_and_a_maximum()
    {
        var s = new AppSettings();
        for (int i = 0; i < 15; i++)
        {
            s.AddRecentFile($@"C:\m{i}.unicomp");
            s.AddRecentComponent($"pieza{i}");
        }

        s.AddRecentFile(@"C:\M3.UNICOMP");

        Assert.Equal(AppSettings.MaxRecentFiles, s.RecentFiles.Count);
        Assert.Equal(@"C:\M3.UNICOMP", s.RecentFiles[0]);
        Assert.Single(s.RecentFiles, p => p.Equals(@"C:\m3.unicomp", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AppSettings.MaxRecentComponents, s.RecentComponents.Count);
        Assert.Equal("pieza14", s.RecentComponents[0]);
    }

    [Fact]
    public void Clone_is_independent()
    {
        var s = new AppSettings { CatalogWidth = 333 };
        s.Favorites.Add("a");
        AppSettings copy = s.Clone();
        copy.CatalogWidth = 444;
        copy.Favorites.Add("b");
        Assert.Equal(333, s.CatalogWidth);
        Assert.Equal(["a"], s.Favorites);
        Assert.Equal(["a", "b"], copy.Favorites);
    }

    [Theory]
    [InlineData("#3DAA6B", 0x3DAA6Bu)]
    [InlineData("3daa6b", 0x3DAA6Bu)]
    [InlineData(" #FFFFFF ", 0xFFFFFFu)]
    [InlineData("#FF3DAA6B", null)]
    [InlineData("verde", null)]
    [InlineData(null, null)]
    public void Accent_parses_only_rgb(string? text, uint? expected) => Assert.Equal(expected, AppSettings.ParseRgb(text));

    [Fact]
    public void Layers_are_visible_by_default_and_toggle()
    {
        var s = new AppSettings();
        Assert.True(s.LayerVisible(AppSettings.LayerLabels));
        Assert.False(s.ToggleLayer(AppSettings.LayerLabels));
        Assert.False(s.LayerVisible(AppSettings.LayerLabels));
        Assert.True(s.LayerVisible(AppSettings.LayerWires));
        Assert.True(s.ToggleLayer(AppSettings.LayerLabels));
        Assert.True(s.Layers[AppSettings.LayerLabels]);
    }

    [Fact]
    public void Data_root_follows_the_override_variable()
    {
        string? before = Environment.GetEnvironmentVariable(AppDataPaths.OverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, @"D:\datos de prueba\ñ");
            Assert.Equal(@"D:\datos de prueba\ñ", AppDataPaths.Root);
            Assert.Equal(@"D:\datos de prueba\ñ\ajustes.json", SettingsStore.DefaultPath);
            Assert.True(AppDataPaths.Overridden);
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, null);
            Assert.EndsWith(@"\Unicomp", AppDataPaths.Root, StringComparison.Ordinal);
            // Sin la variable, la carpeta es la de la persona: --capturar no deja ahí sus informes (ni poda los de ella).
            Assert.False(AppDataPaths.Overridden);
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, " ");
            Assert.False(AppDataPaths.Overridden);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, before);
        }
    }

    /// <summary>E2: el límite del historial viene en 20 versiones automáticas, se guarda y no admite negativos ni disparates.</summary>
    [Fact]
    public void The_history_limit_defaults_to_twenty_round_trips_and_is_clamped()
    {
        using var dir = new TempDirectory();
        string path = dir.File(SettingsStore.FileName);
        var store = new SettingsStore(path);
        Assert.Equal(20, store.Current.HistoryKeep);
        store.Current.HistoryKeep = 7;
        store.Save();
        var loaded = new SettingsStore(path);
        loaded.Load();
        Assert.Equal(7, loaded.Current.HistoryKeep);
        var settings = new AppSettings { HistoryKeep = -3 };
        settings.Normalize();
        Assert.Equal(0, settings.HistoryKeep);
        settings.HistoryKeep = 5000;
        settings.Normalize();
        Assert.Equal(1000, settings.HistoryKeep);
    }
}
