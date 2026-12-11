// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Net.Sockets;
using System.Text;
using Unicomp.Core.Avr;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;

namespace Unicomp.Core.Tests.Avr;

/// <summary>Los hallazgos de la revisión de lectura de F9 (22-nov), cada uno con la prueba que fallaba antes del arreglo.</summary>
public sealed class AvrRevisionTests
{
    private const ulong Ms = 16_000;

    private static string HexFile(string text)
    {
        string file = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"rev-{Guid.NewGuid():N}.hex");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    private sealed class NoCalls : IMcuCallHandler
    {
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b) => (1, 0);
    }

    /// <summary>1 (alta): la corrida 1 daba D6–D11 altos (regla de la flash del ESP32) y D8 a GND se leía 1.</summary>
    [AvrFact]
    public void D8_a_masa_se_lee_bajo_desde_el_arranque()
    {
        const string sketch = "void setup(){ Serial.begin(115200); pinMode(8, INPUT); Serial.println(digitalRead(8)); }\nvoid loop(){}\n";
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        c.Connect(new PinRef("U1", "D8"), new PinRef("U1", "GND"));
        var host = new AvrHost().With("U1", AvrBench.Hex("LeeD8", sketch));
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        live.Advance(0.05);
        Assert.Equal("0", live.Serial("U1").Trim());
    }

    private static (AvrMcu Mcu, TcpClient Client, NetworkStream S) Debugged(string hex)
    {
        var mcu = new AvrMcu("U1", new AvrMcuOptions(HexFile(hex)) { Debug = true });
        var client = new TcpClient("127.0.0.1", mcu.GdbPort) { ReceiveTimeout = 10_000 };
        return (mcu, client, client.GetStream());
    }

    private static string Ask(NetworkStream s, string body)
    {
        int sum = 0;
        foreach (char ch in body) sum += ch;
        s.Write(Encoding.ASCII.GetBytes($"${body}#{sum & 0xFF:x2}"));
        Assert.Equal('+', (char)s.ReadByte());
        int b;
        while ((b = s.ReadByte()) != '$') Assert.True(b >= 0);
        var text = new StringBuilder();
        while ((b = s.ReadByte()) != '#') text.Append((char)b);
        s.ReadByte();
        s.ReadByte();
        s.WriteByte((byte)'+');
        return text.ToString();
    }

    /// <summary>2 (media): un paquete mal formado lanzaba en el hilo del gdbstub y cerraba la app.</summary>
    [AvrFact]
    public void Un_paquete_mal_formado_da_error_y_el_gdbstub_sigue()
    {
        var (mcu, client, s) = Debugged(AvrBench.Hex("Blink", AvrSketchTests.Blink));
        using (mcu)
        using (client)
        {
            Assert.Equal("E01", Ask(s, "m"));
            Assert.Equal("E01", Ask(s, "P22"));
            Assert.Equal("E01", Ask(s, "m0,"));
            Assert.Equal("S05", Ask(s, "?"));
        }
    }

    /// <summary>3 (media): si gdb mandaba «c» antes de que el coordinador mirase Halted, el micro quedaba fuera por «datos inválidos».</summary>
    [AvrFact]
    public void Parado_sigue_parado_hasta_la_siguiente_corrida_aunque_gdb_ya_haya_seguido()
    {
        var (mcu, client, s) = Debugged(AvrBench.Hex("Blink", AvrSketchTests.Blink));
        using (mcu)
        using (client)
        {
            Assert.Equal("S05", Ask(s, "?"));
            Assert.Equal("OK", Ask(s, "Z0,40,2"));
            s.Write(Encoding.ASCII.GetBytes("$c#63"));
            Assert.Equal('+', (char)s.ReadByte());
            var start = System.Diagnostics.Stopwatch.StartNew();
            while (mcu.Halted && start.ElapsedMilliseconds < 5000) Thread.Sleep(5);
            mcu.Release(10_000_000, CosimLayout.WorldBits.None);
            Assert.Null(mcu.Await(new NoCalls()));
            // La parada del punto de parada (la anuncia con S05).
            Assert.Equal("$S05#b8", Encoding.ASCII.GetString([.. Enumerable.Range(0, 7).Select(_ => (byte)s.ReadByte())]));
            s.WriteByte((byte)'+');
            s.Write(Encoding.ASCII.GetBytes("$z0,40,2#" + Sum("z0,40,2")));
            s.Write(Encoding.ASCII.GetBytes("$c#63"));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            // El gdbstub ya siguió por su lado; el micro sigue «parado» para el coordinador hasta su próxima Await.
            while (clock.ElapsedMilliseconds < 500) Thread.Sleep(10);
            Assert.True(mcu.Halted);
            Assert.NotNull(mcu.Await(new NoCalls()));
            Assert.False(mcu.Halted);
        }

        static string Sum(string body)
        {
            int sum = 0;
            foreach (char ch in body) sum += ch;
            return $"{sum & 0xFF:x2}";
        }
    }

    /// <summary>4 (media): con el depurador, RESET bajo no paraba la CPU.</summary>
    [AvrFact]
    public void Con_el_depurador_RESET_bajo_para_la_CPU()
    {
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexFile(AvrBench.Hex("Blink", AvrSketchTests.Blink))) { Debug = true });
        mcu.PostEnLevel(0, false);
        mcu.Release(2_000_000, CosimLayout.WorldBits.None);
        Assert.NotNull(mcu.Await(new NoCalls()));
        Assert.Equal(0ul, mcu.Chip.Core.Instructions);
    }

    /// <summary>6 (media): gdb leía y escribía la E/S en Data, donde los periféricos no guardan su estado.</summary>
    [AvrFact]
    public void Gdb_lee_y_escribe_la_E_S_por_sus_registros()
    {
        var (mcu, client, s) = Debugged(AvrBench.Hex("Blink", AvrSketchTests.Blink));
        using (mcu)
        using (client)
        {
            // Al conectar el micro para: «?» y «c» lo sueltan, como hace gdb.
            Assert.Equal("S05", Ask(s, "?"));
            s.Write(Encoding.ASCII.GetBytes("$c#63"));
            Assert.Equal('+', (char)s.ReadByte());
            var wait = System.Diagnostics.Stopwatch.StartNew();
            while (mcu.Halted && wait.ElapsedMilliseconds < 5000) Thread.Sleep(5);
            mcu.Release(1_000_000, CosimLayout.WorldBits.None);
            Assert.NotNull(mcu.Await(new NoCalls()));
            // DDRB (0x24) con D13 (PB5) en salida.
            Assert.Equal("20", Ask(s, "m800024,1"));
            Assert.Equal("OK", Ask(s, "M800025,1:00"));
            Assert.False(mcu.Chip.Ports.PortBit(13));
            Assert.Equal("OK", Ask(s, "M800025,1:20"));
            Assert.True(mcu.Chip.Ports.Emitted(13)!.Value.Level);
        }
    }

    private static AvrChip Bare(params ushort[] words)
    {
        var chip = AvrChip.Atmega328P(new TraceHost());
        var bytes = new byte[Math.Max(words.Length, 64) * 2];
        for (int i = 0; i < words.Length; i++) (bytes[2 * i], bytes[2 * i + 1]) = ((byte)words[i], (byte)(words[i] >> 8));
        chip.Core.LoadProgram(bytes);
        return chip;
    }

    /// <summary>5 (media-baja): apagar TXEN con un byte en el búfer dejaba UDRE a 0 para siempre.</summary>
    [Fact]
    public void Apagar_el_transmisor_con_un_byte_pendiente_deja_UDRE_a_1()
    {
        var chip = Bare();
        var c = chip.Core;
        c.WriteIo(0xC1, 0x08);
        c.WriteIo(0xC6, (byte)'a');
        c.WriteIo(0xC6, (byte)'b');
        Assert.Equal(0, c.ReadIo(0xC0) & 0x20);
        c.WriteIo(0xC1, 0);
        c.WriteIo(0xC1, 0x08);
        Assert.Equal(0x20, c.ReadIo(0xC0) & 0x20);
    }

    /// <summary>9 (baja): empezar una trama borraba TXC; solo lo borran su vector o escribir un 1 (§20.11.2).</summary>
    [Fact]
    public void Empezar_otra_trama_no_borra_TXC()
    {
        var chip = Bare();
        var c = chip.Core;
        c.WriteIo(0xC1, 0x08);
        c.WriteIo(0xC6, (byte)'a');
        chip.Run(Ms);
        Assert.Equal(0x40, c.ReadIo(0xC0) & 0x40);
        c.WriteIo(0xC6, (byte)'b');
        Assert.Equal(0x40, c.ReadIo(0xC0) & 0x40);
    }

    /// <summary>10 (baja): TCCR1B perdía ICNC1 e ICES1 (bits 7 y 6).</summary>
    [Fact]
    public void TCCR1B_guarda_ICNC1_e_ICES1()
    {
        var c = Bare().Core;
        c.WriteIo(0x81, 0xC1);
        Assert.Equal(0xC1, c.ReadIo(0x81));
    }

    /// <summary>11 (baja): un registro de dirección corto lanzaba IndexOutOfRange (y el constructor de AvrMcu no lo esperaba).</summary>
    [Fact]
    public void Un_HEX_con_un_registro_de_direccion_corto_es_un_error_de_formato()
    {
        Assert.Throws<FormatException>(() => IntelHex.Parse(":00000002FE\n"));
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(HexFile(":00000002FE\n")));
        Assert.Equal(McuFaultKind.StartFailed, mcu.Fault!.Kind);
    }

    /// <summary>12 (baja): un RET a 0x4010 iba a 0 en lugar de dar la vuelta a 0x0010 como el PC de 14 bits.</summary>
    [Fact]
    public void Un_salto_fuera_de_la_flash_da_la_vuelta_como_el_PC_del_chip()
    {
        var chip = Bare(0x9508);
        var c = chip.Core;
        (c.Data[0x8FE], c.Data[0x8FF], c.Sp) = (0x40, 0x10, 0x8FD);
        c.Step();
        c.Step();
        Assert.Equal(0x11, c.Pc);
        Assert.Equal(0, c.IllegalCount);
    }

    /// <summary>8 (baja): en Power-down el desborde del Timer0 despertaba al micro (tabla 9-1: solo INT, PCINT, TWI y WDT).</summary>
    [Fact]
    public void En_Power_down_el_Timer0_no_despierta()
    {
        // 0: SEI; 1: SLEEP; 2: RJMP −1; vector 16 (palabra 32): RETI.
        var words = new ushort[33];
        (words[0], words[1], words[2], words[32]) = (0x9478, 0x9588, 0xCFFF, 0x9518);
        var chip = Bare(words);
        var c = chip.Core;
        c.WriteIo(0x45, 3);
        c.WriteIo(0x6E, 1);
        c.WriteIo(0x53, 0x05);
        chip.Run(5 * Ms);
        Assert.True(c.Sleeping);
        Assert.Equal(2, c.Pc);
        Assert.Equal(0x8FF, c.Sp);
    }
}
