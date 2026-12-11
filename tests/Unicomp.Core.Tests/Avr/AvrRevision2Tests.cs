// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net.Sockets;
using System.Text;
using Unicomp.Core.Avr;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Segunda revisión de lectura de F9 (Devin, 22-nov): los hallazgos que se confirmaron, cada uno con la prueba que falló antes del arreglo.</summary>
public sealed class AvrRevision2Tests
{
    private const ulong Ms = 16_000;

    private static AvrChip Bare(TraceHost? host, params ushort[] words)
    {
        var chip = AvrChip.Atmega328P(host ?? new TraceHost());
        var bytes = new byte[Math.Max(words.Length, 64) * 2];
        for (int i = 0; i < words.Length; i++) (bytes[2 * i], bytes[2 * i + 1]) = ((byte)words[i], (byte)(words[i] >> 8));
        chip.Core.LoadProgram(bytes);
        return chip;
    }

    /// <summary>M1: con I = 0, una interrupción habilitada y pendiente despierta al micro, que sigue tras SLEEP sin ir al vector (el patrón cli(); sleep).</summary>
    [Fact]
    public void Con_I_a_0_una_interrupcion_pendiente_despierta_sin_ir_al_vector()
    {
        // 0: SLEEP; 1: LDI r16,0x55; 2: RJMP −1.
        var chip = Bare(null, 0x9588, 0xE505, 0xCFFF);
        var c = chip.Core;
        c.WriteIo(0x53, 0x01);            // SMCR: Idle con SE
        c.WriteIo(0x68, 0x01);            // PCICR: PCIE0
        c.WriteIo(0x6B, 0x01);            // PCMSK0: PCINT0 (D8)
        chip.Ports.Input(Ms, 8, true);    // un cambio de D8 a 1 ms
        chip.Run(3 * Ms);
        Assert.False(c.Sleeping);
        Assert.Equal(0x55, c.Data[16]);
        Assert.InRange(c.Pc, 1, 2);
    }

    /// <summary>B1: en ADC Noise Reduction (SM = 1) el Timer0 no despierta (tabla 10-1).</summary>
    [Fact]
    public void En_reduccion_de_ruido_del_ADC_el_Timer0_no_despierta()
    {
        var words = new ushort[33];
        (words[0], words[1], words[2], words[32]) = (0x9478, 0x9588, 0xCFFF, 0x9518);
        var chip = Bare(null, words);
        var c = chip.Core;
        c.WriteIo(0x45, 3);
        c.WriteIo(0x6E, 1);
        c.WriteIo(0x53, 0x03);
        chip.Run(5 * Ms);
        Assert.True(c.Sleeping);
    }

    /// <summary>B3: tras un segundo SEI (con I ya a 1) también va una instrucción antes de la interrupción.</summary>
    [Fact]
    public void Tras_un_segundo_SEI_tambien_va_una_instruccion()
    {
        // 0: SEI; 1: SEI; 2: LDI r16,1; 3..: NOP. Vector 1 (palabra 2) no se usa: la interrupción va al vector 5.
        var words = new ushort[16];
        (words[0], words[1], words[2]) = (0x9478, 0x9478, 0xE001);
        var chip = Bare(null, words);
        var c = chip.Core;
        c.Step();
        c.OnAcknowledge(5, _ => c.SetIrq(5, false));
        c.SetIrq(5, true);
        c.Step();                         // el segundo SEI
        Assert.Equal(2, c.Pc);
        c.Step();                         // LDI se ejecuta y luego entra
        Assert.Equal(1, c.Data[16]);
        Assert.Equal(10, c.Pc);
    }

    /// <summary>B4: el paso a paso dormido respeta el modo de reposo (en Power-down el Timer0 no despierta).</summary>
    [Fact]
    public void Paso_a_paso_dormido_respeta_el_modo()
    {
        var words = new ushort[33];
        (words[0], words[1], words[2], words[32]) = (0x9478, 0x9588, 0xCFFF, 0x9518);
        var chip = Bare(null, words);
        var c = chip.Core;
        c.WriteIo(0x45, 1);               // Timer0 sin preescalar: desborda cada 256 ciclos
        c.WriteIo(0x6E, 1);
        c.WriteIo(0x53, 0x05);
        c.Step();
        c.Step();
        for (int i = 0; i < 2000; i++) c.Step();
        Assert.True(c.Sleeping);
    }

    /// <summary>B6: un punto de parada por flanco salta también en una entrada (un botón), no solo en salidas.</summary>
    [AvrFact]
    public void El_punto_de_parada_por_flanco_salta_en_una_entrada()
    {
        string hex = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"rev2-{Guid.NewGuid():N}.hex");
        Directory.CreateDirectory(Path.GetDirectoryName(hex)!);
        File.WriteAllText(hex, AvrBench.Hex("Blink", AvrSketchTests.Blink));
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(hex) { Debug = true });
        mcu.PostPinBreaks(0, 1ul << 2, 0);            // bajada en D2
        mcu.PostPinLevel(0, 2, true);
        mcu.PostPinLevel(500_000, 2, false);
        mcu.Release(2_000_000, CosimLayout.WorldBits.None);
        Assert.Null(mcu.Await(new NoCalls()));
        Assert.True(mcu.Halted);
        Assert.InRange(mcu.HaltedNs, 500_000ul, 510_000ul);
    }

    private sealed class NoCalls : IMcuCallHandler
    {
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b) => (1, 0);
    }

    /// <summary>B5: un paquete con la suma mal se rechaza con «-» y no se ejecuta.</summary>
    [AvrFact]
    public void Un_paquete_con_la_suma_mal_se_rechaza()
    {
        string hex = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"rev2-{Guid.NewGuid():N}.hex");
        Directory.CreateDirectory(Path.GetDirectoryName(hex)!);
        File.WriteAllText(hex, AvrBench.Hex("Blink", AvrSketchTests.Blink));
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(hex) { Debug = true });
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 5_000 };
        var s = client.GetStream();
        s.Write(Encoding.ASCII.GetBytes("$?#00"));
        Assert.Equal('-', (char)s.ReadByte());
    }

    /// <summary>B8: escribir TCNT por encima de TOP en fase correcta no deja la cuenta negativa.</summary>
    [Fact]
    public void Escribir_TCNT_por_encima_de_TOP_en_fase_correcta_no_da_cuentas_negativas()
    {
        var chip = Bare(null);
        var c = chip.Core;
        c.WriteIo(0x47, 50);              // OCR0A = 50 (TOP en el modo 5)
        c.WriteIo(0x44, 0x01);            // WGM00
        c.WriteIo(0x45, 0x09);            // WGM02 + sin preescalar
        chip.Run(70);                     // pasado TOP (50): ahora baja
        c.WriteIo(0x46, 200);
        for (int i = 0; i < 300; i++)
        {
            chip.Run(c.Cycle + 1);
            Assert.InRange(c.ReadIo(0x46), 0, 200);
            Assert.InRange(chip.Timer0.Count, 0, 255);
        }
    }

    /// <summary>Pendiente 7: en fase correcta con TOP = OCRnA, al cargar en TOP un TOP mayor el contador da la vuelta y baja.</summary>
    [Fact]
    public void Al_cargar_un_TOP_mayor_en_TOP_el_contador_baja()
    {
        var chip = Bare(null);
        var c = chip.Core;
        c.WriteIo(0x47, 100);
        c.WriteIo(0x44, 0x01);
        c.WriteIo(0x45, 0x09);
        chip.Run(250);                    // ya con TOP = 100 cargado
        c.WriteIo(0x47, 200);             // se carga en el próximo TOP
        // TOP (100) llega en el ciclo 300: ahí se carga el 200 y el contador baja; antes del ciclo 340 no puede pasar de 100.
        int max = 0;
        while (c.Cycle < 340)
        {
            chip.Run(c.Cycle + 1);
            max = Math.Max(max, chip.Timer0.Count);
        }
        Assert.Equal(100, max);
        Assert.InRange(chip.Timer0.Count, 55, 65);
    }

    /// <summary>B10: la USART en modo síncrono o SPI maestro (UMSEL) avisa de que no está emulado.</summary>
    [Fact]
    public void La_USART_sincrona_avisa()
    {
        var host = new TraceHost();
        var c = Bare(host).Core;
        c.WriteIo(0xC2, 0x46);
        Assert.Contains(host.Notices, n => n.Contains("UMSEL", StringComparison.Ordinal));
    }

    /// <summary>B11: la pila en la zona de E/S escribe los registros (SP = 0x25 y PUSH escribe PORTB).</summary>
    [Fact]
    public void La_pila_en_la_E_S_escribe_sus_registros()
    {
        // LDI r16,0x20; PUSH r16.
        var chip = Bare(null, 0xE200, 0x930F);
        var c = chip.Core;
        c.Sp = 0x25;
        c.Step();
        c.Step();
        Assert.True(chip.Ports.PortBit(13));
    }

    /// <summary>B12: los registros reservados leen 0 y PRR avisa de que no para los periféricos.</summary>
    [Fact]
    public void Los_reservados_leen_0_y_PRR_avisa()
    {
        var host = new TraceHost();
        var c = Bare(host).Core;
        c.WriteIo(0x51, 0xAA);
        Assert.Equal(0, c.ReadIo(0x51));
        c.WriteIo(0x64, 0x20);
        Assert.Contains(host.Notices, n => n.Contains("PRR", StringComparison.Ordinal));
    }
}
