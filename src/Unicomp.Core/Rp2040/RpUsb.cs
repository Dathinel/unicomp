// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El controlador USB (§4.1) en modo dispositivo con un anfitrión dentro: la DPRAM (paquete SETUP en 0, control de cada endpoint y
/// control de búferes con LEN, AVAILABLE, FULL, PID, LAST y doble búfer), SIE_CTRL, SIE_STATUS, BUFF_STATUS, EP_ABORT, SOF e INTR/INTE.
/// El anfitrión hace lo que haría el PC con un puerto serie USB: al subir PULLUP_EN, el reinicio del bus; luego enumera (descriptor del
/// dispositivo, SET_ADDRESS, configuración, SET_CONFIGURATION), abre el CDC-ACM (SET_LINE_CODING a 115200 y DTR/RTS) y desde ahí
/// recoge cada búfer IN lleno del endpoint de datos (lo que el micro escribe: el monitor serie como «UART 0») y llena los OUT que el
/// micro deja disponibles con lo que se teclea. Tiempos de Full Speed: unos 0,7 µs por byte más 20 µs por paquete, SOF cada 1 ms.
/// </summary>
public sealed class RpUsb : RpPeripheral
{
    private uint _addr, _mainCtrl, _sieCtrl, _sieStatus, _intEpCtrl, _buffStatus, _abort, _stallArm, _nakPoll, _stallNak, _muxing, _pwr,
        _phyDirect, _phyOverride, _phyTrim = 0x1F1F, _inte, _intf;
    private uint _frame;
    private bool _sofPending, _connDis;
    private readonly RpEvent _service, _sof, _busReset;
    private IEnumerator<bool>? _host;
    private readonly Queue<byte> _toDevice = new();

    public RpUsb(Rp2040Chip chip) : base(chip)
    {
        _service = new RpEvent(chip, _ => Service());
        _sof = new RpEvent(chip, _ => Sof());
        _busReset = new RpEvent(chip, _ => BusReset());
    }

    /// <summary>El CDC está abierto (configurado y con DTR): lo que se teclee llega al micro.</summary>
    public bool CdcOpen { get; private set; }

    /// <summary>Lo que dio el anfitrión al enumerar (para las pruebas y los avisos).</summary>
    public string HostLog => string.Join("; ", _log);

    private readonly List<string> _log = [];

    public override void Reset()
    {
        (_addr, _mainCtrl, _sieCtrl, _sieStatus, _intEpCtrl, _buffStatus, _abort, _stallArm, _nakPoll, _stallNak, _muxing, _pwr) = (0, 0, 0, 0, 0, 0, 0, 0, 0x100010, 0, 1, 0);
        Array.Clear(_nextBuffer);
        (_phyDirect, _phyOverride, _phyTrim, _inte, _intf, _frame, _sofPending, _connDis) = (0, 0, 0x1F1F, 0, 0, 0, false, false);
        _service.Cancel();
        _sof.Cancel();
        _busReset.Cancel();
        _host = null;
        CdcOpen = false;
        Irq();
    }

    /// <summary>Bytes que el PC manda por el puerto serie USB (el monitor y el REPL).</summary>
    public void Send(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) _toDevice.Enqueue(b);
        Kick();
    }

    // ── Registros ───────────────────────────────────────────────────────────────────────────────────────────────────

    private uint Intr()
    {
        uint v = 0;
        if (_buffStatus != 0) v |= 1u << 4;
        if ((_sieStatus & 1u << 18) != 0) v |= 1u << 3;
        if ((_sieStatus & 1u << 19) != 0) v |= 1u << 12;
        if (_connDis) v |= 1u << 13;
        if ((_sieStatus & 1u << 4) != 0) v |= 1u << 14;
        if ((_sieStatus & 1u << 11) != 0) v |= 1u << 15;
        if ((_sieStatus & 1u << 17) != 0) v |= 1u << 16;
        if (_sofPending) v |= 1u << 17;
        if (_abort != 0) v |= 1u << 18;
        return v;
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return _addr;
            case 0x40: return _mainCtrl;
            case 0x48:
                _sofPending = false;
                Irq();
                return _frame & 0x7FF;
            case 0x4C: return _sieCtrl;
            case 0x50: return _sieStatus | 1u;
            case 0x54: return _intEpCtrl;
            case 0x58: return _buffStatus;
            case 0x5C: return 0;
            case 0x60: return _abort;
            case 0x64: return _abort;
            case 0x68: return _stallArm;
            case 0x6C: return _nakPoll;
            case 0x70: return _stallNak;
            case 0x74: return _muxing;
            case 0x78: return _pwr;
            case 0x7C: return _phyDirect;
            case 0x80: return _phyOverride;
            case 0x84: return _phyTrim;
            case 0x8C: return Intr();
            case 0x90: return _inte;
            case 0x94: return _intf;
            case 0x98: return (Intr() & _inte) | _intf;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset == 0x48 ? _frame & 0x7FF : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x00: _addr = Merge(_addr, value, mask) & 0xF007F; break;
            case 0x40: _mainCtrl = Merge(_mainCtrl, value, mask) & 0x80000003; Connection(); break;
            case 0x4C:
                _sieCtrl = Merge(_sieCtrl, value, mask);
                Connection();
                break;
            case 0x50:
            {
                // SUSPENDED, RESUME, SETUP_REC, TRANS_COMPLETE, BUS_RESET y los de error se borran escribiendo 1 (o por un alias);
                // escribir CONNECTED borra el aviso de conexión (DEV_CONN_DIS).
                uint cleared = mask == 0xFFFFFFFF ? value : mask;
                _sieStatus &= ~(cleared & 0xFF0E0810u);
                if ((cleared & 1u << 16) != 0) _connDis = false;
                break;
            }
            case 0x54: _intEpCtrl = Merge(_intEpCtrl, value, mask); break;
            case 0x58: _buffStatus = ClearOnOne(_buffStatus, value, mask); break;
            case 0x60:
                _abort = Merge(_abort, value, mask);
                Kick();
                break;
            case 0x64: _abort = ClearOnOne(_abort, value, mask); break;
            case 0x68: _stallArm = Merge(_stallArm, value, mask) & 3; break;
            case 0x6C: _nakPoll = Merge(_nakPoll, value, mask); break;
            case 0x70: _stallNak = ClearOnOne(_stallNak, value, mask); break;
            case 0x74: _muxing = Merge(_muxing, value, mask) & 0xF; break;
            case 0x78: _pwr = Merge(_pwr, value, mask) & 0x3F; break;
            case 0x7C: _phyDirect = Merge(_phyDirect, value, mask); break;
            case 0x80: _phyOverride = Merge(_phyOverride, value, mask); break;
            case 0x84: _phyTrim = Merge(_phyTrim, value, mask); break;
            case 0x90:
                _inte = Merge(_inte, value, mask) & 0xFFFFF;
                SofTimer();
                break;
            case 0x94: _intf = Merge(_intf, value, mask) & 0xFFFFF; break;
        }
        Irq();
    }

    private void Irq() => Chip.SetIrq(Rp2040Chip.IrqUsb, ((Intr() & _inte) | _intf) != 0);

    /// <summary>La DPRAM cambió: si fue un control de búfer con AVAILABLE, el anfitrión mira en un momento.</summary>
    internal void DpramWritten(uint offset, uint before, uint after)
    {
        if (offset is >= 0x80 and < 0x100 && (after & 0x04000400) != 0 && after != before) Kick();
    }

    private void Kick()
    {
        if (_host is not null && !_service.Armed) _service.Arm(Chip.NowPs + 20_000_000);
    }

    // ── El anfitrión ────────────────────────────────────────────────────────────────────────────────────────────────

    private bool PullUp => (_mainCtrl & 1) != 0 && (_mainCtrl & 2) == 0 && (_sieCtrl & 1u << 16) != 0;

    private void Connection()
    {
        if (PullUp && _host is null && !_busReset.Armed)
        {
            // El PC ve el pull-up de D+ y reinicia el bus al cabo de unos ms.
            _busReset.Arm(Chip.NowPs + 2_000_000_000);
        }
        else if (!PullUp && (_host is not null || _busReset.Armed))
        {
            _busReset.Cancel();
            _host = null;
            CdcOpen = false;
            _sieStatus &= ~(1u << 16);
            _connDis = true;
            _sof.Cancel();
            Irq();
        }
    }

    private void BusReset()
    {
        Array.Clear(_nextBuffer);
        _sieStatus |= 1u << 19 | 1u << 16;
        _connDis = true;
        _log.Clear();
        Irq();
        _host = Enumerate().GetEnumerator();
        SofTimer();
        _service.Arm(Chip.NowPs + 10_000_000_000);
    }

    private void SofTimer()
    {
        if ((_inte & 1u << 17) != 0 && _host is not null) { if (!_sof.Armed) _sof.Arm(Chip.NowPs + 1_000_000_000); }
        else _sof.Cancel();
    }

    private void Sof()
    {
        _frame = (_frame + 1) & 0x7FF;
        _sofPending = true;
        Irq();
        SofTimer();
    }

    private void Service()
    {
        if (_host is null) return;
        if (!_host.MoveNext())
        {
            _host = null;
            return;
        }
        // Lo que no esperaba al micro sigue en el acto; si espera, la próxima escritura de la DPRAM lo despierta (y un sondeo cada 1 ms).
        if (_host.Current) _service.Arm(Chip.NowPs + _nextDelay);
        else if (!_service.Armed) _service.Arm(Chip.NowPs + 1_000_000_000);
        _nextDelay = 20_000_000;
    }

    private ulong _nextDelay = 20_000_000;

    private uint BufCtrl(int ep, bool @in) => BinaryPrimitives.ReadUInt32LittleEndian(Chip.UsbRam.AsSpan(0x80 + ep * 8 + (@in ? 0 : 4)));

    private void SetBufCtrl(int ep, bool @in, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(Chip.UsbRam.AsSpan(0x80 + ep * 8 + (@in ? 0 : 4)), v);

    private (int Address, bool Double) Buffer(int ep, bool @in)
    {
        if (ep == 0) return (0x100, false);
        uint c = BinaryPrimitives.ReadUInt32LittleEndian(Chip.UsbRam.AsSpan(0x08 + (ep - 1) * 8 + (@in ? 0 : 4)));
        return ((int)(c & 0xFFC0), (c & 1u << 30) != 0);
    }

    private void Done(int ep, bool @in)
    {
        _buffStatus |= 1u << (2 * ep + (@in ? 0 : 1));
        _sieStatus |= 1u << 18;
        Irq();
    }

    /// <summary>EP_ABORT del endpoint: el controlador no le hace caso (§4.1.2.5) y ABORT_DONE lo dice.</summary>
    private bool Aborted(int ep, bool @in) => (_abort >> (2 * ep + (@in ? 0 : 1)) & 1) != 0;

    // Con doble búfer, el búfer (0 o 1) que toca a cada endpoint y sentido: el controlador los alterna (§4.1.2.6.2).
    private readonly int[] _nextBuffer = new int[32];

    /// <summary>Toma el búfer IN lleno que toca (con doble búfer, alternando); null si el micro no lo ha dejado.</summary>
    internal byte[]? TakeIn(int ep)
    {
        if (Aborted(ep, true)) return null;
        uint c = BufCtrl(ep, true);
        var (address, dbl) = Buffer(ep, true);
        int b = dbl ? _nextBuffer[2 * ep] : 0, shift = 16 * b;
        if ((c >> shift & 0x8400) != 0x8400) return null;
        int len = (int)(c >> shift & 0x3FF);
        byte[] data = Chip.UsbRam.AsSpan(address + 64 * b, Math.Min(len, 64)).ToArray();
        SetBufCtrl(ep, true, c & ~(0x8400u << shift));
        if (dbl) _nextBuffer[2 * ep] ^= 1;
        _nextDelay = 20_000_000 + (ulong)data.Length * 700_000;
        Done(ep, true);
        return data;
    }

    /// <summary>Llena el búfer OUT que el micro dejó disponible; false si no hay ninguno.</summary>
    internal bool PutOut(int ep, ReadOnlySpan<byte> data)
    {
        if (Aborted(ep, false)) return false;
        uint c = BufCtrl(ep, false);
        var (address, dbl) = Buffer(ep, false);
        int b = dbl ? _nextBuffer[2 * ep + 1] : 0, shift = 16 * b;
        if ((c >> shift & 0x8400) != 0x0400) return false;
        data.CopyTo(Chip.UsbRam.AsSpan(address + 64 * b));
        c = (c & ~(0x87FFu << shift)) | (0x8000u | (uint)data.Length) << shift;
        SetBufCtrl(ep, false, c);
        if (dbl) _nextBuffer[2 * ep + 1] ^= 1;
        _nextDelay = 20_000_000 + (ulong)data.Length * 700_000;
        Done(ep, false);
        return true;
    }

    private void Setup(ReadOnlySpan<byte> packet)
    {
        packet.CopyTo(Chip.UsbRam.AsSpan(0, 8));
        _sieStatus |= 1u << 17;
        Irq();
    }

    private byte[] _reply = [];

    /// <summary>Una transferencia de control: SETUP, los datos (de entrada en <see cref="_reply"/>) y el estado.</summary>
    private IEnumerable<bool> Control(byte requestType, byte request, ushort value, ushort index, ushort length, byte[]? data = null)
    {
        Span<byte> setup = stackalloc byte[8];
        (setup[0], setup[1]) = (requestType, request);
        BinaryPrimitives.WriteUInt16LittleEndian(setup[2..], value);
        BinaryPrimitives.WriteUInt16LittleEndian(setup[4..], index);
        BinaryPrimitives.WriteUInt16LittleEndian(setup[6..], length);
        Setup(setup);
        yield return true;
        var got = new List<byte>();
        if ((requestType & 0x80) != 0 && length > 0)
        {
            while (true)
            {
                byte[]? chunk;
                while ((chunk = TakeIn(0)) is null) yield return false;
                got.AddRange(chunk);
                yield return true;
                if (chunk.Length < 64 || got.Count >= length) break;
            }
            while (!PutOut(0, [])) yield return false;
        }
        else
        {
            for (int sent = 0; data is not null && sent < data.Length; sent += 64)
            {
                byte[] part = data[sent..Math.Min(data.Length, sent + 64)];
                while (!PutOut(0, part)) yield return false;
                yield return true;
            }
            while (TakeIn0Status() is false) yield return false;
        }
        _reply = [.. got];
        yield return true;
    }

    /// <summary>El paquete de estado IN de longitud 0.</summary>
    private bool TakeIn0Status() => TakeIn(0) is not null;

    private IEnumerable<bool> Enumerate()
    {
        foreach (bool w in Control(0x80, 6, 0x0100, 0, 18)) yield return w;
        if (_reply.Length < 18)
        {
            _log.Add($"descriptor de dispositivo corto ({_reply.Length} B)");
            yield break;
        }
        _log.Add($"VID {BinaryPrimitives.ReadUInt16LittleEndian(_reply.AsSpan(8)):X4} PID {BinaryPrimitives.ReadUInt16LittleEndian(_reply.AsSpan(10)):X4}");
        foreach (bool w in Control(0x00, 5, 1, 0, 0)) yield return w;
        foreach (bool w in Control(0x80, 6, 0x0200, 0, 9)) yield return w;
        if (_reply.Length < 9) yield break;
        ushort total = BinaryPrimitives.ReadUInt16LittleEndian(_reply.AsSpan(2));
        foreach (bool w in Control(0x80, 6, 0x0200, 0, total)) yield return w;
        byte[] config = _reply;
        int comm = -1, dataIn = -1, dataOut = -1, currentClass = -1, currentIface = -1;
        for (int i = 0; i + 2 <= config.Length && config[i] >= 2; i += config[i])
        {
            if (config[i + 1] == 4 && i + 6 <= config.Length)
            {
                currentIface = config[i + 2];
                currentClass = config[i + 5];
                if (currentClass == 2 && comm < 0) comm = currentIface;
            }
            else if (config[i + 1] == 5 && i + 4 <= config.Length && currentClass == 0x0A && (config[i + 3] & 3) == 2)
            {
                int address = config[i + 2];
                if ((address & 0x80) != 0 && dataIn < 0) dataIn = address & 0xF;
                else if ((address & 0x80) == 0 && dataOut < 0) dataOut = address & 0xF;
            }
        }
        foreach (bool w in Control(0x00, 9, config.Length > 5 ? config[5] : (ushort)1, 0, 0)) yield return w;
        if (comm < 0 || dataIn < 0 || dataOut < 0)
        {
            _log.Add("sin interfaz CDC");
            Chip.Notice("El USB del RP2040 se enumeró pero no tiene un puerto serie (CDC): el monitor no lo ve");
            yield break;
        }
        foreach (bool w in Control(0x21, 0x20, 0, (ushort)comm, 7, [0x00, 0xC2, 0x01, 0x00, 0, 0, 8])) yield return w;
        foreach (bool w in Control(0x21, 0x22, 3, (ushort)comm, 0)) yield return w;
        _log.Add($"CDC en la interfaz {comm}, IN {dataIn}, OUT {dataOut}");
        CdcOpen = true;
        while (true)
        {
            bool did = false;
            if (TakeIn(dataIn) is { } bytes)
            {
                foreach (byte b in bytes) Chip.Host.UartByte(Chip.NowNs, 0, 115200, 1, b);
                did = true;
            }
            if (_toDevice.Count > 0)
            {
                int n = Math.Min(64, _toDevice.Count);
                var chunk = new byte[n];
                int k = 0;
                foreach (byte b in _toDevice)
                {
                    if (k == n) break;
                    chunk[k++] = b;
                }
                if (PutOut(dataOut, chunk))
                {
                    for (int i = 0; i < n; i++) _toDevice.Dequeue();
                    did = true;
                }
            }
            yield return did;
        }
    }
}
