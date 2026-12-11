// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Un I²C DW_apb_i2c (§4.3) en modo maestro: FIFO de 16 órdenes (IC_DATA_CMD con CMD de lectura, STOP y RESTART) y de 16 datos
/// recibidos, la dirección de 7 bits de IC_TAR y la velocidad de IC_SS/FS_SCL_HCNT y LCNT sobre clk_sys. Cada inicio, byte y parada lo
/// atiende el mundo en el acto por la llamada de I²C (<see cref="CosimRecords.CallI2c"/>, bus 0 o 1); el resultado (dato recibido,
/// TX_ABRT con su causa, STOP_DET, TX_EMPTY con TX_EMPTY_CTRL) aparece al acabar en el bus: 9 periodos de SCL por byte, uno más el
/// inicio y otro la parada. Un NACK aborta: vacía la FIFO, manda la parada y la FIFO queda vacía hasta leer IC_CLR_TX_ABRT.
/// Si el esclavo (otro micro) estira SCL, el maestro repite el mismo byte cada periodo de SCL; el último byte de una lectura (con STOP, o
/// antes de una escritura o un reinicio) va con NACK. Como esclavo (IC_CON.MASTER_MODE a 0, IC_SAR) es un <see cref="II2cTarget"/>
/// del bus del montaje (§4.3.6): lo que escribe el maestro entra en la FIFO de recepción (el primero con FIRST_DATA_BYTE) y una lectura
/// con la de envío vacía levanta RD_REQ y estira SCL hasta que el programa escribe; START_DET, STOP_DET, RX_DONE y la llamada general
/// (IC_ACK_GENERAL_CALL, GEN_CALL). Simplificaciones declaradas: sin direcciones de 10 bits; un reinicio del maestro llega como STOP_DET
/// (el bus no distingue el reinicio de la parada al avisar a los esclavos).
/// </summary>
public sealed class RpI2c : RpPeripheral, II2cTarget
{
    private readonly int _index;
    private readonly Queue<ushort> _tx = new();
    private readonly Queue<ushort> _rx = new();
    private uint _con, _tar, _sar, _ssH, _ssL, _fsH, _fsL, _mask, _rxTl, _txTl, _enable, _sdaHold, _spklen, _dmaCr, _abortSource, _raw;
    private bool _busy, _active, _reading, _addressed, _slaveRead, _firstByte, _generalCall;
    private uint _ackGc = 1;
    private ushort? _retry;
    private readonly RpEvent _done;
    private readonly RpEvent _input;
    private readonly PriorityQueue<Action, (ulong At, ulong Order)> _inputs = new();
    private ulong _inputAt, _inputOrder;
    private (ulong At, int Address, bool Read, int Result)? _probe;
    private Action? _finish;

    public RpI2c(Rp2040Chip chip, int index) : base(chip)
    {
        _index = index;
        _done = new RpEvent(chip, _ => Done());
        _input = new RpEvent(chip, _ => Present());
    }

    public int Starts { get; private set; }

    public ulong TimeOriginNs { get; set; }

    public void At(ulong worldNs) => _inputAt = (worldNs > TimeOriginNs ? worldNs - TimeOriginNs : 0) * 1000;

    public int PollAddress(int address, bool read)
    {
        lock (Chip.Sync)
        {
            if (_probe is not { } p || p.At != _inputAt || p.Address != address || p.Read != read)
                _probe = (_inputAt, address, read, -1);
            Present();
            return _probe.Value.Result;
        }
    }

    private void Post(Action action)
    {
        _inputs.Enqueue(action, (Math.Max(Chip.NowPs, _inputAt), _inputOrder++));
        Present();
    }

    private void Present()
    {
        _input.Cancel();
        if (_probe is { Result: -1 } p && p.At <= Chip.NowPs)
            _probe = (p.At, p.Address, p.Read, Answers(p.Address, p.Read) ? 0 : 1);
        while (_inputs.TryPeek(out _, out var when) && when.At <= Chip.NowPs) _inputs.Dequeue()();
        ulong next = _probe is { Result: -1 } pending ? pending.At : ulong.MaxValue;
        if (_inputs.TryPeek(out _, out var first)) next = Math.Min(next, first.At);
        if (next != ulong.MaxValue) _input.Arm(next);
    }

    public override void Reset()
    {
        if (_active) Stop();
        _tx.Clear();
        _rx.Clear();
        _done.Cancel();
        (_con, _tar, _sar, _ssH, _ssL, _fsH, _fsL, _mask, _rxTl, _txTl, _enable, _sdaHold, _spklen, _dmaCr, _abortSource, _raw) =
            (0x65, 0x55, 0x55, 0x28, 0x2F, 0x06, 0x0D, 0x8FF, 0, 0, 0, 1, 7, 0, 0, 0);
        (_busy, _active, _reading, _finish, _retry, _ackGc) = (false, false, false, null, null, 1);
        (_addressed, _slaveRead, _firstByte, _generalCall) = (false, false, false, false);
        Irq();
        Chip.Gpio.Refresh();
    }

    private bool Enabled => (_enable & 1) != 0;

    public bool TxReady => _tx.Count < 16;

    public bool RxReady => _rx.Count > 0;

    public RpPinDrive PinDrive(int role) => new(true, false, role == 0 ? I2cBus.Signals[_index].Sda : I2cBus.Signals[_index].Scl, OpenDrain: true);

    private ulong BitPs
    {
        get
        {
            bool fast = (_con >> 1 & 3) >= 2;
            ulong cycles = fast ? _fsH + _fsL : _ssH + _ssL;
            return RpClocks.Ps(Math.Max(cycles, 8), Chip.Clocks.SysHz);
        }
    }

    private uint Raw()
    {
        uint r = _raw;
        if (_tx.Count <= _txTl && ((_con & 0x100) == 0 || !_busy)) r |= 1u << 4;
        if (_rx.Count > _rxTl) r |= 1u << 2;
        return r;
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return _con;
            case 0x04: return _tar;
            case 0x08: return _sar;
            case 0x10:
                if (_rx.Count == 0)
                {
                    _raw |= 1;
                    Irq();
                    return 0;
                }
                uint d = _rx.Dequeue();
                Irq();
                return d;
            case 0x14: return _ssH;
            case 0x18: return _ssL;
            case 0x1C: return _fsH;
            case 0x20: return _fsL;
            case 0x2C: return Raw() & _mask;
            case 0x30: return _mask;
            case 0x34: return Raw();
            case 0x38: return _rxTl;
            case 0x3C: return _txTl;
            case 0x40:
                _raw &= ~(1u | 2 | 8 | 1u << 5 | 1u << 6 | 1u << 7 | 1u << 8 | 1u << 9 | 1u << 10 | 1u << 11 | 1u << 12);
                _abortSource = 0;
                Irq();
                return 0;
            case 0x44: return Clear(1);
            case 0x48: return Clear(2);
            case 0x4C: return Clear(8);
            case 0x50: return Clear(1u << 5);
            case 0x54:
                _abortSource = 0;
                return Clear(1u << 6);
            case 0x58: return Clear(1u << 7);
            case 0x5C: return Clear(1u << 8);
            case 0x60: return Clear(1u << 9);
            case 0x64: return Clear(1u << 10);
            case 0x68: return Clear(1u << 11);
            case 0x6C: return _enable;
            case 0x70:
                return (_busy || _active || _addressed ? 1u : 0) | (_tx.Count < 16 ? 2u : 0) | (_tx.Count == 0 ? 4u : 0) | (_rx.Count > 0 ? 8u : 0)
                    | (_rx.Count >= 16 ? 16u : 0) | (_busy || _active ? 32u : 0) | (_addressed ? 64u : 0);
            case 0x74: return (uint)_tx.Count;
            case 0x78: return (uint)_rx.Count;
            case 0x7C: return _sdaHold;
            case 0x80: return _abortSource;
            case 0x88: return _dmaCr;
            case 0x98: return _ackGc;
            case 0x9C: return _enable & 1;
            case 0xA0: return _spklen;
            case 0xA8: return Clear(1u << 12);
            case 0xF4: return 0x00FFFF6E;
            case 0xF8: return 0x3230312A;
            case 0xFC: return 0x44570140;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset switch
    {
        0x10 => _rx.Count > 0 ? _rx.Peek() : 0u,
        >= 0x40 and <= 0x68 or 0xA8 => 0,
        _ => Read(offset),
    };

    private uint Clear(uint bit)
    {
        _raw &= ~bit;
        Irq();
        return 0;
    }

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x00: _con = Merge(_con, value, mask) & 0x7FF; break;
            case 0x04: _tar = Merge(_tar, value, mask) & 0xFFF; break;
            case 0x08: _sar = Merge(_sar, value, mask) & 0x3FF; break;
            case 0x10:
                // Con TX_ABRT puesto la FIFO de envío sigue vaciada.
                if ((_raw & 1u << 6) != 0 || !Enabled) break;
                if (_tx.Count >= 16)
                {
                    _raw |= 8;
                    Irq();
                    break;
                }
                _tx.Enqueue((ushort)(Merge(0, value, mask) & 0x7FF));
                Kick();
                Irq();
                break;
            case 0x14: _ssH = Merge(_ssH, value, mask) & 0xFFFF; break;
            case 0x18: _ssL = Merge(_ssL, value, mask) & 0xFFFF; break;
            case 0x1C: _fsH = Merge(_fsH, value, mask) & 0xFFFF; break;
            case 0x20: _fsL = Merge(_fsL, value, mask) & 0xFFFF; break;
            case 0x30: _mask = Merge(_mask, value, mask) & 0x1FFF; Irq(); break;
            case 0x38: _rxTl = Merge(_rxTl, value, mask) & 0xFF; Irq(); break;
            case 0x3C: _txTl = Merge(_txTl, value, mask) & 0xFF; Irq(); break;
            case 0x6C:
            {
                uint was = _enable;
                _enable = Merge(_enable, value, mask) & 7;
                if ((was & 1) != 0 && !Enabled)
                {
                    _tx.Clear();
                    _rx.Clear();
                    _retry = null;
                    _addressed = false;
                    // Con el bus tomado (sin STOP), el maestro lo suelta con su parada; lo siguiente empieza con START.
                    if (_active) Stop();
                }
                if ((_enable & 2) != 0)
                {
                    // ABORT: la orden en curso acaba, se vacía la FIFO y va la parada.
                    _tx.Clear();
                    _retry = null;
                    _enable &= ~2u;
                    _abortSource |= 1u << 16;
                    _raw |= 1u << 6;
                    if (_active) Stop();
                }
                Kick();
                Irq();
                break;
            }
            case 0x7C: _sdaHold = Merge(_sdaHold, value, mask); break;
            case 0x88: _dmaCr = Merge(_dmaCr, value, mask) & 3; break;
            case 0x98: _ackGc = Merge(_ackGc, value, mask) & 1; break;
            case 0xA0: _spklen = Merge(_spklen, value, mask) & 0xFF; break;
        }
    }

    private uint Event(int ev) => (uint)_index | (_tar & 0x7F) << 8 | (uint)ev << 16;

    private uint Call(int ev, uint b = 0) => Chip.Host.BusCall(Chip.NowNs, CosimRecords.CallI2c, Event(ev), b);

    private void Kick()
    {
        if (_busy || (_tx.Count == 0 && _retry is null) || !Enabled || (_con & 1) == 0) return;
        ushort cmd = _retry ?? _tx.Dequeue();
        _retry = null;
        bool read = (cmd & 0x100) != 0, stop = (cmd & 0x200) != 0, restart = (cmd & 0x400) != 0;
        int bits = 9;
        uint abort = 0;
        byte? received = null;
        if (!_active || restart || read != _reading)
        {
            bits++;
            uint result = Call(read ? 0 : 1, MasterPins());
            if (result == I2cBus.StretchWrite)
            {
                _active = true;
                Stretch((ushort)(cmd | 0x400), address: true);
                return;
            }
            Starts++;
            _raw |= 1u << 10 | 1u << 8;
            _active = true;
            _reading = read;
            if (result != 0) abort = 1;
        }
        if (abort == 0)
        {
            if (read)
            {
                // El último byte de la lectura va con NACK: con STOP o si lo que sigue es una escritura o un reinicio.
                bool nack = stop || (_tx.Count > 0 && ((_tx.Peek() & 0x100) == 0 || (_tx.Peek() & 0x400) != 0));
                uint v = Call(6, nack ? 1u : 0);
                if (v == I2cBus.StretchRead)
                {
                    Stretch(cmd);
                    return;
                }
                received = (byte)v;
            }
            else
            {
                uint r = Call(5, (uint)(cmd & 0xFF));
                if (r == I2cBus.StretchWrite)
                {
                    Stretch(cmd);
                    return;
                }
                if (r != 0) abort = 1u << 3;
            }
        }
        if (abort != 0 || stop)
        {
            bits++;
            Call(3);
            _active = false;
        }
        _busy = true;
        if (abort != 0) _tx.Clear();
        _finish = () =>
        {
            if (received is byte r)
            {
                if (_rx.Count < 16) _rx.Enqueue(r);
                else _raw |= 2;
            }
            if (abort != 0)
            {
                _abortSource |= abort;
                _raw |= 1u << 6;
            }
            if (abort != 0 || stop) _raw |= 1u << 9;
        };
        _done.Arm(Chip.NowPs + BitPs * (ulong)bits);
    }

    /// <summary>El esclavo estira SCL: el mismo byte, sin otro inicio, dentro de un periodo de SCL.</summary>
    private void Stretch(ushort cmd, bool address = false)
    {
        _retry = address ? cmd : (ushort)(cmd & ~0x400);
        _busy = true;
        _finish = null;
        _done.Arm(Chip.NowPs + BitPs);
    }

    /// <summary>SDA + 1 y SCL + 1 del maestro para el inicio (el bus los usa si aún no ha visto los PIN_STATE).</summary>
    private uint MasterPins()
    {
        int sda = -1, scl = -1;
        for (int pin = 0; pin < RpGpio.Pins; pin++)
        {
            if (Chip.Gpio.Function(pin) != RpGpio.FuncI2c || (pin >> 1 & 1) != _index) continue;
            if ((pin & 1) == 0) sda = pin;
            else scl = pin;
        }
        return sda < 0 || scl < 0 ? 0 : (uint)(sda + 1) | (uint)(scl + 1) << 8;
    }

    private void Stop()
    {
        Call(3);
        _active = false;
        _raw |= 1u << 9;
    }

    private void Done()
    {
        _busy = false;
        _finish?.Invoke();
        _finish = null;
        Irq();
        if ((_dmaCr & 3) != 0) Chip.Dma.Poll();
        Kick();
    }

    private void Irq() => Chip.SetIrq(Rp2040Chip.IrqI2c0 + _index, (Raw() & _mask) != 0);

    // ── Esclavo ──

    /// <summary>Encendido como esclavo: IC_CON.MASTER_MODE a 0 y IC_SLAVE_DISABLE a 0.</summary>
    public bool SlaveOn => Enabled && (_con & 1) == 0 && (_con & 0x40) == 0;

    /// <summary>Direccionado ahora por un maestro.</summary>
    public bool Addressed => _addressed;

    private int Pin(int role)
    {
        if (!SlaveOn) return -1;
        for (int pin = 0; pin < RpGpio.Pins; pin++)
            if (Chip.Gpio.Function(pin) == RpGpio.FuncI2c && (pin >> 1 & 1) == _index && (pin & 1) == role) return pin;
        return -1;
    }

    public int SdaGpio => Pin(0);

    public int SclGpio => Pin(1);

    public bool Answers(int address, bool read) =>
        SlaveOn && (address == (_sar & 0x7F) || (address == 0 && !read && (_ackGc & 1) != 0));

    public bool Address(int address, bool read)
    {
        lock (Chip.Sync)
        {
            bool matches = _probe is { Result: >= 0 } p && p.At == _inputAt && p.Address == address && p.Read == read
                ? p.Result == 0 : Answers(address, read);
            if (!matches) return false;
            Post(() =>
            {
                // Lo que quedó de una lectura anterior no sale en esta: se tira con TX_ABRT (ABRT_SLVFLUSH_TXFIFO, §4.3.10.1.2).
                if (read && _tx.Count > 0)
                {
                    _tx.Clear();
                    _abortSource |= 1u << 13;
                    _raw |= 1u << 6;
                }
                (_addressed, _slaveRead, _firstByte, _generalCall) = (true, read, true, address == 0);
                _raw |= 1u << 10;
                Irq();
            });
            return true;
        }
    }

    /// <summary>Estira SCL: la FIFO de recepción llena, o una lectura con la de envío vacía (RD_REQ sin atender).</summary>
    public bool Busy => _inputs.Count > 0 || (_addressed && (_slaveRead ? _tx.Count == 0 : _rx.Count >= 16));

    public int Write(byte value, bool force = false)
    {
        lock (Chip.Sync)
        {
            if (Busy && !force) return -1;
            if ((!_addressed || _slaveRead) && _inputs.Count == 0) return 1;
            Post(() => Receive(value));
            return 0;
        }
    }

    private void Receive(byte value)
    {
        if (!_addressed || _slaveRead) return;
        if (_rx.Count >= 16)
        {
            _raw |= 2;
            Irq();
            return;
        }
        _rx.Enqueue((ushort)(value | (_firstByte ? 1u << 11 : 0)));
        _firstByte = false;
        if (_generalCall) _raw |= 1u << 11;
        Irq();
    }

    public int Read(bool masterAck, bool force = false)
    {
        lock (Chip.Sync)
        {
            if (_inputs.Count > 0 && !force) return -1;
            if (!_addressed || !_slaveRead) return 0xFF;
            // El cierre de la escritura debe llegar a onReceive antes de pedir onRequest en la siguiente transacción.
            if (!force && (_raw & _mask & (1u << 9)) != 0) return -1;
            if (_tx.Count == 0)
            {
                Post(() => { _raw |= 1u << 5; Irq(); });
                return force ? 0xFF : -1;
            }
            byte v = (byte)_tx.Dequeue();
            Post(() => { if (!masterAck) _raw |= 1u << 7; Irq(); });
            return v;
        }
    }

    public void StopCondition()
    {
        lock (Chip.Sync)
        {
            Post(() =>
            {
                if (!_addressed) return;
                _addressed = false;
                _raw |= 1u << 9;
                Irq();
            });
        }
    }
}
