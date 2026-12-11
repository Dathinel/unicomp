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

namespace Unicomp.Core.Avr;

/// <summary>
/// El gdbstub del AVR emulado: el protocolo remoto de gdb por TCP en 127.0.0.1, con el mapa de avr-gdb (registros r0–r31, SREG, SP de
/// 2 bytes y PC de 4 en bytes; flash desde 0, SRAM desde 0x800000 y EEPROM desde 0x810000). Atiende ?, g/G, p/P, m/M, c, s, Z0/Z1 y
/// z0/z1, Ctrl+C, D y k, y las consultas que avr-gdb hace al conectar. La CPU corre en el hilo de la simulación (<see cref="Run"/>):
/// al parar (punto de parada, paso, Ctrl+C, flanco de un pin) avisa a gdb y la simulación espera congelada hasta «c» o «s».
/// </summary>
public sealed class AvrGdbStub : IDisposable
{
    public const int SramBase = 0x800000, EepromBase = 0x810000;

    private readonly AvrMcu _mcu;
    private readonly AvrCore _core;
    private readonly TcpListener _listener;
    private readonly Thread _thread;
    private readonly object _gate = new();
    private readonly HashSet<int> _breaks = [];
    private NetworkStream? _stream;
    private volatile bool _halted, _step, _closed, _resume, _attaching;
    private UInt128 _fall, _rise;

    // effects: los registros de E/S que gdb no lee ni escribe por sus periféricos (leerlos o escribirlos hace algo: las UDR, SPDR, SPSR).
    public AvrGdbStub(AvrMcu mcu, AvrCore core, IReadOnlySet<int>? effects = null)
    {
        (_mcu, _core, _effects) = (mcu, core, effects ?? new HashSet<int> { 0xC6, 0x4E, 0x4D });
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _thread = new Thread(Serve) { IsBackground = true, Name = $"gdbstub {mcu.Reference}" };
        _thread.Start();
    }

    public int Port { get; }

    /// <summary>Parado por el depurador: la simulación no corre la CPU hasta que gdb siga.</summary>
    public bool Halted => _halted;

    /// <summary>Corre la CPU hasta <paramref name="until"/>; false si paró (y ya avisó a gdb).</summary>
    public bool Run(ulong until)
    {
        if (_halted) return false;
        lock (_gate)
        {
            if (_resume)
            {
                // Seguir desde un punto de parada: la instrucción de ese PC se ejecuta antes de volver a mirarlos.
                _resume = false;
                _core.Step();
            }
            if (_step)
            {
                _step = false;
                return Stop();
            }
            if (_core.Cycle < until) _core.Run(until);
            if (_core.AtBreak || _core.StopRequested)
            {
                _core.StopRequested = false;
                // La parada de la conexión no se anuncia: gdb la pregunta con «?».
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

    /// <summary>La pausa del montaje o un punto de parada en un instante: para antes de la próxima instrucción.</summary>
    public void Break() => _core.StopRequested = true;

    public void PinBreaks(UInt128 fall, UInt128 rise) => (_fall, _rise) = (fall, rise);

    /// <summary>Un pin cambió de nivel (salida, o entrada que llega del mundo): para si hay un punto de parada en ese flanco.</summary>
    public void LevelChanged(int gpio, bool level)
    {
        if (gpio < 128 && (((level ? _rise : _fall) >> gpio) & UInt128.One) != 0) _core.StopRequested = true;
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
                // Como el gdbstub de QEMU: al conectar gdb el micro para (en la próxima instrucción que corra el hilo de la simulación).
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
                // gdb se fue sin «D»: el micro sigue solo.
                lock (_gate) _core.ClearBreakpoints();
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
                // Un Ctrl+C a mitad de un paquete es la pausa, no parte del paquete.
                if (b == 0x03)
                {
                    if (!_halted) Break();
                    continue;
                }
                packet.Append((char)b);
            }
            int hi = SumDigit(s), lo = SumDigit(s);
            if (b < 0 || hi < 0 || lo < 0) return;
            int sum = 0;
            foreach (char ch in packet.ToString()) sum += ch;
            // La suma mal: «-» y gdb lo repite.
            if (!int.TryParse($"{(char)hi}{(char)lo}", System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int given) || given != (sum & 0xFF))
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
                // Un paquete mal formado no tira la app: gdb recibe un error.
                reply = "E01";
            }
            if (reply is not null) Send(reply);
        }
    }

    // Un dígito de la suma; un Ctrl+C entre ellos es la pausa (RSP: en cualquier punto), no parte de la suma.
    private int SumDigit(NetworkStream s)
    {
        int b;
        while ((b = s.ReadByte()) == 0x03)
            if (!_halted) Break();
        return b;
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

    /// <summary>La respuesta a un paquete; null si llegará más tarde (c y s responden al parar).</summary>
    internal string? Handle(string p)
    {
        if (p.Length == 0) return "";
        switch (p[0])
        {
            case '?':
                // Espera a que la CPU haya parado (corre en el hilo de la simulación); si el mundo no corre, la da por parada.
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (!_halted && clock.ElapsedMilliseconds < 3_000) Thread.Sleep(5);
                _halted = true;
                _attaching = false;
                return "S05";
            case 'g':
                lock (_gate) return Hex(Registers());
            case 'G':
                lock (_gate) SetRegisters(FromHex(p.AsSpan(1)));
                return "OK";
            case 'p':
            {
                int n = int.Parse(p.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                lock (_gate)
                {
                    var regs = Registers();
                    var (off, len) = RegisterSlot(n);
                    return off < 0 ? "E01" : Hex(regs.AsSpan(off, len));
                }
            }
            case 'P':
            {
                int eq = p.IndexOf('=', StringComparison.Ordinal);
                int n = int.Parse(p.AsSpan(1, eq - 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                lock (_gate)
                {
                    var regs = Registers();
                    var (off, len) = RegisterSlot(n);
                    if (off < 0) return "E01";
                    FromHex(p.AsSpan(eq + 1))[..len].CopyTo(regs.AsSpan(off));
                    SetRegisters(regs);
                }
                return "OK";
            }
            case 'm':
            {
                var (addr, len) = AddressLength(p.AsSpan(1));
                // Lo que cae fuera de la memoria de su tramo (flash, SRAM o EEPROM) no se lee: se recorta, y si no queda nada, error.
                int valid = Math.Clamp(Math.Min(len, (int)Math.Min(int.MaxValue, Math.Max(0, RegionEnd(addr) - addr))), 0, 4096);
                if (valid == 0) return "E01";
                var buffer = new byte[valid];
                lock (_gate)
                    for (int i = 0; i < buffer.Length; i++) buffer[i] = Peek(addr + i);
                return Hex(buffer);
            }
            case 'M':
            {
                int colon = p.IndexOf(':', StringComparison.Ordinal);
                var (addr, len) = AddressLength(p.AsSpan(1, colon - 1));
                var data = FromHex(p.AsSpan(colon + 1));
                lock (_gate)
                    for (int i = 0; i < Math.Min(len, data.Length); i++) Poke(addr + i, data[i]);
                return "OK";
            }
            case 'c':
                if (p.Length > 1) lock (_gate) _core.Pc = (int)(uint.Parse(p.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 2);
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
                int pc = (int)(uint.Parse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 2);
                lock (_gate)
                {
                    if (p[0] == 'Z') _breaks.Add(pc);
                    else _breaks.Remove(pc);
                    _core.ClearBreakpoints();
                    foreach (int b in _breaks) _core.SetBreakpoint(b, true);
                }
                return "OK";
            }
            case 'D':
                lock (_gate)
                {
                    _breaks.Clear();
                    _core.ClearBreakpoints();
                }
                Continue(false);
                return "OK";
            case 'k':
                Continue(false);
                return null;
            case 'H':
                return "OK";
            case 'q':
                if (p.StartsWith("qSupported", StringComparison.Ordinal)) return "PacketSize=1000";
                if (p == "qAttached") return "1";
                if (p.StartsWith("qSymbol", StringComparison.Ordinal)) return "OK";
                return "";
            default:
                return "";
        }
    }

    private void Continue(bool step)
    {
        // Una parada pedida antes (la de conectar, que «?» dio por hecha) no vale para lo que sigue.
        _attaching = false;
        _core.StopRequested = false;
        _step = step;
        _resume = true;
        _halted = false;
    }

    // ── Registros y memoria en el formato de avr-gdb ──────────────────────────────────────────────────────────────────────

    private byte[] Registers()
    {
        var r = new byte[39];
        Array.Copy(_core.Data, r, 32);
        r[32] = _core.Sreg;
        r[33] = (byte)_core.Sp;
        r[34] = (byte)(_core.Sp >> 8);
        uint pc = (uint)_core.Pc * 2;
        for (int i = 0; i < 4; i++) r[35 + i] = (byte)(pc >> (8 * i));
        return r;
    }

    private void SetRegisters(byte[] r)
    {
        if (r.Length < 39) return;
        Array.Copy(r, _core.Data, 32);
        _core.Sreg = r[32];
        _core.Sp = r[33] | r[34] << 8;
        _core.Pc = (int)((uint)(r[35] | r[36] << 8 | r[37] << 16 | r[38] << 24) / 2);
    }

    private static (int Offset, int Length) RegisterSlot(int n) => n switch
    {
        < 32 => (n, 1),
        32 => (32, 1),
        33 => (33, 2),
        34 => (35, 4),
        _ => (-1, 0),
    };

    private readonly IReadOnlySet<int> _effects;

    private const int SpsrAddr = 0x4D;

    /// <summary>El final (exclusivo) del tramo de memoria de gdb al que pertenece <paramref name="addr"/>.</summary>
    private long RegionEnd(long addr) => addr switch
    {
        >= EepromBase => EepromBase + _core.Eeprom.Length,
        >= SramBase => SramBase + _core.Data.Length,
        _ => _core.Flash.Length * 2L,
    };

    private byte Peek(long addr) => addr switch
    {
        >= EepromBase => addr - EepromBase < _core.Eeprom.Length ? _core.Eeprom[addr - EepromBase] : (byte)0,
        >= SramBase => _core.PeekIo((int)(addr - SramBase)),
        _ => addr / 2 < _core.Flash.Length ? (byte)(_core.Flash[addr / 2] >> (int)(addr % 2 * 8)) : (byte)0xFF,
    };

    private void Poke(long addr, byte v)
    {
        if (addr >= EepromBase)
        {
            if (addr - EepromBase < _core.Eeprom.Length) _core.Eeprom[addr - EepromBase] = v;
        }
        else if (addr >= SramBase)
        {
            int a = (int)(addr - SramBase);
            // La E/S por sus registros (PORTB = 0x20 enciende el LED); las UDR y SPDR mandarían un byte y se escriben sin efecto. SPSR
            // solo tiene efecto al leerla (medio borrado de SPIF): escribirla pone SPI2X.
            if (a >= AvrCore.IoStart && a < _core.IoEnd && (!_effects.Contains(a) || a == SpsrAddr)) _core.WriteIo(a, v);
            else if (a < _core.Data.Length) _core.Data[a] = v;
        }
    }

    private static (long Address, int Length) AddressLength(ReadOnlySpan<char> s)
    {
        int comma = s.IndexOf(',');
        // Sin signo: «ffffffffffffffff» no es −1 (que caería en la flash), es una dirección que no existe y da E01.
        return (checked((long)ulong.Parse(s[..comma], NumberStyles.HexNumber, CultureInfo.InvariantCulture)), int.Parse(s[(comma + 1)..], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
    }

    private static string Hex(ReadOnlySpan<byte> b) => Convert.ToHexStringLower(b);

    private static byte[] FromHex(ReadOnlySpan<char> s) => Convert.FromHexString(s);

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
