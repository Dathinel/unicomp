using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Preferences.Logic;

namespace Unicomp.App.Tests.Views;

/// <summary>Preferencias trabaja sobre un Clone(): Guardar copia solo lo editable (diseno.md §3.9).</summary>
public sealed class PreferencesDraftTests
{
    [Fact]
    public void Commit_copia_lo_editable_y_deja_la_ventana_y_los_recientes()
    {
        var live = new AppSettings { WindowWidth = 1600, CatalogWidth = 300 };
        live.RecentFiles.Add(@"C:\a.unicomp");
        AppSettings draft = live.Clone();
        draft.Theme = AppSettings.LightTheme;
        draft.AccentColor = "#4f9dde";
        draft.UiScale = 125;
        draft.Presentation = true;
        draft.OpenBenchOnMeasure = false;
        draft.SimulationSpeed = 0.1;
        draft.StudentName = " Ana ";
        draft.AutosaveMinutes = 7;
        draft.WindowWidth = 10;
        draft.CatalogWidth = 999;
        draft.RecentFiles.Clear();

        PreferencesDraft.Commit(draft, live);

        Assert.Equal((AppSettings.LightTheme, "#4F9DDE", 125, true, false, 0.1, "Ana", 7),
            (live.Theme, live.AccentColor, live.UiScale, live.Presentation, live.OpenBenchOnMeasure, live.SimulationSpeed, live.StudentName, live.AutosaveMinutes));
        Assert.Equal((1600d, 300d), (live.WindowWidth, live.CatalogWidth));
        Assert.Equal([@"C:\a.unicomp"], live.RecentFiles);
        Assert.Equal(0xFF4F9DDEu, live.Accent);
    }

    [Fact]
    public void La_velocidad_del_archivo_cae_en_la_opcion_mas_cercana()
    {
        Assert.Equal(0, PreferencesDraft.SpeedIndex(1));
        Assert.Equal(1, PreferencesDraft.SpeedIndex(0.2));
        Assert.Equal(2, PreferencesDraft.SpeedIndex(0));
        Assert.Equal(0, PreferencesDraft.SpeedIndex(50));
    }
}
