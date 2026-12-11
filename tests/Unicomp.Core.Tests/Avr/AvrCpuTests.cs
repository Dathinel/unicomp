// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Avr;

namespace Unicomp.Core.Tests.Avr;

/// <summary>La CPU sola, con código escrito a mano: banderas, ciclos de cada instrucción y la entrada de las interrupciones (manual del juego de instrucciones de AVR).</summary>
public sealed class AvrCpuTests
{
    private static AvrCore Core(params ushort[] words)
    {
        var core = new AvrCore(32 * 1024, 0x900, 26, 1024);
        var bytes = new byte[words.Length * 2];
        for (int i = 0; i < words.Length; i++) (bytes[2 * i], bytes[2 * i + 1]) = ((byte)words[i], (byte)(words[i] >> 8));
        core.LoadProgram(bytes);
        return core;
    }

    private static void Steps(AvrCore core, int n)
    {
        for (int i = 0; i < n; i++) core.Step();
    }

    [Fact]
    public void ADD_y_SUBI_ponen_las_banderas_de_la_hoja()
    {
        // LDI r16,0x7F; LDI r17,1; ADD r16,r17 → 0x80 con H, V y N (S = N ⊕ V = 0).
        var c = Core(0xE70F, 0xE011, 0x0F01, 0x5801);
        Steps(c, 3);
        Assert.Equal(0x80, c.Data[16]);
        Assert.Equal(AvrCore.FlagH | AvrCore.FlagV | AvrCore.FlagN, c.Sreg);
        // SUBI r16,0x81 → 0xFF con préstamo: H, S, N y C.
        Steps(c, 1);
        Assert.Equal(0xFF, c.Data[16]);
        Assert.Equal(AvrCore.FlagH | AvrCore.FlagS | AvrCore.FlagN | AvrCore.FlagC, c.Sreg);
        Assert.Equal(4ul, c.Cycle);
    }

    [Fact]
    public void RCALL_RET_y_RJMP_cuestan_3_4_y_2_ciclos_y_la_pila_guarda_el_retorno_alto_primero()
    {
        // 0: RCALL +1 → 2; 1: RJMP −1; 2: RET.
        var c = Core(0xD001, 0xCFFF, 0x9508);
        c.Step();
        Assert.Equal((2, 3ul), (c.Pc, c.Cycle));
        // La dirección de vuelta (1) queda en la pila con el byte alto en la dirección más baja, como la lee gdb.
        Assert.Equal((0x00, 0x01), (c.Data[0x8FE], c.Data[0x8FF]));
        c.Step();
        Assert.Equal((1, 7ul), (c.Pc, c.Cycle));
        c.Step();
        Assert.Equal((1, 9ul), (c.Pc, c.Cycle));
    }

    [Fact]
    public void Un_salto_condicional_salta_entera_una_instruccion_de_dos_palabras()
    {
        // CPSE r0,r0 (iguales) salta JMP 0 (dos palabras): 1 + 2 ciclos y PC en 3.
        var c = Core(0x1000, 0x940C, 0x0000, 0x0000);
        c.Step();
        Assert.Equal((3, 3ul), (c.Pc, c.Cycle));
    }

    [Fact]
    public void ST_con_postincremento_y_LD_con_predecremento_usan_X_en_dos_ciclos()
    {
        // X = 0x0100; r16 = 0x42; ST X+, r16; LD r17, −X.
        var c = Core(0xE0A0, 0xE0B1, 0xE402, 0x930D, 0x911E);
        Steps(c, 5);
        Assert.Equal(0x42, c.Data[0x100]);
        Assert.Equal(0x42, c.Data[17]);
        Assert.Equal((0x00, 0x01), (c.Data[26], c.Data[27]));
        Assert.Equal(3ul + 2 + 2, c.Cycle);
    }

    [Fact]
    public void MUL_deja_el_producto_en_r1_r0()
    {
        var c = Core(0xEC08, 0xE013, 0x9F01);
        Steps(c, 3);
        Assert.Equal((0x58, 0x02), (c.Data[0], c.Data[1]));
        Assert.Equal(0, c.Sreg & (AvrCore.FlagC | AvrCore.FlagZ));
        Assert.Equal(4ul, c.Cycle);
    }

    [Fact]
    public void Tras_SEI_va_una_instruccion_y_la_interrupcion_entra_en_4_ciclos()
    {
        // 0: RJMP a 0x10; 0x10: SEI; NOP; NOP.
        var words = new ushort[0x14];
        words[0] = 0xC00F;
        words[0x10] = 0x9478;
        var c = Core(words);
        bool acked = false;
        c.OnAcknowledge(1, _ => { acked = true; c.SetIrq(1, false); });
        c.SetIrq(1, true);
        c.Step();
        Assert.Equal(0x10, c.Pc);
        c.Step();
        // Justo tras SEI no entra.
        Assert.Equal((0x11, false), (c.Pc, acked));
        c.Step();
        // Tras el NOP sí: al vector 1 (palabra 2), con I a 0 y la vuelta a 0x12 en la pila.
        Assert.True(acked);
        Assert.Equal(2, c.Pc);
        Assert.Equal(0, c.Sreg & AvrCore.FlagI);
        Assert.Equal(2ul + 1 + 1 + 4, c.Cycle);
        Assert.Equal((0x00, 0x12), (c.Data[0x8FE], c.Data[0x8FF]));
    }

    [Fact]
    public void Un_punto_de_parada_para_antes_de_ejecutar_su_instruccion()
    {
        var c = Core(0, 0, 0, 0xCFFC);
        c.SetBreakpoint(2, true);
        c.Run(1000);
        Assert.True(c.AtBreak);
        Assert.Equal((2, 2ul), (c.Pc, c.Cycle));
    }

    [Fact]
    public void El_HEX_con_la_suma_mal_no_se_carga()
    {
        Assert.Equal([1, 2, 3, 4], IntelHex.Parse(":0400000001020304F2\n:00000001FF\n"));
        Assert.Throws<FormatException>(() => IntelHex.Parse(":0400000001020304F3\n"));
        // Un hueco entre registros queda borrado (0xFF), como la flash.
        Assert.Equal([0xAA, 0xFF, 0xBB], IntelHex.Parse(":01000000AA55\n:01000200BB42\n:00000001FF\n"));
    }

    [Fact]
    public void Los_ns_y_los_ciclos_van_y_vuelven_a_62_5_ns()
    {
        Assert.Equal(62ul, AvrChip.CyclesToNs(1));
        Assert.Equal(125ul, AvrChip.CyclesToNs(2));
        Assert.Equal(1ul, AvrChip.NsToCycles(1));
        Assert.Equal(1ul, AvrChip.NsToCycles(62));
        Assert.Equal(2ul, AvrChip.NsToCycles(63));
        Assert.Equal(16_000_000ul, AvrChip.NsToCycles(1_000_000_000));
        for (ulong c = 0; c < 100; c++) Assert.Equal(c, AvrChip.NsToCycles(AvrChip.CyclesToNs(c)));
    }
}
