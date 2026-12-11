// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Rp2040;

/// <summary>
/// El temporizador de 64 bits en µs (§4.6): TIMEHW/TIMELW para ponerlo, TIMELR que retiene TIMEHR, TIMERAWH/L sin retener, cuatro
/// alarmas que comparan los 32 bits bajos (ARMED, INTR, INTE, INTF, INTS y TIMER_IRQ_0–3) y PAUSE. El tic de 1 µs se da por
/// configurado como lo deja el SDK (WATCHDOG.TICK con clk_ref de 12 MHz).
/// </summary>
public sealed class RpTimer : RpPeripheral
{
    private ulong _offsetUs, _pausedAt;
    private bool _paused, _frozen;

    // Parado por TIMEPAUSE o congelado por DORMANT: el contador no avanza.
    private bool Stopped => _paused || _frozen;

    private void Stop(bool paused, bool frozen)
    {
        bool was = Stopped;
        if (!was) _pausedAt = Now;
        (_paused, _frozen) = (paused, frozen);
        if (was && !Stopped) _offsetUs = _pausedAt - Chip.NowPs / 1_000_000;
        for (int i = 0; i < 4; i++) Schedule(i);
    }

    /// <summary>DORMANT: el reloj de referencia se para con el oscilador.</summary>
    internal void Freeze(bool on) => Stop(_paused, on);
    private uint _latchHigh, _writeLow, _armed, _intr, _inte, _intf, _dbgPause = 7;
    private readonly uint[] _alarm = new uint[4];
    private readonly RpEvent[] _events = new RpEvent[4];

    public RpTimer(Rp2040Chip chip) : base(chip)
    {
        for (int i = 0; i < 4; i++)
        {
            int n = i;
            _events[i] = new RpEvent(chip, _ => Fire(n));
        }
    }

    public override void Reset()
    {
        foreach (var e in _events) e.Cancel();
        (_offsetUs, _paused, _latchHigh, _writeLow, _armed, _intr, _inte, _intf, _dbgPause) = (0, false, 0, 0, 0, 0, 0, 0, 7);
        _frozen = false;
        _offsetUs = unchecked(0 - Chip.NowPs / 1_000_000);
        Irq();
    }

    /// <summary>El tiempo en µs de ahora.</summary>
    public ulong Now => Stopped ? _pausedAt : Chip.NowPs / 1_000_000 + _offsetUs;

    private ulong PsOf(ulong us) => (us - _offsetUs + 1) * 1_000_000 - 1;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x08: return _latchHigh;
            case 0x0C:
            {
                ulong t = Now;
                _latchHigh = (uint)(t >> 32);
                return (uint)t;
            }
            case >= 0x10 and <= 0x1C: return _alarm[(offset - 0x10) / 4];
            case 0x20: return _armed;
            case 0x24: return (uint)(Now >> 32);
            case 0x28: return (uint)Now;
            case 0x2C: return _dbgPause;
            case 0x30: return _paused ? 1u : 0;
            case 0x34: return _intr;
            case 0x38: return _inte;
            case 0x3C: return _intf;
            case 0x40: return (_intr & _inte) | _intf;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset == 0x0C ? (uint)Now : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x00:
            {
                ulong t = (ulong)Merge(0, value, mask) << 32 | _writeLow;
                _offsetUs = t - Chip.NowPs / 1_000_000;
                if (Stopped) _pausedAt = t;
                for (int i = 0; i < 4; i++) Schedule(i);
                break;
            }
            case 0x04: _writeLow = Merge(_writeLow, value, mask); break;
            case >= 0x10 and <= 0x1C:
            {
                int n = (int)(offset - 0x10) / 4;
                _alarm[n] = Merge(_alarm[n], value, mask);
                _armed |= 1u << n;
                Schedule(n);
                break;
            }
            case 0x20:
                _armed = ClearOnOne(_armed, value, mask);
                for (int i = 0; i < 4; i++)
                    if ((_armed >> i & 1) == 0) _events[i].Cancel();
                break;
            case 0x2C: _dbgPause = Merge(_dbgPause, value, mask) & 6; break;
            case 0x30:
            {
                Stop((Merge(_paused ? 1u : 0, value, mask) & 1) != 0, _frozen);
                break;
            }
            case 0x34: _intr = ClearOnOne(_intr, value, mask) & 0xF; Irq(); break;
            case 0x38: _inte = Merge(_inte, value, mask) & 0xF; Irq(); break;
            case 0x3C: _intf = Merge(_intf, value, mask) & 0xF; Irq(); break;
        }
    }

    private void Schedule(int n)
    {
        if ((_armed >> n & 1) == 0 || Stopped)
        {
            _events[n].Cancel();
            return;
        }
        ulong now = Now;
        uint delta = _alarm[n] - (uint)now;
        // Compara en cada tic: si ya coincide, salta en el acto.
        ulong at = delta == 0 ? Chip.NowPs : PsOf(now + delta) - 999_999;
        _events[n].Arm(Math.Max(at, Chip.NowPs));
    }

    private void Fire(int n)
    {
        if ((_armed >> n & 1) == 0) return;
        _armed &= ~(1u << n);
        _intr |= 1u << n;
        Irq();
    }

    private void Irq()
    {
        uint s = (_intr & _inte) | _intf;
        for (int i = 0; i < 4; i++) Chip.SetIrq(Rp2040Chip.IrqTimer0 + i, (s >> i & 1) != 0);
    }
}
