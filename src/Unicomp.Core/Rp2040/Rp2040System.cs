// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Rp2040;

/// <summary>
/// CLOCKS (§2.15 de la hoja) con los dos PLL (§2.18), el XOSC de 12 MHz de la placa y el ROSC (unos 6,5 MHz): de ahí salen clk_ref,
/// clk_sys (el de los núcleos), clk_peri (UART y SPI), clk_usb, clk_adc y clk_rtc, con sus divisores. Los relojes con multiplexor
/// sin fallos (clk_ref y clk_sys) dicen el elegido en SELECTED; los demás leen 1. El contador de frecuencia FC0 mide en el acto.
/// Cambiar clk_sys cambia el paso de ciclos a ps desde ese ciclo (<see cref="PsAt"/>, <see cref="CycleAt"/>).
/// </summary>
public sealed class RpClocks : RpPeripheral
{
    public const ulong XoscHz = 12_000_000, RoscHz = 6_500_000;
    private const ulong PsPerSecond = 1_000_000_000_000;

    private readonly uint[] _ctrl = new uint[10], _div = new uint[10];
    private uint _resus, _fcSrc, _fcResult, _fcStatus, _inte, _intf;
    private readonly uint[] _misc = new uint[6];

    private ulong _segCycle, _segPs, _hz = RoscHz;

    public RpClocks(Rp2040Chip chip) : base(chip)
    {
        PllSys = new RpPll(chip, this);
        PllUsb = new RpPll(chip, this);
        Reset();
    }

    public RpPll PllSys { get; }

    public RpPll PllUsb { get; }

    private const int Ref = 4, Sys = 5, Peri = 6, Usb = 7, Adc = 8, Rtc = 9;

    public override void Reset()
    {
        Array.Clear(_ctrl);
        Array.Fill(_div, 0x100u);
        (_resus, _fcSrc, _fcResult, _fcStatus, _inte, _intf) = (0xFF, 0, 0, 0, 0, 0);
        Array.Clear(_misc);
        Changed();
    }

    /// <summary>Si el XOSC está encendido y estable.</summary>
    public bool XoscOn { get; set; }

    public ulong SysHz => _hz;

    public ulong RefHz => Divide(Source(Ref), _div[Ref] >> 8 & 3);

    public ulong PeriHz => (_ctrl[Peri] & 1u << 11) == 0 ? 0 : AuxPeri();

    /// <summary>clk_rtc de un GPIN (CLK_RTC_CTRL.AUXSRC 4 o 5): un reloj de fuera del chip, que sigue en DORMANT.</summary>
    public bool RtcExternal => (_ctrl[Rtc] >> 5 & 7) is 4 or 5;

    public ulong UsbHz => (_ctrl[Usb] & 1u << 11) == 0 ? 0 : Divide(AuxUsbLike(_ctrl[Usb]), _div[Usb] >> 8 & 3);

    public ulong AdcHz => (_ctrl[Adc] & 1u << 11) == 0 ? 0 : Divide(AuxUsbLike(_ctrl[Adc]), _div[Adc] >> 8 & 3);

    private ulong Xosc => XoscOn ? XoscHz : 0;

    private static ulong Divide(ulong hz, uint integer) => integer == 0 ? hz : hz / integer;

    private static ulong DivideFrac(ulong hz, uint div)
    {
        // Entero en los bits 8–31 y fracción en 0–7 (0 en la parte entera es 2^24).
        ulong d = div == 0 ? 1ul << 32 : div;
        return d < 0x100 ? hz : (ulong)((UInt128)hz * 256 / d);
    }

    private ulong Source(int clock)
    {
        uint c = _ctrl[clock];
        if (clock == Ref)
            return (c & 3) switch
            {
                0 => RoscHz,
                1 => (c >> 5 & 3) == 0 ? PllUsb.Hz(Xosc) : 0,
                _ => Xosc,
            };
        // clk_sys
        if ((c & 1) == 0) return RefHz;
        return (c >> 5 & 7) switch
        {
            0 => PllSys.Hz(Xosc),
            1 => PllUsb.Hz(Xosc),
            2 => RoscHz,
            3 => Xosc,
            _ => 0,
        };
    }

    private ulong AuxPeri() => (_ctrl[Peri] >> 5 & 7) switch
    {
        0 => _hz,
        1 => PllSys.Hz(Xosc),
        2 => PllUsb.Hz(Xosc),
        3 => RoscHz,
        4 => Xosc,
        _ => 0,
    };

    private ulong AuxUsbLike(uint c) => (c >> 5 & 7) switch
    {
        0 => PllUsb.Hz(Xosc),
        1 => PllSys.Hz(Xosc),
        2 => RoscHz,
        3 => Xosc,
        _ => 0,
    };

    /// <summary>Algo cambió en los relojes: clk_sys se recalcula y, si es otro, el paso de ciclos a ps empieza en el ciclo de ahora.</summary>
    internal void Changed()
    {
        ulong hz = DivideFrac(Source(Sys), _div[Sys]);
        if (hz == 0) hz = RoscHz;
        if (hz == _hz) return;
        ulong cycle = Chip.NowCycle;
        (_segPs, _segCycle, _hz) = (PsAt(cycle), cycle, hz);
        ClockChanged?.Invoke();
    }

    /// <summary>Cambió algún reloj (UART, SPI, PWM, ADC recalculan sus tiempos).</summary>
    public event Action? ClockChanged;

    public ulong PsAt(ulong cycle) => cycle >= _segCycle
        ? _segPs + (ulong)((UInt128)(cycle - _segCycle) * PsPerSecond / _hz)
        : _segPs - Math.Min(_segPs, (ulong)((UInt128)(_segCycle - cycle) * PsPerSecond / _hz));

    /// <summary>El primer ciclo en o tras <paramref name="ps"/>.</summary>
    public ulong CycleAt(ulong ps)
    {
        if (ps == ulong.MaxValue) return ulong.MaxValue;
        if (ps >= _segPs) return _segCycle + (ulong)(((UInt128)(ps - _segPs) * _hz + PsPerSecond - 1) / PsPerSecond);
        ulong back = (ulong)((UInt128)(_segPs - ps) * _hz / PsPerSecond);
        return _segCycle - Math.Min(_segCycle, back);
    }

    /// <summary>ps de <paramref name="cycles"/> ciclos de un reloj de <paramref name="hz"/>.</summary>
    public static ulong Ps(ulong cycles, ulong hz) => hz == 0 ? ulong.MaxValue / 4 : (ulong)((UInt128)cycles * PsPerSecond / hz);

    public override uint Read(uint offset)
    {
        if (offset < 0x78)
        {
            int clock = (int)(offset / 12), reg = (int)(offset % 12);
            return reg switch
            {
                0 => _ctrl[clock],
                4 => clock == Peri ? 0 : _div[clock],
                _ => clock is Ref or Sys ? 1u << (int)(_ctrl[clock] & 3) : 1u,
            };
        }
        return offset switch
        {
            0x78 => _resus,
            0x7C => 0,
            0x94 => _fcSrc,
            0x98 => _fcStatus,
            0x9C => _fcResult,
            >= 0xA0 and <= 0xB4 => offset >= 0xB0 ? 0xFFFFFFFF : _misc[(offset - 0xA0) / 4],
            0xB8 => 0,
            0xBC => _inte,
            0xC0 => _intf,
            0xC4 => _intf,
            _ => 0,
        };
    }

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset < 0x78)
        {
            int clock = (int)(offset / 12), reg = (int)(offset % 12);
            if (reg == 0) _ctrl[clock] = Merge(_ctrl[clock], value, mask);
            else if (reg == 4) _div[clock] = Merge(_div[clock], value, mask);
            Changed();
            ClockChanged?.Invoke();
            return;
        }
        switch (offset)
        {
            case 0x78: _resus = Merge(_resus, value, mask); break;
            case 0x94:
                _fcSrc = Merge(_fcSrc, value, mask) & 0xFF;
                ulong hz = _fcSrc switch
                {
                    1 => PllSys.Hz(Xosc),
                    2 => PllUsb.Hz(Xosc),
                    3 or 4 => RoscHz,
                    5 => Xosc,
                    8 => RefHz,
                    9 => _hz,
                    0xA => PeriHz,
                    0xB => UsbHz,
                    0xC => AdcHz,
                    _ => 0,
                };
                _fcResult = (uint)(hz / 1000) << 5;
                _fcStatus = 1u << 4 | 1u;
                break;
            case >= 0xA0 and <= 0xAC: _misc[(offset - 0xA0) / 4] = Merge(_misc[(offset - 0xA0) / 4], value, mask); break;
            case 0xBC: _inte = Merge(_inte, value, mask); break;
            case 0xC0: _intf = Merge(_intf, value, mask); break;
        }
    }
}

/// <summary>Un PLL (§2.18): f = f_ref / REFDIV · FBDIV / (POSTDIV1 · POSTDIV2), encendido con PD y VCOPD a 0; engancha en el acto.</summary>
public sealed class RpPll(Rp2040Chip chip, RpClocks clocks) : RpPeripheral(chip)
{
    private uint _cs = 1, _pwr = 0x2D, _fbdiv, _prim = 0x77000;

    public override void Reset() => (_cs, _pwr, _fbdiv, _prim) = (1, 0x2D, 0, 0x77000);

    private bool On => (_pwr & 0x21) == 0;

    public ulong Hz(ulong reference)
    {
        if ((_cs & 1u << 8) != 0) return reference;
        uint refdiv = _cs & 0x3F, pd1 = _prim >> 16 & 7, pd2 = _prim >> 12 & 7;
        if (!On || refdiv == 0 || _fbdiv == 0 || pd1 == 0 || pd2 == 0) return 0;
        ulong vco = reference / refdiv * _fbdiv;
        return (_pwr & 8) != 0 ? 0 : vco / (pd1 * pd2);
    }

    public override uint Read(uint offset) => offset switch
    {
        0x0 => _cs | (On && _fbdiv != 0 ? 1u << 31 : 0),
        0x4 => _pwr,
        0x8 => _fbdiv,
        0xC => _prim,
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x0: _cs = Merge(_cs, value, mask) & 0x13F; break;
            case 0x4: _pwr = Merge(_pwr, value, mask) & 0x2D; break;
            case 0x8: _fbdiv = Merge(_fbdiv, value, mask) & 0xFFF; break;
            case 0xC: _prim = Merge(_prim, value, mask) & 0x77000; break;
        }
        clocks.Changed();
    }
}

/// <summary>RESETS (§2.14): un bit por bloque; al ponerse a 1 el bloque vuelve a su estado de reinicio y RESET_DONE dice los que salieron.</summary>
public sealed class RpResets(Rp2040Chip chip) : RpPeripheral(chip)
{
    // La bootrom ya saca IO_QSPI y PADS_QSPI del reinicio para leer la flash.
    private uint _reset = 0x01FFFFFF & ~(1u << 6 | 1u << 9), _wdsel;

    public override void Reset() => (_reset, _wdsel) = (0x01FFFFFF & ~(1u << 6 | 1u << 9), 0);

    public override uint Read(uint offset) => offset switch
    {
        0x0 => _reset,
        0x4 => _wdsel,
        0x8 => ~_reset & 0x01FFFFFF,
        _ => 0,
    };

    public bool InReset(int bit) => (_reset >> bit & 1) != 0;

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset == 0x4)
        {
            _wdsel = Merge(_wdsel, value, mask);
            return;
        }
        if (offset != 0) return;
        uint now = Merge(_reset, value, mask) & 0x01FFFFFF, entering = now & ~_reset;
        _reset = now;
        for (int bit = 0; bit < 25; bit++)
            if ((entering >> bit & 1) != 0) Block(bit)?.Reset();
    }

    private RpPeripheral? Block(int bit) => bit switch
    {
        0 => Chip.Adc,
        2 => Chip.Dma,
        3 => Chip.I2cs[0],
        4 => Chip.I2cs[1],
        5 => Chip.Gpio,
        6 => Chip.IoQspi,
        8 => Chip.Pads,
        10 => Chip.Pios[0],
        11 => Chip.Pios[1],
        1 => Chip.BusCtrl,
        9 => Chip.PadsQspi,
        12 => Chip.Clocks.PllSys,
        13 => Chip.Clocks.PllUsb,
        14 => Chip.Pwm,
        15 => Chip.Rtc,
        16 => Chip.Spis[0],
        17 => Chip.Spis[1],
        18 => Chip.SysCfg,
        20 => Chip.Tbman,
        21 => Chip.Timer,
        22 => Chip.Uarts[0],
        23 => Chip.Uarts[1],
        24 => Chip.Usb,
        _ => null,
    };
}

/// <summary>
/// PSM (§2.13): FRCE_ON, FRCE_OFF y DONE. Forzar apagado el núcleo 1 (bit 16) lo para; soltarlo lo devuelve a la espera de la bootrom,
/// que vacía su buzón y manda un 0 al núcleo 0 (§2.8.2).
/// </summary>
public sealed class RpPsm(Rp2040Chip chip) : RpPeripheral(chip)
{
    private uint _on, _off, _wdsel;

    public override void Reset() => (_on, _off, _wdsel) = (0, 0, 0);

    public override uint Read(uint offset) => offset switch
    {
        0x0 => _on,
        0x4 => _off,
        0x8 => _wdsel,
        0xC => 0x1FFFF & ~_off,
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x0: _on = Merge(_on, value, mask) & 0x1FFFF; break;
            case 0x8: _wdsel = Merge(_wdsel, value, mask) & 0x1FFFF; break;
            case 0x4:
            {
                uint was = _off;
                _off = Merge(_off, value, mask) & 0x1FFFF;
                if ((_off & ~was & 1u << 16) != 0) Chip.Rom2.Core1Off();
                if ((was & ~_off & 1u << 16) != 0) Chip.Rom2.Core1Restart();
                break;
            }
        }
    }
}

/// <summary>
/// El perro guardián (§4.7): cuenta hacia abajo dos veces por tic de 1 µs (erratum RP2040-E1, que el SDK compensa cargando el doble);
/// al llegar a 0, o con TRIGGER, reinicia el chip con REASON puesto. SCRATCH0–7 sobreviven a su reinicio (la bootrom mira 4–7 para
/// arrancar en un PC dado). TICK da el tic de 1 µs del temporizador.
/// </summary>
public sealed class RpWatchdog : RpPeripheral
{
    private uint _ctrl = 0x07000000, _load, _reason, _tick = 0x200;
    private ulong _loadedPs;
    private readonly RpEvent _expire;

    public RpWatchdog(Rp2040Chip chip) : base(chip) => _expire = new RpEvent(chip, _ => Fire(1));

    public uint[] Scratch { get; } = new uint[8];

    private uint _keptReason;

    public override void Reset()
    {
        _expire.Cancel();
        (_ctrl, _load, _tick) = (0x07000000, 0, 0x200);
        _reason = _keptReason;
        _keptReason = 0;
    }

    internal void ScratchKeep(bool warm)
    {
        if (!warm)
        {
            Array.Clear(Scratch);
            _reason = 0;
        }
    }

    private uint Remaining()
    {
        if ((_ctrl & 1u << 30) == 0) return _ctrl & 0xFFFFFF;
        ulong us = (Chip.NowPs - _loadedPs) / 1_000_000 * 2;
        return us >= _load ? 0 : (uint)(_load - us);
    }

    public override uint Read(uint offset) => offset switch
    {
        0x0 => (_ctrl & 0xFF000000) | Remaining(),
        0x4 => 0,
        0x8 => _reason,
        >= 0x0C and <= 0x28 => Scratch[(offset - 0x0C) / 4],
        0x2C => (_tick & 0x3FF) | ((_tick & 0x200) != 0 ? 1u << 10 : 0),
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x0:
            {
                uint v = Merge(_ctrl, value, mask);
                if ((v & 1u << 31) != 0)
                {
                    Fire(2);
                    return;
                }
                _ctrl = v & 0x7F000000 | (_ctrl & 0xFFFFFF);
                Rearm();
                break;
            }
            case 0x4:
                _load = Merge(_load, value, mask) & 0xFFFFFF;
                _loadedPs = Chip.NowPs;
                _ctrl = (_ctrl & 0xFF000000) | _load;
                Rearm();
                break;
            case >= 0x0C and <= 0x28: Scratch[(offset - 0x0C) / 4] = Merge(Scratch[(offset - 0x0C) / 4], value, mask); break;
            case 0x2C: _tick = Merge(_tick, value, mask) & 0x3FF; break;
        }
    }

    private void Rearm()
    {
        if ((_ctrl & 1u << 30) == 0) _expire.Cancel();
        else _expire.Arm(_loadedPs + (ulong)_load * 1_000_000 / 2);
    }

    private void Fire(uint reason)
    {
        _keptReason = reason;
        Chip.Schedule(Chip.NowPs, _ => Chip.Reset(warm: true));
    }
}

/// <summary>SYSINFO (§2.20): CHIP_ID del RP2040 B2 (revisión 2, pieza 2, fabricante 0x927) y PLATFORM de un ASIC.</summary>
public sealed class RpSysInfo(Rp2040Chip chip) : RpPeripheral(chip)
{
    public override uint Read(uint offset) => offset switch
    {
        0x0 => 0x20002927,
        0x4 => 0x2,
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask) { }
}

/// <summary>Un bloque de registros que solo guarda lo escrito (SYSCFG, BUSCTRL, PADS_QSPI, TBMAN), con sus valores de reinicio.</summary>
public class RpScratch(Rp2040Chip chip, uint baseAddress, params uint[] resetValues) : RpPeripheral(chip)
{
    private readonly uint[] _regs = new uint[64];

    public uint BaseAddress { get; } = baseAddress;

    public override void Reset()
    {
        Array.Clear(_regs);
        for (int i = 0; i < resetValues.Length && i < _regs.Length; i++) _regs[i] = resetValues[i];
    }

    public override uint Read(uint offset) => offset / 4 < _regs.Length ? _regs[offset / 4] : 0;

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset / 4 < _regs.Length) _regs[offset / 4] = Merge(_regs[offset / 4], value, mask);
    }
}

/// <summary>SYSCFG (§2.21): registros de configuración sin efecto en la emulación.</summary>
public sealed class RpSysCfg(Rp2040Chip chip) : RpScratch(chip, 0x40004000, 0, 0, 0x2, 0, 0, 0, 0);

/// <summary>El XOSC (§2.16): ENABLE = 0xFAB lo enciende y STATUS.STABLE sube en el acto (el cristal de 12 MHz de la placa).</summary>
public sealed class RpXosc(Rp2040Chip chip) : RpPeripheral(chip)
{
    private uint _ctrl, _startup = 0xC4, _dormant = Rp2040Chip.DormantWake;

    /// <summary>Al despertar de DORMANT el registro vuelve a «wake».</summary>
    internal void Woke() => _dormant = Rp2040Chip.DormantWake;

    public override void Reset()
    {
        (_ctrl, _startup, _dormant) = (0, 0xC4, Rp2040Chip.DormantWake);
        Chip.Clocks.XoscOn = false;
        Chip.Clocks.Changed();
    }

    private bool On => (_ctrl >> 12 & 0xFFF) == 0xFAB;

    public override uint Read(uint offset) => offset switch
    {
        0x0 => _ctrl,
        0x4 => On ? 1u << 31 | 1u << 12 : 0,
        0x8 => _dormant,
        0xC => _startup,
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x0:
                _ctrl = Merge(_ctrl, value, mask) & 0xFFFFFF;
                Chip.Clocks.XoscOn = On;
                Chip.Clocks.Changed();
                break;
            case 0x8:
                _dormant = Merge(_dormant, value, mask);
                if (_dormant == Rp2040Chip.DormantComa) Chip.EnterDormant();
                break;
            case 0xC: _startup = Merge(_startup, value, mask); break;
        }
    }
}

/// <summary>El ROSC (§2.17): siempre encendido a unos 6,5 MHz; RANDOMBIT da bits de un generador fijo (la emulación es repetible).</summary>
public sealed class RpRosc(Rp2040Chip chip) : RpPeripheral(chip)
{
    private readonly uint[] _regs = new uint[9];
    private uint _lfsr = 0xACE1u;

    public override void Reset()
    {
        Array.Clear(_regs);
        _regs[0] = 0xFABAA0;
        _regs[3] = Rp2040Chip.DormantWake;
        _lfsr = 0xACE1u;
    }

    /// <summary>Al despertar de DORMANT el registro vuelve a «wake».</summary>
    internal void Woke() => _regs[3] = Rp2040Chip.DormantWake;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x18: return 1u << 31 | 1u << 12;
            case 0x1C:
                _lfsr ^= _lfsr << 13;
                _lfsr ^= _lfsr >> 17;
                _lfsr ^= _lfsr << 5;
                return _lfsr & 1;
            case 0x20: return 0;
            default: return offset / 4 < _regs.Length ? _regs[offset / 4] : 0;
        }
    }

    public override uint Peek(uint offset) => offset == 0x1C ? _lfsr & 1 : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset / 4 < _regs.Length) _regs[offset / 4] = Merge(_regs[offset / 4], value, mask);
        // ROSC.DORMANT (§2.17.8): «coma» lo para (y con él lo que vaya a su reloj).
        if (offset == 0x0C && _regs[3] == Rp2040Chip.DormantComa) Chip.EnterDormant();
    }
}

/// <summary>VREG_AND_CHIP_RESET (§2.10): el regulador del núcleo y CHIP_RESET con HAD_POR tras encender.</summary>
public sealed class RpVreg(Rp2040Chip chip) : RpPeripheral(chip)
{
    private uint _vreg = 0xB1, _bod = 0x91, _chipReset = 1u << 8;

    public override void Reset() => (_vreg, _bod) = (0xB1, 0x91);

    /// <summary>Tras el primer arranque, un reinicio del perro guardián ya no es de encendido.</summary>
    public void WarmReset() => _chipReset = 0;

    public override uint Read(uint offset) => offset switch
    {
        0x0 => _vreg | 1u << 12,
        0x4 => _bod,
        0x8 => _chipReset,
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x0: _vreg = Merge(_vreg, value, mask) & 0xF3; break;
            case 0x4: _bod = Merge(_bod, value, mask) & 0xF1; break;
            case 0x8: _chipReset = Merge(_chipReset, value, mask) & (1u << 24 | _chipReset); break;
        }
    }
}

/// <summary>
/// El RTC (§4.8): SETUP_0/1 y CTRL.LOAD cargan la fecha, RTC_ACTIVE sigue a RTC_ENABLE y RTC_1/RTC_0 dan la fecha que corre desde
/// la carga, con el día de la semana. Simplificación declarada: las alarmas del RTC (IRQ_SETUP) no saltan.
/// </summary>
public sealed class RpRtc(Rp2040Chip chip) : RpPeripheral(chip)
{
    private uint _clkdiv, _setup0, _setup1, _ctrl, _irq0, _irq1, _inte, _intf;
    private DateTime _base = new(2021, 1, 1);
    private ulong _basePs;
    private DateTime _latched;

    public override void Reset()
    {
        (_clkdiv, _setup0, _setup1, _ctrl, _irq0, _irq1, _inte, _intf) = (0, 0, 0, 0, 0, 0, 0, 0);
        _frozen = false;
        Update();
    }

    private RpEvent? _second;

    private bool Running => (_ctrl & 1) != 0;

    /// <summary>
    /// La alarma (§4.8.5): casa mientras la hora tiene los campos encendidos de IRQ_SETUP_0/1 (un segundo entero), con MATCH_ENA. El SDK la
    /// apaga en su manejador quitando MATCH_ENA.
    /// </summary>
    private bool Matching()
    {
        if ((_irq0 & 1u << 28) == 0 || !Running) return false;
        var t = Now;
        return ((_irq0 & 1u << 26) == 0 || t.Year == (int)(_irq0 >> 12 & 0xFFF))
            && ((_irq0 & 1u << 25) == 0 || t.Month == (int)(_irq0 >> 8 & 0xF))
            && ((_irq0 & 1u << 24) == 0 || t.Day == (int)(_irq0 & 0x1F))
            && ((_irq1 & 1u << 31) == 0 || Dotw(t) == (int)(_irq1 >> 24 & 7))
            && ((_irq1 & 1u << 30) == 0 || t.Hour == (int)(_irq1 >> 16 & 0x1F))
            && ((_irq1 & 1u << 29) == 0 || t.Minute == (int)(_irq1 >> 8 & 0x3F))
            && ((_irq1 & 1u << 28) == 0 || t.Second == (int)(_irq1 & 0x3F));
    }

    private uint Intr => Matching() ? 1u : 0;

    /// <summary>La línea de la IRQ y, con la alarma encendida y el reloj en marcha, el próximo segundo en que mirar otra vez.</summary>
    private void Update()
    {
        Chip.SetIrq(Rp2040Chip.IrqRtc, ((Intr & _inte) | _intf) != 0);
        if (Intr != 0 && Chip.Dormant && Chip.Clocks.RtcExternal) Chip.WakeFromDormant();
        if (_frozen)
        {
            _second?.Cancel();
            return;
        }
        if ((_irq0 & 1u << 28) == 0 || !Running)
        {
            _second?.Cancel();
            return;
        }
        _second ??= new RpEvent(Chip, _ => Update());
        ulong elapsed = Chip.NowPs - _basePs, sec = 1_000_000_000_000;
        _second.Arm(_basePs + (elapsed / sec + 1) * sec);
    }

    private DateTime Now => (_ctrl & 1) == 0 || _frozen ? _base : _base.AddTicks((long)((Chip.NowPs - _basePs) / 100_000_000) * 1000);

    private bool _frozen;

    /// <summary>
    /// DORMANT: con clk_rtc de un oscilador del chip, el RTC se para con él; solo con un reloj externo (GPIN) sigue y su alarma despierta
    /// (§2.11.5.2).
    /// </summary>
    internal void Freeze(bool on)
    {
        if (on && !_frozen && !Chip.Clocks.RtcExternal)
        {
            _base = Now;
            _frozen = true;
            _second?.Cancel();
        }
        else if (!on && _frozen)
        {
            _frozen = false;
            _basePs = Chip.NowPs;
            Update();
        }
    }

    // El día de la semana es el DOTW que cargó el programa y cuenta el RTC un día tras otro (§4.8.3), no el del calendario.
    private DateTime _dotwDate = new(2021, 1, 1);
    private int _dotw = (int)new DateTime(2021, 1, 1).DayOfWeek;

    private int Dotw(DateTime t) => ((_dotw + (t.Date - _dotwDate.Date).Days) % 7 + 7) % 7;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x0: return _clkdiv;
            case 0x4: return _setup0;
            case 0x8: return _setup1;
            case 0xC: return _ctrl | ((_ctrl & 1) != 0 ? 2u : 0);
            case 0x10: return _irq0 | ((_irq0 & 1u << 28) != 0 ? 1u << 29 : 0);
            case 0x14: return _irq1;
            case 0x18:
                return (uint)(_latched.Year << 12 | _latched.Month << 8 | _latched.Day);
            case 0x1C:
                _latched = Now;
                return (uint)(Dotw(_latched) << 24 | _latched.Hour << 16 | _latched.Minute << 8 | _latched.Second);
            case 0x20: return Intr;
            case 0x24: return _inte;
            case 0x28: return _intf;
            case 0x2C: return (Intr & _inte) | _intf;
            default: return 0;
        }
    }

    public override uint Peek(uint offset) => offset == 0x1C ? (uint)(Dotw(Now) << 24 | Now.Hour << 16 | Now.Minute << 8 | Now.Second) : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x0: _clkdiv = Merge(_clkdiv, value, mask); break;
            case 0x4: _setup0 = Merge(_setup0, value, mask); break;
            case 0x8: _setup1 = Merge(_setup1, value, mask); break;
            case 0xC:
            {
                uint v = Merge(_ctrl, value, mask);
                if ((_ctrl & 1) != 0 && (v & 1) == 0) _base = Now;
                if ((v & 0x10) != 0)
                {
                    int year = (int)(_setup0 >> 12 & 0xFFF), month = (int)(_setup0 >> 8 & 0xF), day = (int)(_setup0 & 0x1F);
                    int hour = (int)(_setup1 >> 16 & 0x1F), minute = (int)(_setup1 >> 8 & 0x3F), second = (int)(_setup1 & 0x3F);
                    try
                    {
                        _base = new DateTime(Math.Max(1, year), Math.Clamp(month, 1, 12), Math.Clamp(day, 1, DateTime.DaysInMonth(Math.Max(1, year), Math.Clamp(month, 1, 12))), Math.Min(hour, 23), Math.Min(minute, 59), Math.Min(second, 59));
                        (_dotwDate, _dotw) = (_base, (int)(_setup1 >> 24 & 7));
                    }
                    catch (ArgumentOutOfRangeException) { }
                }
                if ((v & 1) != 0 && ((_ctrl & 1) == 0 || (v & 0x10) != 0)) _basePs = Chip.NowPs;
                _ctrl = v & 0x101;
                break;
            }
            case 0x10: _irq0 = Merge(_irq0, value, mask) & ~(1u << 29); break;
            case 0x14: _irq1 = Merge(_irq1, value, mask); break;
            case 0x24: _inte = Merge(_inte, value, mask) & 1; break;
            case 0x28: _intf = Merge(_intf, value, mask) & 1; break;
        }
        Update();
    }
}

/// <summary>
/// IO_QSPI (§2.19.6): los seis pines de la flash. Solo cuenta el CS (GPIO_QSPI_SS_CTRL.OUTOVER), que el SDK fuerza para mandar órdenes
/// a la flash (flash_do_cmd) y que el SSI ve como inicio y fin de cada orden.
/// </summary>
public sealed class RpIoQspi(Rp2040Chip chip) : RpPeripheral(chip)
{
    private readonly uint[] _ctrl = new uint[6];

    public override void Reset() => Array.Clear(_ctrl);

    /// <summary>OUTOVER del CS: 2 fuerza bajo, 3 fuerza alto, 0 lo lleva el SSI.</summary>
    public uint CsOverride => _ctrl[1] >> 8 & 3;

    public override uint Read(uint offset) => offset < 0x30 && (offset & 4) != 0 ? _ctrl[offset / 8] : offset < 0x30 && offset / 8 == 1 ? (CsOverride == 2 ? 0u : 1u << 17) : 0;

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset >= 0x30 || (offset & 4) == 0) return;
        uint before = CsOverride;
        _ctrl[offset / 8] = Merge(_ctrl[offset / 8], value, mask);
        if (offset / 8 == 1 && before != CsOverride) Chip.Ssi.CsChanged(CsOverride == 2);
    }
}

/// <summary>
/// El SSI de la flash (§4.10) como un SPI de 8 bits: cada byte escrito en DR0 va a la flash de la placa (una W25Q16JV) y su respuesta
/// entra en la FIFO de recepción. La flash entiende las órdenes que usan el boot2 y el SDK fuera del XIP: leer los registros de
/// estado (05h y 35h, con QE ya puesto), el JEDEC ID (9Fh), el ID único (4Bh) y leer (03h). El borrado y la escritura los hace la
/// bootrom mínima. Una orden acaba al subir el CS forzado o, sin forzar, cuando el programa mira SR con la FIFO de envío vacía.
/// </summary>
public sealed class RpSsi(Rp2040Chip chip) : RpPeripheral(chip)
{
    /// <summary>
    /// Lo que espera un fallo de la caché de XIP: leer una línea (8 bytes) por QSPI con el SSI como esté. En SPI estándar, la orden, 24
    /// bits de dirección y 64 de datos; en dual o quad (CTRLR0.SPI_FRF), la instrucción y la dirección por SPI_CTRLR0 (INST_L, ADDR_L,
    /// TRANS_TYPE), los ciclos de espera y los datos por las líneas que haya; por BAUDR ciclos de clk_sys cada uno, y dos de bus.
    /// </summary>
    public int XipMissCycles
    {
        get
        {
            uint baud = _regs[5] & 0xFFFE;
            if (baud == 0) baud = 2;
            int frf = (int)(_regs[0] >> 21 & 3), clocks;
            if (frf == 0) clocks = 8 + 24 + 64;
            else
            {
                int lanes = frf == 1 ? 2 : 4;
                uint sc = _regs[0xF4 / 4];
                int inst = (int)(sc >> 8 & 3) switch { 0 => 0, 1 => 4, 2 => 8, _ => 16 }, addr = (int)(sc >> 2 & 0xF) * 4;
                int trans = (int)(sc & 3);
                clocks = (trans == 2 ? inst / lanes : inst) + (trans != 0 ? addr / lanes : addr) + (int)(sc >> 11 & 0x1F) + 64 / lanes;
            }
            return clocks * (int)baud + 2;
        }
    }

    private readonly uint[] _regs = new uint[64];
    private readonly Queue<byte> _rx = new();
    private readonly List<byte> _command = [];
    private bool _forced;

    public override void Reset()
    {
        Array.Clear(_regs);
        _rx.Clear();
        _command.Clear();
    }

    /// <summary>El ID único de la flash (el SDK lo lee al arrancar para <c>pico_get_unique_board_id</c>).</summary>
    public static readonly byte[] UniqueId = [0xE6, 0x60, 0x58, 0x38, 0x83, 0x48, 0x2A, 0x2E];

    internal void CsChanged(bool low)
    {
        _forced = low;
        _command.Clear();
    }

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x24: return (uint)_rx.Count;
            case 0x28:
                if (!_forced) _command.Clear();
                return 1u << 1 | 1u << 2 | (_rx.Count > 0 ? 1u << 3 : 0);
            case 0x60: return _rx.Count > 0 ? _rx.Dequeue() : 0u;
            case 0x5C: return 0x3430312A;
            default: return offset / 4 < _regs.Length ? _regs[offset / 4] : 0;
        }
    }

    public override uint Peek(uint offset) => offset == 0x60 ? (_rx.Count > 0 ? _rx.Peek() : 0u) : offset == 0x28 ? 1u << 1 | 1u << 2 : Read(offset);

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset == 0x60)
        {
            if (_rx.Count < 16) _rx.Enqueue(Respond((byte)value));
            return;
        }
        if (offset == 0x08)
        {
            _rx.Clear();
            _command.Clear();
        }
        if (offset / 4 < _regs.Length) _regs[offset / 4] = Merge(_regs[offset / 4], value, mask);
    }

    private byte Respond(byte b)
    {
        _command.Add(b);
        int i = _command.Count - 1;
        if (i == 0) return 0;
        switch (_command[0])
        {
            case 0x05: return 0x00;
            case 0x35: return 0x02;
            case 0x9F: return i switch { 1 => 0xEF, 2 => 0x40, 3 => 0x15, _ => 0 };
            case 0x4B: return i >= 5 && i - 5 < UniqueId.Length ? UniqueId[i - 5] : (byte)0;
            case 0x03 when i >= 4:
            {
                int a = (_command[1] << 16 | _command[2] << 8 | _command[3]) + (i - 4);
                return Chip.Flash[a % Chip.Flash.Length];
            }
            default: return 0;
        }
    }
}

/// <summary>
/// BUSCTRL (§2.1.5): BUS_PRIORITY de los cuatro maestros y BUS_PRIORITY_ACK, que la confirma enseguida (el emulador no tiene transacciones
/// en vuelo que esperar; el SDK la espera tras cambiarla). Los contadores de rendimiento y su selección se escriben y se leen; no cuentan.
/// </summary>
public sealed class RpBusCtrl(Rp2040Chip chip) : RpPeripheral(chip)
{
    private uint _priority;
    private readonly uint[] _perf = new uint[8];

    public override void Reset()
    {
        _priority = 0;
        for (int i = 0; i < 4; i++) (_perf[2 * i], _perf[2 * i + 1]) = (0, 0x1F);
    }

    public override uint Read(uint offset) => offset switch
    {
        0x00 => _priority,
        0x04 => 1,
        >= 0x08 and <= 0x24 => _perf[(offset - 0x08) / 4],
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset == 0x00) _priority = Merge(_priority, value, mask) & 0x1111;
        else if (offset is >= 0x08 and <= 0x24)
        {
            int i = (int)(offset - 0x08) / 4;
            // Escribir un contador lo pone a 0; la selección se guarda.
            _perf[i] = (i & 1) == 0 ? 0 : Merge(_perf[i], value, mask) & 0x1F;
        }
    }
}
