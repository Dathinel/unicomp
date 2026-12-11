// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Avr;

/// <summary>
/// La TWI (I²C) en modo maestro, con los códigos de estado de TWSR de la hoja (0x08 inicio, 0x10 reinicio, 0x18/0x20 SLA+W con o
/// sin ACK, 0x28/0x30 dato enviado, 0x40/0x48 SLA+R, 0x50/0x58 dato recibido con ACK o NACK, 0xF8 nada). Cada acción la atiende el
/// mundo al empezar, por una llamada de I²C como las del ESP32 (<see cref="CosimRecords.CallI2c"/>: inicio de lectura o escritura con
/// la dirección, byte escrito, byte pedido y parada), y TWINT sube cuando acabaría en el bus: 9 periodos de SCL un byte, uno el
/// inicio, con SCL = F_CPU / (16 + 2·TWBR·4^TWPS). SDA y SCL quedan en drenador abierto mientras TWEN. Como esclava (TWAR, TWAMR, la
/// llamada general con TWGCE) contesta a otro micro del montaje por <see cref="II2cTarget"/>: la dirección se reconoce de forma
/// asíncrona (despierta de Power-down, tabla 9-1) y cada suceso del maestro (0x60/0x70 SLA+W, 0x80/0x88/0x90/0x98 dato, 0xA0 parada,
/// 0xA8 SLA+R, 0xB8/0xC0/0xC8 dato enviado) sube TWINT; mientras TWINT está a 1 la esclava estira SCL y el maestro AVR espera (reintenta
/// cada periodo de SCL), como en el bus. Simplificación declarada: sin pérdida de arbitraje entre maestros.
/// </summary>
public sealed class AvrTwi : AvrPeripheral, II2cTarget
{
    public const int Twbr = 0xB8, Twsr = 0xB9, Twar = 0xBA, Twdr = 0xBB, Twcr = 0xBC, Twamr = 0xBD;

    /// <summary>Señales de SDA y SCL en la frontera (las de I2CEXT0 que entiende <see cref="I2cBus"/>).</summary>
    public static readonly int SdaSignal = I2cBus.Signals[0].Sda, SclSignal = I2cBus.Signals[0].Scl;

    private enum Phase { Idle, Started, Address, Writing, Reading }

    private readonly AvrPorts _pins;
    private readonly int _vector, _sda, _scl;
    private readonly Func<uint, uint, uint, uint> _call;
    private byte _twbr, _twsr = 0xF8, _twar, _twdr = 0xFF, _twcr, _twamr;
    private Phase _phase;
    private bool _read;
    private int _address;
    private byte _pendingStatus;
    private readonly SlaveInput _input;
    private ulong _inputAt;

    public ulong TimeOriginNs { get; set; }

    public void At(ulong worldNs) => _inputAt = AvrChip.NsToCycles(worldNs > TimeOriginNs ? worldNs - TimeOriginNs : 0);

    // La recepción de dirección es asíncrona: su cola debe despertar la CPU aun con clkI/O parado.
    internal sealed class SlaveInput(AvrCore core, Action present) : AvrPeripheral(core)
    {
        public void Schedule(ulong at) => Reschedule(at);
        public override void OnEvent(ulong cycle)
        {
            Next = ulong.MaxValue;
            present();
        }
    }

    // call: Una llamada síncrona al mundo (tipo, a, b) en el ciclo actual; devuelve el valor.
    public AvrTwi(AvrCore core, int vector, AvrPorts pins, int sda, int scl, Func<uint, uint, uint, uint> call) : base(core)
    {
        (_vector, _pins, _sda, _scl, _call) = (vector, pins, sda, scl, call);
        _input = new SlaveInput(core, Present);
        core.Attach(_input);
        core.MapIo(Twbr, _ => _twbr, (_, v) => _twbr = v);
        core.MapIo(Twsr, _ => _twsr, (_, v) => _twsr = (byte)((_twsr & 0xF8) | (v & 3)));
        core.MapIo(Twar, _ => _twar, (_, v) => _twar = v);
        core.MapIo(Twamr, _ => _twamr, (_, v) => _twamr = v);
        core.MapIo(Twdr, _ => _twdr, (_, v) => WriteData(v));
        core.MapIo(Twcr, _ => _twcr, (_, v) => WriteControl(v));
    }

    /// <summary>Transacciones iniciadas (para las pruebas y la tarjeta).</summary>
    public int Starts { get; private set; }

    public void Reset()
    {
        (_twbr, _twsr, _twar, _twdr, _twcr, _twamr, _phase, _slave, _deferred) = (0, 0xF8, 0, 0xFF, 0, 0, Phase.Idle, Slave.None, false);
        DiscardElapsed();
        _waiting = false;
        _inputAt = 0;
        Pins();
        Irq();
        Reschedule(ulong.MaxValue);
    }

    private int BitCycles => 16 + 2 * _twbr * (1 << (2 * (_twsr & 3)));

    private uint Ev(int ev) => (uint)(_address << 8 | ev << 16);

    private void WriteData(byte v)
    {
        // Escribir TWDR con TWINT a 0 (el bus ocupado, como maestro o como esclava direccionada) pone TWWC y no cambia nada.
        if ((_twcr & 0x80) == 0 && (Next != ulong.MaxValue || _slave != Slave.None || _slaveEvents.Count > 0)) _twcr |= 0x08;
        else
        {
            _twdr = v;
            _twcr &= unchecked((byte)~0x08);
        }
    }

    private void WriteControl(byte v)
    {
        bool enabled = (_twcr & 0x04) != 0;
        bool clear = (v & 0x80) != 0;
        // TWINT se borra escribiendo un 1; TWWC lo borra una escritura válida de TWDR.
        _twcr = (byte)((v & 0x7F & ~0x08) | (clear ? 0 : _twcr & 0x80) | (_twcr & 0x08));
        if (enabled != ((v & 0x04) != 0)) Pins();
        if ((v & 0x04) == 0)
        {
            _phase = Phase.Idle;
            _slave = Slave.None;
            DiscardElapsed();
            Reschedule(ulong.MaxValue);
            Irq();
            return;
        }
        if (clear)
        {
            // Parada, el registro ya dice lo escrito; la acción (que sale al bus) espera a que vuelva el reloj.
            if (Frozen) _deferred = true;
            else Proceed();
        }
        Irq();
    }

    private bool _deferred;

    protected override void Resumed()
    {
        if (!_deferred) return;
        _deferred = false;
        Proceed();
        Irq();
    }

    // Borrar TWINT: como esclava (sin TWSTA) da paso al siguiente suceso del maestro, y con TWSTO se recupera (hoja: «In Slave mode,
    // setting the TWSTO bit can be used to recover from an error condition … the TWI returns to a well-defined unaddressed Slave mode»);
    // si no, es una acción de maestro.
    private void Proceed()
    {
        bool slave = _phase == Phase.Idle && (_slave != Slave.None || _slaveEvents.Count > 0);
        if (slave && (_twcr & 0x30) == 0x10)
        {
            (_slave, _twcr, _twsr) = (Slave.None, (byte)(_twcr & ~0x10), (byte)(0xF8 | (_twsr & 3)));
            DiscardElapsed();
            return;
        }
        if (slave && (_twcr & 0x20) == 0) Present();
        else Act();
    }

    private void Act()
    {
        bool start = (_twcr & 0x20) != 0, stop = (_twcr & 0x10) != 0;
        ulong cycles = (ulong)BitCycles;
        if (stop)
        {
            if (_phase != Phase.Idle) _call(CosimRecords.CallI2c, Ev(3), 0);
            _phase = Phase.Idle;
            // TWSTO baja solo al acabar la parada; si además va TWSTA, el inicio sigue detrás.
            _twcr &= unchecked((byte)~0x10);
            if (!start)
            {
                _twsr = (byte)(0xF8 | (_twsr & 3));
                Reschedule(ulong.MaxValue);
                return;
            }
        }
        if (start)
        {
            // Pasa a maestro: lo que quedara de esclava se acaba.
            _slave = Slave.None;
            DiscardElapsed();
            _pendingStatus = _phase == Phase.Idle ? (byte)0x08 : (byte)0x10;
            _phase = Phase.Started;
            Starts++;
            Reschedule(Now + cycles);
            return;
        }
        switch (_phase)
        {
            case Phase.Started:
            {
                _address = _twdr >> 1;
                _read = (_twdr & 1) != 0;
                uint nack = _call(CosimRecords.CallI2c, Ev(_read ? 0 : 1), 0);
                if (nack == I2cBus.StretchWrite) { Wait(); return; }
                _pendingStatus = _read ? (nack == 0 ? (byte)0x40 : (byte)0x48) : (nack == 0 ? (byte)0x18 : (byte)0x20);
                _phase = nack == 0 ? (_read ? Phase.Reading : Phase.Writing) : Phase.Address;
                break;
            }
            case Phase.Writing:
            {
                uint nack = _call(CosimRecords.CallI2c, Ev(5), _twdr);
                if (nack == I2cBus.StretchWrite)
                {
                    Wait();
                    return;
                }
                _pendingStatus = nack == 0 ? (byte)0x28 : (byte)0x30;
                break;
            }
            case Phase.Reading:
            {
                // b: el ACK (0) o NACK (1) que el maestro dará al byte, según su TWEA.
                uint value = _call(CosimRecords.CallI2c, Ev(6), (_twcr & 0x40) != 0 ? 0u : 1u);
                if (value == I2cBus.StretchRead)
                {
                    Wait();
                    return;
                }
                _twdr = (byte)value;
                _pendingStatus = (_twcr & 0x40) != 0 ? (byte)0x50 : (byte)0x58;
                break;
            }
            default:
                // Sin transacción (o tras un NACK de la dirección) no hay nada que mandar: el maestro espera su parada.
                return;
        }
        Reschedule(Now + 9 * cycles);
    }

    // La esclava estira SCL: se vuelve a probar el mismo byte un periodo de SCL después.
    private bool _waiting;

    private void Wait()
    {
        _waiting = true;
        Reschedule(Now + (ulong)BitCycles);
    }

    public override void OnEvent(ulong cycle)
    {
        Next = ulong.MaxValue;
        if (_waiting)
        {
            _waiting = false;
            Act();
            return;
        }
        _twsr = (byte)(_pendingStatus | (_twsr & 3));
        _twcr |= 0x80;
        Irq();
    }

    private void Pins()
    {
        bool on = (_twcr & 0x04) != 0;
        _pins.SetOverride(_sda, on ? new PinOverride(true, true, OpenDrain: true, Signal: SdaSignal) : null);
        _pins.SetOverride(_scl, on ? new PinOverride(true, true, OpenDrain: true, Signal: SclSignal) : null);
    }

    private void Irq() => Core.SetIrq(_vector, (_twcr & 0x81) == 0x81);

    public int SdaGpio => _sda;

    public int SclGpio => _scl;

    private enum Slave { None, Receiver, General, Transmitter }

    private Slave _slave;
    // Un único estado avanza al consumir los eventos; los sellos iguales conservan el orden del bus.
    private readonly PriorityQueue<(byte Status, int Data, bool AddressMatched), (ulong At, ulong Order)> _slaveEvents = new();
    private ulong _slaveEventOrder;
    private sealed class AddressProbe(ulong at, int address, bool read)
    {
        public ulong At { get; } = at;
        public int Address { get; } = address;
        public bool Read { get; } = read;
        public int Result { get; set; } = -1;
    }
    private AddressProbe? _probe;

    public int PollAddress(int address, bool read)
    {
        if (_probe is not { } p || p.At != _inputAt || p.Address != address || p.Read != read)
            _probe = new AddressProbe(_inputAt, address, read);
        Present();
        return _probe.Result;
    }

    // El firmware solo cancela estado ya ocurrido; las entradas futuras pertenecen al bus.
    private void DiscardElapsed()
    {
        while (_slaveEvents.TryPeek(out _, out var when) && when.At <= Core.Cycle) _slaveEvents.Dequeue();
        Present();
    }

    public bool Answers(int address, bool read)
    {
        // Sin TWEN o sin TWEA la TWI no contesta a su dirección (hoja, «Slave Receiver Mode»).
        if ((_twcr & 0x44) != 0x44) return false;
        if (address == 0) return !read && (_twar & 1) != 0;
        return ((address ^ (_twar >> 1)) & ~(_twamr >> 1) & 0x7F) == 0;
    }

    public bool Address(int address, bool read)
    {
        bool matches = _probe is { Result: >= 0 } p && p.At == _inputAt && p.Address == address && p.Read == read
            ? p.Result == 0 : Answers(address, read);
        if (!matches) return false;
        Post(read ? (byte)0xA8 : address == 0 ? (byte)0x70 : (byte)0x60, address, addressMatched: _inputAt <= Core.Cycle);
        return true;
    }

    /// <summary>Estira SCL: el programa aún no ha atendido el suceso anterior (TWINT a 1 o pendiente).</summary>
    public bool Busy => (_twcr & 0x80) != 0 || _slaveEvents.Count > 0;

    public int Write(byte value, bool force = false)
    {
        if (Busy && !force) return -1;
        if (_slave is not (Slave.Receiver or Slave.General) && !(force && _slaveEvents.Count > 0)) return 1;
        bool ack = (_twcr & 0x40) != 0;
        // Sin espera el ACK es provisional; Present valida la recepción y la llamada general en orden temporal.
        Post(ack ? (byte)0x80 : (byte)0x88, value);
        return ack ? 0 : 1;
    }

    public int Read(bool masterAck, bool force = false)
    {
        if (Busy && !force) return -1;
        if (_slave != Slave.Transmitter && !(force && _slaveEvents.Count > 0)) return 0xFF;
        byte value = _twdr;
        // Hoja, «Slave Transmitter Mode»: 0xB8 con ACK; 0xC0 con el NACK del maestro (el último); 0xC8 si era el último (TWEA a 0) y
        // el maestro aún da ACK. Tras 0xC0 y 0xC8 la esclava ya no está direccionada.
        bool last = (_twcr & 0x40) == 0;
        Post(!masterAck ? (byte)0xC0 : last ? (byte)0xC8 : (byte)0xB8, -1);
        return value;
    }

    public void StopCondition()
    {
        // Parada o reinicio estando direccionada como receptora: 0xA0. La transmisora ya dio su 0xC0/0xC8 con el último byte.
        if (_slave != Slave.None || _slaveEvents.Count > 0) Post(0xA0, -1);
    }

    private void Post(byte status, int data, bool addressMatched = false)
    {
        _slaveEvents.Enqueue((status, data, addressMatched), (Math.Max(Core.Cycle, _inputAt), _slaveEventOrder++));
        if ((_twcr & 0x80) == 0) Present();
    }

    // El siguiente suceso del maestro, si el programa ya atendió el anterior (TWINT a 0). Va aunque la TWI esté parada: la detección de
    // la dirección es asíncrona y despierta de Power-down.
    private void Present()
    {
        _input.Schedule(ulong.MaxValue);
        if (_probe is { Result: -1 } p)
        {
            if (p.At <= Core.Cycle) p.Result = Answers(p.Address, p.Read) ? 0 : 1;
            else _input.Schedule(p.At);
        }
        while ((_twcr & 0x80) == 0 && _slaveEvents.TryPeek(out var e, out var when))
        {
            if (when.At > Core.Cycle) { _input.Schedule(Math.Min(when.At, _input.Next)); return; }
            _slaveEvents.Dequeue();
            byte status = e.Status;
            if (status is 0x60 or 0x70 or 0xA8)
            {
                _slave = Slave.None;
                if ((_twcr & 4) == 0 || (!e.AddressMatched && !Answers(e.Data, status == 0xA8))) continue;
                _slave = status == 0xA8 ? Slave.Transmitter : status == 0x70 ? Slave.General : Slave.Receiver;
            }
            else if (status is 0x80 or 0x88)
            {
                if (_slave is not (Slave.Receiver or Slave.General)) continue;
                if (_slave == Slave.General) status += 0x10;
            }
            else if (status == 0xA0)
            {
                bool receiver = _slave is Slave.Receiver or Slave.General;
                _slave = Slave.None;
                if (!receiver) continue;
            }
            else if (_slave != Slave.Transmitter) continue;
            if (status is 0x88 or 0x98 or 0xC0 or 0xC8) _slave = Slave.None;
            _twsr = (byte)(status | (_twsr & 3));
            if (e.Data >= 0 && status is not (0x60 or 0x70 or 0xA8)) _twdr = (byte)e.Data;
            _twcr |= 0x80;
            Irq();
        }
    }
}
