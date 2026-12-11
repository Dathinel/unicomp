// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Radio;

namespace Unicomp.Core.Tests.Radio;

/// <summary>El concentrador de radio (F8) solo, con nodos de mentira: tiempo virtual, pérdidas fijas y por distancia, determinismo.</summary>
public class RadioHubTests
{
    private sealed class Listener(string id, RadioTech tech = RadioTech.EspNow, double sensitivity = -98) : IRadioNode
    {
        public List<RadioDelivery> Got { get; } = [];

        public string Id => id;

        public RadioTech Tech => tech;

        public double SensitivityDbm => sensitivity;

        public bool Wants(RadioPacket packet) => packet.Data.Length > 0 && packet.Data[0] != 0xEE;

        public void Receive(in RadioDelivery delivery) => Got.Add(delivery);
    }

    private static (RadioHub Hub, Listener A, Listener B) Pair(RadioConfig config)
    {
        var hub = new RadioHub { Config = config, Record = true };
        var a = new Listener("A");
        var b = new Listener("B");
        hub.Register(a);
        hub.Register(b);
        return (hub, a, b);
    }

    [Fact]
    public void Una_trama_llega_al_fin_de_su_tiempo_en_el_aire_mas_la_latencia_configurada()
    {
        var (hub, a, b) = Pair(new RadioConfig { FixedLoss = 0, LatencySeconds = 0.020 });
        hub.Transmit("A", RadioTech.EspNow, 1, [1, 2, 3], start: 1.0, airtime: 0.001, txPowerDbm: 19.5);
        hub.Advance(1.0209);
        Assert.Empty(b.Got);
        hub.Advance(1.021);
        var d = Assert.Single(b.Got);
        Assert.Equal(1.021, d.Time, 12);
        Assert.Empty(a.Got);
        // Entregada a su hora nominal: el mundo no llegó tarde.
        Assert.Equal(0, hub.Stats(RadioTech.EspNow).MeanLag, 12);
    }

    [Fact]
    public void Una_trama_ya_pasada_se_entrega_en_la_proxima_llamada_con_su_hora_nominal()
    {
        var (hub, _, b) = Pair(new RadioConfig { FixedLoss = 0 });
        hub.Advance(5);
        hub.Transmit("A", RadioTech.EspNow, 1, [1], start: 1.0, airtime: 0.001, txPowerDbm: 0);
        Assert.Empty(b.Got);
        hub.Advance(5.0001);
        Assert.Equal(1.001, Assert.Single(b.Got).Time, 12);
        // El retraso medido es el real: se pidió en 5,0001 s una entrega de las 1,001.
        Assert.Equal(5.0001 - 1.001, hub.Stats(RadioTech.EspNow).MeanLag, 9);
    }

    [Fact]
    public void La_perdida_fija_se_mide_dentro_de_la_tolerancia_binomial()
    {
        const int n = 4000;
        foreach (double p in new[] { 0.05, 0.2, 0.5 })
        {
            var (hub, _, b) = Pair(new RadioConfig { FixedLoss = p, Seed = 77 });
            for (int i = 0; i < n; i++) hub.Transmit("A", RadioTech.EspNow, 1, [1], i * 0.01, 0.0003, 0);
            hub.Advance(1000);
            var s = hub.Stats(RadioTech.EspNow);
            double tolerance = 4 * Math.Sqrt(p * (1 - p) / n);
            Assert.Equal(n, s.Offered);
            Assert.Equal(n - s.Lost, b.Got.Count);
            Assert.InRange(s.LossRate, p - tolerance, p + tolerance);
        }
    }

    [Fact]
    public void Con_la_misma_semilla_se_pierden_las_mismas_tramas_y_con_otra_no()
    {
        static List<long> Run(ulong seed)
        {
            var (hub, _, _) = Pair(new RadioConfig { FixedLoss = 0.3, Seed = seed });
            for (int i = 0; i < 500; i++) hub.Transmit("A", RadioTech.EspNow, 1, [1], i * 0.01, 0.0003, 0);
            hub.Advance(100);
            return [.. hub.Events.Where(e => e.Lost).Select(e => e.Packet)];
        }

        Assert.Equal(Run(5), Run(5));
        Assert.NotEqual(Run(5), Run(6));
    }

    [Fact]
    public void Las_tramas_que_no_le_interesan_al_nodo_no_gastan_una_decision()
    {
        var (hub, _, b) = Pair(new RadioConfig { FixedLoss = 0 });
        hub.Transmit("A", RadioTech.EspNow, 1, [0xEE], 0, 0.001, 0);
        hub.Transmit("A", RadioTech.Nrf24, 1, [1], 0, 0.001, 0);
        hub.Advance(1);
        Assert.Empty(b.Got);
        Assert.Equal(0, hub.Stats(RadioTech.EspNow).Offered);
    }

    [Fact]
    public void El_RSSI_sigue_el_modelo_log_distancia_y_la_perdida_sube_con_la_distancia()
    {
        var (hub, _, _) = Pair(new RadioConfig());
        hub.SetPosition("A", Vector3.Zero);
        hub.SetPosition("B", new Vector3(10, 0, 0));
        // 19,5 dBm − (40,2 + 10·3·log10(10)) = −50,7 dBm
        Assert.Equal(-50.7, hub.Rssi("A", "B", 19.5), 6);
        Assert.True(hub.LossProbability(-50.7, -98) < 1e-6);
        Assert.Equal(0.5, hub.LossProbability(-98, -98), 12);
        Assert.True(hub.LossProbability(-110, -98) > 0.99);

        // A unos 380 m el margen se acaba (con el exponente 3, el ESP32 a 19,5 dBm y −98 dBm de sensibilidad).
        hub.SetPosition("B", new Vector3(380, 0, 0));
        Assert.InRange(hub.LossProbability(hub.Rssi("A", "B", 19.5), -98), 0.3, 0.7);
        double open = hub.Rssi("A", "B", 19.5);
        hub.ExtraLossDb = (_, _) => 12;   // una pared
        Assert.Equal(open - 12, hub.Rssi("A", "B", 19.5), 9);
    }

    [Fact]
    public void Con_el_modelo_de_canal_las_perdidas_dependen_de_la_distancia_entre_las_piezas()
    {
        int Lost(double meters)
        {
            var (hub, _, _) = Pair(new RadioConfig { Seed = 3 });
            hub.SetPosition("B", new Vector3((float)meters, 0, 0));
            for (int i = 0; i < 400; i++) hub.Transmit("A", RadioTech.EspNow, 1, [1], i * 0.01, 0.0003, 19.5);
            return (int)hub.Stats(RadioTech.EspNow).Lost;
        }

        Assert.Equal(0, Lost(3));
        // p sale del modelo (a 380 m el margen es −0,08 dB: 0,513) y se acepta ±4σ de una binomial de 400.
        var probe = new RadioHub { Config = new RadioConfig() };
        probe.SetPosition("B", new Vector3(380, 0, 0));
        double p = probe.LossProbability(probe.Rssi("A", "B", 19.5), -98);
        Assert.InRange(p, 0.5, 0.53);
        Assert.InRange(Lost(380), 400 * p - 4 * Math.Sqrt(400 * p * (1 - p)), 400 * p + 4 * Math.Sqrt(400 * p * (1 - p)));
        Assert.Equal(400, Lost(2000));
    }

    [Fact]
    public void Las_perdidas_de_un_nodo_no_cambian_al_anadir_o_reordenar_otros_nodos()
    {
        static List<long> LostFor(bool extraFirst)
        {
            var hub = new RadioHub { Config = new RadioConfig { FixedLoss = 0.4, Seed = 11 }, Record = true };
            var a = new Listener("A");
            var b = new Listener("B");
            if (extraFirst) hub.Register(new Listener("Z"));
            hub.Register(a);
            hub.Register(b);
            for (int i = 0; i < 300; i++) hub.Transmit("A", RadioTech.EspNow, 1, [1], i * 0.01, 0.0003, 0);
            hub.Advance(100);
            return [.. hub.Events.Where(e => e.Lost && e.To == "B").Select(e => e.Packet)];
        }

        Assert.Equal(LostFor(false), LostFor(true));
    }
}
