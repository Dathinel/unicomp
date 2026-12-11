// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Rp2040;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// La revisión de ChatGPT de F10 (23-nov, 16 hallazgos, trabajo codex-ucrevf10b). Cada prueba se vio fallar antes de su arreglo; los
/// rechazados van razonados en «Resultado de F10».
/// </summary>
public sealed class Rp2040Revision3Tests
{
    private const ulong Us = 1_000_000, Ms = 1_000_000_000;
    private const uint Sm0 = 0xC8, Ram = 0x20001000;

    private static (Rp2040Chip Chip, RpTraceHost Host) Idle() => Rp2040CpuTests.Program([0xE7FE]);

    /// <summary>El núcleo duerme (WFI en bucle): el chip corre solo por eventos y se pueden simular minutos.</summary>
    private static (Rp2040Chip Chip, RpTraceHost Host) Asleep() => Rp2040CpuTests.Program([0xBF30, 0xE7FD]);

    private static void Load(RpPio pio, params ushort[] program)
    {
        for (int i = 0; i < program.Length; i++) pio.Write(0x48 + 4 * (uint)i, program[i], 0xFFFFFFFF);
    }

    private static void W(RpPeripheral p, uint offset, uint value) => p.Write(offset, value, 0xFFFFFFFF);

    /// <summary>1: disparar otra vez un canal ocupado lo recargaba y copiaba un elemento de más, fuera del bloque.</summary>
    [Fact]
    public void Disparar_un_canal_DMA_ocupado_no_lo_recarga()
    {
        var (chip, _) = Idle();
        for (uint i = 0; i < 5; i++) chip.Write32(chip.Core0, Ram + 4 * i, i + 1);
        var dma = chip.Dma;
        W(dma, 0x420, 1u << 16 | 1000);                 // temporizador 0: una cada 1000 ciclos
        W(dma, 0x00, Ram);
        W(dma, 0x04, Ram + 0x100);
        W(dma, 0x08, 4);
        W(dma, 0x0C, 1 | 2u << 2 | 1u << 4 | 1u << 5 | 0x3Bu << 15);
        chip.RunUntil(chip.NowPs + 200 * Us);
        Assert.Equal(1u, chip.Read32(chip.Core0, Ram + 0x100));
        W(dma, 0x430, 1);
        chip.RunUntil(chip.NowPs + 2 * Ms);
        Assert.Equal([1u, 2, 3, 4, 0], Enumerable.Range(0, 5).Select(i => chip.Read32(chip.Core0, Ram + 0x100 + 4 * (uint)i)));
    }

    /// <summary>2: con IRQ_QUIET, el disparo nulo que cierra la cadena no levantaba la interrupción.</summary>
    [Fact]
    public void El_disparo_nulo_con_IRQ_QUIET_levanta_la_interrupcion()
    {
        var (chip, _) = Idle();
        var dma = chip.Dma;
        W(dma, 0x404, 1);
        W(dma, 0x10, 1 | 1u << 21 | 0x3Fu << 15);      // CTRL (alias sin disparo): EN, IRQ_QUIET
        W(dma, 0x1C, 0);                                // AL1_TRANS_COUNT_TRIG = 0: el disparo nulo
        Assert.Equal(1u, dma.Read(0x400) & 1);
        Assert.Equal(1u, chip.Core0.IrqLevels >> Rp2040Chip.IrqDma0 & 1);
    }

    /// <summary>3: el DREQ del ADC no miraba DREQ_EN (ni el umbral): el DMA se llevaba la muestra.</summary>
    [Fact]
    public void El_DREQ_del_ADC_mira_DREQ_EN_y_el_umbral()
    {
        var (chip, _) = Idle();
        var adc = chip.Adc;
        W(adc, 0x08, 1);                                // FCS.EN, sin DREQ_EN
        W(adc, 0x00, 1 | 1u << 2);                      // EN y START_ONCE
        chip.RunUntil(chip.NowPs + 20 * Us);
        Assert.Equal(1u, adc.Read(0x08) >> 16 & 0xF);
        var dma = chip.Dma;
        W(dma, 0x00, 0x4004C00C);
        W(dma, 0x04, Ram);
        W(dma, 0x08, 1);
        W(dma, 0x0C, 1 | 1u << 2 | 36u << 15);
        chip.RunUntil(chip.NowPs + 20 * Us);
        Assert.Equal(1u, adc.Read(0x08) >> 16 & 0xF);
        // Con DREQ_EN y umbral 2, una muestra no basta; con dos, sí.
        W(adc, 0x08, 1 | 8 | 2u << 24);
        chip.Dma.Poll();
        Assert.Equal(1u, adc.Read(0x08) >> 16 & 0xF);
        W(adc, 0x00, 1 | 1u << 2);
        chip.RunUntil(chip.NowPs + 20 * Us);
        Assert.Equal(1u, adc.Read(0x08) >> 16 & 0xF);
    }

    /// <summary>4: con doble búfer, el controlador no alternaba: con solo el búfer 1 listo el endpoint se atascaba.</summary>
    [Fact]
    public void El_USB_alterna_los_dos_buferes_del_endpoint()
    {
        var (chip, _) = Idle();
        var ram = chip.UsbRam;
        void Put(int at, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(ram.AsSpan(at), v);
        Put(0x08, 1u << 31 | 1u << 30 | 0x180);         // EP1 IN: doble búfer en 0x180 y 0x1C0
        Put(0x0C, 1u << 31 | 1u << 30 | 0x200);         // EP1 OUT: en 0x200 y 0x240
        ram[0x180] = 1;
        ram[0x1C0] = 2;
        Put(0x88, 1u << 15 | 1u << 10 | 3);
        Assert.Equal(3, chip.Usb.TakeIn(1)!.Length);
        Assert.Null(chip.Usb.TakeIn(1));
        // Ahora solo el búfer 1: es el que toca.
        Put(0x88, (1u << 15 | 1u << 10 | 5) << 16);
        var second = chip.Usb.TakeIn(1);
        Assert.NotNull(second);
        Assert.Equal(5, second!.Length);
        Assert.Equal(2, second[0]);
        Put(0x8C, 1u << 10);
        Assert.True(chip.Usb.PutOut(1, [9]));
        Put(0x8C, (1u << 10) << 16);
        Assert.True(chip.Usb.PutOut(1, [10, 11]));
        Assert.Equal(10, ram[0x240]);
        Assert.Equal(1u << 15 | 2, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(ram.AsSpan(0x8C)) >> 16 & 0x87FF);
    }

    private static RpPio Pio(Rp2040Chip chip, uint pinctrl, uint shiftctrl = 0, uint clkdiv = 1000u << 16)
    {
        var pio = chip.Pios[0];
        W(pio, Sm0 + 0x00, clkdiv);
        W(pio, Sm0 + 0x08, shiftctrl);
        W(pio, Sm0 + 0x14, pinctrl);
        chip.Gpio.Write(2 * 8 + 4, RpGpio.FuncPio0, 0xFFFFFFFF);
        return pio;
    }

    private const uint SetGp2 = 2u << 5 | 1u << 26;

    /// <summary>5: IN con autopush y la RX llena seguía (el SET de después ya salía) y dejaba la muestra en el ISR.</summary>
    [Fact]
    public void IN_con_autopush_y_la_RX_llena_espera()
    {
        var (chip, _) = Idle();
        // set pindirs,1; set x,4; in pins,32; jmp x-- 2; set pins,1; wait 1 gpio 3
        var pio = Pio(chip, SetGp2, 1u << 16);
        Load(pio, 0xE081, 0xE024, 0x4000, 0x0042, 0xE001, 0x2083);
        W(pio, 0x00, 1);
        chip.RunUntil(chip.NowPs + 5 * Ms);
        Assert.False(chip.Gpio.Level(2));
        Assert.Equal(4u, pio.Read(0x0C) >> 4 & 0xF);
        pio.Read(0x20);
        chip.RunUntil(chip.NowPs + 2 * Ms);
        Assert.True(chip.Gpio.Level(2));
        Assert.Equal(4u, pio.Read(0x0C) >> 4 & 0xF);
    }

    /// <summary>6: con autopull, PULL tiraba la palabra que el autopull ya había cargado en el OSR.</summary>
    [Fact]
    public void PULL_con_autopull_no_tira_el_OSR_lleno()
    {
        var (chip, _) = Idle();
        // out x,32; pull block; out y,32; in y,32; push block; jmp 5
        var pio = Pio(chip, 0, 1u << 17);
        Load(pio, 0x6020, 0x80A0, 0x6040, 0x4040, 0x8020, 0x0005);
        foreach (uint v in new uint[] { 0xA, 0xB, 0xC }) W(pio, 0x10, v);
        W(pio, 0x00, 1);
        chip.RunUntil(chip.NowPs + 5 * Ms);
        Assert.Equal(0xBu, pio.Read(0x20));
    }

    /// <summary>7: side-set y SET en el mismo pin y la misma instrucción: ganaba el SET; gana el side-set (§3.5.6).</summary>
    [Fact]
    public void El_side_set_gana_al_SET_de_la_misma_maquina()
    {
        var (chip, _) = Idle();
        // side-set de 1 bit en GP2. set pindirs,1 side 0; set pins,0 side 1 [15]; jmp 2 side 1
        var pio = Pio(chip, SetGp2 | 2u << 10 | 1u << 29);
        Load(pio, 0xE081, 0xFF00, 0x1002);
        W(pio, 0x00, 1);
        chip.RunUntil(chip.NowPs + 1 * Ms);
        Assert.True(chip.Gpio.Level(2));
    }

    /// <summary>8: una instrucción forzada parada (PULL) con la máquina deshabilitada no seguía al llegar el dato.</summary>
    [Fact]
    public void Una_instruccion_forzada_parada_sigue_con_la_maquina_deshabilitada()
    {
        var (chip, _) = Idle();
        var pio = Pio(chip, 0);
        W(pio, Sm0 + 0x10, 0x80A0);
        chip.RunUntil(chip.NowPs + 2 * Ms);
        W(pio, 0x10, 0x55);
        chip.RunUntil(chip.NowPs + 2 * Ms);
        Assert.Equal(0u, pio.Read(0x0C) & 0xF);
    }

    /// <summary>9: MOV EXEC con retardo esperaba el retardo antes de la instrucción inyectada; el retardo se ignora.</summary>
    [Fact]
    public void MOV_EXEC_ignora_su_retardo()
    {
        var (chip, host) = Idle();
        // pull block; mov x,osr; mov exec,x [31]; jmp 3 — con X = «set pins,1».
        var pio = Pio(chip, SetGp2, 0, 1u << 16);
        Load(pio, 0x80A0, 0xA027, 0xBF81, 0x0003);
        W(pio, Sm0 + 0x10, 0xE081);
        W(pio, 0x10, 0xE001);
        ulong start = chip.NowNs;
        W(pio, 0x00, 1);
        chip.RunUntil(chip.NowPs + 1 * Ms);
        var rise = host.Edges(2).First(e => e.Level);
        // Un ciclo del PIO con el ROSC son unos 154 ns: la instrucción inyectada va en el cuarto, no 31 después.
        Assert.InRange((long)(rise.Ns - start), 0, 10 * 154);
    }

    /// <summary>10: saltarse un bucle de cuenta largo lo recortaba a int.MaxValue ciclos.</summary>
    [Fact]
    public void Un_bucle_PIO_largo_no_se_recorta()
    {
        var (chip, _) = Asleep();
        // mov x,~null; jmp x-- 1 [31]; set pins,1; jmp 3 — 32·2³² ciclos (unas 6 h a 6,5 MHz).
        var pio = Pio(chip, SetGp2, 0, 1u << 16);
        Load(pio, 0xA02B, 0x1F41, 0xE001, 0x0003);
        W(pio, Sm0 + 0x10, 0xE081);
        W(pio, 0x00, 1);
        chip.RunUntil(chip.NowPs + 400_000 * Ms);
        Assert.False(chip.Gpio.Level(2));
    }

    /// <summary>11: INTF quedaba bajo INTE: INTS = (INTR &amp; INTE) | INTF («after masking &amp; forcing»).</summary>
    [Fact]
    public void INTF_fuerza_la_interrupcion_aunque_INTE_este_a_cero()
    {
        var (chip, _) = Idle();
        W(chip.Timer, 0x3C, 1);
        Assert.Equal(1u, chip.Timer.Read(0x40));
        Assert.Equal(1u, chip.Core0.IrqLevels & 1);
        W(chip.Dma, 0x408, 1);
        Assert.Equal(1u, chip.Dma.Read(0x40C));
    }

    /// <summary>12: el retorno de excepción no ponía el evento de WFE: un WFE justo después dormía.</summary>
    [Fact]
    public void El_retorno_de_excepcion_pone_el_evento_de_WFE()
    {
        // svc #0; wfe; movs r5,#1; b . — SVC: bx lr
        var (chip, _) = Rp2040CpuTests.Program([0xDF00, 0xBF20, 0x2501, 0xE7FE, 0x4770], (CortexM0.ExcSvc, 4));
        chip.RunUntil(10 * Us);
        Assert.Equal(1u, chip.Core0[5]);
    }

    /// <summary>13: sin privilegio, CPSID ponía PRIMASK y MRS leía MSP; CPS no hace nada y MRS da 0 (B4.2).</summary>
    [Fact]
    public void Sin_privilegio_CPS_no_hace_nada_y_MRS_MSP_da_cero()
    {
        // movs r0,#1; msr CONTROL,r0; isb; cpsid i; mrs r1,MSP; mrs r2,PRIMASK; b .
        var (chip, _) = Rp2040CpuTests.Program([0x2001, 0xF380, 0x8814, 0xF3BF, 0x8F6F, 0xB672, 0xF3EF, 0x8108, 0xF3EF, 0x8210, 0xE7FE]);
        chip.Core0[1] = 0x1234;
        chip.RunUntil(10 * Us);
        Assert.False(chip.Core0.Primask);
        Assert.Equal(0u, chip.Core0[1]);
        Assert.Equal(0u, chip.Core0[2]);
    }

    /// <summary>14: volver de una excepción con EPSR.T = 0 en el marco seguía ejecutando; da HardFault.</summary>
    [Fact]
    public void Volver_con_T_a_cero_da_HardFault()
    {
        // svc #0; movs r5,#1; b . — SVC: ldr r0,[sp,#28]; movs r1,#1; lsls r1,#24; bics r0,r1; str r0,[sp,#28]; bx lr — HardFault: movs r6,#0x77; b .
        var (chip, _) = Rp2040CpuTests.Program([0xDF00, 0x2501, 0xE7FE, 0x9807, 0x2101, 0x0609, 0x4388, 0x9007, 0x4770, 0x2677, 0xE7FE],
            (CortexM0.ExcSvc, 3), (CortexM0.ExcHardFault, 9));
        chip.RunUntil(10 * Us);
        Assert.Equal(0x77u, chip.Core0[6]);
        Assert.NotEqual(1u, chip.Core0[5]);
    }

    /// <summary>15: gdb leía byte a byte los periféricos con desplazamientos sin alinear y perdía los tres bytes altos.</summary>
    [Fact]
    public void Gdb_lee_los_cuatro_bytes_de_un_registro_del_APB()
    {
        var (chip, _) = Idle();
        Assert.Equal(new byte[] { 0x27, 0x29, 0x00, 0x20 }, Enumerable.Range(0, 4).Select(i => chip.DebugRead8(0x40000000 + (uint)i)));
    }

    /// <summary>16: en fase correcta el contador del PWM llegaba a TOP + 1; va 0…TOP y vuelve (§4.5.2.1).</summary>
    [Fact]
    public void El_PWM_en_fase_correcta_no_pasa_de_TOP()
    {
        var (chip, _) = Idle();
        var pwm = chip.Pwm;
        W(pwm, 0x10, 3);
        W(pwm, 0x04, 1u << 4);
        W(pwm, 0x00, 1 | 2);
        ulong half = 1_000_000_000_000 / chip.Clocks.SysHz / 2;
        var seen = new List<uint>();
        for (int i = 0; i < 40; i++)
        {
            chip.RunUntil(chip.NowPs + half);
            seen.Add(pwm.Read(0x08));
        }
        Assert.All(seen, v => Assert.InRange(v, 0u, 3u));
        Assert.Contains(3u, seen);
        Assert.Contains(0u, seen);
    }
}
