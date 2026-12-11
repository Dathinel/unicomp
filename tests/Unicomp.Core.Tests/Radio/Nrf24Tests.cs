// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Devices;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Radio;

namespace Unicomp.Core.Tests.Radio;

/// <summary>
/// El nRF24L01+ (F8) con su mapa de registros, sus órdenes de SPI, su temporización y Enhanced ShockBurst sobre el concentrador: dos
/// módulos con un banco de mentira que mezcla avisos y entregas en orden de tiempo, como el <see cref="DeviceBank"/>.
/// </summary>
public class Nrf24Tests
{
    private const byte Nop = 0xFF, RRegister = 0x00, WRegister = 0x20, RRxPayload = 0x61, WTxPayload = 0xA0, FlushTx = 0xE1, WTxPayloadNoAck = 0xB0;
    private const byte Config = 0x00, EnAa = 0x01, SetupRetr = 0x04, RfCh = 0x05, RfSetup = 0x06, Status = 0x07, ObserveTx = 0x08, Rpd = 0x09,
        RxAddrP0 = 0x0A, TxAddr = 0x10, RxPwP0 = 0x11, FifoStatus = 0x17;

    private sealed class Chip : IDeviceHost, IRadioNode
    {
        private readonly PriorityQueue<int, (double, long)> _timers = new();
        private long _n;

        public Chip(string id, RadioHub hub)
        {
            Component = id;
            Radio = hub;
            Model = new Nrf24();
            Model.Attach(this);
            hub.Register(this);
        }

        public Nrf24 Model { get; }

        public string Component { get; }

        public RadioHub? Radio { get; }

        public double Time { get; set; }

        public ulong Seed => 1;

        public IDictionary<string, double> Quantities { get; } = new Dictionary<string, double>();

        public List<(double Time, bool? Level)> Irq { get; } = [];

        public double Param(string name, double fallback) => fallback;

        public void Schedule(double time, int tag) => _timers.Enqueue(tag, (Math.Max(time, Time), _n++));

        public void SetPin(string pin, bool? level)
        {
            if (pin == "IRQ") Irq.Add((Time, level));
        }

        public void Log(string bus, string text) { }

        public double? NextTimer => _timers.TryPeek(out _, out var p) ? p.Item1 : null;

        public void FireTimer()
        {
            _timers.TryDequeue(out int tag, out var p);
            Time = p.Item1;
            Model.OnTimer(tag, p.Item1);
        }

        public string Id => Component;

        public RadioTech Tech => Model.Tech;

        public double SensitivityDbm => Model.SensitivityDbm;

        public bool Wants(RadioPacket packet) => Model.Wants(packet);

        public void Receive(in RadioDelivery delivery)
        {
            Time = delivery.Time;
            Model.OnRadio(delivery);
        }

        /// <summary>Una transacción SPI con CSN bajando y subiendo, un byte cada microsegundo desde <paramref name="t"/>.</summary>
        public byte[] Spi(double t, params byte[] mosi)
        {
            Time = t;
            Model.OnPin(new PinEvent("CSN", false, t));
            var miso = new byte[mosi.Length];
            for (int i = 0; i < mosi.Length; i++)
            {
                Time = t + i * 1e-6;
                miso[i] = Model.OnSpi(mosi[i], Time);
            }
            Time = t + mosi.Length * 1e-6;
            Model.OnPin(new PinEvent("CSN", true, Time));
            return miso;
        }

        public void Ce(double t, bool level)
        {
            Time = t;
            Model.OnPin(new PinEvent("CE", level, t));
        }

        public byte Read(double t, byte reg) => Spi(t, (byte)(RRegister | reg), Nop)[1];

        public void Write(double t, byte reg, params byte[] value) => Spi(t, [(byte)(WRegister | reg), .. value]);
    }

    private sealed class Air
    {
        public RadioHub Hub { get; }

        public Chip A { get; }

        public Chip B { get; }

        public Air(RadioConfig? config = null)
        {
            Hub = new RadioHub { Config = config ?? new RadioConfig { FixedLoss = 0 } };
            A = new Chip("E1", Hub);
            B = new Chip("E2", Hub);
        }

        /// <summary>Corre el mundo hasta <paramref name="until"/>: avisos de los dos chips y entregas, lo que venza antes.</summary>
        public void Run(double until)
        {
            while (true)
            {
                double ta = A.NextTimer ?? double.PositiveInfinity, tb = B.NextTimer ?? double.PositiveInfinity, th = Hub.NextDelivery ?? double.PositiveInfinity;
                double next = Math.Min(ta, Math.Min(tb, th));
                if (next > until) return;
                if (ta == next) A.FireTimer();
                else if (tb == next) B.FireTimer();
                else Hub.DeliverNext(until);
            }
        }

        /// <summary>Los dos con la misma dirección, 32 bytes de carga, A de transmisor y B de receptor, en reposo desde 10 ms.</summary>
        public void Link(byte setupRetr = 0x35, byte rfSetup = 0x26)
        {
            byte[] address = [0x45, 0x4D, 0x54, 0x30, 0x31];
            foreach (var chip in new[] { A, B })
            {
                chip.Write(0.0001, Config, 0x0E);          // PWR_UP, EN_CRC, CRCO
                chip.Write(0.0002, SetupRetr, setupRetr);
                chip.Write(0.0003, RfSetup, rfSetup);      // 250 kbps, 0 dBm
                chip.Write(0.0004, RfCh, 80);
                chip.Write(0.0005, RxAddrP0, address);
                chip.Write(0.0006, RxPwP0, 32);
            }
            A.Write(0.0007, TxAddr, address);
            B.Write(0.0008, Config, 0x0F);                 // PRIM_RX
            Run(0.010);
        }
    }

    private static byte[] Payload(byte seed) => [.. Enumerable.Range(0, 32).Select(i => (byte)(seed + i))];

    [Fact]
    public void Los_registros_arrancan_con_los_valores_de_la_hoja_y_el_primer_byte_de_MISO_es_STATUS()
    {
        var a = new Air().A;
        Assert.Equal(0x08, a.Read(0.001, Config));
        Assert.Equal(0x3F, a.Read(0.002, EnAa));
        Assert.Equal(0x03, a.Read(0.003, 0x03));
        Assert.Equal(0x03, a.Read(0.004, SetupRetr));
        Assert.Equal(0x02, a.Read(0.005, RfCh));
        Assert.Equal(0x0E, a.Read(0.006, RfSetup));
        Assert.Equal(new byte[] { 0xE7, 0xE7, 0xE7, 0xE7, 0xE7 }, a.Spi(0.007, RRegister | TxAddr, Nop, Nop, Nop, Nop, Nop)[1..]);
        Assert.Equal(new byte[] { 0xC2, 0xC2, 0xC2, 0xC2, 0xC2 }, a.Spi(0.008, RRegister | (RxAddrP0 + 1), Nop, Nop, Nop, Nop, Nop)[1..]);
        Assert.Equal(0x11, a.Read(0.009, FifoStatus));
        // NOP devuelve STATUS: RX_P_NO = 7 (FIFO vacía) y nada más.
        Assert.Equal(0x0E, a.Spi(0.010, Nop)[0]);
    }

    [Fact]
    public void Escribir_y_leer_direcciones_ancho_canal_y_STATUS_se_comporta_como_en_la_hoja()
    {
        var a = new Air().A;
        a.Write(0.001, RxAddrP0, 1, 2, 3, 4, 5);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, a.Spi(0.002, RRegister | RxAddrP0, Nop, Nop, Nop, Nop, Nop)[1..]);
        a.Write(0.003, RfCh, 0xFF);
        Assert.Equal(0x7F, a.Read(0.004, RfCh));
        a.Write(0.005, 0x03, 0);   // SETUP_AW = 0 no vale
        Assert.Equal(0x03, a.Read(0.006, 0x03));
        a.Write(0.007, 0x03, 1);
        Assert.Equal(0x01, a.Read(0.008, 0x03));
    }

    [Fact]
    public void Un_paquete_llega_al_receptor_con_ACK_y_las_dos_FIFO_y_las_banderas_cuadran()
    {
        var air = new Air();
        air.Link();
        var (a, b) = (air.A, air.B);
        b.Ce(0.011, true);
        a.Spi(0.012, [WTxPayload, .. Payload(10)]);
        Assert.Equal(0, a.Read(0.0121, FifoStatus) & 0x10);   // TX FIFO con un paquete
        a.Ce(0.013, true);
        air.Run(0.020);

        Assert.NotEqual(0, a.Read(0.021, Status) & 0x20);        // TX_DS
        Assert.Equal(0, a.Read(0.0211, Status) & 0x10);          // sin MAX_RT
        Assert.Equal(0x10, a.Read(0.0212, FifoStatus) & 0x10);   // TX FIFO vacía otra vez
        Assert.NotEqual(0, b.Read(0.022, Status) & 0x40);        // RX_DR
        Assert.Equal(0, b.Read(0.0221, FifoStatus) & 1);         // RX FIFO con datos
        var got = b.Spi(0.023, [RRxPayload, .. new byte[32]]);
        Assert.Equal(Payload(10), got[1..]);
        Assert.Equal(1, b.Read(0.024, FifoStatus) & 1);          // y vacía tras leerla
        Assert.Equal(0, a.Read(0.025, ObserveTx) & 0x0F);        // sin retransmisiones
        Assert.Equal(1, b.Read(0.026, Rpd));                     // a 1 m, más de −64 dBm
        var s = air.Hub.Stats(RadioTech.Nrf24);
        Assert.Equal(2, s.Transmissions);   // el paquete y su ACK
        Assert.Equal(0, s.Lost);
    }

    [Fact]
    public void El_tiempo_de_la_transmision_sale_de_los_bits_del_paquete_y_la_velocidad()
    {
        var air = new Air();
        air.Hub.Record = true;
        air.Link();
        air.B.Ce(0.011, true);
        air.A.Spi(0.012, [WTxPayload, .. Payload(1)]);
        air.A.Ce(0.013, true);
        air.Run(0.030);
        var data = air.Hub.Events.First(e => e.From == "E1");
        // 32 B a 250 kbps con dirección de 5 B y CRC de 2: (8 + 40 + 9 + 256 + 16)/250 kbps = 1,316 ms. CE sube en 13 ms; 130 µs hasta TX.
        Assert.Equal(0.013 + 130e-6 + 329 / 250e3, data.Arrival, 9);
        var ack = air.Hub.Events.First(e => e.From == "E2");
        // El ACK sin carga: 8 + 40 + 9 + 16 = 73 bits, tras 130 µs.
        Assert.Equal(data.Arrival + 130e-6 + 73 / 250e3, ack.Arrival, 9);
    }

    [Fact]
    public void Sin_receptor_se_reintenta_ARC_veces_y_acaba_en_MAX_RT_con_el_paquete_en_la_FIFO()
    {
        var air = new Air();
        air.Link(setupRetr: 0x13);   // ARD 500 µs, 3 reintentos
        var a = air.A;
        a.Spi(0.012, [WTxPayload, .. Payload(7)]);
        a.Ce(0.013, true);
        air.Run(0.030);
        Assert.NotEqual(0, a.Read(0.031, Status) & 0x10);         // MAX_RT
        Assert.Equal(0, a.Read(0.0311, Status) & 0x20);           // y ningún TX_DS
        Assert.Equal(3, a.Read(0.0312, ObserveTx) & 0x0F);        // ARC_CNT = 3
        Assert.Equal(1, a.Read(0.0313, ObserveTx) >> 4);          // PLOS_CNT = 1
        Assert.Equal(0, a.Read(0.0314, FifoStatus) & 0x10);       // el paquete sigue en la FIFO
        Assert.Equal(4, air.Hub.Stats(RadioTech.Nrf24).Transmissions);   // el primero y tres reintentos
        // FLUSH_TX saca el paquete y escribir 1 en las banderas las limpia.
        a.Spi(0.032, FlushTx);
        Assert.Equal(0x10, a.Read(0.033, FifoStatus) & 0x10);
        a.Write(0.034, Status, 0x70);
        Assert.Equal(0, a.Read(0.035, Status) & 0x70);
    }

    [Fact]
    public void IRQ_baja_con_una_bandera_sin_mascara_y_sube_al_limpiarla()
    {
        var air = new Air();
        air.Link();
        var (a, b) = (air.A, air.B);
        b.Ce(0.011, true);
        a.Spi(0.012, [WTxPayload, .. Payload(3)]);
        a.Ce(0.013, true);
        air.Run(0.020);
        Assert.Equal(false, a.Irq.Last().Level);   // TX_DS
        Assert.Equal(false, b.Irq.Last().Level);   // RX_DR
        a.Write(0.021, Status, 0x70);
        Assert.Equal(true, a.Irq.Last().Level);
        // Con MASK_RX_DR en CONFIG, B no avisa de otro paquete.
        b.Write(0.022, Status, 0x70);
        b.Spi(0.0225, [RRxPayload, .. new byte[32]]);
        Assert.Equal(true, b.Irq.Last().Level);
        b.Write(0.0226, Config, 0x0F | 0x40);
        a.Spi(0.024, [WTxPayload, .. Payload(4)]);
        a.Ce(0.025, false);
        a.Ce(0.026, true);
        air.Run(0.040);
        Assert.NotEqual(0, b.Read(0.041, Status) & 0x40);
        Assert.Equal(true, b.Irq.Last().Level);
    }

    [Fact]
    public void Sin_ACK_la_transmision_acaba_sola_y_el_receptor_no_contesta()
    {
        var air = new Air();
        air.Link();
        var (a, b) = (air.A, air.B);
        b.Ce(0.011, true);
        a.Spi(0.012, [WTxPayloadNoAck, .. Payload(9)]);
        a.Ce(0.013, true);
        air.Run(0.020);
        Assert.NotEqual(0, a.Read(0.021, Status) & 0x20);
        Assert.Equal(1, air.Hub.Stats(RadioTech.Nrf24).Transmissions);
        Assert.NotEqual(0, b.Read(0.022, Status) & 0x40);
    }

    [Fact]
    public void Con_perdidas_nunca_hay_un_paquete_duplicado_en_el_receptor_aunque_se_pierda_el_ACK()
    {
        int retriedAndDelivered = 0;
        for (ulong seed = 1; seed <= 120; seed++)
        {
            var air = new Air(new RadioConfig { FixedLoss = 0.4, Seed = seed });
            air.Link(setupRetr: 0x1F);   // ARD 500 µs, 15 reintentos
            air.B.Ce(0.011, true);
            air.A.Spi(0.012, [WTxPayload, .. Payload(5)]);
            air.A.Ce(0.013, true);
            air.Run(0.060);
            int queued = 0;
            while ((air.B.Read(0.061 + queued * 1e-3, FifoStatus) & 1) == 0 && queued < 4)
            {
                air.B.Spi(0.0611 + queued * 1e-3, [RRxPayload, .. new byte[32]]);
                queued++;
            }
            Assert.True(queued <= 1, $"semilla {seed}: {queued} copias");
            if (queued == 1 && (air.A.Read(0.07, ObserveTx) & 0x0F) > 0 && (air.A.Read(0.0701, Status) & 0x20) != 0) retriedAndDelivered++;
        }
        Assert.True(retriedAndDelivered > 5, $"solo {retriedAndDelivered} corridas con reintento y entrega");
    }

    [Fact]
    public void Dos_corridas_con_la_misma_semilla_dan_el_mismo_resultado_y_con_otra_no()
    {
        static string Run(ulong seed)
        {
            var air = new Air(new RadioConfig { FixedLoss = 0.5, Seed = seed });
            air.Hub.Record = true;
            air.Link(setupRetr: 0x1F);
            air.B.Ce(0.011, true);
            for (int i = 0; i < 6; i++)
            {
                air.A.Spi(0.012 + i * 0.03, [WTxPayload, .. Payload((byte)i)]);
                air.A.Ce(0.0125 + i * 0.03, true);
                air.Run(0.040 + i * 0.03);
                air.A.Ce(0.0399 + i * 0.03, false);
            }
            return string.Join(";", air.Hub.Events.Select(e => $"{e.Packet}{e.From}{(e.Lost ? "x" : e.Arrival.ToString("R", System.Globalization.CultureInfo.InvariantCulture))}"));
        }

        Assert.Equal(Run(9), Run(9));
        Assert.NotEqual(Run(9), Run(10));
    }

    [Fact]
    public void Una_trama_en_otro_canal_no_se_oye()
    {
        var air = new Air();
        air.Link();
        var (a, b) = (air.A, air.B);
        b.Write(0.011, RfCh, 81);
        b.Ce(0.012, true);
        a.Spi(0.013, [WTxPayload, .. Payload(1)]);
        a.Ce(0.014, true);
        air.Run(0.040);
        Assert.Equal(1, b.Read(0.041, FifoStatus) & 1);
        Assert.NotEqual(0, a.Read(0.042, Status) & 0x10);   // MAX_RT: nadie contestó
    }

    [Fact]
    public void Una_carga_en_el_ACK_llega_al_transmisor_por_su_tuberia_0()
    {
        var air = new Air();
        air.Link();
        var (a, b) = (air.A, air.B);
        a.Write(0.0101, 0x1D, 0x02);   // FEATURE EN_ACK_PAY
        b.Write(0.0102, 0x1D, 0x02);
        b.Spi(0.0104, [0xA8 | 0, 0xAA, 0xBB, 0xCC]);   // W_ACK_PAYLOAD tubería 0
        b.Ce(0.011, true);
        a.Spi(0.012, [WTxPayload, .. Payload(2)]);
        a.Ce(0.013, true);
        air.Run(0.030);
        Assert.NotEqual(0, a.Read(0.031, Status) & 0x40);   // RX_DR: llegó la carga del ACK
        var got = a.Spi(0.032, [RRxPayload, Nop, Nop, Nop]);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, got[1..]);
    }

    [Fact]
    public void Con_el_ACK_perdido_la_carga_del_ACK_se_repite_en_la_retransmision_hasta_un_PID_nuevo()
    {
        int lostAckThenOk = 0, withTxDs = 0;
        for (ulong seed = 1; seed <= 80; seed++)
        {
            var air = new Air(new RadioConfig { FixedLoss = 0.5, Seed = seed });
            air.Link(setupRetr: 0x4F);   // ARD 1500 µs, 15 reintentos: a 250 kbps el ACK con carga tarda más de los 500 µs
            var (a, b) = (air.A, air.B);
            a.Write(0.0101, 0x1D, 0x02);
            b.Write(0.0102, 0x1D, 0x02);
            b.Spi(0.0104, [0xA8, 0xAA, 0xBB, 0xCC]);   // W_ACK_PAYLOAD tubería 0
            b.Ce(0.011, true);
            a.Spi(0.012, [WTxPayload, .. Payload(2)]);
            a.Ce(0.013, true);
            air.Run(0.060);
            if ((a.Read(0.061, Status) & 0x20) == 0) continue;   // sin TX_DS (agotó los reintentos): nada que comprobar
            withTxDs++;
            int retries = a.Read(0.0611, ObserveTx) & 0x0F;
            var got = a.Spi(0.062, [RRxPayload, Nop, Nop, Nop]);
            // Si llegó el ACK, trae la carga, también cuando el primer ACK se perdió y lo que llegó fue el de un reintento.
            Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, got[1..]);
            if (retries > 0) lostAckThenOk++;
        }
        Assert.True(lostAckThenOk > 5, $"solo {lostAckThenOk} corridas con un ACK perdido y reintento ({withTxDs} con TX_DS)");
    }
}
