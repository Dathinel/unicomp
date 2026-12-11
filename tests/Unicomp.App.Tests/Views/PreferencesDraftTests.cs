// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Preferences.Logic;

namespace Unicomp.App.Tests.Views;

/// <summary>Preferencias trabaja sobre un Clone(): Guardar copia solo lo editable (diseno.md §3.9).</summary>
public sealed class PreferencesDraftTests
{
    [Fact]
    public void OpenScad_se_guarda_y_dice_cual_usa_o_que_falta()
    {
        var live = new AppSettings();
        var draft = live.Clone();
        draft.OpenScad = @"C:\Program Files\OpenSCAD";
        PreferencesDraft.Commit(draft, live);
        Assert.Equal(@"C:\Program Files\OpenSCAD", live.OpenScad);
        Assert.StartsWith("No se encuentra OpenSCAD: descárguelo de openscad.org", PreferencesDraft.OpenScadStatus(null, null), StringComparison.Ordinal);
        Assert.StartsWith("Ahí no está openscad.exe", PreferencesDraft.OpenScadStatus(@"D:\x", null), StringComparison.Ordinal);
        Assert.Equal(@"Las piezas de .scad se generan con D:\o\openscad.exe.", PreferencesDraft.OpenScadStatus(null, @"D:\o\openscad.exe"));
    }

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
    public void La_carpeta_del_modulo_del_ESP32_se_guarda_y_se_explica()
    {
        var live = new AppSettings();
        var draft = live.Clone();
        draft.Esp32ModuleFolder = @"D:\modulos\esp32";
        PreferencesDraft.Commit(draft, live);
        Assert.Equal(@"D:\modulos\esp32", live.Esp32ModuleFolder);
        draft.Esp32ModuleFolder = "relativa";
        PreferencesDraft.Commit(draft, live);
        Assert.Null(live.Esp32ModuleFolder);

        Assert.Equal("Módulo encontrado en esta carpeta.", PreferencesDraft.ModuleStatus(@"D:\m\", @"D:\m\unicomp-mcu-esp32.exe"));
        Assert.Equal(@"En esa carpeta no está unicomp-mcu-esp32.exe; se usa el de E:\e\unicomp-mcu-esp32.exe.", PreferencesDraft.ModuleStatus(@"D:\m", @"E:\e\unicomp-mcu-esp32.exe"));
        Assert.Equal(@"Se usa el módulo de E:\e\unicomp-mcu-esp32.exe.", PreferencesDraft.ModuleStatus(null, @"E:\e\unicomp-mcu-esp32.exe"));
        Assert.StartsWith("No se encuentra el módulo del ESP32: sin él", PreferencesDraft.ModuleStatus(" ", null), StringComparison.Ordinal);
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
