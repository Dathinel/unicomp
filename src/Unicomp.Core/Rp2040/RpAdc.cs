// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El ADC de 12 bits (§4.9): cuatro entradas (GP26–GP29) y el sensor de temperatura (canal 4, con TS_EN: V = 0,706 − (T − 27)·0,001721),
/// 96 ciclos de clk_adc por conversión (2 µs a 48 MHz), START_ONCE y START_MANY con DIV, el turno rotatorio de RROBIN, la FIFO de 4
/// con SHIFT, umbral, UNDER y OVER, y ADC_IRQ_FIFO. La tensión sale de la pista analógica del mundo con ADC_VREF de su fila de
/// alimentación. Simplificación declarada: sin el ruido ni los errores de linealidad del ADC real (ni el erratum E11).
/// </summary>
public sealed class RpAdc : RpPeripheral
{
    private uint _cs, _result, _fcs, _div, _inte, _intf;
    private readonly Queue<ushort> _fifo = new();
    private readonly RpEvent _done;

    public RpAdc(Rp2040Chip chip) : base(chip) => _done = new RpEvent(chip, _ => Done());

    public ulong Conversions { get; private set; }

    public bool FifoReady => _fifo.Count > 0;

    /// <summary>DREQ del DMA: FCS.DREQ_EN y la FIFO en su umbral (§4.9.2.5).</summary>
    public bool DmaReady => (_fcs & 8) != 0 && Level();

    public override void Reset()
    {
        _done.Cancel();
        _fifo.Clear();
        (_cs, _result, _fcs, _div, _inte, _intf) = (0, 0, 0, 0, 0, 0);
        Irq();
    }

    private int Channel => (int)(_cs >> 12 & 7);

    private ulong ConversionPs => RpClocks.Ps(96, Chip.Clocks.AdcHz == 0 ? 48_000_000 : Chip.Clocks.AdcHz);

    /// <summary>La lectura de un canal en este instante (para las pruebas también).</summary>
    public ushort Sample(int channel)
    {
        ulong ns = Chip.NowNs;
        double vref = Chip.Host.Analog(4, ns);
        if (!double.IsFinite(vref) || vref < 0.5) vref = 3.3;
        double v = channel switch
        {
            < 4 => Chip.Host.Analog(channel, ns),
            4 when (_cs & 2) != 0 => 0.706 - (Chip.Host.TemperatureC - 27) * 0.001721,
            _ => 0,
        };
        if (!double.IsFinite(v)) v = 0;
        return (ushort)Math.Clamp((int)Math.Round(v / vref * 4096), 0, 4095);
    }

    private void Start()
    {
        if ((_cs & 1) == 0 || _done.Armed) return;
        _cs &= ~(1u << 8);
        ulong period = ConversionPs;
        if ((_cs & 8) != 0 && (_div >> 8) > 0)
            period = Math.Max(period, RpClocks.Ps((1 + (_div >> 8)) * 256 + (_div & 0xFF), (Chip.Clocks.AdcHz == 0 ? 48_000_000 : Chip.Clocks.AdcHz) * 256));
        _done.Arm(Chip.NowPs + period);
    }

    private void Done()
    {
        _result = Sample(Channel);
        Conversions++;
        _cs |= 1u << 8;
        if ((_fcs & 1) != 0)
        {
            ushort v = (ushort)((_fcs & 2) != 0 ? _result >> 4 : _result);
            if (_fifo.Count < 4) _fifo.Enqueue(v);
            else _fcs |= 1u << 11;
        }
        // RROBIN: el siguiente canal habilitado tras el de ahora.
        uint rr = _cs >> 16 & 0x1F;
        if (rr != 0)
        {
            int ch = Channel;
            for (int i = 1; i <= 5; i++)
            {
                int next = (ch + i) % 5;
                if ((rr >> next & 1) != 0)
                {
                    _cs = (_cs & ~(7u << 12)) | (uint)next << 12;
                    break;
                }
            }
        }
        Irq();
        if ((_fcs & 8) != 0) Chip.Dma.Poll();
        if ((_cs & 8) != 0) Start();
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x00: return _cs;
            case 0x04: return _result;
            case 0x08:
                return (_fcs & 0x0F000C0F) | (_fifo.Count == 0 ? 1u << 8 : 0) | (_fifo.Count >= 4 ? 1u << 9 : 0) | (uint)_fifo.Count << 16;
            case 0x0C:
                if (_fifo.Count == 0)
                {
                    _fcs |= 1u << 10;
                    return 0;
                }
                uint v = _fifo.Dequeue();
                Irq();
                return v;
            case 0x10: return _div;
            case 0x14: return Level() ? 1u : 0;
            case 0x18: return _inte;
            case 0x1C: return _intf;
            case 0x20: return ((Level() ? 1u : 0) & _inte) | _intf;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset == 0x0C ? (_fifo.Count > 0 ? _fifo.Peek() : 0u) : Read(offset);

    private bool Level() => _fifo.Count > 0 && _fifo.Count >= (int)(_fcs >> 24 & 0xF);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x00:
            {
                uint v = Merge(_cs, value, mask);
                _cs = (v & 0x1F770B) | (_cs & 0x100);
                if ((v & 4) != 0 || (_cs & 8) != 0) Start();
                if ((_cs & 8) == 0 && (v & 4) == 0 && _done.Armed && (v & 1) == 0) _done.Cancel();
                if ((_cs & 1) != 0 && !_done.Armed) _cs |= 1u << 8;
                break;
            }
            case 0x08:
            {
                uint v = Merge(_fcs, value, mask);
                _fcs = (v & 0x0F00000F) | (_fcs & 0xC00 & ~(v & mask & 0xC00));
                Irq();
                break;
            }
            case 0x10: _div = Merge(_div, value, mask) & 0xFFFFFF; break;
            case 0x18: _inte = Merge(_inte, value, mask) & 1; Irq(); break;
            case 0x1C: _intf = Merge(_intf, value, mask) & 1; Irq(); break;
        }
    }

    private void Irq() => Chip.SetIrq(Rp2040Chip.IrqAdcFifo, (((Level() ? 1u : 0) & _inte) | _intf) != 0);
}
