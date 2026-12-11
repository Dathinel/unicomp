// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El gdbstub del RP2040 emulado: el protocolo remoto de gdb por TCP en 127.0.0.1 para <c>arm-none-eabi-gdb</c>, con la descripción
/// del perfil M (r0–r12, sp, lr, pc y xpsr como el registro 25) por qXfer:features. Se depura el núcleo 0; el 1 para y sigue con él.
/// Atiende ?, g/G, p/P, m/M, c, s, Z0/Z1 y z0/z1 (en los dos núcleos), Ctrl+C, D y k. Como el del AVR, para el micro al conectar y la
/// simulación espera congelada hasta «c» o «s».
/// </summary>
public sealed class Rp2040GdbStub : IDisposable
{
    private const string TargetXml = """
        <?xml version="1.0"?>
        <!DOCTYPE target SYSTEM "gdb-target.dtd">
        <target version="1.0"><architecture>arm</architecture><feature name="org.gnu.gdb.arm.m-profile">
        <reg name="r0" bitsize="32"/><reg name="r1" bitsize="32"/><reg name="r2" bitsize="32"/><reg name="r3" bitsize="32"/>
        <reg name="r4" bitsize="32"/><reg name="r5" bitsize="32"/><reg name="r6" bitsize="32"/><reg name="r7" bitsize="32"/>
        <reg name="r8" bitsize="32"/><reg name="r9" bitsize="32"/><reg name="r10" bitsize="32"/><reg name="r11" bitsize="32"/>
        <reg name="r12" bitsize="32"/><reg name="sp" bitsize="32" type="data_ptr"/><reg name="lr" bitsize="32"/>
        <reg name="pc" bitsize="32" type="code_ptr"/><reg name="xpsr" bitsize="32" regnum="25"/></feature></target>
        """;

    private readonly Rp2040Chip _chip;
    private readonly TcpListener _listener;
    private readonly Thread _thread;
    private readonly object _gate;
    private readonly HashSet<uint> _breaks = [];
    private NetworkStream? _stream;
    private volatile bool _halted, _step, _closed, _resume, _attaching;
    private UInt128 _fall, _rise;

    public Rp2040GdbStub(Rp2040Chip chip, string reference)
    {
        _chip = chip;
        _gate = chip.Sync;
        foreach (var c in chip.Cores) c.DebuggerAttached = true;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _thread = new Thread(Serve) { IsBackground = true, Name = $"gdbstub {reference}" };
        _thread.Start();
    }

    public int Port { get; }

    public bool Halted => _halted;

    private CortexM0 Core => _chip.Core0;

    /// <summary>Corre el chip hasta <paramref name="untilPs"/>; false si paró (y ya avisó a gdb).</summary>
    public bool Run(ulong untilPs)
    {
        if (_halted) return false;
        lock (_gate)
        {
            if (_resume)
            {
                _resume = false;
                foreach (var c in _chip.Cores) c.ResumeFromBreak();
            }
            if (_step)
            {
                _step = false;
                Core.StepOne();
                return Stop();
            }
            if (!_chip.RunUntil(untilPs))
            {
                foreach (var c in _chip.Cores) c.StopRequested = false;
                if (_attaching)
                {
                    _attaching = false;
                    _halted = true;
                    return false;
                }
                return Stop();
            }
        }
        return true;
    }

    private bool Stop()
    {
        _halted = true;
        Send("S05");
        return false;
    }

    public void Break()
    {
        _chip.StopRequested = true;
        foreach (var c in _chip.Cores) c.StopRequested = true;
    }

    public void PinBreaks(UInt128 fall, UInt128 rise) => (_fall, _rise) = (fall, rise);

    public void LevelChanged(int gpio, bool level)
    {
        if (gpio < 128 && (((level ? _rise : _fall) >> gpio) & UInt128.One) != 0) Break();
    }

    private void Serve()
    {
        while (!_closed)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            using (client)
            {
                client.NoDelay = true;
                _stream = client.GetStream();
                if (!_halted)
                {
                    _attaching = true;
                    Break();
                }
                try
                {
                    Session(_stream);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException)
                {
                }
                _stream = null;
                lock (_gate)
                {
                    _breaks.Clear();
                    foreach (var c in _chip.Cores) c.ClearBreakpoints();
                }
                _halted = false;
            }
        }
    }

    private void Session(NetworkStream s)
    {
        var packet = new StringBuilder();
        while (!_closed)
        {
            int b = s.ReadByte();
            if (b < 0) return;
            if (b == 0x03)
            {
                if (!_halted) Break();
                continue;
            }
            if (b != '$') continue;
            packet.Clear();
            while ((b = s.ReadByte()) >= 0 && b != '#')
            {
                if (b == 0x03)
                {
                    if (!_halted) Break();
                    continue;
                }
                packet.Append((char)b);
            }
            int hi = s.ReadByte(), lo = s.ReadByte();
            if (b < 0 || hi < 0 || lo < 0) return;
            int sum = 0;
            foreach (char ch in packet.ToString()) sum += ch;
            if (!int.TryParse($"{(char)hi}{(char)lo}", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int given) || given != (sum & 0xFF))
            {
                s.WriteByte((byte)'-');
                continue;
            }
            s.WriteByte((byte)'+');
            string? reply;
            try
            {
                reply = Handle(packet.ToString());
            }
            catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or IndexOutOfRangeException)
            {
                reply = "E01";
            }
            if (reply is not null) Send(reply);
        }
    }

    private void Send(string body)
    {
        var s = _stream;
        if (s is null) return;
        int sum = 0;
        foreach (char c in body) sum += c;
        byte[] data = Encoding.ASCII.GetBytes($"${body}#{sum & 0xFF:x2}");
        lock (s)
        {
            try
            {
                s.Write(data);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
            }
        }
    }

    internal string? Handle(string p)
    {
        if (p.Length == 0) return "";
        switch (p[0])
        {
            case '?':
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!_halted && clock.ElapsedMilliseconds < 3_000) Thread.Sleep(5);
                _halted = true;
                _attaching = false;
                return "S05";
            }
            case 'g':
                lock (_gate) return Hex(Registers());
            case 'G':
                lock (_gate) SetRegisters(Convert.FromHexString(p.AsSpan(1)));
                return "OK";
            case 'p':
            {
                int n = int.Parse(p.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                lock (_gate) return Slot(n) is int i ? Hex(Registers().AsSpan(i * 4, 4)) : "E01";
            }
            case 'P':
            {
                int eq = p.IndexOf('=', StringComparison.Ordinal);
                int n = int.Parse(p.AsSpan(1, eq - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                lock (_gate)
                {
                    if (Slot(n) is not int i) return "E01";
                    var regs = Registers();
                    Convert.FromHexString(p.AsSpan(eq + 1)).AsSpan(0, 4).CopyTo(regs.AsSpan(i * 4));
                    SetRegisters(regs);
                }
                return "OK";
            }
            case 'm':
            {
                var (addr, len) = AddressLength(p.AsSpan(1));
                len = Math.Clamp(len, 0, 4096);
                if (len == 0 || _chip.Faults(addr)) return "E01";
                var buffer = new byte[len];
                int valid = 0;
                lock (_gate)
                    for (; valid < len && !_chip.Faults(addr + (uint)valid); valid++) buffer[valid] = _chip.DebugRead8(addr + (uint)valid);
                return Hex(buffer.AsSpan(0, valid));
            }
            case 'M':
            {
                int colon = p.IndexOf(':', StringComparison.Ordinal);
                var (addr, len) = AddressLength(p.AsSpan(1, colon - 1));
                var data = Convert.FromHexString(p.AsSpan(colon + 1));
                lock (_gate)
                    for (int i = 0; i < Math.Min(len, data.Length); i++) _chip.DebugWrite8(addr + (uint)i, data[i]);
                return "OK";
            }
            case 'c':
                if (p.Length > 1) lock (_gate) Core.Pc = uint.Parse(p.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                Continue(false);
                return null;
            case 's':
                Continue(true);
                return null;
            case 'Z':
            case 'z':
            {
                var parts = p[1..].Split(',');
                if (parts.Length < 2 || parts[0] is not ("0" or "1")) return "";
                uint at = uint.Parse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture) & ~1u;
                lock (_gate)
                {
                    if (p[0] == 'Z') _breaks.Add(at);
                    else _breaks.Remove(at);
                    foreach (var c in _chip.Cores)
                    {
                        c.ClearBreakpoints();
                        foreach (uint b in _breaks) c.SetBreakpoint(b, true);
                    }
                }
                return "OK";
            }
            case 'D':
                lock (_gate)
                {
                    _breaks.Clear();
                    foreach (var c in _chip.Cores) c.ClearBreakpoints();
                }
                Continue(false);
                return "OK";
            case 'k':
                Continue(false);
                return null;
            case 'H':
            case 'T':
                return "OK";
            case 'v':
                return "";
            case 'q':
                if (p.StartsWith("qSupported", StringComparison.Ordinal)) return "PacketSize=1000;qXfer:features:read+";
                if (p == "qAttached") return "1";
                if (p == "qC") return "QC1";
                if (p == "qfThreadInfo") return "m1";
                if (p == "qsThreadInfo") return "l";
                if (p.StartsWith("qSymbol", StringComparison.Ordinal)) return "OK";
                if (p.StartsWith("qXfer:features:read:target.xml:", StringComparison.Ordinal))
                {
                    var (offset, length) = AddressLength(p.AsSpan("qXfer:features:read:target.xml:".Length));
                    string xml = TargetXml;
                    if (offset >= xml.Length) return "l";
                    string part = xml.Substring((int)offset, Math.Min(length, xml.Length - (int)offset));
                    return ((int)offset + part.Length >= xml.Length ? "l" : "m") + part;
                }
                return "";
            default:
                return "";
        }
    }

    private void Continue(bool step)
    {
        _attaching = false;
        _chip.StopRequested = false;
        foreach (var c in _chip.Cores) c.StopRequested = false;
        _step = step;
        _resume = true;
        _halted = false;
    }

    /// <summary>r0–r15 y xpsr (17 palabras); el número de gdb 25 es xpsr.</summary>
    private static int? Slot(int n) => n switch
    {
        < 16 => n,
        25 => 16,
        _ => null,
    };

    private byte[] Registers()
    {
        var r = new byte[17 * 4];
        for (int i = 0; i < 16; i++) BitConverter.TryWriteBytes(r.AsSpan(i * 4), i == 15 ? Core.Pc : Core[i]);
        BitConverter.TryWriteBytes(r.AsSpan(64), Core.Xpsr);
        return r;
    }

    private void SetRegisters(byte[] r)
    {
        if (r.Length < 68) return;
        for (int i = 0; i < 15; i++) Core[i] = BitConverter.ToUInt32(r, i * 4);
        Core.Pc = BitConverter.ToUInt32(r, 60);
        Core.Xpsr = BitConverter.ToUInt32(r, 64);
    }

    private static (uint Address, int Length) AddressLength(ReadOnlySpan<char> s)
    {
        int comma = s.IndexOf(',');
        return (uint.Parse(s[..comma], NumberStyles.HexNumber, CultureInfo.InvariantCulture), int.Parse(s[(comma + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static string Hex(ReadOnlySpan<byte> b) => Convert.ToHexStringLower(b);

    public void Dispose()
    {
        _closed = true;
        _listener.Stop();
        try
        {
            _stream?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        _halted = false;
    }
}
