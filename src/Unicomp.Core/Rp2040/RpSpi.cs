using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// Un SPI PL022 (§4.4) en modo maestro: FIFO de 8 en cada sentido, tramas de 4 a 16 bits a clk_peri / (CPSDVSR·(1 + SCR)). Cada
/// trama la contesta el dispositivo del mundo con el CS bajo por la llamada de SPI (<see cref="CosimRecords.CallSpi"/>, con los
/// pines SCK, TX y RX para comprobar el cableado) al empezar, y su respuesta entra en la FIFO de recepción al acabar. Las de más de
/// 8 bits van en dos llamadas (primero el byte alto). Simplificaciones declaradas: sin modo esclavo y sin los formatos TI y
/// Microwire (avisan).
/// </summary>
public sealed class RpSpi : RpPeripheral
{
    private readonly int _index;
    private readonly Queue<ushort> _tx = new(), _rx = new();
    private uint _cr0, _cr1, _cpsr, _imsc, _ris, _dmacr;
    private bool _busy;
    private ushort _reply;
    private readonly RpEvent _done;

    public RpSpi(Rp2040Chip chip, int index) : base(chip)
    {
        _index = index;
        _done = new RpEvent(chip, _ => Done());
    }

    public int Transfers { get; private set; }

    public override void Reset()
    {
        _tx.Clear();
        _rx.Clear();
        _done.Cancel();
        (_cr0, _cr1, _cpsr, _imsc, _ris, _dmacr, _busy) = (0, 0, 0, 0, 0, 0, false);
        Irq();
        Chip.Gpio.Refresh();
    }

    private bool Enabled => (_cr1 & 2) != 0;

    private bool Master => (_cr1 & 4) == 0;

    private int Bits => (int)(_cr0 & 0xF) + 1;

    public bool TxReady => _tx.Count < 8;

    public bool RxReady => _rx.Count > 0;

    public RpPinDrive PinDrive(int role) => role switch
    {
        1 => new RpPinDrive(!_busy, Enabled && Master),
        2 => new RpPinDrive((_cr0 & 0x40) != 0, Enabled && Master),
        3 => new RpPinDrive(false, Enabled && Master && (_cr1 & 8) == 0),
        _ => default,
    };

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x000: return _cr0;
            case 0x004: return _cr1;
            case 0x008:
            {
                if (_rx.Count == 0) return 0;
                ushort v = _rx.Dequeue();
                Levels();
                return v;
            }
            case 0x00C:
                return (_tx.Count == 0 ? 1u : 0) | (_tx.Count < 8 ? 2u : 0) | (_rx.Count > 0 ? 4u : 0) | (_rx.Count >= 8 ? 8u : 0) | (_busy || _tx.Count > 0 ? 16u : 0);
            case 0x010: return _cpsr;
            case 0x014: return _imsc;
            case 0x018: return _ris;
            case 0x01C: return _ris & _imsc;
            case 0x024: return _dmacr;
            case 0xFE0: return 0x22;
            case 0xFE4: return 0x10;
            case 0xFE8: return 0x34;
            case 0xFF0: return 0x0D;
            case 0xFF4: return 0xF0;
            case 0xFF8: return 0x05;
            case 0xFFC: return 0xB1;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset == 8 ? (_rx.Count > 0 ? _rx.Peek() : 0u) : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x000:
                _cr0 = Merge(_cr0, value, mask) & 0xFFFF;
                Chip.Gpio.Refresh();
                break;
            case 0x004:
                _cr1 = Merge(_cr1, value, mask) & 0xF;
                if (!Master && Enabled) Chip.Notice($"El SPI{_index} del RP2040 en modo esclavo no está emulado");
                Chip.Gpio.Refresh();
                Kick();
                break;
            case 0x008:
                if (_tx.Count < 8) _tx.Enqueue((ushort)(value & ((1u << Bits) - 1)));
                Levels();
                Kick();
                break;
            case 0x010: _cpsr = Merge(_cpsr, value, mask) & 0xFE; break;
            case 0x014: _imsc = Merge(_imsc, value, mask) & 0xF; Irq(); break;
            case 0x020: _ris = ClearOnOne(_ris, value & 3, mask) & 0xF; Irq(); break;
            case 0x024: _dmacr = Merge(_dmacr, value, mask) & 3; break;
        }
    }

    private ulong FramePs
    {
        get
        {
            ulong div = Math.Max(2u, _cpsr) * (1 + (_cr0 >> 8 & 0xFF));
            return RpClocks.Ps((ulong)Bits * div, Math.Max(1, Chip.Clocks.PeriHz));
        }
    }

    private int RolePin(int role)
    {
        for (int pin = 0; pin < RpGpio.Pins; pin++)
            if (Chip.Gpio.Function(pin) == RpGpio.FuncSpi && (pin >> 3 & 1) == _index && (pin & 3) == role) return pin;
        return -1;
    }

    private void Kick()
    {
        if (_busy || _tx.Count == 0 || !Enabled || !Master) return;
        if ((_cr0 >> 4 & 3) != 0) Chip.Notice($"El SPI{_index} del RP2040 usa el formato TI o Microwire, que no está emulado: va como Motorola");
        ushort word = _tx.Dequeue();
        _busy = true;
        int sck = RolePin(2), mosi = RolePin(3), miso = RolePin(0);
        uint Call(byte b) => Chip.Host.BusCall(Chip.NowNs, CosimRecords.CallSpi, 0, b | (uint)(sck + 1) << 8 | (uint)(mosi + 1) << 16 | (uint)(miso + 1) << 24);
        _reply = Bits > 8
            ? (ushort)(((Call((byte)(word >> 8)) & 0xFF) << 8 | (Call((byte)word) & 0xFF)) & ((1 << Bits) - 1))
            : (ushort)(Call((byte)word) & 0xFF & ((1 << Bits) - 1));
        Transfers++;
        Levels();
        _done.Arm(Chip.NowPs + FramePs);
    }

    private void Done()
    {
        _busy = false;
        if (_rx.Count < 8) _rx.Enqueue(_reply);
        else _ris |= 1;
        Levels();
        Kick();
    }

    private void Levels()
    {
        if (_rx.Count >= 4) _ris |= 4; else _ris &= ~4u;
        if (_tx.Count <= 4) _ris |= 8; else _ris &= ~8u;
        Irq();
        if ((_dmacr & 3) != 0) Chip.Dma.Poll();
    }

    private void Irq() => Chip.SetIrq(Rp2040Chip.IrqSpi0 + _index, (_ris & _imsc) != 0);
}
