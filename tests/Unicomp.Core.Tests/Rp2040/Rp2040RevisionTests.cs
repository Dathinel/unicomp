// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Rp2040;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// Los hallazgos de la revisión de lectura de F10 (23-nov, un agente aparte, 17 hallazgos), cada uno con su prueba: el SysTick de un
/// núcleo dormido, FDEBUG, dos fallos en una instrucción, el reinicio del núcleo 1 y de las líneas de IRQ, los eventos del mundo tras un
/// reinicio, el DMA con la UART y con sus temporizadores, el PWM sin IRQ, el interpolador, RVR = 0, ejecutar en la E/S, SVC con PRIMASK,
/// BKPT con depurador, leer el SSI desde gdb y la FIFO TX llena de la UART.
/// </summary>
public sealed class Rp2040RevisionTests
{
    private const ulong Us = 1_000_000;

    private static (Rp2040Chip Chip, RpTraceHost Host) Idle() => Rp2040CpuTests.Program([0xE7FE]);

    /// <summary>1: el SysTick sin TICKINT con el núcleo en WFI se rearmaba en el mismo instante para siempre.</summary>
    [Fact]
    public async Task El_SysTick_de_un_nucleo_dormido_no_cuelga_el_reloj()
    {
        // ldr r0,=0xE000E010; ldr r1,=100; str r1,[r0,#4]; movs r1,#5; str r1,[r0]; wfi; b .
        var (chip, _) = Rp2040CpuTests.Program([0x4803, 0x4904, 0x6041, 0x2105, 0x6001, 0xBF30, 0xE7FE, 0x0000, 0xE010, 0xE000, 100, 0]);
        var run = Task.Run(() => chip.RunUntil(chip.NowPs + 2000 * Us));
        Assert.True(await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(20))) == run, "el reloj se quedó dando vueltas al evento del SysTick");
        Assert.True(chip.Core0.Sleeping);
    }

    /// <summary>2: una máquina parada en PULL con la FIFO TX vacía pone TXSTALL en FDEBUG.</summary>
    [Fact]
    public void Una_maquina_PIO_parada_en_PULL_pone_TXSTALL()
    {
        var (chip, _) = Idle();
        var pio = chip.Pios[1];
        pio.Write(0x48, 0x80A0, 0xFFFFFFFF);
        pio.Write(0x00, 1u << 2, 0xFFFFFFFF);
        chip.RunUntil(chip.NowPs + 10 * Us);
        Assert.Equal(1u << (24 + 2), pio.Read(0x08));
    }

    /// <summary>3: un LDM a una dirección sin memoria fallaba dos veces y bloqueaba la CPU en lugar de dar HardFault.</summary>
    [Fact]
    public void Un_LDM_sin_memoria_da_HardFault_y_no_bloquea()
    {
        // movs r0,#0x80; lsls r0,r0,#24; ldm r0!,{r1,r2}; b . ; HardFault: movs r6,#0x77; b .
        var (chip, _) = Rp2040CpuTests.Program([0x2080, 0x0600, 0xC806, 0xE7FE, 0x2677, 0xE7FE], (CortexM0.ExcHardFault, 4));
        chip.RunUntil(10 * Us);
        Assert.False(chip.Core0.Locked, chip.Core0.FaultReason);
        Assert.Equal(0x77u, chip.Core0[6]);
    }

    /// <summary>4: reiniciar el núcleo 1 por la PSM (multicore_reset_core1) lo dejaba bloqueado si lo estaba.</summary>
    [Fact]
    public void Reiniciar_el_nucleo_1_por_la_PSM_lo_deja_como_nuevo()
    {
        var (chip, _) = Idle();
        chip.Core1.Lock("prueba");
        chip.Psm.Write(0x4, 1u << 16, 1u << 16);
        chip.Psm.Write(0x4, 0, 1u << 16);
        Assert.False(chip.Core1.Locked);
        Assert.Equal(0, chip.Core1.Ipsr);
        Assert.True(chip.Core1.Off);
        // La bootrom del núcleo 1 dice que está lista con un 0 en el buzón del núcleo 0.
        Assert.Equal(0u, chip.Sio.ReadFor(0, 0x58));
    }

    /// <summary>5 y 6: tras un reinicio, las líneas de IRQ quedaban altas y se perdían los eventos que había puesto el mundo.</summary>
    [Fact]
    public void Un_reinicio_baja_las_lineas_de_IRQ_y_conserva_los_eventos_del_mundo()
    {
        var (chip, _) = Idle();
        chip.Sio.WriteFor(1, 0x54, 7);
        Assert.NotEqual(0u, chip.Core0.IrqLevels);
        bool fired = false;
        chip.Schedule(chip.NowPs + 50 * Us, _ => fired = true);
        chip.Reset(warm: true);
        Assert.Equal(0u, chip.Core0.IrqLevels);
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.True(fired);
    }

    /// <summary>7: la UART que manda por DMA se paraba al llenarse su FIFO (nadie volvía a mirar el DREQ al vaciarse).</summary>
    [Fact]
    public void La_UART_manda_por_DMA_mas_de_lo_que_cabe_en_su_FIFO()
    {
        var (chip, host) = Idle();
        for (int i = 0; i < 40; i++) chip.Sram[0x1000 + i] = (byte)('A' + i % 26);
        var uart = chip.Uarts[0];
        uart.Write(0x24, 1, 0xFFFFFFFF);
        uart.Write(0x2C, 0x70, 0xFFFFFFFF);
        uart.Write(0x30, 0x301, 0xFFFFFFFF);
        uart.Write(0x48, 2, 0xFFFFFFFF);
        var dma = chip.Dma;
        dma.Write(0x00, 0x20001000, 0xFFFFFFFF);
        dma.Write(0x04, 0x40034000, 0xFFFFFFFF);
        dma.Write(0x08, 40, 0xFFFFFFFF);
        // EN, bytes, incrementa la lectura, DREQ 20 (UART0_TX), encadenado a sí mismo.
        dma.Write(0x0C, 1u | 1u << 4 | 20u << 15, 0xFFFFFFFF);
        chip.RunUntil(chip.NowPs + 100_000 * Us);
        Assert.Equal(40, host.Uart.Count(u => u.Uart == 1));
    }

    /// <summary>8: los temporizadores de ritmo del DMA daban todas las transferencias de golpe.</summary>
    [Fact]
    public void El_temporizador_del_DMA_reparte_las_transferencias()
    {
        var (chip, _) = Idle();
        var dma = chip.Dma;
        // Una transferencia cada 1000 ciclos de clk_sys (el ROSC de 6,5 MHz: 153,8 µs).
        dma.Write(0x420, 1u << 16 | 1000, 0xFFFFFFFF);
        dma.Write(0x00, 0x20001000, 0xFFFFFFFF);
        dma.Write(0x04, 0x20002000, 0xFFFFFFFF);
        dma.Write(0x08, 10, 0xFFFFFFFF);
        dma.Write(0x0C, 1u | 2u << 2 | 1u << 4 | 1u << 5 | 0x3Bu << 15, 0xFFFFFFFF);
        chip.RunUntil(chip.NowPs + 500 * Us);
        uint left = dma.Read(0x08);
        Assert.InRange(left, 6u, 8u);
        chip.RunUntil(chip.NowPs + 2000 * Us);
        Assert.Equal(0u, dma.Read(0x08));
    }

    /// <summary>12: INTR del PWM es el estado crudo: marca la vuelta aunque INTE esté a 0.</summary>
    [Fact]
    public void El_PWM_marca_la_vuelta_en_INTR_sin_IRQ()
    {
        var (chip, _) = Idle();
        chip.Pwm.Write(0x10, 99, 0xFFFFFFFF);
        chip.Pwm.Write(0x00, 1, 0xFFFFFFFF);
        Assert.Equal(0u, chip.Pwm.Read(0xA4));
        chip.RunUntil(chip.NowPs + 100 * Us);
        Assert.Equal(1u, chip.Pwm.Read(0xA4) & 1);
        chip.Pwm.Write(0xA4, 1, 0xFFFFFFFF);
        Assert.Equal(0u, chip.Pwm.Read(0xA4) & 1);
    }

    /// <summary>10: el recorte del interpolador 1 lanzaba con BASE0 > BASE1 (Math.Clamp) y CROSS_RESULT cruzaba lo que devuelve.</summary>
    [Fact]
    public void El_interpolador_recorta_sin_lanzar_y_cruza_solo_al_hacer_POP()
    {
        var (chip, _) = Idle();
        var sio = chip.Sio;
        // Interpolador 1, carril 0: recorte, máscara de los 32 bits.
        sio.WriteFor(0, 0xC0 + 0x2C, 1u << 22 | 31u << 10);
        sio.WriteFor(0, 0xC0 + 0x08, 10);
        sio.WriteFor(0, 0xC0 + 0x0C, 5);
        sio.WriteFor(0, 0xC0 + 0x00, 7);
        _ = sio.ReadFor(0, 0xC0 + 0x20);
        // Interpolador 0: carril 0 con CROSS_RESULT; PEEK da su propio resultado y POP deja en ACCUM0 el del carril 1.
        sio.WriteFor(0, 0x80 + 0x2C, 1u << 17 | 31u << 10);
        sio.WriteFor(0, 0x80 + 0x30, 31u << 10);
        sio.WriteFor(0, 0x80 + 0x00, 1);
        sio.WriteFor(0, 0x80 + 0x04, 100);
        Assert.Equal(1u, sio.ReadFor(0, 0x80 + 0x20));
        Assert.Equal(1u, sio.ReadFor(0, 0x80 + 0x14));
        Assert.Equal(100u, sio.ReadFor(0, 0x80 + 0x00));
    }

    /// <summary>11: con RVR = 0 el SysTick para en la vuelta siguiente (no un evento por ciclo).</summary>
    [Fact]
    public void Con_RVR_a_cero_el_SysTick_se_para()
    {
        var st = new SysTick { Reload = 0 };
        st.WriteCsr(1, 0);
        Assert.Equal(ulong.MaxValue, st.NextZero(10));
    }

    /// <summary>13: buscar una instrucción en la E/S leía el registro y lo ejecutaba; es una zona XN: HardFault.</summary>
    [Fact]
    public void Saltar_a_la_E_S_da_HardFault()
    {
        // ldr r0,=0x40000001; bx r0; b . ; (relleno); 0x40000001 ; HardFault: movs r6,#0x77; b .
        var (chip, _) = Rp2040CpuTests.Program([0x4801, 0x4700, 0xE7FE, 0x0000, 0x0001, 0x4000, 0x2677, 0xE7FE], (CortexM0.ExcHardFault, 6));
        chip.RunUntil(10 * Us);
        Assert.Equal(0x77u, chip.Core0[6]);
    }

    /// <summary>14: un SVC con PRIMASK puesto no puede tomarse: sube a HardFault (no queda pendiente para luego).</summary>
    [Fact]
    public void Un_SVC_con_PRIMASK_da_HardFault()
    {
        // cpsid i; svc #0; b . ; HardFault: movs r6,#0x77; b .
        var (chip, _) = Rp2040CpuTests.Program([0xB672, 0xDF00, 0xE7FE, 0x2677, 0xE7FE], (CortexM0.ExcHardFault, 3));
        chip.RunUntil(10 * Us);
        Assert.Equal(0x77u, chip.Core0[6]);
    }

    /// <summary>15: un paso del depurador sobre un BKPT daba HardFault aunque hubiera depurador.</summary>
    [Fact]
    public void Un_paso_sobre_BKPT_con_depurador_para_sin_fallar()
    {
        var (chip, _) = Rp2040CpuTests.Program([0xBE00, 0xE7FE]);
        chip.Core0.DebuggerAttached = true;
        chip.Core0.StepOne();
        Assert.True(chip.Core0.AtBreak);
        Assert.Empty(chip.Core0.FaultLog);
    }

    /// <summary>16: leer el SSI desde gdb sacaba bytes de su FIFO de recepción.</summary>
    [Fact]
    public void Leer_el_SSI_desde_el_depurador_no_saca_nada_de_su_FIFO()
    {
        var (chip, _) = Idle();
        chip.Ssi.Write(0x60, 0x05, 0xFFFFFFFF);
        Assert.Equal(1u, chip.Ssi.Read(0x24));
        chip.DebugRead8(0x18000060);
        Assert.Equal(1u, chip.Ssi.Read(0x24));
    }

    /// <summary>17: escribir con la FIFO TX llena de la UART ponía OERIS, que es solo de recepción.</summary>
    [Fact]
    public void Escribir_con_la_FIFO_TX_llena_no_pone_OERIS()
    {
        var (chip, _) = Idle();
        var uart = chip.Uarts[1];
        uart.Write(0x24, 100, 0xFFFFFFFF);
        uart.Write(0x2C, 0x60, 0xFFFFFFFF);
        uart.Write(0x30, 0x301, 0xFFFFFFFF);
        for (int i = 0; i < 5; i++) uart.Write(0x000, (uint)'x', 0xFFFFFFFF);
        Assert.Equal(0u, uart.Read(0x03C) & 1u << 10);
    }
}
