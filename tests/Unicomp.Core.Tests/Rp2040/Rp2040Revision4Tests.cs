// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Rp2040;
using Unicomp.Core.Sync;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// La revisión de ChatGPT de la cuarta tanda de F10 (23-nov, codex-ucrevf10e, 16 hallazgos). Cada prueba se vio fallar antes de su arreglo.
/// </summary>
public sealed class Rp2040Revision4Tests(ITestOutputHelper output)
{
    private const ulong Us = 1_000_000, Ms = 1_000_000_000;
    private const uint Ram = 0x20001000;

    private static (Rp2040Chip Chip, RpTraceHost Host) Idle() => Rp2040CpuTests.Program([0xE7FE]);

    private static void W(RpPeripheral p, uint offset, uint value) => p.Write(offset, value, 0xFFFFFFFF);

    // ldr r0,=<registro>; ldr r1,="coma"; str r1,[r0]; movs r5,#1; b .
    private static (Rp2040Chip Chip, RpTraceHost Host) Coma(uint register) =>
        Rp2040CpuTests.Program([0x4802, 0x4903, 0x6001, 0x2501, 0xE7FE, 0x0000, (ushort)register, (ushort)(register >> 16), 0x6D61, 0x636F]);

    /// <summary>1 (alta): «coma» en ROSC.DORMANT (§2.17.8) no dormía; y en el 0x0C de un bloque de relleno (BUSCTRL) sí.</summary>
    [Fact]
    public void DORMANT_por_el_ROSC_y_no_por_otro_bloque()
    {
        var (rosc, _) = Coma(0x4006000C);
        rosc.RunUntil(rosc.NowPs + 100 * Us);
        Assert.True(rosc.Dormant);
        Assert.Equal(0u, rosc.Core0[5]);
        var (busctrl, _) = Coma(0x4003000C);
        busctrl.RunUntil(busctrl.NowPs + 100 * Us);
        Assert.False(busctrl.Dormant);
        Assert.Equal(1u, busctrl.Core0[5]);
    }

    /// <summary>2 (alta): un reinicio en DORMANT (§2.13) dejaba los núcleos parados para siempre.</summary>
    [Fact]
    public void Un_reinicio_saca_de_DORMANT()
    {
        var (chip, _) = Coma(0x40024008);
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.True(chip.Dormant);
        chip.Reset();
        Assert.False(chip.Dormant);
        // Los núcleos vuelven a ejecutar (el programa llega otra vez a su «coma» y se vuelve a dormir).
        ulong before = chip.Instructions;
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.True(chip.Instructions > before);
    }

    /// <summary>3 (alta): con la condición de despertar ya puesta (GP5 alto, por nivel) entrar en DORMANT se quedaba dormido (§2.11.5.2).</summary>
    [Fact]
    public void DORMANT_no_duerme_si_la_condicion_de_despertar_ya_esta()
    {
        var (chip, _) = Coma(0x40024008);
        chip.Gpio.Input(5, true);
        W(chip.Gpio, 0x160, 2u << (4 * 5));            // GP5, nivel alto
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.False(chip.Dormant);
        Assert.Equal(1u, chip.Core0[5]);
    }

    /// <summary>4: en DORMANT el PIO (de clk_sys) seguía, y la alarma del RTC con su reloj interno despertaba (§2.11.5.2: solo con reloj externo).</summary>
    [Fact]
    public void En_DORMANT_se_para_el_PIO_y_el_RTC_sin_reloj_externo_no_despierta()
    {
        var (chip, host) = Coma(0x40024008);
        var pio = chip.Pios[0];
        // set pindirs,1; set pins,1; set pins,0; jmp 1 — a un ciclo cada uno.
        ushort[] program = [0xE081, 0xE001, 0xE000, 0x0001];
        for (int i = 0; i < program.Length; i++) W(pio, 0x48 + 4 * (uint)i, program[i]);
        W(pio, 0xC8 + 0x14, 2u << 5 | 1u << 26);
        chip.Gpio.Write(2 * 8 + 4, RpGpio.FuncPio0, 0xFFFFFFFF);
        W(pio, 0x00, 1);
        var rtc = chip.Rtc;
        W(rtc, 0x04, 2024u << 12 | 1u << 8 | 1);
        W(rtc, 0x08, 0);
        W(rtc, 0x0C, 0x11);
        W(rtc, 0x14, 1u << 28 | 1);
        W(rtc, 0x10, 1u << 28);
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.True(chip.Dormant);
        int edges = host.Edges(2).Count;
        chip.RunUntil(chip.NowPs + 1_500 * Ms);
        Assert.Equal(edges, host.Edges(2).Count);
        Assert.True(chip.Dormant);
    }

    /// <summary>5: una instrucción que fija sus ciclos (LDR, los saltos) pisaba la espera del fallo de la caché al buscarla (§2.6.3.1).</summary>
    [Fact]
    public void La_espera_de_la_cache_no_la_pisa_la_instruccion()
    {
        // ldr r0,[r1] ×4 (una línea); wfi; b . (la segunda línea)
        ushort[] code = [0x6808, 0x6808, 0x6808, 0x6808, 0xBF30, 0xE7FD];
        ulong Cycles(uint at)
        {
            var (c, _) = Idle();
            for (int i = 0; i < code.Length; i++)
            {
                if (at >= 0x20000000) c.Write16(c.Core0, at + 2 * (uint)i, code[i]);
                else System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(c.Flash.AsSpan((int)(at & 0xFFFFFF) + 2 * i), code[i]);
            }
            c.Core0.Start(at, 0x20040000);
            c.Core0[1] = Ram;
            ulong start = c.Core0.Cycle;
            c.RunUntil(c.NowPs + 1 * Ms);
            return c.Core0.Cycle - start;
        }
        int miss = Idle().Chip.Ssi.XipMissCycles;
        Assert.Equal(2 * (ulong)miss, Cycles(0x10000400) - Cycles(0x20002000));
    }

    private static void StreamSetup(Rp2040Chip chip, uint words)
    {
        for (int i = 0; i < 4 * (int)words; i++) chip.Flash[0x1000 + i] = (byte)(i + 1);
        chip.Write32(chip.Core0, 0x14000014, 0x10001000);   // STREAM_ADDR
        chip.Write32(chip.Core0, 0x14000018, words);        // STREAM_CTR
    }

    /// <summary>6 (alta): el DMA del ejemplo de §2.6.3.4 lee XIP_AUX (0x50400000) y copiaba ceros.</summary>
    [Fact]
    public void El_DMA_lee_el_flujo_de_XIP_por_XIP_AUX()
    {
        var (chip, _) = Idle();
        StreamSetup(chip, 4);
        var dma = chip.Dma;
        W(dma, 0x00, 0x50400000);
        W(dma, 0x04, Ram);
        W(dma, 0x08, 4);
        W(dma, 0x0C, 1 | 2u << 2 | 1u << 5 | 37u << 15);
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.Equal(0x04030201u, chip.Read32(chip.Core0, Ram));
        Assert.Equal(0x100F0E0Du, chip.Read32(chip.Core0, Ram + 12));
        Assert.Equal(0u, chip.Read32(chip.Core0, 0x14000018));
    }

    /// <summary>7: STREAM_CTR es lo que le queda por traer al flujo (no lo que falta por leer); la FIFO (dos palabras) guarda lo traído (§2.6.3.4).</summary>
    [Fact]
    public void STREAM_CTR_cuenta_lo_que_falta_por_traer()
    {
        var (chip, _) = Idle();
        StreamSetup(chip, 1);
        Assert.Equal(0u, chip.Read32(chip.Core0, 0x14000018));
        Assert.Equal(0u, chip.Read32(chip.Core0, 0x14000008) & 2);       // FIFO_EMPTY a 0
        StreamSetup(chip, 3);
        Assert.Equal(4u, chip.Read32(chip.Core0, 0x14000008) & 4);       // FIFO_FULL
        chip.Write32(chip.Core0, 0x14000018, 0);                         // parar: lo traído sigue
        Assert.Equal(0x04030201u, chip.Read32(chip.Core0, 0x1400001C));
    }

    /// <summary>8: el flujo pasaba del final de la flash con el módulo de su tamaño menos 3 (no el de las lecturas normales).</summary>
    [Fact]
    public void El_flujo_vuelve_al_principio_de_la_flash_como_las_lecturas()
    {
        var (chip, _) = Idle();
        for (int i = 0; i < 8; i++) chip.Flash[i] = (byte)(i + 1);
        chip.Write32(chip.Core0, 0x14000014, 0x10000000 + (uint)chip.Flash.Length);
        chip.Write32(chip.Core0, 0x14000018, 1);
        Assert.Equal(chip.Read32(chip.Core0, 0x13000000), chip.Read32(chip.Core0, 0x1400001C));
    }

    /// <summary>9: la caché guardaba etiquetas y no datos: tras cambiar la flash sin FLUSH se leía lo nuevo (§2.6.3.2: hay que vaciarla).</summary>
    [Fact]
    public void La_cache_guarda_sus_datos_hasta_FLUSH()
    {
        var (chip, _) = Idle();
        uint before = chip.Read32(chip.Core0, 0x10000100);
        chip.Flash[0x100] ^= 0xFF;
        Assert.Equal(before, chip.Read32(chip.Core0, 0x10000100));
        Assert.NotEqual(before, chip.Read32(chip.Core0, 0x13000100));
        chip.Write32(chip.Core0, 0x14000004, 1);
        Assert.NotEqual(before, chip.Read32(chip.Core0, 0x10000100));
    }

    /// <summary>10: lo que quedó en la FIFO de envío del esclavo I²C salía en la lectura siguiente; se tira con TX_ABRT (§4.3.10.1.2).</summary>
    [Fact]
    public void El_I2C_esclavo_tira_lo_que_sobro_de_la_lectura_anterior()
    {
        var (chip, _) = Idle();
        var i2c = chip.I2cs[1];
        W(i2c, 0x00, 0x04);
        W(i2c, 0x08, 0x30);
        W(i2c, 0x6C, 1);
        Assert.True(i2c.Address(0x30, true));
        Assert.Equal(-1, i2c.Read(true));
        foreach (uint b in new uint[] { 1, 2, 3, 4 }) W(i2c, 0x10, b);
        Assert.Equal(1, i2c.Read(false));
        i2c.StopCondition();
        Assert.True(i2c.Address(0x30, true));
        Assert.Equal(-1, i2c.Read(true));
        Assert.Equal(1u << 6, i2c.Read(0x34) & 1u << 6);
        Assert.Equal(1u << 13, i2c.Read(0x80) & 1u << 13);              // ABRT_SLVFLUSH_TXFIFO
    }

    /// <summary>
    /// 11: el STM32 de Renode leía el «espera» del bus como dato. Al unir F9 (el puente de Renode reintenta el byte con el esclavo
    /// estirando SCL, `Stm32I2c.Reintentar`) el STM32 sí espera: lo prueba `I2cCrossFamilyTests` con un STM32 maestro y un AVR o un
    /// RP2040 esclavos. El ESP32 de QEMU solo con el módulo nuevo.
    /// </summary>
    [Fact]
    public void Quien_espera_al_esclavo_que_estira_SCL()
    {
        Assert.True(McuFamily.Stm32F1.I2cMasterWaits);
        Assert.True(McuFamily.Stm32F4.I2cMasterWaits);
        Assert.False(McuFamily.Esp32.I2cMasterWaits);
        Assert.True(McuFamily.Rp2040.I2cMasterWaits);
        Assert.True(McuFamily.Avr.I2cMasterWaits);
    }

    private static PinRef Pin(string text) => GuideStep.ParsePin(text);

    /// <summary>12: con los dos I2C de una Pico como esclavos, el segundo no se encontraba en sus redes (el motor daba uno solo).</summary>
    [ArduinoPicoFact]
    public void Los_dos_I2C_esclavos_de_una_Pico_contestan_cada_uno_en_sus_redes()
    {
        const string master = """
            #include <Wire.h>
            void setup() { Wire.begin(); Serial.begin(115200); }
            void loop() { Wire.requestFrom(0x31, 3); while (Wire.available()) Serial.print((char)Wire.read()); Serial.println(); delay(20); }
            """;
        const string slave = """
            #include <Wire.h>
            void a() { Wire.write("cer"); }
            void b() { Wire1.write("uno"); }
            void setup() { Wire.begin(0x30); Wire.onRequest(a); Wire1.begin(0x31); Wire1.onRequest(b); }
            void loop() { delay(100); }
            """;
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        c.Components.Add(new ComponentInstance("U2", "Placa_Pico"));
        c.Connect(Pin("U1.GND"), Pin("U2.GND"));
        c.Connect(Pin("U1.GP4"), Pin("U2.GP26"));
        c.Connect(Pin("U1.GP5"), Pin("U2.GP27"));
        foreach (var (r, line) in new[] { ("R1", "U1.GP4"), ("R2", "U1.GP5") })
        {
            c.Components.Add(new ComponentInstance(r, "Resistencia_10k", 4_700));
            c.Connect(Pin("U1.3V3"), Pin($"{r}.1"));
            c.Connect(Pin($"{r}.2"), Pin(line));
        }
        var host = new Rp2040Host().With("U1", Rp2040Bench.Uf2("WireLectorPico31", master)).With("U2", Rp2040Bench.Uf2("WireDosEsclavas", slave));
        using var live = new LiveSimulation(Rp2040CosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.6);
        string serial = live.Serial("U1");
        output.WriteLine(serial);
        Assert.Contains("uno\r\nuno", serial, StringComparison.Ordinal);
    }

    private sealed class FakeTarget(int cs, int sck, int rx, int tx) : ISpiTarget
    {
        public int Exchanges { get; private set; }

        public int CsGpio => cs;

        public int SckGpio => sck;

        public int RxGpio => rx;

        public int TxGpio => tx;

        public IReadOnlyList<int> CsCandidates => [cs];

        public byte Exchange(byte fromMaster)
        {
            Exchanges++;
            return 0x5A;
        }
    }

    /// <summary>13: sin SCK en ninguno de los dos micros (−1 y −1) el byte pasaba igual: un pin que no existe no es una conexión.</summary>
    [Fact]
    public void El_SPI_entre_micros_no_pasa_sin_SCK()
    {
        var catalog = Rp2040CosimTests.Catalog.Value;
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Pico"));
        c.Components.Add(new ComponentInstance("U2", "Placa_Pico"));
        c.Connect(Pin("U1.GP17"), Pin("U2.GP9"));
        c.Connect(Pin("U1.GP19"), Pin("U2.GP8"));
        c.Connect(Pin("U1.GP16"), Pin("U2.GP11"));
        var sim = CircuitAnalysis.Simulation(c, catalog, new HashSet<string> { "U1", "U2" });
        var family = McuFamily.Rp2040;
        var master = new CircuitMcuPort(sim, "U1", family: family);
        var slave = new CircuitMcuPort(sim, "U2", family: family);
        var target = new FakeTarget(9, -1, 8, 11);
        master.SpiMicros = () => [(slave, target)];
        // CSn propio en GP17 (en la llamada), sin SCK (0), TX en GP19 y RX en GP16.
        var (_, value) = master.ServeCall(0, CosimRecords.CallSpi, 18u << 16, 0x42u | 0u << 8 | 20u << 16 | 17u << 24);
        Assert.Equal(0, target.Exchanges);
        Assert.Equal(0xFFu, value);
    }

    /// <summary>14: Microwire no llevaba su CSn en la llamada: el esclavo nunca quedaba seleccionado (§4.4.3.13, FSS bajo durante la trama).</summary>
    [Fact]
    public void Microwire_lleva_su_CSn_en_la_llamada()
    {
        var (chip, host) = Idle();
        var css = new List<uint>();
        host.CallHandler = (kind, a, b) =>
        {
            if (kind == CosimRecords.CallSpi && (a >> 8 & 0xFF) != 1) css.Add(a >> 16 & 0xFF);
            return 0;
        };
        foreach (int pin in new[] { 16, 17, 18, 19 }) chip.Gpio.Write((uint)pin * 8 + 4, RpGpio.FuncSpi, 0xFFFFFFFF);
        W(chip.Clocks, 0x48, 1u << 11);
        var spi = chip.Spis[0];
        W(spi, 0x00, 7 | 2u << 4);
        W(spi, 0x10, 2);
        W(spi, 0x04, 2);
        W(spi, 0x08, 0xA5);
        chip.RunUntil(chip.NowPs + 50 * Us);
        Assert.NotEmpty(css);
        Assert.All(css, cs => Assert.Equal(18u, cs));
    }

    /// <summary>15: con CRC-16, OUT_REV y OUT_INV se quedaban en los 16 bits de abajo; dan la vuelta e invierten el registro entero (§2.5.7, SNIFF_CTRL).</summary>
    [Fact]
    public void OUT_REV_y_OUT_INV_con_CRC16_van_sobre_los_32_bits()
    {
        var (chip, _) = Idle();
        var dma = chip.Dma;
        W(dma, 0x438, 1);
        W(dma, 0x434, 1 | 2u << 5 | 1u << 10);
        Assert.Equal(0x80000000u, dma.Read(0x438));
        W(dma, 0x434, 1 | 2u << 5 | 1u << 11);
        Assert.Equal(0xFFFFFFFEu, dma.Read(0x438));
    }

    /// <summary>16: la alarma semanal miraba el día de la semana de .NET, no el DOTW que se cargó y cuenta el RTC (§4.8.3).</summary>
    [Fact]
    public void La_alarma_semanal_mira_el_DOTW_cargado()
    {
        var (chip, _) = Idle();
        var rtc = chip.Rtc;
        W(rtc, 0x04, 2024u << 12 | 1u << 8 | 1);       // 1-ene-2024 (lunes en el calendario)
        W(rtc, 0x08, 0u << 24);                        // DOTW = 0, como lo cargue el programa
        W(rtc, 0x0C, 0x11);
        W(rtc, 0x14, 1u << 31 | 0u << 24 | 1u << 28 | 1); // DOTW_ENA, DOTW 0, SEC_ENA, segundo 1
        W(rtc, 0x10, 1u << 28);
        chip.RunUntil(chip.NowPs + 1_500 * Ms);
        Assert.Equal(1u, rtc.Read(0x20));
        Assert.Equal(0u, rtc.Read(0x1C) >> 24 & 7);
    }
}
