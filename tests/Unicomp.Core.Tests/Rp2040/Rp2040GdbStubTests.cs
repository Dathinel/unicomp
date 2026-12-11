// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Unicomp.Core.Cosim;
using Unicomp.Core.Rp2040;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>
/// El gdbstub del RP2040 con un cliente del protocolo remoto escrito aquí: la descripción del perfil M por qXfer, parar al conectar,
/// leer la tabla de vectores de la flash, un punto de parada en el manejador de reinicio, los registros (PC y xpsr), un paso y seguir.
/// </summary>
public sealed class Rp2040GdbStubTests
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

    private static uint Word(string hex) => BinaryPrimitives.ReadUInt32LittleEndian(Convert.FromHexString(hex));

    private static void Continue(Rsp gdb, Rp2040Mcu mcu, string what = "c")
    {
        gdb.Send(what);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (mcu.Halted && clock.ElapsedMilliseconds < 5000) Thread.Sleep(1);
    }

    [ArduinoPicoFact]
    public void Para_en_el_reinicio_lee_registros_da_un_paso_y_sigue()
    {
        using var mcu = new Rp2040Mcu("U1", new Rp2040McuOptions(Rp2040Bench.Uf2("Blink", Rp2040SketchTests.Blink)) { Debug = true });
        Assert.True(mcu.SupportsDebug);
        using var client = new TcpClient("127.0.0.1", mcu.GdbPort);
        client.ReceiveTimeout = 10_000;
        var gdb = new Rsp(client);
        Assert.Contains("qXfer:features:read+", gdb.Ask("qSupported:multiprocess+"));
        string xml = gdb.Ask("qXfer:features:read:target.xml:0,fff");
        Assert.StartsWith("l", xml, StringComparison.Ordinal);
        Assert.Contains("org.gnu.gdb.arm.m-profile", xml);
        Assert.Equal("S05", gdb.Ask("?"));
        // La tabla de vectores del programa va tras el boot2, en 0x10000100: SP inicial y manejador de reinicio.
        uint reset = Word(gdb.Ask("m10000104,4")) & ~1u;
        Assert.InRange(reset, 0x10000100u, 0x10200000u);
        Assert.Equal("OK", gdb.Ask($"Z0,{reset:x},2"));
        Continue(gdb, mcu);
        mcu.Release(50_000_000, CosimLayout.WorldBits.None);
        Assert.Null(mcu.Await(new NoCalls()));
        Assert.True(mcu.Halted);
        Assert.Equal("S05", gdb.Reply());
        string regs = gdb.Ask("g");
        Assert.Equal(17 * 8, regs.Length);
        Assert.Equal(reset, Word(regs.Substring(15 * 8, 8)));
        Assert.Equal(reset, Word(gdb.Ask("pf")));
        // xpsr con el bit Thumb (24) y modo hilo.
        Assert.Equal(1u << 24, Word(gdb.Ask("p19")) & 0x010001FF);
        Assert.Equal("OK", gdb.Ask($"z0,{reset:x},2"));
        Continue(gdb, mcu, "s");
        mcu.Release(60_000_000, CosimLayout.WorldBits.None);
        mcu.Await(new NoCalls());
        Assert.Equal("S05", gdb.Reply());
        uint after = Word(gdb.Ask("pf"));
        Assert.NotEqual(reset, after);
        Assert.InRange(after, 0x10000100u, 0x10200000u);
        Continue(gdb, mcu);
        mcu.Release(100_000_000, CosimLayout.WorldBits.None);
        Assert.NotNull(mcu.Await(new NoCalls()));
        Assert.False(mcu.Halted);
        Assert.True(mcu.Chip.Instructions > 1000, mcu.Chip.Instructions.ToString(CultureInfo.InvariantCulture));
    }
}
