namespace Unicomp.Core.Rp2040;

/// <summary>
/// El SIO (§2.3.1): CPUID, los GPIO del programa (GPIO_OUT y GPIO_OE con sus SET, CLR y XOR; GPIO_IN), los buzones entre núcleos
/// (8 palabras por sentido, FIFO_ST con VLD, RDY, WOF y ROE, y la IRQ de cada núcleo), los 32 cerrojos, el divisor de cada núcleo
/// (resultado en el acto: CSR.READY siempre a 1) y los dos interpoladores de cada núcleo. Sin alias atómicos (es del propio núcleo).
/// </summary>
public sealed class RpSio(Rp2040Chip chip) : RpPeripheral(chip)
{
    private uint _out, _oe, _hiOut, _hiOe;
    private readonly Queue<uint>[] _rx = [new(), new()];
    private readonly bool[] _wof = new bool[2], _roe = new bool[2];
    private uint _locks;
    private readonly Divider[] _div = [new(), new()];
    private readonly Interp[,] _interp = { { new(0), new(1) }, { new(0), new(1) } };

    public override void Reset()
    {
        (_out, _oe, _hiOut, _hiOe, _locks) = (0, 0, 0, 0, 0);
        foreach (var q in _rx) q.Clear();
        Array.Clear(_wof);
        Array.Clear(_roe);
        foreach (var d in _div) d.Reset();
        foreach (var i in _interp) i.Reset();
    }

    public uint Out => _out;

    public uint Oe => _oe;

    public override uint Read(uint offset) => ReadFor(0, offset);

    public override void Write(uint offset, uint value, uint mask) => WriteFor(0, offset, value);

    public override uint Peek(uint offset) => offset switch
    {
        0x58 => 0,
        _ when offset >= 0x100 => 0,
        _ => ReadFor(0, offset),
    };

    public uint ReadFor(int core, uint offset)
    {
        switch (offset)
        {
            case 0x000: return (uint)core;
            case 0x004: return Chip.Gpio.InputLevels;
            case 0x008: return 0x3E;
            case 0x010: return _out;
            case 0x020: return _oe;
            case 0x030: return _hiOut;
            case 0x040: return _hiOe;
            case 0x050:
                return (_rx[core].Count > 0 ? 1u : 0) | (_rx[1 - core].Count < 8 ? 2u : 0) | (_wof[core] ? 4u : 0) | (_roe[core] ? 8u : 0);
            case 0x058:
                if (_rx[core].Count == 0)
                {
                    _roe[core] = true;
                    Irq(core);
                    return 0;
                }
                uint v = _rx[core].Dequeue();
                Irq(core);
                // Hay sitio otra vez: quien espera para escribir lo ve (el SDK duerme en WFE).
                Chip.Cores[1 - core].SignalEvent();
                return v;
            case 0x05C: return _locks;
            case >= 0x060 and <= 0x078: return _div[core].Read(offset);
            case >= 0x080 and < 0x100: return _interp[core, (offset - 0x80) / 0x40].Read((offset - 0x80) % 0x40);
            case >= 0x100 and < 0x180:
            {
                uint bit = 1u << (int)((offset - 0x100) / 4);
                if ((_locks & bit) != 0) return 0;
                _locks |= bit;
                return bit;
            }
            default: return 0;
        }
    }

    public void WriteFor(int core, uint offset, uint value)
    {
        switch (offset)
        {
            case 0x010: SetOut(value); break;
            case 0x014: SetOut(_out | value); break;
            case 0x018: SetOut(_out & ~value); break;
            case 0x01C: SetOut(_out ^ value); break;
            case 0x020: SetOe(value); break;
            case 0x024: SetOe(_oe | value); break;
            case 0x028: SetOe(_oe & ~value); break;
            case 0x02C: SetOe(_oe ^ value); break;
            case 0x030: _hiOut = value & 0x3F; break;
            case 0x034: _hiOut |= value & 0x3F; break;
            case 0x038: _hiOut &= ~value; break;
            case 0x03C: _hiOut ^= value & 0x3F; break;
            case 0x040: _hiOe = value & 0x3F; break;
            case 0x044: _hiOe |= value & 0x3F; break;
            case 0x048: _hiOe &= ~value; break;
            case 0x04C: _hiOe ^= value & 0x3F; break;
            case 0x050:
                _wof[core] = _roe[core] = false;
                Irq(core);
                break;
            case 0x054: Push(core, value); break;
            case >= 0x060 and <= 0x078: _div[core].Write(offset, value); break;
            case >= 0x080 and < 0x100: _interp[core, (offset - 0x80) / 0x40].Write((offset - 0x80) % 0x40, value); break;
            case >= 0x100 and < 0x180: _locks &= ~(1u << (int)((offset - 0x100) / 4)); break;
        }
    }

    private void SetOut(uint v)
    {
        v &= 0x3FFFFFFF;
        if (v == _out) return;
        _out = v;
        Chip.Gpio.Refresh();
    }

    private void SetOe(uint v)
    {
        v &= 0x3FFFFFFF;
        if (v == _oe) return;
        _oe = v;
        Chip.Gpio.Refresh();
    }

    /// <summary>El núcleo <paramref name="from"/> deja una palabra en el buzón del otro.</summary>
    public void Push(int from, uint value)
    {
        int to = 1 - from;
        if (_rx[to].Count >= 8)
        {
            _wof[from] = true;
            Irq(from);
            return;
        }
        _rx[to].Enqueue(value);
        Irq(to);
        Chip.Cores[to].SignalEvent();
        if (to == 1) Chip.Rom2.LauncherPoll();
    }

    /// <summary>Lo que hay en el buzón de <paramref name="core"/> (la bootrom del núcleo 1 lo lee así).</summary>
    public bool TryPop(int core, out uint value)
    {
        bool ok = _rx[core].TryDequeue(out value);
        if (ok)
        {
            Irq(core);
            Chip.Cores[1 - core].SignalEvent();
        }
        return ok;
    }

    public void Drain(int core)
    {
        _rx[core].Clear();
        Irq(core);
    }

    private void Irq(int core) => Chip.SetIrq(core, Rp2040Chip.IrqSioProc0 + core, _rx[core].Count > 0 || _wof[core] || _roe[core]);

    /// <summary>El divisor de un núcleo (§2.3.1.5): sin signo o con signo según el último registro escrito; entre 0, el resultado de la hoja.</summary>
    private sealed class Divider
    {
        private uint _dividend, _divisor, _quotient, _remainder;
        private bool _signed, _dirty;

        public void Reset() => (_dividend, _divisor, _quotient, _remainder, _signed, _dirty) = (0, 0, 0, 0, false, false);

        public uint Read(uint offset)
        {
            switch (offset)
            {
                case 0x60 or 0x68: return _dividend;
                case 0x64 or 0x6C: return _divisor;
                case 0x70:
                    _dirty = false;
                    return _quotient;
                case 0x74: return _remainder;
                case 0x78: return 1u | (_dirty ? 2u : 0);
                default: return 0;
            }
        }

        public void Write(uint offset, uint value)
        {
            switch (offset)
            {
                case 0x60: (_dividend, _signed) = (value, false); break;
                case 0x64: (_divisor, _signed) = (value, false); break;
                case 0x68: (_dividend, _signed) = (value, true); break;
                case 0x6C: (_divisor, _signed) = (value, true); break;
                case 0x70: _quotient = value; _dirty = true; return;
                case 0x74: _remainder = value; _dirty = true; return;
                default: return;
            }
            _dirty = true;
            if (_divisor == 0)
            {
                _quotient = _signed ? ((int)_dividend < 0 ? 1u : 0xFFFFFFFF) : 0xFFFFFFFF;
                _remainder = _dividend;
            }
            else if (_signed)
            {
                int a = (int)_dividend, b = (int)_divisor;
                if (a == int.MinValue && b == -1) (_quotient, _remainder) = (0x80000000, 0);
                else (_quotient, _remainder) = ((uint)(a / b), (uint)(a % b));
            }
            else (_quotient, _remainder) = (_dividend / _divisor, _dividend % _divisor);
        }
    }

    /// <summary>Un interpolador (§2.3.1.6): dos carriles con desplazamiento, máscara, signo, entradas y resultados cruzados, mezcla y recorte.</summary>
    private sealed class Interp(int number)
    {
        private readonly uint[] _accum = new uint[2], _base = new uint[3], _ctrl = new uint[2];

        public void Reset()
        {
            Array.Clear(_accum);
            Array.Clear(_base);
            Array.Clear(_ctrl);
        }

        private (uint Lane0, uint Lane1, uint Full) Compute()
        {
            var raw = new uint[2];
            var result = new uint[2];
            for (int lane = 0; lane < 2; lane++)
            {
                uint c = _ctrl[lane];
                int shift = (int)(c & 31), lsb = (int)(c >> 5 & 31), msb = (int)(c >> 10 & 31);
                uint input = _accum[(c >> 16 & 1) != 0 ? 1 - lane : lane];
                uint shifted = shift == 0 ? input : input >> shift;
                uint mask = msb >= lsb ? (uint)(((1ul << (msb - lsb + 1)) - 1) << lsb) : 0;
                uint masked = shifted & mask;
                if ((c >> 15 & 1) != 0 && msb < 31 && (masked >> msb & 1) != 0) masked |= ~0u << (msb + 1);
                raw[lane] = masked;
                // ADD_RAW: el resultado del carril lleva la entrada sin desplazar ni enmascarar (no cambia FULL).
                result[lane] = ((c >> 18 & 1) != 0 ? input : masked) | (c >> 19 & 3) << 28;
            }
            uint l0 = result[0] + _base[0], l1 = result[1] + _base[1];
            if ((_ctrl[0] >> 21 & 1) != 0 && number == 0)
            {
                // Mezcla: carril 1 = BASE0 + (BASE1 − BASE0)·alfa/256, con alfa los 8 bits bajos del carril 1.
                uint alpha = raw[1] & 0xFF;
                bool signed = (_ctrl[1] >> 15 & 1) != 0;
                l1 = signed
                    ? (uint)((int)_base[0] + (int)(((long)(int)_base[1] - (int)_base[0]) * alpha >> 8))
                    : (uint)(_base[0] + (uint)(((ulong)(_base[1] - _base[0]) * alpha) >> 8));
                l0 = _base[0] + raw[0];
            }
            if ((_ctrl[0] >> 22 & 1) != 0 && number == 1)
            {
                bool signed = (_ctrl[0] >> 15 & 1) != 0;
                l0 = signed ? (uint)Math.Clamp((int)raw[0], (int)_base[0], (int)_base[1]) : Math.Clamp(raw[0], _base[0], _base[1]);
            }
            if ((_ctrl[0] >> 17 & 1) != 0) (l0, l1) = (l1, l0);
            uint full = _base[2] + raw[0] + raw[1];
            return (l0, l1, full);
        }

        public uint Read(uint offset)
        {
            var (l0, l1, full) = Compute();
            switch (offset)
            {
                case 0x00: return _accum[0];
                case 0x04: return _accum[1];
                case 0x08: return _base[0];
                case 0x0C: return _base[1];
                case 0x10: return _base[2];
                case 0x14: Write(0x00, l0); Write(0x04, l1); return l0;
                case 0x18: Write(0x00, l0); Write(0x04, l1); return l1;
                case 0x1C: Write(0x00, l0); Write(0x04, l1); return full;
                case 0x20: return l0;
                case 0x24: return l1;
                case 0x28: return full;
                case 0x2C: return _ctrl[0];
                case 0x30: return _ctrl[1];
                default: return 0;
            }
        }

        public void Write(uint offset, uint value)
        {
            switch (offset)
            {
                case 0x00: _accum[0] = value; break;
                case 0x04: _accum[1] = value; break;
                case 0x08: _base[0] = value; break;
                case 0x0C: _base[1] = value; break;
                case 0x10: _base[2] = value; break;
                case 0x2C: _ctrl[0] = value & 0x7FFFFF; break;
                case 0x30: _ctrl[1] = value & 0x1FFFFF; break;
                case 0x34: _accum[0] += value; break;
                case 0x38: _accum[1] += value; break;
                case 0x3C: _base[0] = value & 0xFFFF; _base[1] = value >> 16; break;
            }
        }
    }
}
