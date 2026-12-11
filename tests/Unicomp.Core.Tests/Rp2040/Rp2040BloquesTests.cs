// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Rp2040;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// Los bloques del RP2040 que estaban sin emular en «Pendiente de F10» (cuarta tanda): las alarmas del RTC, el sniffer del DMA, los
/// formatos TI y Microwire del SPI, CTS/RTS de la UART, DORMANT y la caché de XIP. Cada prueba se vio fallar antes de su bloque.
/// </summary>
public sealed class Rp2040BloquesTests
{
    private const ulong Us = 1_000_000, Ms = 1_000_000_000, S = 1_000_000_000_000;
    private const uint Ram = 0x20001000;

    private static (Rp2040Chip Chip, RpTraceHost Host) Idle() => Rp2040CpuTests.Program([0xE7FE]);

    private static void W(RpPeripheral p, uint offset, uint value) => p.Write(offset, value, 0xFFFFFFFF);

    /// <summary>La alarma del RTC (§4.8.5): salta en el segundo que casa con los campos encendidos, mientras casa, y MATCH_ACTIVE sigue a MATCH_ENA.</summary>
    [Fact]
    public void La_alarma_del_RTC_salta_en_su_segundo()
    {
        var (chip, _) = Idle();
        var rtc = chip.Rtc;
        W(rtc, 0x04, 2024u << 12 | 1u << 8 | 1);      // 1-ene-2024
        W(rtc, 0x08, 0);                               // 00:00:00
        W(rtc, 0x0C, 0x11);                            // LOAD y ENABLE
        W(rtc, 0x14, 1u << 28 | 3);                    // SEC_ENA, segundo 3
        W(rtc, 0x10, 1u << 28);                        // MATCH_ENA
        W(rtc, 0x24, 1);                               // INTE
        Assert.Equal(1u << 29, rtc.Read(0x10) & 1u << 29);
        chip.RunUntil(chip.NowPs + 2_500 * Ms);
        Assert.Equal(0u, rtc.Read(0x20));
        chip.RunUntil(chip.NowPs + 1_000 * Ms);
        Assert.Equal(1u, rtc.Read(0x20));
        Assert.Equal(1u, rtc.Read(0x2C));
        Assert.Equal(1u, chip.Core0.IrqLevels >> Rp2040Chip.IrqRtc & 1);
        // Quitar MATCH_ENA la apaga (lo que hace el manejador del SDK).
        W(rtc, 0x10, 0);
        Assert.Equal(0u, rtc.Read(0x20));
        Assert.Equal(0u, chip.Core0.IrqLevels >> Rp2040Chip.IrqRtc & 1);
    }

    /// <summary>
    /// DORMANT (§2.11.5): escribir «coma» en XOSC.DORMANT para los núcleos y el reloj (el temporizador no cuenta) hasta un suceso de
    /// DORMANT_WAKE_INTE en un pin; al despertar el registro dice «wake» y el programa sigue tras el store.
    /// </summary>
    [Fact]
    public void DORMANT_para_hasta_el_flanco_del_pin_que_despierta()
    {
        // ldr r0,=XOSC_DORMANT; ldr r1,="coma"; str r1,[r0]; movs r5,#1; b .
        var (chip, _) = Rp2040CpuTests.Program([0x4802, 0x4903, 0x6001, 0x2501, 0xE7FE, 0x0000, 0x4008, 0x4002, 0x6D61, 0x636F]);
        W(chip.Gpio, 0x160, 1u << (4 * 5 + 3));        // GP5, flanco de subida
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.Equal(0u, chip.Core0[5]);
        uint t0 = chip.Timer.Read(0x28);
        chip.RunUntil(chip.NowPs + 5 * Ms);
        Assert.Equal(t0, chip.Timer.Read(0x28));
        Assert.Equal(0u, chip.Core0[5]);
        chip.Gpio.Input(5, true);
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.Equal(1u, chip.Core0[5]);
        Assert.Equal(0x77616B65u, chip.Read32(chip.Core0, 0x40024008));
        Assert.InRange(chip.Timer.Read(0x28) - t0, 1u, 200u);
    }

    /// <summary>
    /// La caché de XIP (§2.6.3): 16 KiB en dos vías de líneas de 8 bytes. CTR_ACC cuenta cada acceso a la flash y CTR_HIT los que sirve la
    /// caché; FLUSH la vacía; el alias 0x13000000 no la mira ni la llena; un fallo cuesta la lectura por QSPI (con la caché apagada, siempre).
    /// </summary>
    [Fact]
    public void La_cache_de_XIP_cuenta_aciertos_y_los_fallos_cuestan()
    {
        var (chip, _) = Idle();
        var core = chip.Core0;
        chip.Read32(core, 0x10000100);
        chip.Read32(core, 0x10000104);                 // la misma línea: acierto
        Assert.Equal(2u, chip.Read32(core, 0x14000010));
        Assert.Equal(1u, chip.Read32(core, 0x1400000C));
        chip.Write32(core, 0x14000004, 1);             // FLUSH
        chip.Read32(core, 0x10000100);
        chip.Read32(core, 0x13000100);                 // sin caché
        chip.Read32(core, 0x13000100);
        Assert.Equal(5u, chip.Read32(core, 0x14000010));
        Assert.Equal(1u, chip.Read32(core, 0x1400000C));
        chip.Write32(core, 0x1400000C, 0);
        Assert.Equal(0u, chip.Read32(core, 0x1400000C));

        // El mismo bucle (16 NOP, subs r1,#1, bne; al acabar, WFI) desde la SRAM y desde la flash: la diferencia son los fallos de línea.
        ushort[] loop = [.. Enumerable.Repeat((ushort)0xBF00, 16), 0x3901, 0xD1ED, 0xBF30, 0xE7FD];
        ulong Cycles(uint at, bool cacheOn)
        {
            var (c, _) = Idle();
            for (int i = 0; i < loop.Length; i++)
            {
                if (at >= 0x20000000) c.Write16(c.Core0, at + 2 * (uint)i, loop[i]);
                else System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(c.Flash.AsSpan((int)(at & 0xFFFFFF) + 2 * i), loop[i]);
            }
            if (!cacheOn) c.Write32(c.Core0, 0x14000000, 2);
            c.Core0.Start(at, 0x20040000);
            c.Core0[1] = 3;
            ulong start = c.Core0.Cycle;
            c.RunUntil(c.NowPs + 2 * Ms);
            return c.Core0.Cycle - start;
        }
        ulong sram = Cycles(0x20002000, true), cached = Cycles(0x10000400, true), uncached = Cycles(0x10000400, false);
        Assert.True(cached > sram, $"SRAM {sram}, flash con caché {cached}");
        Assert.True(uncached > cached, $"con caché {cached}, sin caché {uncached}");
    }

    private static RpUart Uart0(Rp2040Chip chip)
    {
        W(chip.Clocks, 0x48, 1u << 11);                // CLK_PERI de clk_sys
        foreach (int pin in new[] { 0, 1, 2, 3 }) chip.Gpio.Write((uint)pin * 8 + 4, RpGpio.FuncUart, 0xFFFFFFFF);
        var uart = chip.Uarts[0];
        W(uart, 0x24, 4);                              // IBRD: rápido
        W(uart, 0x2C, 0x70);                           // 8 bits, FIFO
        return uart;
    }

    /// <summary>CTS (CR.CTSEN, §4.2.4.5): con nCTS alto no empieza ninguna trama; al bajar sale lo que esperaba y CTSMIS lo dice.</summary>
    [Fact]
    public void La_UART_espera_a_CTS()
    {
        var (chip, host) = Idle();
        var uart = Uart0(chip);
        chip.Gpio.Input(2, true);
        W(uart, 0x30, 1 | 1u << 8 | 1u << 9 | 1u << 15); // UARTEN, TXE, RXE, CTSEN
        W(uart, 0x00, 0x41);
        chip.RunUntil(chip.NowPs + 500 * Us);
        Assert.DoesNotContain(host.Uart, u => u.Uart == 1);
        Assert.Equal(0u, uart.Read(0x18) & 1);         // FR.CTS: no
        chip.Gpio.Input(2, false);
        chip.RunUntil(chip.NowPs + 500 * Us);
        Assert.Contains(host.Uart, u => u.Uart == 1 && u.Value == 0x41);
        Assert.Equal(1u, uart.Read(0x18) & 1);
        Assert.Equal(2u, uart.Read(0x3C) & 2);         // CTSRMIS
    }

    /// <summary>RTS (CR.RTSEN): nRTS bajo mientras la FIFO de recepción no llega a su umbral; al llegar, alto (que el otro espere).</summary>
    [Fact]
    public void La_UART_levanta_RTS_al_llegar_al_umbral()
    {
        var (chip, _) = Idle();
        var uart = Uart0(chip);
        W(uart, 0x34, 0);                              // RXIFLSEL = 1/8: 4 bytes
        W(uart, 0x30, 1 | 1u << 8 | 1u << 9 | 1u << 14); // UARTEN, TXE, RXE, RTSEN
        Assert.False(uart.PinDrive(3).Out);
        uart.Receive(chip.NowPs, [1, 2, 3]);
        chip.RunUntil(chip.NowPs + 2 * Ms);
        Assert.False(uart.PinDrive(3).Out);
        uart.Receive(chip.NowPs, [4]);
        chip.RunUntil(chip.NowPs + 2 * Ms);
        Assert.True(uart.PinDrive(3).Out);
        uart.Read(0x00);
        Assert.False(uart.PinDrive(3).Out);
    }

    private static uint Sniff(Rp2040Chip chip, byte[] data, uint calc, uint seed, uint extra = 0)
    {
        for (int i = 0; i < data.Length; i++) chip.Write8(chip.Core0, Ram + (uint)i, data[i]);
        var dma = chip.Dma;
        W(dma, 0x438, seed);
        W(dma, 0x434, 1 | calc << 5 | extra);
        W(dma, 0x00, Ram);
        W(dma, 0x04, Ram + 0x200);
        W(dma, 0x08, (uint)data.Length);
        W(dma, 0x0C, 1 | 1u << 4 | 0x3Fu << 15 | 1u << 23);   // bytes, lee incrementando, sin DREQ, SNIFF_EN
        chip.RunUntil(chip.NowPs + 50 * Us);
        return dma.Read(0x438);
    }

    /// <summary>El sniffer del DMA (§2.5.5.4): CRC-32, CRC-16-CCITT, suma y paridad de lo que pasa por el canal.</summary>
    [Fact]
    public void El_sniffer_del_DMA_calcula_CRC_suma_y_paridad()
    {
        byte[] check = Encoding.ASCII.GetBytes("123456789");
        // El CRC-32 de siempre (el de zlib) con los datos al revés, la salida al revés e invertida: 0xCBF43926.
        Assert.Equal(0xCBF43926u, Sniff(Idle().Chip, check, 1, 0xFFFFFFFF, 1u << 10 | 1u << 11));
        // CRC-32 sin reflejar (MPEG-2) y CRC-16-CCITT (el «FALSE») con semilla de unos.
        Assert.Equal(0x0376E6E7u, Sniff(Idle().Chip, check, 0, 0xFFFFFFFF));
        Assert.Equal(0x29B1u, Sniff(Idle().Chip, check, 2, 0xFFFF) & 0xFFFF);
        Assert.Equal(0x1DDu, Sniff(Idle().Chip, check, 0xF, 0));
        // Paridad: 0x31…0x39 tienen 3,3,4,3,4,4,5,3,4 unos: 33, impar.
        Assert.Equal(1u, Sniff(Idle().Chip, check, 0xE, 0) & 1);
    }
}
