// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// La revisión de Devin de F10 (23-nov, 12 hallazgos). Cada prueba se vio fallar antes de su arreglo. Los rechazados (2: MOV PC, 3:
/// FORCE_MSB, 4: TXRIS en reposo, 9: TXUNDER) van razonados en «Resultado de F10» con la cita del ARMv6-M ARM o de la hoja.
/// </summary>
public sealed class Rp2040Revision2Tests(ITestOutputHelper output)
{
    private const ulong Us = 1_000_000, Ms = 1_000_000_000;

    private static (Rp2040Chip Chip, RpTraceHost Host) Idle() => Rp2040CpuTests.Program([0xE7FE]);

    /// <summary>1: un STRB a NVIC_IPR escribía el byte en el carril 0 y borraba las otras tres prioridades.</summary>
    [Fact]
    public void Un_STRB_a_la_prioridad_del_NVIC_solo_cambia_su_byte()
    {
        // ldr r0,=0xE000E414; ldr r1,=0x40404040; str r1,[r0]; movs r2,#0x80; strb r2,[r0,#1]; b .
        var (chip, _) = Rp2040CpuTests.Program([0x4802, 0x4903, 0x6001, 0x2280, 0x7042, 0xE7FE, 0xE414, 0xE000, 0x4040, 0x4040]);
        chip.RunUntil(10 * Us);
        Assert.Equal(0x40408040u, chip.Core0.DebugRead32(0xE000E414));
    }

    /// <summary>5: dos máquinas que escriben el mismo pin en el mismo ciclo: gana la de número más alto (§3.5.6), aunque corra antes.</summary>
    [Fact]
    public void Dos_maquinas_PIO_en_el_mismo_pin_y_ciclo_gana_la_de_numero_mas_alto()
    {
        var (chip, host) = Idle();
        var pio = chip.Pios[0];
        // SM0: set pindirs,1; set pins,0; jmp 1. SM1: set pindirs,1; set pins,1; jmp 4.
        ushort[] program = [0xE081, 0xE000, 0x0001, 0xE081, 0xE001, 0x0004];
        for (int i = 0; i < program.Length; i++) pio.Write(0x48 + 4 * (uint)i, program[i], 0xFFFFFFFF);
        foreach (int sm in new[] { 0, 1 })
        {
            uint b = 0xC8 + (uint)sm * 0x18;
            pio.Write(b + 0x14, 2u << 5 | 1u << 26, 0xFFFFFFFF);
            pio.Write(b + 0x10, (uint)(sm * 3), 0xFFFFFFFF);
        }
        chip.Gpio.Write(2 * 8 + 4, RpGpio.FuncPio0, 0xFFFFFFFF);
        // SM1 se enciende antes que SM0, en el mismo instante: los dos ejecutan en los mismos ciclos.
        pio.Write(0x00, 2, 0xFFFFFFFF);
        pio.Write(0x00, 3, 0xFFFFFFFF);
        chip.RunUntil(chip.NowPs + 10 * Us);
        Assert.True(chip.Gpio.Level(2));
        Assert.Equal(0u, chip.Pios[0].Read(0x3C) & ~(1u << 2));
        Assert.True(host.Pins.Last(p => p.State.Gpio == 2).State.Level);
    }

    /// <summary>6: WFE con PRIMASK y una IRQ pendiente que tendría prioridad dormía hasta un SEV; despierta como WFI (no la toma).</summary>
    [Fact]
    public void WFE_con_PRIMASK_y_una_IRQ_pendiente_no_se_queda_dormido()
    {
        // cpsid i; ldr r0,=ISER; ldr r1,=1<<26; ldr r2,=ISPR; str r1,[r0]; str r1,[r2]; wfe; movs r6,#0x77; b .
        var (chip, _) = Rp2040CpuTests.Program([0xB672, 0x4804, 0x4904, 0x4A05, 0x6001, 0x6011, 0xBF20, 0x2677, 0xE7FE, 0x0000,
            0xE100, 0xE000, 0x0000, 0x0400, 0xE200, 0xE000]);
        chip.RunUntil(10 * Us);
        Assert.Equal(0x77u, chip.Core0[6]);
        Assert.Equal(0, chip.Core0.Ipsr);
    }

    /// <summary>7: volver a encender el SysTick seguía desde el resto que quedó; al poner ENABLE se carga RVR.</summary>
    [Fact]
    public void Encender_el_SysTick_carga_RVR_aunque_quedara_un_resto()
    {
        var st = new SysTick { Reload = 100 };
        st.WriteCsr(5, 0);
        Assert.Equal(70u, st.Current(30));
        st.WriteCsr(4, 30);
        st.WriteCsr(5, 40);
        Assert.Equal(100u, st.Current(40));
    }

    /// <summary>8: RESETS no reiniciaba el RTC (ni BUSCTRL, PADS_QSPI, SYSCFG, TBMAN).</summary>
    [Fact]
    public void RESETS_reinicia_el_RTC()
    {
        var (chip, _) = Idle();
        uint rtc = 0x4005C000;
        // Se sacan del reinicio, como hace el SDK; el bit que vuelve a 1 es el que reinicia el bloque.
        chip.Resets.Write(0, 0, 1u << 15 | 1u << 18);
        chip.Write32(chip.Core0, rtc, 1234);
        Assert.Equal(1234u, chip.Read32(chip.Core0, rtc));
        chip.Resets.Write(0, 1u << 15, 1u << 15);
        Assert.Equal(0u, chip.Read32(chip.Core0, rtc));
        // SYSCFG (bit 18) vuelve a sus valores de reinicio.
        chip.Write32(chip.Core0, 0x40004000, 0x55);
        chip.Resets.Write(0, 1u << 18, 1u << 18);
        Assert.Equal(0u, chip.Read32(chip.Core0, 0x40004000));
    }

    /// <summary>10: el APB por encima de 0x4006FFFF repetía los bloques de abajo (para el DMA y gdb, que no pasan por Faults).</summary>
    [Fact]
    public void Por_encima_del_APB_no_hay_bloques_repetidos()
    {
        var (chip, _) = Idle();
        Assert.Equal(0x20002927u, chip.Read32(chip.Core0, 0x40000000));
        Assert.Equal(0u, chip.Read32(chip.Core0, 0x40080000));
        Assert.True(chip.Faults(0x40080000));
    }

    /// <summary>11: EP_ABORT no paraba al anfitrión: seguía recogiendo el búfer IN armado.</summary>
    [MicroPythonPicoFact]
    public void EP_ABORT_para_el_endpoint_hasta_que_se_quita()
    {
        var (chip, host) = Rp2040MicroPythonTests.Boot(output);
        Rp2040MicroPythonTests.Send(chip, host, "\r\n", ">>> ");
        // El endpoint IN de datos del CDC de MicroPython es el 2: su bit de EP_ABORT es 2·2.
        chip.Usb.Write(0x60, 1u << 4, 1u << 4);
        int before = host.Uart.Count;
        chip.Usb.Send("print(6*7)\r\n"u8);
        chip.RunUntil(chip.NowPs + 200 * Ms);
        Assert.Equal(1u << 4, chip.Usb.Read(0x64) & 1u << 4);
        Assert.Equal(before, host.Uart.Count);
        chip.Usb.Write(0x60, 0, 1u << 4);
        chip.RunUntil(chip.NowPs + 200 * Ms);
        Assert.Contains("42", host.Serial(0)[^20..]);
    }

    /// <summary>12: deshabilitar el I²C a mitad de transacción (sin STOP) dejaba el bus tomado y lo siguiente seguía sin START.</summary>
    [Fact]
    public void Deshabilitar_el_I2C_a_mitad_suelta_el_bus_con_su_parada()
    {
        var (chip, host) = Idle();
        var log = new List<string>();
        host.CallHandler = (kind, a, b) =>
        {
            int ev = (int)(a >> 16) & 0xFF;
            log.Add(ev switch { 0 => "R", 1 => "W", 5 => $"{b:X2}", 6 => "r", 3 => "P", _ => "?" });
            return 0;
        };
        var i2c = chip.I2cs[0];
        i2c.Write(0x04, 0x38, 0xFFFFFFFF);
        i2c.Write(0x6C, 1, 0xFFFFFFFF);
        i2c.Write(0x10, 0xF3, 0xFFFFFFFF);
        chip.RunUntil(chip.NowPs + 500 * Us);
        i2c.Write(0x6C, 0, 0xFFFFFFFF);
        i2c.Write(0x6C, 1, 0xFFFFFFFF);
        i2c.Write(0x10, 0xF4, 0xFFFFFFFF);
        i2c.Write(0x10, 0xF5 | 1u << 9, 0xFFFFFFFF);
        chip.RunUntil(chip.NowPs + 1000 * Us);
        Assert.Equal("W F3 P W F4 F5 P", string.Join(" ", log));
    }
}
