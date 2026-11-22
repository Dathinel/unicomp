using Unicomp.Core.Cosim;

namespace Unicomp.Core.Avr;

/// <summary>
/// La TWI (I²C) en modo maestro, con los códigos de estado de TWSR de la hoja (0x08 inicio, 0x10 reinicio, 0x18/0x20 SLA+W con o
/// sin ACK, 0x28/0x30 dato enviado, 0x40/0x48 SLA+R, 0x50/0x58 dato recibido con ACK o NACK, 0xF8 nada). Cada acción la atiende el
/// mundo al empezar, por una llamada de I²C como las del ESP32 (<see cref="CosimRecords.CallI2c"/>: inicio de lectura o escritura con
/// la dirección, byte escrito, byte pedido y parada), y TWINT sube cuando acabaría en el bus: 9 periodos de SCL un byte, uno el
/// inicio, con SCL = F_CPU / (16 + 2·TWBR·4^TWPS). SDA y SCL quedan en drenador abierto mientras TWEN. Simplificaciones declaradas:
/// sin modo esclavo, sin pérdida de arbitraje y sin estirar SCL.
/// </summary>
public sealed class AvrTwi : AvrPeripheral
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

    // call: Una llamada síncrona al mundo (tipo, a, b) en el ciclo actual; devuelve el valor.
    public AvrTwi(AvrCore core, int vector, AvrPorts pins, int sda, int scl, Func<uint, uint, uint, uint> call) : base(core)
    {
        (_vector, _pins, _sda, _scl, _call) = (vector, pins, sda, scl, call);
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
        (_twbr, _twsr, _twar, _twdr, _twcr, _twamr, _phase) = (0, 0xF8, 0, 0xFF, 0, 0, Phase.Idle);
        Pins();
        Irq();
        Reschedule(ulong.MaxValue);
    }

    private int BitCycles => 16 + 2 * _twbr * (1 << (2 * (_twsr & 3)));

    private uint Ev(int ev) => (uint)(_address << 8 | ev << 16);

    private void WriteData(byte v)
    {
        // Escribir TWDR con TWINT a 0 (el bus ocupado) pone TWWC y no cambia nada.
        if ((_twcr & 0x80) == 0 && Next != ulong.MaxValue) _twcr |= 0x08;
        else _twdr = v;
    }

    private void WriteControl(byte v)
    {
        bool enabled = (_twcr & 0x04) != 0;
        bool clear = (v & 0x80) != 0;
        // TWINT se borra escribiendo un 1; TWWC solo lo borra la acción siguiente.
        _twcr = (byte)((v & 0x7F & ~0x08) | (clear ? 0 : _twcr & 0x80) | (_twcr & 0x08));
        if (enabled != ((v & 0x04) != 0)) Pins();
        if ((v & 0x04) == 0)
        {
            _phase = Phase.Idle;
            Reschedule(ulong.MaxValue);
            Irq();
            return;
        }
        if (clear) Act();
        Irq();
    }

    private void Act()
    {
        _twcr &= unchecked((byte)~0x08);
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
            _pendingStatus = _phase == Phase.Idle ? (byte)0x08 : (byte)0x10;
            _phase = Phase.Started;
            Starts++;
            Reschedule(Core.Cycle + cycles);
            return;
        }
        switch (_phase)
        {
            case Phase.Started:
            {
                _address = _twdr >> 1;
                _read = (_twdr & 1) != 0;
                uint nack = _call(CosimRecords.CallI2c, Ev(_read ? 0 : 1), 0);
                _pendingStatus = _read ? (nack == 0 ? (byte)0x40 : (byte)0x48) : (nack == 0 ? (byte)0x18 : (byte)0x20);
                _phase = nack == 0 ? (_read ? Phase.Reading : Phase.Writing) : Phase.Address;
                break;
            }
            case Phase.Writing:
            {
                uint nack = _call(CosimRecords.CallI2c, Ev(5), _twdr);
                _pendingStatus = nack == 0 ? (byte)0x28 : (byte)0x30;
                break;
            }
            case Phase.Reading:
            {
                _twdr = (byte)_call(CosimRecords.CallI2c, Ev(6), 0);
                _pendingStatus = (_twcr & 0x40) != 0 ? (byte)0x50 : (byte)0x58;
                break;
            }
            default:
                // Sin transacción (o tras un NACK de la dirección) no hay nada que mandar: el maestro espera su parada.
                return;
        }
        Reschedule(Core.Cycle + 9 * cycles);
    }

    public override void OnEvent(ulong cycle)
    {
        Next = ulong.MaxValue;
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
}
