// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El DMA (§2.5): 12 canales con READ_ADDR, WRITE_ADDR, TRANS_COUNT y CTRL en sus cuatro alias (el último registro de cada alias
/// dispara), tamaños de 1, 2 y 4 bytes con incremento, anillo (RING_SIZE, RING_SEL), encadenado (CHAIN_TO), IRQ_QUIET, BSWAP,
/// MULTI_CHAN_TRIGGER, CHAN_ABORT, los cuatro temporizadores de ritmo y las IRQ DMA_IRQ_0/1. El ritmo de cada transferencia lo da su
/// DREQ (FIFO de PIO, SPI, UART, I²C y ADC con sitio o con datos; 0x3F, sin ritmo): un canal con su DREQ abierto copia en el acto y
/// espera a que el periférico vuelva a pedir. Simplificaciones declaradas: sin el sniffer (CRC) y sin el coste de ciclos del bus.
/// </summary>
public sealed class RpDma : RpPeripheral
{
    private sealed class Channel
    {
        public uint Read, Write, Count, Reload, Ctrl;
        public bool Busy;
    }

    private readonly Channel[] _ch = new Channel[12];
    private uint _intr, _sniffCtrl, _sniffData;
    private readonly uint[] _inte = new uint[2], _intf = new uint[2], _timer = new uint[4];
    private bool _running;

    public RpDma(Rp2040Chip chip) : base(chip)
    {
        for (int i = 0; i < 12; i++) _ch[i] = new Channel();
    }

    public override void Reset()
    {
        for (int i = 0; i < 12; i++) _ch[i] = new Channel();
        (_intr, _sniffCtrl, _sniffData) = (0, 0, 0);
        Array.Clear(_inte);
        Array.Clear(_intf);
        Array.Clear(_timer);
        Irqs();
    }

    private static uint CtrlRead(Channel c) => (c.Ctrl & ~(1u << 24)) | (c.Busy ? 1u << 24 : 0);

    public override uint Read(uint offset)
    {
        if (offset < 0x300)
        {
            var c = _ch[offset / 0x40];
            return (offset % 0x40) switch
            {
                0x00 or 0x14 or 0x28 or 0x3C => c.Read,
                0x04 or 0x18 or 0x2C or 0x34 => c.Write,
                0x08 or 0x1C or 0x24 or 0x38 => c.Count,
                _ => CtrlRead(c),
            };
        }
        return offset switch
        {
            0x400 => _intr,
            0x404 => _inte[0],
            0x408 => _intf[0],
            0x40C => (_intr & _inte[0]) | _intf[0],
            0x414 => _inte[1],
            0x418 => _intf[1],
            0x41C => (_intr & _inte[1]) | _intf[1],
            >= 0x420 and <= 0x42C => _timer[(offset - 0x420) / 4],
            0x434 => _sniffCtrl,
            0x438 => SniffOut(),
            0x448 => 12,
            >= 0x800 and < 0xB00 when (offset & 0x3F) == 0x04 => _ch[(offset - 0x800) / 0x40].Reload,
            _ => 0,
        };
    }

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset < 0x300)
        {
            int n = (int)(offset / 0x40);
            var c = _ch[n];
            uint reg = offset % 0x40;
            bool trigger = reg is 0x0C or 0x1C or 0x2C or 0x3C;
            switch (reg)
            {
                case 0x00 or 0x14 or 0x28 or 0x3C: c.Read = Merge(c.Read, value, mask); break;
                case 0x04 or 0x18 or 0x2C or 0x34: c.Write = Merge(c.Write, value, mask); break;
                case 0x08 or 0x1C or 0x24 or 0x38:
                    c.Reload = Merge(c.Reload, value, mask);
                    if (!c.Busy) c.Count = c.Reload;
                    break;
                default:
                {
                    uint v = Merge(c.Ctrl, value, mask);
                    // Los bits de error se borran escribiendo 1.
                    c.Ctrl = (v & 0x00FFFFFF) | (c.Ctrl & 0xE0000000 & ~(value & mask & 0x60000000));
                    break;
                }
            }
            // Un disparo con valor nulo en el registro que dispara es el «null trigger»: no arranca nada; con IRQ_QUIET, es el que levanta
            // la interrupción del fin de la cadena (§2.5.2.3).
            if (trigger && value != 0) Trigger(n);
            else if (trigger && (c.Ctrl & 1u << 21) != 0)
            {
                _intr |= 1u << n;
                Irqs();
            }
            return;
        }
        switch (offset)
        {
            case 0x400: _intr = ClearOnOne(_intr, value, mask) & 0xFFF; Irqs(); break;
            case 0x404: _inte[0] = Merge(_inte[0], value, mask) & 0xFFF; Irqs(); break;
            case 0x408: _intf[0] = Merge(_intf[0], value, mask) & 0xFFF; Irqs(); break;
            case 0x40C: _intr = ClearOnOne(_intr, value, mask) & 0xFFF; Irqs(); break;
            case 0x414: _inte[1] = Merge(_inte[1], value, mask) & 0xFFF; Irqs(); break;
            case 0x418: _intf[1] = Merge(_intf[1], value, mask) & 0xFFF; Irqs(); break;
            case 0x41C: _intr = ClearOnOne(_intr, value, mask) & 0xFFF; Irqs(); break;
            case >= 0x420 and <= 0x42C:
            {
                int k = (int)(offset - 0x420) / 4;
                _timer[k] = Merge(_timer[k], value, mask);
                (_timerFrom[k], _timerUsed[k]) = (Chip.NowPs, 0);
                break;
            }
            case 0x430:
            {
                uint v = Merge(0, value, mask);
                for (int i = 0; i < 12; i++)
                    if ((v >> i & 1) != 0) Trigger(i);
                break;
            }
            case 0x434: _sniffCtrl = Merge(_sniffCtrl, value, mask) & 0xFFF; break;
            case 0x438: _sniffData = Merge(_sniffData, value, mask); break;
            case 0x444:
            {
                uint v = Merge(0, value, mask);
                for (int i = 0; i < 12; i++)
                    if ((v >> i & 1) != 0) _ch[i].Busy = false;
                break;
            }
        }
    }

    private void Trigger(int n)
    {
        var c = _ch[n];
        // Un disparo a un canal ocupado no hace nada (§2.5.2).
        if ((c.Ctrl & 1) == 0 || c.Busy) return;
        c.Count = c.Reload;
        c.Busy = c.Count > 0;
        if (!c.Busy)
        {
            Finish(n);
            return;
        }
        Poll();
    }

    /// <summary>Un periférico cambió el estado de sus DREQ (o se disparó un canal): los canales que pueden, copian.</summary>
    public void Poll()
    {
        if (_running) return;
        _running = true;
        try
        {
            bool any = true;
            for (int guard = 0; any && guard < 1_000_000; guard++)
            {
                any = false;
                for (int n = 0; n < 12; n++)
                {
                    var c = _ch[n];
                    if (!c.Busy || (c.Ctrl & 1) == 0) continue;
                    int sel = (int)(c.Ctrl >> 15 & 0x3F);
                    if (!Dreq(sel))
                    {
                        Wait(sel);
                        continue;
                    }
                    Consume(sel);
                    Transfer(n);
                    any = true;
                }
            }
        }
        finally
        {
            _running = false;
        }
    }

    private bool Dreq(int sel) => sel switch
    {
        >= 0 and <= 3 => Chip.Pios[0].TxReady(sel),
        >= 4 and <= 7 => Chip.Pios[0].RxReady(sel - 4),
        >= 8 and <= 11 => Chip.Pios[1].TxReady(sel - 8),
        >= 12 and <= 15 => Chip.Pios[1].RxReady(sel - 12),
        16 => Chip.Spis[0].TxReady,
        17 => Chip.Spis[0].RxReady,
        18 => Chip.Spis[1].TxReady,
        19 => Chip.Spis[1].RxReady,
        20 => Chip.Uarts[0].TxReady,
        21 => Chip.Uarts[0].RxReady,
        22 => Chip.Uarts[1].TxReady,
        23 => Chip.Uarts[1].RxReady,
        32 => Chip.I2cs[0].TxReady,
        33 => Chip.I2cs[0].RxReady,
        34 => Chip.I2cs[1].TxReady,
        35 => Chip.I2cs[1].RxReady,
        >= 24 and <= 31 => Chip.Pwm.WrapReady(sel - 24),
        36 => Chip.Adc.DmaReady,
        37 => Chip.Xip.StreamReady,
        0x3F => true,
        >= 0x3B and <= 0x3E => TimerAvailable(sel - 0x3B) > 0,
        _ => false,
    };

    private void Consume(int sel)
    {
        if (sel is >= 24 and <= 31) Chip.Pwm.ConsumeWrap(sel - 24);
        else if (sel is >= 0x3B and <= 0x3E) _timerUsed[sel - 0x3B]++;
    }

    /// <summary>Un canal espera a su DREQ: los que dependen del tiempo (PWM, temporizadores) se despiertan solos.</summary>
    private void Wait(int sel)
    {
        if (sel is >= 24 and <= 31) Chip.Pwm.WakeDmaAtWrap(sel - 24);
        else if (sel is >= 0x3B and <= 0x3E)
        {
            int k = sel - 0x3B;
            uint x = _timer[k] >> 16, y = _timer[k] & 0xFFFF;
            if (x == 0 || y == 0) return;
            // El instante del DREQ siguiente: (usados + 1)·Y/X ciclos de clk_sys desde que se puso el temporizador.
            ulong cycles = (ulong)Math.Ceiling((_timerUsed[k] + 1) * (double)y / x);
            _timerEvents[k] ??= new RpEvent(Chip, _ => Poll());
            // Un ns de margen: el paso de ciclos a ps redondea hacia abajo y el DREQ aún no estaría (y se rearmaría en el mismo instante).
            _timerEvents[k]!.Arm(Math.Max(Chip.NowPs + 1000, _timerFrom[k] + RpClocks.Ps(cycles, Chip.Clocks.SysHz) + 1000));
        }
    }

    private readonly ulong[] _timerFrom = new ulong[4], _timerUsed = new ulong[4];
    private readonly RpEvent?[] _timerEvents = new RpEvent?[4];

    /// <summary>DREQ disponibles del temporizador k: X/Y por ciclo de clk_sys desde que se escribió (§2.5.5.2).</summary>
    private long TimerAvailable(int k)
    {
        uint x = _timer[k] >> 16, y = _timer[k] & 0xFFFF;
        if (x == 0 || y == 0) return 0;
        ulong cycles = (ulong)((UInt128)(Chip.NowPs - _timerFrom[k]) * Chip.Clocks.SysHz / 1_000_000_000_000);
        return (long)((UInt128)cycles * x / y) - (long)_timerUsed[k];
    }

    private void Transfer(int n)
    {
        var c = _ch[n];
        int size = 1 << (int)(c.Ctrl >> 2 & 3);
        var core = Chip.Core0;
        Chip.InDma = true;
        uint v = size switch
        {
            1 => Chip.Read8(core, c.Read),
            2 => Chip.Read16(core, c.Read & ~1u),
            _ => Chip.Read32(core, c.Read & ~3u),
        };
        if ((c.Ctrl & 1u << 22) != 0)
            v = size switch { 2 => (uint)((v & 0xFF) << 8 | (v >> 8 & 0xFF)), 4 => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(v), _ => v };
        Chip.InDma = false;
        switch (size)
        {
            case 1: Chip.Write8(core, c.Write, (byte)v); break;
            case 2: Chip.Write16(core, c.Write & ~1u, (ushort)v); break;
            default: Chip.Write32(core, c.Write & ~3u, v); break;
        }
        int ring = (int)(c.Ctrl >> 6 & 0xF);
        bool ringWrite = (c.Ctrl & 1u << 10) != 0;
        if ((_sniffCtrl & 1) != 0 && (c.Ctrl & 1u << 23) != 0 && (_sniffCtrl >> 1 & 0xF) == n) Sniff(v, size);
        if ((c.Ctrl & 1u << 4) != 0) c.Read = Step(c.Read, size, ring != 0 && !ringWrite ? ring : 0);
        if ((c.Ctrl & 1u << 5) != 0) c.Write = Step(c.Write, size, ring != 0 && ringWrite ? ring : 0);
        if (--c.Count == 0)
        {
            c.Busy = false;
            Finish(n);
        }
    }

    /// <summary>
    /// El sniffer (§2.5.5.4) con lo que copia su canal: los bytes de cada transferencia en el orden de la memoria (BSWAP los da la vuelta), por
    /// CRC-32 (0x04C11DB7, de MSB a LSB; CALC 1 con cada byte al revés), CRC-16-CCITT (0x1021; CALC 3 al revés), paridad (0xE) o suma (0xF).
    /// </summary>
    private void Sniff(uint value, int size)
    {
        int calc = (int)(_sniffCtrl >> 5 & 0xF);
        if ((_sniffCtrl & 1u << 9) != 0)
            value = size switch { 2 => (value & 0xFF) << 8 | (value >> 8 & 0xFF), 4 => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(value), _ => value };
        switch (calc)
        {
            case 0xE:
                _sniffData ^= (uint)System.Numerics.BitOperations.PopCount(size == 4 ? value : value & ((1u << 8 * size) - 1)) & 1;
                return;
            case 0xF:
                _sniffData += size == 4 ? value : value & ((1u << 8 * size) - 1);
                return;
        }
        for (int i = 0; i < size; i++)
        {
            uint b = value >> 8 * i & 0xFF;
            if (calc is 1 or 3) b = BitOps.Reverse(b) >> 24;
            if (calc is 0 or 1)
            {
                _sniffData ^= b << 24;
                for (int k = 0; k < 8; k++) _sniffData = (_sniffData & 0x80000000) != 0 ? _sniffData << 1 ^ 0x04C11DB7 : _sniffData << 1;
            }
            else if (calc is 2 or 3)
            {
                uint crc = (_sniffData & 0xFFFF) ^ b << 8;
                for (int k = 0; k < 8; k++) crc = (crc & 0x8000) != 0 ? (crc << 1 ^ 0x1021) & 0xFFFF : crc << 1 & 0xFFFF;
                _sniffData = (_sniffData & 0xFFFF0000) | crc;
            }
        }
    }

    /// <summary>SNIFF_DATA al leerlo: OUT_REV da la vuelta a los 32 bits y OUT_INV los invierte, sea cual sea el cálculo (§2.5.7).</summary>
    private uint SniffOut()
    {
        uint v = _sniffData;
        if ((_sniffCtrl & 1u << 10) != 0) v = BitOps.Reverse(v);
        if ((_sniffCtrl & 1u << 11) != 0) v = ~v;
        return v;
    }

    private static uint Step(uint address, int size, int ring)
    {
        uint next = address + (uint)size;
        if (ring == 0) return next;
        uint m = (1u << ring) - 1;
        return (address & ~m) | (next & m);
    }

    private void Finish(int n)
    {
        var c = _ch[n];
        if ((c.Ctrl & 1u << 21) == 0)
        {
            _intr |= 1u << n;
            Irqs();
        }
        int chain = (int)(c.Ctrl >> 11 & 0xF);
        if (chain != n) Trigger(chain);
    }

    private void Irqs()
    {
        // INTS: primero la máscara y después el forzado («after masking & forcing»).
        Chip.SetIrq(Rp2040Chip.IrqDma0, ((_intr & _inte[0]) | _intf[0]) != 0);
        Chip.SetIrq(Rp2040Chip.IrqDma0 + 1, ((_intr & _inte[1]) | _intf[1]) != 0);
    }
}
