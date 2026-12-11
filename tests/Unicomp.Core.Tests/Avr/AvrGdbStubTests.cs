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

/// <summary>
/// El gdbstub del AVR con un cliente del protocolo remoto de gdb escrito aquí (avr-gdb no está en el equipo): punto de parada en el
/// vector del desborde del Timer0, registros y memoria con el mapa de avr-gdb, seguir y parar otra vez un desborde después.
/// </summary>
public sealed class AvrGdbStubTests
{
    private sealed class Rsp(TcpClient client)
    {
        private readonly NetworkStream _s = client.GetStream();

        public string Ask(string body)
        {
            Send(body);
            return Reply();
        }

        public void Send(string body)
        {
            int sum = 0;
            foreach (char c in body) sum += c;
            _s.Write(Encoding.ASCII.GetBytes($"${body}#{sum & 0xFF:x2}"));
            Assert.Equal('+', (char)_s.ReadByte());
        }

        public string Reply()
        {
            int b;
            while ((b = _s.ReadByte()) != '$') Assert.True(b >= 0, "gdbstub cerró");
            var text = new StringBuilder();
            while ((b = _s.ReadByte()) != '#') text.Append((char)b);
            _s.ReadByte();
            _s.ReadByte();
            _s.WriteByte((byte)'+');
            return text.ToString();
        }
    }

    private sealed class NoCalls : IMcuCallHandler
    {
        public (uint Status, uint Value) OnCall(ulong t, uint kind, uint a, uint b) => (1, 0);
    }

    /// <summary>«c» y espera a que el gdbstub lo haya atendido (contesta «+» antes de atenderlo).</summary>
    private static void Continue(Rsp gdb, AvrMcu mcu)
    {
        gdb.Send("c");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (mcu.Halted && clock.ElapsedMilliseconds < 5000) Thread.Sleep(1);
    }

    [AvrFact]
    public void Para_en_el_vector_del_Timer0_lee_registros_y_memoria_y_sigue()
    {
        string hex = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "avr", $"gdb-{Guid.NewGuid():N}.hex");
        File.WriteAllText(hex, AvrBench.Hex("Blink", AvrSketchTests.Blink));
        using var mcu = new AvrMcu("U1", new AvrMcuOptions(hex) { Debug = true });
        Assert.True(mcu.SupportsDebug);
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort);
        client.ReceiveTimeout = 10_000;
        var gdb = new Rsp(client);
        Assert.StartsWith("PacketSize", gdb.Ask("qSupported:multiprocess+"), StringComparison.Ordinal);
        // Al conectar el micro queda parado (como QEMU con -S); nadie corre la CPU aquí, así que «?» lo da por parado.
        Assert.Equal("S05", gdb.Ask("?"));
        // TIMER0_OVF es el vector 16: palabra 32, byte 0x40 para gdb.
        Assert.Equal("OK", gdb.Ask("Z0,40,2"));
        Continue(gdb, mcu);
        mcu.Release(10_000_000, CosimLayout.WorldBits.None);
        Assert.Null(mcu.Await(new NoCalls()));
        Assert.True(mcu.Halted);
        Assert.Equal("S05", gdb.Reply());
        ulong first = mcu.HaltedNs;
        string regs = gdb.Ask("g");
        Assert.Equal(39 * 2, regs.Length);
        // PC (los 4 últimos bytes, en bytes) en el vector; SP en la SRAM.
        Assert.Equal("40000000", regs[^8..]);
        int sp = Convert.ToInt32(regs.Substring(66, 2), 16) | Convert.ToInt32(regs.Substring(68, 2), 16) << 8;
        Assert.InRange(sp, 0x100, 0x8FF);
        // timer0_overflow_count (la primera variable de .bss tras _edata) se lee por la SRAM de avr-gdb (0x800000 + dirección).
        Assert.Equal(8, gdb.Ask("m800100,4").Length);
        Assert.Equal("ff", gdb.Ask("m810000,1"));
        Continue(gdb, mcu);
        Assert.Null(mcu.Await(new NoCalls()));
        Assert.Equal("S05", gdb.Reply());
        // Un desborde del Timer0 después: 256 · 64 ciclos = 1024 µs, más lo que tarde en entrar (la instrucción en curso o el cli() de
        // micros(), que deja la interrupción esperando unos 20 ciclos).
        Assert.InRange((long)(mcu.HaltedNs - first), 1_023_000, 1_026_000);
        Assert.Equal("OK", gdb.Ask("z0,40,2"));
        Continue(gdb, mcu);
        var end = mcu.Await(new NoCalls());
        Assert.NotNull(end);
        Assert.Equal(10_000_000ul, end.Value.ReachedNs);
    }
}
