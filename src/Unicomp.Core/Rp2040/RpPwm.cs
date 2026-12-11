// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El PWM (§4.5): ocho porciones con contador de 16 bits a clk_sys / (INT + FRAC/16), TOP, CC de los canales A y B, fase correcta,
/// inversión, PH_ADV/PH_RET, la entrada B como puerta o contador de flancos (DIVMODE) y la IRQ de vuelta (PWM_IRQ_WRAP). Hacia el
/// mundo sale el descriptor de cada pin (periodo y alto), no los flancos; el nivel del pin es el de un ciclo de trabajo ≥ 50 %.
/// f = f_sys / ((TOP + 1)·(PH_CORRECT + 1)·DIV).
/// </summary>
public sealed class RpPwm : RpPeripheral
{
    private sealed class Slice
    {
        public uint Csr, Div = 0x10, Cc, Top = 0xFFFF;
        public ulong StartPs;
        public uint StartCtr;
        public ulong Counted;
        // Vueltas contadas hasta StartPs, la marca de INTR (vueltas ya vistas) y la del DREQ del DMA.
        public ulong Wraps, IntrMark, DmaMark;
    }

    private readonly Slice[] _s = new Slice[8];
    private uint _intr, _inte, _intf;
    private readonly RpEvent[] _wrap = new RpEvent[8];
    private readonly PwmDescriptor?[] _sent = new PwmDescriptor?[RpGpio.Pins];

    public RpPwm(Rp2040Chip chip) : base(chip)
    {
        for (int i = 0; i < 8; i++)
        {
            _s[i] = new Slice();
            int n = i;
            _wrap[i] = new RpEvent(chip, _ => Wrapped(n));
        }
    }

    public override void Reset()
    {
        for (int i = 0; i < 8; i++)
        {
            _s[i] = new Slice();
            _wrap[i].Cancel();
        }
        (_intr, _inte, _intf) = (0, 0, 0);
        Irq();
        Chip.Gpio.Refresh();
    }

    private static uint Div16(Slice s)
    {
        uint integer = s.Div >> 4 & 0xFF;
        return (integer == 0 ? 256u : integer) * 16 + (s.Div & 0xF);
    }

    private static bool Running(Slice s) => (s.Csr & 1) != 0 && (s.Csr >> 4 & 3) == 0;

    private static ulong Period(Slice s) => ((ulong)s.Top + 1) * ((s.Csr & 2) != 0 ? 2ul : 1ul);

    private ulong TicksSince(Slice s, ulong ps) => (ulong)((UInt128)(ps - s.StartPs) * Chip.Clocks.SysHz * 16 / ((UInt128)1_000_000_000_000 * Div16(s)));

    private ulong PsOfTicks(Slice s, ulong ticks) => (ulong)((UInt128)ticks * Div16(s) * 1_000_000_000_000 / ((UInt128)Chip.Clocks.SysHz * 16));

    /// <summary>La posición en el periodo (0 … Period − 1) de ahora.</summary>
    private ulong Position(Slice s)
    {
        ulong p = Period(s);
        ulong t = s.StartCtr + (Running(s) ? TicksSince(s, Chip.NowPs) : 0) + s.Counted;
        return t % p;
    }

    private uint Counter(Slice s)
    {
        ulong pos = Position(s);
        if ((s.Csr & 2) == 0) return (uint)pos;
        return pos <= s.Top ? (uint)pos : (uint)(Period(s) - 1 - pos);
    }

    /// <summary>Vueltas del contador desde que se encendió el chip (las de antes de cada cambio, más las de ahora).</summary>
    private ulong WrapCount(Slice s) => s.Wraps + (s.StartCtr + (Running(s) ? TicksSince(s, Chip.NowPs) : 0) + s.Counted) / Period(s);

    private void Rebase(Slice s)
    {
        s.Wraps = WrapCount(s);
        s.StartCtr = (uint)Position(s);
        s.Counted = 0;
        s.StartPs = Chip.NowPs;
    }

    private static (ulong High, ulong Period) Duty(Slice s, int channel)
    {
        uint cc = channel == 0 ? s.Cc & 0xFFFF : s.Cc >> 16;
        ulong period = Period(s), high = Math.Min(cc, (ulong)s.Top + 1) * ((s.Csr & 2) != 0 ? 2ul : 1ul);
        bool inv = (s.Csr >> (2 + channel) & 1) != 0;
        return (inv ? period - high : high, period);
    }

    public RpPinDrive PinDrive(int slice, int channel)
    {
        var s = _s[slice];
        var (high, period) = Duty(s, channel);
        bool level = (s.Csr & 1) != 0 ? high * 2 >= period : (s.Csr >> (2 + channel) & 1) != 0;
        return new RpPinDrive(level, channel == 0 || (s.Csr >> 4 & 3) == 0);
    }

    /// <summary>Manda al mundo el descriptor de cada pin con función PWM que cambió (y el final de los que dejaron de serlo).</summary>
    public void Publish()
    {
        for (int pin = 0; pin < RpGpio.Pins; pin++)
        {
            PwmDescriptor? d = null;
            if (Chip.Gpio.Function(pin) == RpGpio.FuncPwm)
            {
                int slice = pin >> 1 & 7, ch = pin & 1;
                var s = _s[slice];
                if ((s.Csr & 1) != 0 && (ch == 0 || (s.Csr >> 4 & 3) == 0))
                {
                    var (high, period) = Duty(s, ch);
                    ulong tickPs = PsOfTicks(s, 1);
                    d = new PwmDescriptor(pin, slice * 2 + ch, false, period * tickPs, high * tickPs, 0, (uint)Math.Max(1, (int)Math.Ceiling(Math.Log2(s.Top + 1.0))), 1);
                }
            }
            if (d is null && _sent[pin] is { } was && was.Active)
            {
                _sent[pin] = was with { Flags = 0, HighPs = 0 };
                Chip.Host.Pwm(Chip.NowNs, _sent[pin]!.Value);
            }
            else if (d is { } nd && _sent[pin] != nd)
            {
                _sent[pin] = nd;
                Chip.Host.Pwm(Chip.NowNs, nd);
            }
        }
    }

    public override uint Read(uint offset)
    {
        if (offset < 0xA0)
        {
            var s = _s[offset / 0x14];
            return (offset % 0x14) switch
            {
                0x00 => s.Csr,
                0x04 => s.Div,
                0x08 => Counter(s),
                0x0C => s.Cc,
                _ => s.Top,
            };
        }
        return offset switch
        {
            0xA0 => Enables(),
            0xA4 => Intr(),
            0xA8 => _inte,
            0xAC => _intf,
            0xB0 => (Intr() & _inte) | _intf,
            _ => 0,
        };
    }

    /// <summary>INTR (§4.5) es el estado crudo: la porción dio la vuelta desde que se borró, haya o no IRQ.</summary>
    private uint Intr()
    {
        uint v = _intr;
        for (int i = 0; i < 8; i++)
            if (WrapCount(_s[i]) > _s[i].IntrMark) v |= 1u << i;
        return v;
    }

    /// <summary>DREQ_PWM_WRAPn: una transferencia por vuelta de la porción.</summary>
    public bool WrapReady(int n) => WrapCount(_s[n]) > _s[n].DmaMark;

    public void ConsumeWrap(int n) => _s[n].DmaMark = Math.Max(_s[n].DmaMark + 1, WrapCount(_s[n]) - 1);

    /// <summary>El DMA espera la próxima vuelta de la porción: el evento de vuelta lo despierta.</summary>
    public void WakeDmaAtWrap(int n)
    {
        _dmaWaiting |= 1u << n;
        ArmWrap(n);
    }

    private uint _dmaWaiting;

    private uint Enables()
    {
        uint v = 0;
        for (int i = 0; i < 8; i++) v |= (_s[i].Csr & 1) << i;
        return v;
    }

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset < 0xA0)
        {
            int n = (int)(offset / 0x14);
            var s = _s[n];
            Rebase(s);
            switch (offset % 0x14)
            {
                case 0x00:
                {
                    uint v = Merge(s.Csr, value, mask);
                    if ((v & 0x80) != 0) s.StartCtr = (uint)((s.StartCtr + 1) % Period(s));
                    if ((v & 0x40) != 0) s.StartCtr = (uint)((s.StartCtr + Period(s) - 1) % Period(s));
                    s.Csr = v & 0x3F;
                    break;
                }
                case 0x04: s.Div = Merge(s.Div, value, mask) & 0xFFF; break;
                case 0x08: s.StartCtr = Merge(0, value, mask) & 0xFFFF; break;
                case 0x0C: s.Cc = Merge(s.Cc, value, mask); break;
                default: s.Top = Merge(s.Top, value, mask) & 0xFFFF; break;
            }
            Changed(n);
            return;
        }
        switch (offset)
        {
            case 0xA0:
            {
                uint v = Merge(Enables(), value, mask);
                for (int i = 0; i < 8; i++)
                {
                    Rebase(_s[i]);
                    _s[i].Csr = (_s[i].Csr & ~1u) | (v >> i & 1);
                    Changed(i);
                }
                break;
            }
            case 0xA4:
            {
                uint clear = mask == 0xFFFFFFFF ? value : mask;
                for (int i = 0; i < 8; i++)
                    if ((clear >> i & 1) != 0) _s[i].IntrMark = WrapCount(_s[i]);
                _intr = ClearOnOne(_intr, value, mask) & 0xFF;
                Irq();
                break;
            }
            case 0xA8:
                _inte = Merge(_inte, value, mask) & 0xFF;
                for (int i = 0; i < 8; i++) ArmWrap(i);
                Irq();
                break;
            case 0xAC: _intf = Merge(_intf, value, mask) & 0xFF; Irq(); break;
        }
    }

    private void Changed(int n)
    {
        ArmWrap(n);
        Chip.Gpio.Refresh();
        Publish();
    }

    private void ArmWrap(int n)
    {
        var s = _s[n];
        if (((_inte | _dmaWaiting) >> n & 1) == 0 || !Running(s))
        {
            _wrap[n].Cancel();
            return;
        }
        ulong left = Period(s) - Position(s);
        // Un ps tras la vuelta: el redondeo del paso de tics a ps no la deja un tic antes.
        _wrap[n].Arm(Chip.NowPs + Math.Max(1, PsOfTicks(s, left)) + 1);
    }

    private void Wrapped(int n)
    {
        Irq();
        if ((_dmaWaiting >> n & 1) != 0)
        {
            _dmaWaiting &= ~(1u << n);
            Chip.Dma.Poll();
        }
        ArmWrap(n);
    }

    /// <summary>Las entradas B de las porciones que cuentan flancos o van con puerta.</summary>
    public void InputsChanged(uint changed)
    {
        for (int n = 0; n < 8; n++)
        {
            var s = _s[n];
            uint mode = s.Csr >> 4 & 3;
            if ((s.Csr & 1) == 0 || mode == 0) continue;
            for (int pin = n * 2 + 1; pin < RpGpio.Pins; pin += 16)
            {
                if ((changed >> pin & 1) == 0 || Chip.Gpio.Function(pin) != RpGpio.FuncPwm) continue;
                bool level = Chip.Gpio.Level(pin);
                if ((mode == 2 && level) || (mode == 3 && !level)) s.Counted++;
                if (mode == 1)
                {
                    // Con puerta: cuenta clk_sys/DIV mientras B está alto.
                    if (!level) s.Counted += TicksSince(s, Chip.NowPs);
                    s.StartPs = Chip.NowPs;
                }
            }
        }
    }

    private void Irq() => Chip.SetIrq(Rp2040Chip.IrqPwmWrap, ((Intr() & _inte) | _intf) != 0);
}
