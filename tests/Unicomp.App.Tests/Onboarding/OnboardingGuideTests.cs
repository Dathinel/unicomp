// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Onboarding;
using Unicomp.App.Services.Settings;

namespace Unicomp.App.Tests.Onboarding;

/// <summary>El recorrido y las pistas de una sola vez (diseno.md §3.9): puros, sin ventana.</summary>
public sealed class OnboardingGuideTests
{
    [Fact]
    public void El_recorrido_tiene_los_seis_pasos_en_orden()
    {
        Assert.Equal(6, OnboardingGuide.Tour.Count);
        Assert.Equal(
            [TourTarget.Catalog, TourTarget.Canvas, TourTarget.Wire, TourTarget.Simulate, TourTarget.Guide, TourTarget.Report],
            OnboardingGuide.Tour.Select(s => s.Target).ToArray());
        Assert.All(OnboardingGuide.Tour, s =>
        {
            Assert.False(string.IsNullOrWhiteSpace(s.Title));
            Assert.False(string.IsNullOrWhiteSpace(s.Text));
        });
    }

    [Fact]
    public void El_primer_arranque_ofrece_el_recorrido_una_sola_vez()
    {
        var settings = new AppSettings();

        Assert.True(OnboardingGuide.ShouldOfferTour(settings));
        OnboardingGuide.MarkTourDone(settings);
        Assert.False(OnboardingGuide.ShouldOfferTour(settings));
    }

    [Fact]
    public void Una_pista_se_da_una_sola_vez_y_queda_anotada()
    {
        var settings = new AppSettings();

        Assert.Equal(OnboardingGuide.FirstOrbit, OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstOrbit)?.Id);
        Assert.Null(OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstOrbit));
        Assert.Contains(OnboardingGuide.FirstOrbit, settings.HintsShown);
    }

    [Fact]
    public void En_un_mismo_refresco_solo_sale_una_pista_y_la_otra_queda_para_despues()
    {
        var settings = new AppSettings();
        var turn = new OnboardingGuide.HintTurn();

        Assert.Null(OnboardingGuide.TakeHint(settings, "no-existe", turn));
        Assert.Equal(OnboardingGuide.FirstSimulate, OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstSimulate, turn)?.Id);
        Assert.Null(OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstValue, turn));
        Assert.DoesNotContain(OnboardingGuide.FirstValue, settings.HintsShown);

        var next = new OnboardingGuide.HintTurn();
        Assert.Equal(OnboardingGuide.FirstValue, OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstValue, next)?.Id);
    }

    [Fact]
    public void Una_pista_desconocida_o_con_las_pistas_apagadas_no_se_da()
    {
        var settings = new AppSettings();

        Assert.Null(OnboardingGuide.TakeHint(settings, "no-existe"));
        Assert.Empty(settings.HintsShown);

        settings.HintsEnabled = false;
        Assert.Null(OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstWire));
        Assert.Empty(settings.HintsShown);
    }

    [Fact]
    public void Volver_a_mostrar_las_pistas_las_reactiva_todas()
    {
        var settings = new AppSettings { HintsEnabled = false };
        OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstValue);
        settings.HintsShown.Add(OnboardingGuide.FirstValue);

        OnboardingGuide.ResetHints(settings);

        Assert.True(settings.HintsEnabled);
        Assert.Empty(settings.HintsShown);
        Assert.NotNull(OnboardingGuide.TakeHint(settings, OnboardingGuide.FirstValue));
    }
}
