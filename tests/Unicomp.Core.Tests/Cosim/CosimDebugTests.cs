// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>
/// F3: el mundo se congela con el micro. Un punto de parada (por pin o una pausa) para el micro en el instante exacto y el
/// coordinador no avanza el mundo hasta que sigue; al seguir, la traza es la misma que sin parar.
/// </summary>
public class CosimDebugTests
{
    private const ulong Fall27 = 1ul << 27;

    private static PinState Out(int gpio, bool level) => PinState.Create(gpio, PinMode.GpioOutput, level, inputEnabled: true);

    [Fact]
    public void Un_punto_de_parada_por_pin_de_entrada_para_el_micro_y_el_mundo_en_el_flanco()
    {
        var seen = new List<ulong>();
        using var rig = new CosimRig(new LambdaFirmware(pin: (m, g, l) => seen.Add(m.Now)), debug: true);
        rig.Port.Edge(2_345_678, 27, true).Edge(4_000_001, 27, false).Edge(6_000_000, 27, true);
        Assert.True(rig.Coordinator.SetPinBreaks("U1", fall: Fall27, rise: 0));
        rig.Run(0.01);

        var halt = Assert.IsType<McuHalt>(rig.Coordinator.Halt);
        Assert.InRange(halt.MicroNs - 4_000_001, 0ul, 3ul);
        Assert.Equal(halt.MicroNs, halt.WorldNs);   // el micro se unió con el mundo en 0
        ulong frozen = rig.World.NowNs;
        // El firmware aún no vio la bajada: la parada es antes de su primera instrucción con el nivel nuevo.
        Assert.Single(seen);
        for (int i = 0; i < 5; i++) rig.Run(0.01);
        Assert.Equal(frozen, rig.World.NowNs);
        // El mundo va como mucho una corrida (1 ms) por delante del instante de la parada.
        Assert.InRange(frozen - halt.WorldNs, 0ul, 1_000_000ul);

        rig.Resume();
        rig.Run(0.01);
        Assert.Null(rig.Coordinator.Halt);
        Assert.Equal(3, seen.Count);
        Assert.True(rig.World.NowNs > frozen + 5_000_000);
    }

    [Fact]
    public void Un_punto_de_parada_por_pin_de_salida_para_tras_la_instruccion_que_lo_cambia()
    {
        using var rig = new CosimRig(new LambdaFirmware(start: m =>
        {
            m.At(250_000, x => x.SetPin(Out(2, false)));
            m.At(1_250_000, x => x.SetPin(Out(2, true)));
            m.At(2_250_000, x => x.SetPin(Out(2, false)));
        }), debug: true);
        Assert.True(rig.Coordinator.SetPinBreaks("U1", fall: 0, rise: 1ul << 2));
        rig.Run(0.005);
        var halt = Assert.IsType<McuHalt>(rig.Coordinator.Halt);
        Assert.Equal(1_250_000ul, halt.MicroNs);
        rig.Resume();
        rig.Run(0.005);
        Assert.Null(rig.Coordinator.Halt);
        Assert.Equal(3, rig.Port.Pins.Count(p => p.State.Gpio == 2));
    }

    [Fact]
    public void Pausar_para_al_principio_de_la_corrida_siguiente()
    {
        using var rig = new CosimRig(new LambdaFirmware(), debug: true);
        rig.Run(0.003);
        Assert.True(rig.Coordinator.RequestBreak("U1"));
        rig.Run(0.003);
        var halt = Assert.IsType<McuHalt>(rig.Coordinator.Halt);
        Assert.Equal(0ul, halt.MicroNs % 1_000_000);
        rig.Resume();
        rig.Run(0.003);
        Assert.Null(rig.Coordinator.Halt);
    }

    [Fact]
    public void Sin_depurador_el_micro_no_admite_puntos_de_parada()
    {
        using var rig = new CosimRig(new LambdaFirmware());
        Assert.False(rig.Coordinator.SetPinBreaks("U1", Fall27, 0));
        Assert.False(rig.Coordinator.RequestBreak("U1"));
    }

    /// <summary>Parar y seguir no cambia nada de lo que pasa: la misma traza de salidas que una corrida sin paradas.</summary>
    [Fact]
    public void Parar_y_seguir_da_la_misma_traza_que_sin_parar()
    {
        string Trace(bool stop)
        {
            using var rig = new CosimRig(new LambdaFirmware(pin: (m, g, l) => m.After(1234, x => x.SetPin(Out(4, l)))), debug: true);
            for (int i = 0; i < 40; i++) rig.Port.Edge((ulong)(i * 211_117 + 7), 27, i % 2 == 0);
            if (stop) rig.Coordinator.SetPinBreaks("U1", Fall27, 0);
            while (rig.World.NowNs < 10_000_000)
            {
                rig.Run(0.0007);
                if (rig.Coordinator.Halt is not null) rig.Resume();
            }
            var text = new StringBuilder();
            foreach (var (t, s) in rig.Port.Pins) text.Append(t).Append(':').Append(s.Raw).Append(';');
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        }
        Assert.Equal(Trace(stop: false), Trace(stop: true));
    }
}
