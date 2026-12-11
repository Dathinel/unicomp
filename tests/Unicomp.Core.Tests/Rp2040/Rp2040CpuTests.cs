// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using Unicomp.Core.Rp2040;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// El Cortex-M0+ y los periféricos del RP2040 con programas cortos escritos a mano (codificaciones Thumb de DDI 0419, A6): banderas y
/// MULS, SVC con su apilado y vuelta, el HardFault por acceso desalineado, el divisor, los cerrojos y los buzones del SIO, una alarma
/// del temporizador con su IRQ y una máquina PIO con SET, side-set, OUT con autopull y retardos.
/// </summary>
public sealed class Rp2040CpuTests
{
    private const uint Code = 0x20000100;
    private const ulong Us = 1_000_000;

    /// <summary>Un chip con un programa en la SRAM: tabla de vectores en 0x20000000 (SP 0x20040000) y el código en 0x20000100.</summary>
    internal static (Rp2040Chip Chip, RpTraceHost Host) Program(ushort[] code, params (int Vector, int Offset)[] handlers)
    {
        var image = new byte[0x100 + code.Length * 2];
        BinaryPrimitives.WriteUInt32LittleEndian(image, 0x20040000);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(4), Code | 1);
        foreach (var (v, off) in handlers) BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(v * 4), (uint)(Code + off * 2) | 1);
        for (int i = 0; i < code.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(0x100 + i * 2), code[i]);
        var host = new RpTraceHost();
        var chip = new Rp2040Chip(host) { RamImage = [(0x20000000, image)] };
        chip.Reset();
        return (chip, host);
    }

    [Fact]
    public void Suma_resta_y_multiplica_con_sus_banderas()
    {
        // movs r0,#200; movs r1,#100; adds r2,r0,r1; subs r3,r1,r0; muls r0,r1; b .
        var (chip, _) = Program([0x20C8, 0x2164, 0x1842, 0x1A0B, 0x4348, 0xE7FE]);
        chip.RunUntil(10 * Us);
        var c = chip.Core0;
        Assert.Equal(300u, c[2]);
        Assert.Equal(unchecked((uint)-100), c[3]);
        Assert.Equal(20000u, c[0]);
        // MULS deja N y Z del producto; C y V, los de la resta (100 − 200: borrow y sin desbordamiento).
        Assert.Equal(0u, c.Xpsr >> 28);
    }

    [Fact]
    public void SVC_entra_en_su_manejador_y_vuelve_al_hilo()
    {
        // movs r5,#0; svc #0; movs r5,#1; b . ; manejador: movs r4,#0x55; bx lr
        var (chip, _) = Program([0x2500, 0xDF00, 0x2501, 0xE7FE, 0x2455, 0x4770], (CortexM0.ExcSvc, 4));
        chip.RunUntil(10 * Us);
        var c = chip.Core0;
        Assert.Equal(0x55u, c[4]);
        Assert.Equal(1u, c[5]);
        Assert.Equal(0, c.Ipsr);
        Assert.Equal(0x20040000u, c.Sp);
    }

    [Fact]
    public void Un_LDR_desalineado_da_HardFault()
    {
        // movs r0,#1; ldr r1,[r0]; b . ; HardFault: movs r6,#0x77; b .
        var (chip, _) = Program([0x2001, 0x6801, 0xE7FE, 0x2677, 0xE7FE], (CortexM0.ExcHardFault, 3));
        chip.RunUntil(10 * Us);
        Assert.Equal(0x77u, chip.Core0[6]);
        Assert.Equal(CortexM0.ExcHardFault, chip.Core0.Ipsr);
        Assert.Contains(chip.Core0.FaultLog, f => f.Contains("desalineado", StringComparison.Ordinal));
        Assert.False(chip.Core0.Locked);
    }

    [Fact]
    public void El_SIO_divide_reparte_cerrojos_y_lleva_los_buzones()
    {
        var (chip, _) = Program([0xE7FE]);
        var sio = chip.Sio;
        sio.WriteFor(0, 0x68, unchecked((uint)-7));
        sio.WriteFor(0, 0x6C, 2);
        Assert.Equal(unchecked((uint)-3), sio.ReadFor(0, 0x70));
        Assert.Equal(unchecked((uint)-1), sio.ReadFor(0, 0x74));
        sio.WriteFor(1, 0x60, 7);
        sio.WriteFor(1, 0x64, 0);
        Assert.Equal(0xFFFFFFFFu, sio.ReadFor(1, 0x70));
        Assert.Equal(7u, sio.ReadFor(1, 0x74));
        // El cerrojo 3: el primero que lo lee lo coge (lee su bit), el segundo lee 0; escribir lo suelta.
        Assert.Equal(1u << 3, sio.ReadFor(0, 0x10C));
        Assert.Equal(0u, sio.ReadFor(1, 0x10C));
        sio.WriteFor(0, 0x10C, 1);
        Assert.Equal(1u << 3, sio.ReadFor(1, 0x10C));
        // El buzón del núcleo 1 lleva lo que escribe el 0 (el núcleo 1 está en la ROM: la bootrom lo lee y lo devuelve).
        sio.WriteFor(0, 0x54, 0);
        Assert.Equal(1u, sio.ReadFor(0, 0x50) & 1);
        Assert.Equal(0u, sio.ReadFor(0, 0x58));
        // Leer vacío pone ROE.
        sio.ReadFor(0, 0x58);
        Assert.Equal(8u, sio.ReadFor(0, 0x50) & 8);
    }

    [Fact]
    public void Una_alarma_del_temporizador_salta_en_su_microsegundo()
    {
        var (chip, _) = Program([0xE7FE]);
        uint now = chip.Timer.Read(0x28);
        chip.Timer.Write(0x38, 1, 0xFFFFFFFF);
        chip.Timer.Write(0x10, now + 250, 0xFFFFFFFF);
        Assert.Equal(1u, chip.Timer.Read(0x20));
        chip.RunUntil(chip.NowPs + 249 * Us);
        Assert.Equal(0u, chip.Timer.Read(0x34));
        chip.RunUntil(chip.NowPs + 2 * Us);
        Assert.Equal(1u, chip.Timer.Read(0x34));
        Assert.Equal(0u, chip.Timer.Read(0x20));
        Assert.Equal(1u, chip.Core0.IrqLevels & 1);
    }

    [Fact]
    public void Una_maquina_PIO_saca_SET_y_OUT_con_autopull_a_su_reloj()
    {
        var (chip, host) = Program([0xE7FE]);
        var pio = chip.Pios[0];
        // set pindirs,1; set pins,1 [3]; out pins,1 (autopull de 1 bit); jmp 1
        ushort[] program = [0xE081, 0xE301, 0x6001, 0x0001];
        for (int i = 0; i < program.Length; i++) pio.Write(0x48 + 4 * (uint)i, program[i], 0xFFFFFFFF);
        const uint sm0 = 0xC8;
        pio.Write(sm0 + 0x00, 1000u << 16, 0xFFFFFFFF);
        pio.Write(sm0 + 0x08, 1u << 17 | 1u << 25 | 1u << 19, 0xFFFFFFFF);
        // SET y OUT a GP2, un pin cada uno.
        pio.Write(sm0 + 0x14, 2u | 2u << 5 | 1u << 20 | 1u << 26, 0xFFFFFFFF);
        chip.Gpio.Write(2 * 8 + 4, RpGpio.FuncPio0, 0xFFFFFFFF);
        foreach (uint bit in new uint[] { 1, 0, 1, 0 }) pio.Write(0x10, bit, 0xFFFFFFFF);
        pio.Write(0x00, 1, 0xFFFFFFFF);
        chip.RunUntil(chip.NowPs + 10_000 * Us);
        var edges = host.Edges(2).SkipWhile(e => !e.Level).ToList();
        // Sin configurar, clk_sys es el ROSC (6,5 MHz): un ciclo de la máquina son 1000 de clk_sys, 153 846 ns. SET [3] ocupa 4, OUT y JMP
        // uno: sube en el SET, baja en el OUT de un 0 diez ciclos después y vuelve a subir dos más tarde; sin datos, OUT espera en alto.
        Assert.Equal([true, false, true, false, true], edges.Select(e => e.Level));
        long tick = (long)Math.Round(1000 / 6.5e6 * 1e9);
        long[] gaps = [.. edges.Zip(edges.Skip(1), (x, y) => (long)(y.Ns - x.Ns))];
        Assert.All(gaps.Where((_, i) => i % 2 == 0), g => Assert.InRange(g, 10 * tick - 2, 10 * tick + 2));
        Assert.All(gaps.Where((_, i) => i % 2 == 1), g => Assert.InRange(g, 2 * tick - 2, 2 * tick + 2));
        Assert.Equal(0u, pio.Read(0x0C) & 0xF);
    }
}
