// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Simulation;

namespace Unicomp.Core.Tests;

/// <summary>Formas de onda de las fuentes: valores en fases conocidas, offset, frecuencia y periodo.</summary>
public class WaveformTests
{
    [Fact]
    public void Continua_vale_lo_mismo_en_todo_instante()
    {
        var dc = new Dc(3.3);
        Assert.Equal(3.3, dc.Value(0));
        Assert.Equal(3.3, dc.Value(1.234));
        Assert.Equal(3.3, dc.Value(-5));
        dc.Level = 9;
        Assert.Equal(9, dc.Value(0));
    }

    [Fact]
    public void Senoidal_en_las_cuatro_fases_del_periodo()
    {
        // 2·sen(2π·t) con offset 1, f = 1 Hz: en 0, T/4, T/2 y 3T/4 vale 1, 3, 1 y −1.
        var s = new Sine(2, 1, offset: 1);
        Assert.Equal(1, s.Value(0), 12);
        Assert.Equal(3, s.Value(0.25), 12);
        Assert.Equal(1, s.Value(0.5), 12);
        Assert.Equal(-1, s.Value(0.75), 12);
    }

    [Fact]
    public void Senoidal_un_periodo_completo_vuelve_al_valor_inicial()
    {
        var s = new Sine(5, 440, offset: 2);
        double t = 0.001234;
        Assert.Equal(s.Value(t), s.Value(t + 1.0 / 440), 9);
        Assert.Equal(s.Value(t), s.Value(t + 7.0 / 440), 9);
    }

    [Fact]
    public void Senoidal_respeta_la_fase_inicial()
    {
        // Fase de 90°: sen(90°) = 1 en t = 0 → arranca en el pico.
        var s = new Sine(4, 100, phaseDegrees: 90);
        Assert.Equal(4, s.Value(0), 12);
    }

    [Fact]
    public void Pulso_alterna_nivel_alto_y_bajo_con_su_ancho()
    {
        // Periodo 10 ms, ancho 3 ms, retardo 2 ms: bajo hasta 2 ms, alto de 2 a 5 ms, bajo el resto.
        var p = new Pulse(0, 5, period: 10e-3, width: 3e-3, delay: 2e-3);
        Assert.Equal(0, p.Value(0));
        Assert.Equal(0, p.Value(1.9e-3));
        Assert.Equal(5, p.Value(2e-3));
        Assert.Equal(5, p.Value(4.9e-3));
        Assert.Equal(0, p.Value(5.1e-3));
        // El segundo periodo repite: alto otra vez entre 12 y 15 ms.
        Assert.Equal(5, p.Value(13e-3));
        Assert.Equal(0, p.Value(11e-3));
    }

    [Fact]
    public void Pulso_con_flancos_lineales_interpola_la_subida_y_la_bajada()
    {
        // Sube de 0 a 10 en 2 ms, alto 4 ms, baja en 2 ms: en mitad de cada flanco vale 5.
        var p = new Pulse(0, 10, period: 10e-3, width: 4e-3, rise: 2e-3, fall: 2e-3);
        Assert.Equal(5, p.Value(1e-3), 9);
        Assert.Equal(10, p.Value(2.5e-3), 9);
        Assert.Equal(5, p.Value(7e-3), 9);
    }

    [Fact]
    public void Lineal_a_trozos_interpola_y_se_mantiene_fuera_del_rango()
    {
        var pwl = new Piecewise([(0, 0), (2, 10), (4, 0)]);
        Assert.Equal(0, pwl.Value(-1));
        Assert.Equal(0, pwl.Value(0));
        Assert.Equal(5, pwl.Value(1), 12);   // mitad de la subida 0→10
        Assert.Equal(10, pwl.Value(2), 12);
        Assert.Equal(5, pwl.Value(3), 12);   // mitad de la bajada 10→0
        Assert.Equal(0, pwl.Value(4), 12);
        Assert.Equal(0, pwl.Value(99));
    }
}
