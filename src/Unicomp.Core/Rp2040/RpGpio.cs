// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Rp2040;

/// <summary>Lo que un periférico saca por un pin: nivel, habilitación de salida y la señal de la frontera (UART, I²C).</summary>
public readonly record struct RpPinDrive(bool Out, bool Oe, int Signal = PinState.SimpleGpio, bool OpenDrain = false);

/// <summary>
/// IO_BANK0 (§2.19.6): la función de cada GPIO (FUNCSEL: SPI, UART, I²C, PWM, SIO, PIO0, PIO1…), las anulaciones de salida, de
/// habilitación, de entrada y de IRQ, y las interrupciones por nivel y por flanco de cada pin hacia cada núcleo (INTR, PROCn_INTE,
/// INTF, INTS e IO_IRQ_BANK0). Con PADS_BANK0 (pull-up, pull-down, IE, OD, intensidad) saca el <see cref="PinState"/> de cada pin
/// hacia el mundo cuando cambia. Un pin en salida se lee a sí mismo; uno en entrada, lo que diga el mundo.
/// </summary>
public sealed class RpGpio : RpPeripheral
{
    public const int Pins = 30;
    public const int FuncSpi = 1, FuncUart = 2, FuncI2c = 3, FuncPwm = 4, FuncSio = 5, FuncPio0 = 6, FuncPio1 = 7, FuncNull = 0x1F;

    private readonly uint[] _ctrl = new uint[Pins];
    private readonly uint[] _intr = new uint[4];
    private readonly uint[,] _inte = new uint[2, 4], _intf = new uint[2, 4];
    private readonly uint[] _dormant = new uint[12];
    private uint _world, _levels, _padOut, _padOe, _softI2cCandidate, _lastSoft;

    /// <summary>Los pines que eran de un I²C y ahora mueve el programa por el SIO (el I²C por software sobre los mismos pines).</summary>
    public uint SoftI2cPins
    {
        get
        {
            uint m = 0;
            for (int pin = 0; pin < Pins; pin++)
                if (Function(pin) == FuncSio && (_softI2cCandidate >> pin & 1) != 0) m |= 1u << pin;
            return m;
        }
    }
    private readonly PinState?[] _emitted = new PinState?[Pins];

    public RpGpio(Rp2040Chip chip) : base(chip) => Array.Fill(_ctrl, (uint)FuncNull);

    public override void Reset()
    {
        Array.Fill(_ctrl, (uint)FuncNull);
        _softI2cCandidate = _lastSoft = 0;
        Array.Clear(_intr);
        Array.Clear(_inte);
        Array.Clear(_intf);
        Array.Clear(_dormant);
        Refresh();
    }

    public int Function(int pin) => (int)(_ctrl[pin] & 0x1F);

    /// <summary>Lo que lee GPIO_IN del SIO y los periféricos: el nivel de cada pin tras INOVER (0 sin IE).</summary>
    public uint InputLevels => _levels;

    public bool Level(int pin) => (_levels >> pin & 1) != 0;

    /// <summary>Lo que sale hacia los pads (OUTTOPAD) y su habilitación (OETOPAD).</summary>
    public uint PadOut => _padOut;

    public uint PadOe => _padOe;

    /// <summary>Pines unidos a algo de la propia placa (el CYW43439 de la Pico W): su <see cref="PinState"/> no sale al anfitrión.</summary>
    public uint Internal { get; set; }

    /// <summary>Cambió lo que sale hacia un pad (habilitación, nivel): el 1-Wire y el CS de SPI por llamadas.</summary>
    public event Action<int, bool, bool>? PadChanged;

    /// <summary>Cambió el nivel que ve el chip en un pin (los puntos de parada por flanco del depurador).</summary>
    public event Action<int, bool>? LevelChanged;

    /// <summary>Un nivel del mundo en un pin (desde la frontera), en el instante de ahora.</summary>
    public void Input(int pin, bool level)
    {
        if ((uint)pin >= Pins) return;
        uint bit = 1u << pin;
        uint w = level ? _world | bit : _world & ~bit;
        if (w == _world) return;
        _world = w;
        Inputs();
    }

    private RpPinDrive Drive(int pin)
    {
        switch (Function(pin))
        {
            case FuncSpi: return Chip.Spis[pin >> 3 & 1].PinDrive(pin & 3);
            case FuncUart: return Chip.Uarts[(pin + 4) >> 3 & 1].PinDrive(pin & 3);
            case FuncI2c: return Chip.I2cs[pin >> 1 & 1].PinDrive(pin & 1);
            case FuncPwm: return Chip.Pwm.PinDrive(pin >> 1 & 7, pin & 1);
            case FuncSio: return new RpPinDrive((Chip.Sio.Out >> pin & 1) != 0, (Chip.Sio.Oe >> pin & 1) != 0);
            case FuncPio0: return Chip.Pios[0].PinDrive(pin);
            case FuncPio1: return Chip.Pios[1].PinDrive(pin);
            default: return default;
        }
    }

    /// <summary>
    /// Recalcula la salida de los pines (todos, o los de <paramref name="pins"/> cuando solo cambió lo que saca un periférico ya elegido:
    /// el PIO de la Pico W mueve su bus millones de veces) y la manda al mundo si cambió (y las entradas, que en salida se leen a sí mismas).
    /// </summary>
    public void Refresh(uint pins = uint.MaxValue)
    {
        bool all = pins == uint.MaxValue;
        if (all) InputMasks();
        uint padOut = _padOut & ~pins, padOe = _padOe & ~pins;
        for (int pin = 0; pin < Pins; pin++)
        {
            if ((pins >> pin & 1) == 0) continue;
            var d = Drive(pin);
            uint c = _ctrl[pin];
            bool o = (c >> 8 & 3) switch { 0 => d.Out, 1 => !d.Out, 2 => false, _ => true };
            bool e = (c >> 12 & 3) switch { 0 => d.Oe, 1 => !d.Oe, 2 => false, _ => true };
            uint pad = Chip.Pads.Pad(pin);
            if ((pad & 0x80) != 0) e = false;
            if (o) padOut |= 1u << pin;
            if (e) padOe |= 1u << pin;
            int f = Function(pin);
            // Un pin que era de I²C y pasa al SIO sigue siendo del bus (MicroPython hace así el escaneo, por software): ver RpSoftI2c.
            if (f == FuncI2c) _softI2cCandidate |= 1u << pin;
            else if (f != FuncSio) _softI2cCandidate &= ~(1u << pin);
            bool soft = f == FuncSio && (_softI2cCandidate >> pin & 1) != 0;
            // Los pines que no salen de la placa (la radio de la Pico W) no van al mundo: su reloj de bus cambia millones de veces.
            if ((Internal >> pin & 1) != 0) continue;
            if (soft) d = d with { Signal = (pin & 1) == 0 ? I2cBus.Signals[pin >> 1 & 1].Sda : I2cBus.Signals[pin >> 1 & 1].Scl };
            var mode = e ? (f is FuncSio or FuncPio0 or FuncPio1 ? PinMode.GpioOutput : PinMode.PeripheralOutput) : PinMode.Input;
            // El I²C saca solo ceros (drenador abierto): en la frontera el pin queda suelto en alto con su señal y las transacciones van por llamadas.
            if ((f == FuncI2c && (c >> 12 & 3) == 0 && (c >> 8 & 3) == 0) || soft)
            {
                mode = PinMode.PeripheralOutput;
                o = true;
            }
            bool analog = (pad & 0x40) == 0 && pin >= 26 && !e;
            var state = PinState.Create(pin, analog ? PinMode.Analog : mode, o && mode != PinMode.Input, (pad & 8) != 0, (pad & 4) != 0, (pad & 0x40) != 0,
                (int)(pad >> 4 & 3), d.OpenDrain || f == FuncI2c || soft, d.Signal);
            if (_emitted[pin] != state)
            {
                _emitted[pin] = state;
                Chip.Host.PinChanged(Chip.NowNs, state);
            }
        }
        uint softNow = all ? SoftI2cPins : _lastSoft;
        uint changed = (padOut ^ _padOut) | (padOe ^ _padOe) | (softNow ^ _lastSoft);
        _lastSoft = softNow;
        _padOut = padOut;
        _padOe = padOe;
        if (PadChanged is { } handler)
            for (uint m = changed; m != 0; m &= m - 1)
            {
                int pin = System.Numerics.BitOperations.TrailingZeroCount(m);
                handler(pin, (padOe >> pin & 1) != 0, (padOut >> pin & 1) != 0);
            }
        Inputs();
        if (all) Chip.Pwm.Publish();
    }

    private uint _inputEnable, _inputInvert, _inputLow, _inputHigh;

    private void InputMasks()
    {
        (_inputEnable, _inputInvert, _inputLow, _inputHigh) = (0, 0, 0, 0);
        for (int pin = 0; pin < Pins; pin++)
        {
            uint bit = 1u << pin;
            if ((Chip.Pads.Pad(pin) & 0x40) != 0) _inputEnable |= bit;
            switch (_ctrl[pin] >> 16 & 3)
            {
                case 1: _inputInvert |= bit; break;
                case 2: _inputLow |= bit; break;
                case 3: _inputHigh |= bit; break;
            }
        }
    }

    private void Inputs()
    {
        // IE del pad y INOVER de cada pin, en máscaras (las rehace el Refresh completo, que es el que sigue a sus escrituras).
        uint raw = ((_padOe & _padOut) | (~_padOe & _world)) & _inputEnable;
        uint levels = ((raw ^ _inputInvert) & ~_inputLow) | _inputHigh;
        uint changed = levels ^ _levels;
        uint old = _levels;
        _levels = levels;
        if (changed == 0) return;
        for (uint m = changed; m != 0; m &= m - 1)
        {
            int pin = System.Numerics.BitOperations.TrailingZeroCount(m);
            bool v = (levels >> pin & 1) != 0;
            bool irqLevel = (_ctrl[pin] >> 28 & 3) switch { 0 => v, 1 => !v, 2 => false, _ => true };
            bool wasIrq = (_ctrl[pin] >> 28 & 3) switch { 0 => (old >> pin & 1) != 0, 1 => (old >> pin & 1) == 0, 2 => false, _ => true };
            if (irqLevel != wasIrq) _intr[pin / 8] |= (irqLevel ? 8u : 4u) << (4 * (pin % 8));
            LevelChanged?.Invoke(pin, v);
        }
        Chip.Pios[0].InputsChanged();
        Chip.Pios[1].InputsChanged();
        Chip.Pwm.InputsChanged(changed);
        DormantWake();
        Chip.Uarts[0].InputsChanged(changed);
        Chip.Uarts[1].InputsChanged(changed);
        Irqs();
    }

    /// <summary>INTR con los bits de nivel de ahora (los de flanco quedan hasta que se borran).</summary>
    /// <summary>DORMANT_WAKE_INTS: los sucesos de INTR con su máscara de DORMANT_WAKE_INTE, y los forzados.</summary>
    private uint DormantInts(int reg) => (Raw(reg) & _dormant[reg]) | _dormant[4 + reg];

    /// <summary>Mira si ya hay un suceso de despertar al entrar en DORMANT.</summary>
    internal void DormantWakeCheck() => DormantWake();

    /// <summary>Un suceso que despierta de DORMANT.</summary>
    private void DormantWake()
    {
        if (!Chip.Dormant) return;
        for (int r = 0; r < 4; r++)
            if (DormantInts(r) != 0)
            {
                Chip.WakeFromDormant();
                return;
            }
    }

    private uint Raw(int reg)
    {
        uint v = _intr[reg];
        for (int i = 0; i < 8; i++)
        {
            int pin = reg * 8 + i;
            if (pin >= Pins) break;
            bool l = (_levels >> pin & 1) != 0;
            l = (_ctrl[pin] >> 28 & 3) switch { 0 => l, 1 => !l, 2 => false, _ => true };
            v |= (l ? 2u : 1u) << (4 * i);
        }
        return v;
    }

    private uint Status(int pin)
    {
        var d = Drive(pin);
        uint bit = 1u << pin;
        return (d.Out ? 1u << 8 : 0) | ((_padOut & bit) != 0 ? 1u << 9 : 0) | (d.Oe ? 1u << 12 : 0) | ((_padOe & bit) != 0 ? 1u << 13 : 0)
            | ((_levels & bit) != 0 ? 1u << 17 | 1u << 19 : 0);
    }

    private void Irqs()
    {
        for (int core = 0; core < 2; core++)
        {
            bool any = false;
            for (int r = 0; r < 4 && !any; r++) any = (_inte[core, r] | _intf[core, r]) != 0 && ((Raw(r) & _inte[core, r]) | _intf[core, r]) != 0;
            Chip.SetIrq(core, Rp2040Chip.IrqIoBank0, any);
        }
    }

    public override uint Read(uint offset)
    {
        if (offset < Pins * 8) return (offset & 4) != 0 ? _ctrl[offset / 8] : Status((int)(offset / 8));
        return offset switch
        {
            >= 0xF0 and <= 0xFC => Raw((int)(offset - 0xF0) / 4),
            >= 0x100 and <= 0x10C => _inte[0, (offset - 0x100) / 4],
            >= 0x110 and <= 0x11C => _intf[0, (offset - 0x110) / 4],
            >= 0x120 and <= 0x12C => (Raw((int)(offset - 0x120) / 4) & _inte[0, (offset - 0x120) / 4]) | _intf[0, (offset - 0x120) / 4],
            >= 0x130 and <= 0x13C => _inte[1, (offset - 0x130) / 4],
            >= 0x140 and <= 0x14C => _intf[1, (offset - 0x140) / 4],
            >= 0x150 and <= 0x15C => (Raw((int)(offset - 0x150) / 4) & _inte[1, (offset - 0x150) / 4]) | _intf[1, (offset - 0x150) / 4],
            >= 0x160 and <= 0x17C => _dormant[(offset - 0x160) / 4],
            >= 0x180 and <= 0x18C => DormantInts((int)(offset - 0x180) / 4),
            _ => 0,
        };
    }

    public override void Write(uint offset, uint value, uint mask)
    {
        if (offset < Pins * 8)
        {
            if ((offset & 4) == 0) return;
            int pin = (int)(offset / 8);
            uint before = _ctrl[pin];
            _ctrl[pin] = Merge(_ctrl[pin], value, mask) & 0x3033331F;
            if (before != _ctrl[pin]) Refresh();
            return;
        }
        switch (offset)
        {
            case >= 0xF0 and <= 0xFC:
            {
                int r = (int)(offset - 0xF0) / 4;
                // Solo los bits de flanco se borran escribiendo 1.
                _intr[r] = ClearOnOne(_intr[r], value & 0xCCCCCCCC, mask);
                break;
            }
            case >= 0x100 and <= 0x10C: _inte[0, (offset - 0x100) / 4] = Merge(_inte[0, (offset - 0x100) / 4], value, mask); break;
            case >= 0x110 and <= 0x11C: _intf[0, (offset - 0x110) / 4] = Merge(_intf[0, (offset - 0x110) / 4], value, mask); break;
            case >= 0x130 and <= 0x13C: _inte[1, (offset - 0x130) / 4] = Merge(_inte[1, (offset - 0x130) / 4], value, mask); break;
            case >= 0x140 and <= 0x14C: _intf[1, (offset - 0x140) / 4] = Merge(_intf[1, (offset - 0x140) / 4], value, mask); break;
            case >= 0x160 and <= 0x17C:
                _dormant[(offset - 0x160) / 4] = Merge(_dormant[(offset - 0x160) / 4], value, mask);
                DormantWake();
                break;
            default: return;
        }
        Irqs();
    }
}

/// <summary>PADS_BANK0 (§2.19.6.3): por pin OD, IE, DRIVE, PUE, PDE, SCHMITT y SLEWFAST; al reinicio IE = 1, 4 mA y pull-down.</summary>
public sealed class RpPads : RpPeripheral
{
    private readonly uint[] _pads = new uint[RpGpio.Pins];
    private uint _voltage, _swclk, _swd;

    public RpPads(Rp2040Chip chip) : base(chip) => Fill();

    private void Fill()
    {
        Array.Fill(_pads, 0x56u);
        (_voltage, _swclk, _swd) = (0, 0xDA, 0x5A);
    }

    public override void Reset()
    {
        Fill();
        Chip.Gpio?.Refresh();
    }

    public uint Pad(int pin) => _pads[pin];

    public override uint Read(uint offset) => offset switch
    {
        0x0 => _voltage,
        >= 0x4 and < 0x4 + RpGpio.Pins * 4 => _pads[(offset - 4) / 4],
        0x7C => _swclk,
        0x80 => _swd,
        _ => 0,
    };

    public override void Write(uint offset, uint value, uint mask)
    {
        switch (offset)
        {
            case 0x0: _voltage = Merge(_voltage, value, mask) & 1; break;
            case >= 0x4 and < 0x4 + RpGpio.Pins * 4:
            {
                int pin = (int)(offset - 4) / 4;
                uint before = _pads[pin];
                _pads[pin] = Merge(_pads[pin], value, mask) & 0xFF;
                if (before != _pads[pin]) Chip.Gpio.Refresh();
                break;
            }
            case 0x7C: _swclk = Merge(_swclk, value, mask) & 0xFF; break;
            case 0x80: _swd = Merge(_swd, value, mask) & 0xFF; break;
        }
    }
}
