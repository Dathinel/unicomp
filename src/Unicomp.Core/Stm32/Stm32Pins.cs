// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Stm32;

/// <summary>
/// Lo eléctrico de los pines de un STM32 a partir de los registros que manda el puente de Renode (F11): el modo, las resistencias, el
/// drenador abierto y el nivel de cada pin (<see cref="PinState"/>), qué periférico lleva un pin en función alternativa (la señal que
/// reconoce la frontera: I²C, UART, SPI) y el PWM de los temporizadores. F1 (RM0008 §9.2): CRL, CRH, IDR, ODR y el MAPR del AFIO; la
/// función alternativa sale de la tabla de pines por omisión (con los remapeos del I2C1, la USART1 y el SPI1). F4 (RM0368 §8.4):
/// MODER, OTYPER, PUPDR, IDR, ODR, AFRL y AFRH; la función sale del número de AF de cada pin (tabla 9 de la hoja del F401).
/// </summary>
public sealed class Stm32Pins
{
    /// <summary>Lo que lleva un pin en función alternativa.</summary>
    public enum Role { None, UartTx, UartRx, I2cScl, I2cSda, SpiSck, SpiMosi, SpiMiso, Timer }

    /// <summary>La función de un pin: el periférico (índice de UART del monitor, bus de I²C o SPI, temporizador) y el canal (0–3).</summary>
    public readonly record struct PinFunction(Role Role, int Unit, int Channel = 0);

    private readonly bool _f1;
    private readonly uint[][] _ports = new uint[4][];
    private readonly uint[][] _timers;
    private readonly PinState[] _states = new PinState[64];
    private readonly PinFunction[] _functions = new PinFunction[64];
    private uint _mapr;

    public Stm32Pins(McuFamily family)
    {
        ArgumentNullException.ThrowIfNull(family);
        if (!family.IsStm32Family) throw new ArgumentException("No es un STM32.", nameof(family));
        _f1 = family == McuFamily.Stm32F1;
        _timers = new uint[_f1 ? 4 : 8][];
        TimerClockHz = _f1 ? 72_000_000 : 84_000_000;
        for (int g = 0; g < 64; g++) _states[g] = family.ResetState(g);
    }

    /// <summary>
    /// El reloj de los temporizadores con la configuración del núcleo STM32 de Arduino (72 MHz en el F103, 84 en el F401, tanto en
    /// APB1 ×2 como en APB2). shortcut: no se lee del RCC; si un programa cambia los relojes, leerlo de la foto del RCC.
    /// </summary>
    public int TimerClockHz { get; }

    public PinState State(int gpio) => _states[gpio];

    public PinFunction FunctionOf(int gpio) => _functions[gpio];

    /// <summary>Los temporizadores de la foto «T» por su índice: TIM1–TIM4 en el F1; TIM1–TIM5, TIM9, TIM10 y TIM11 en el F4.</summary>
    public int TimerNumber(int index) => _f1 ? index + 1 : index < 5 ? index + 1 : index + 4;

    /// <summary>Un puerto nuevo (índice 0–3 = A–D); devuelve los números de los pines que cambiaron.</summary>
    public IReadOnlyList<int> Port(int port, ReadOnlySpan<uint> regs)
    {
        if (port is < 0 or > 3) return [];
        if (regs.Length < (_f1 ? 4 : 7)) throw new CosimProtocolException($"foto del puerto {port} con {regs.Length} registros");
        _ports[port] = regs.ToArray();
        bool remapped = _f1 && regs.Length > 4 && _mapr != regs[4];
        if (_f1 && regs.Length > 4) _mapr = regs[4];
        var changed = new List<int>();
        // Una UART del F1 cuyo TX está en función alternativa hace de RX en su pin de entrada (el F1 no lo dice en el registro).
        for (int g = remapped ? 0 : port * 16; g < (remapped ? 64 : (port + 1) * 16); g++)
        {
            var (state, function) = Decode(g);
            if (state != _states[g] || function != _functions[g])
            {
                (_states[g], _functions[g]) = (state, function);
                changed.Add(g);
            }
        }
        if (_f1)
        {
            // El RX de una UART depende del TX de otro pin (quizá de otro puerto): se rehacen los RX conocidos.
            foreach (int rx in new[] { 10, 3, 27, 23, 6, 20, 30 })
            {
                if (_ports[rx / 16] is null || changed.Contains(rx)) continue;
                var (state, function) = Decode(rx);
                if (state == _states[rx] && function == _functions[rx]) continue;
                (_states[rx], _functions[rx]) = (state, function);
                changed.Add(rx);
            }
        }
        return changed;
    }

    /// <summary>
    /// Un temporizador nuevo: CR1, CCMR1, CCMR2, CCER, PSC, ARR, CCR1–CCR4 y BDTR. En el F1 un canal encendido (CCxE) se queda el pin que
    /// comparte con una UART o un SPI (PA9 es TX de la USART1 y TIM1_CH2): devuelve los pines que cambiaron de función.
    /// </summary>
    public IReadOnlyList<int> Timer(int index, ReadOnlySpan<uint> regs)
    {
        if (index < 0 || index >= _timers.Length) return [];
        if (regs.Length < 11) throw new CosimProtocolException($"foto del temporizador {index} con {regs.Length} registros");
        _timers[index] = regs.ToArray();
        var changed = new List<int>();
        if (!_f1) return changed;
        for (int g = 0; g < 64; g++)
        {
            if (_ports[g / 16] is null || F1Timer(g, _mapr).Unit != index + 1) continue;
            var (state, function) = Decode(g);
            if (state == _states[g] && function == _functions[g]) continue;
            (_states[g], _functions[g]) = (state, function);
            changed.Add(g);
        }
        return changed;
    }

    /// <summary>RM0008 §9.3.7 y AFIO_MAPR: canales principales de TIM1–4, incluidos los remapeos.</summary>
    private static PinFunction F1Timer(int g, uint mapr)
    {
        uint t1 = (mapr >> 6) & 3, t2 = (mapr >> 8) & 3, t3 = (mapr >> 10) & 3;
        if (t1 < 2 && g is >= 8 and <= 11) return new(Role.Timer, 1, g - 8);
        for (int ch = 0; ch < 4; ch++)
        {
            int pin2 = ch switch { 0 => (t2 & 1) != 0 ? 15 : 0, 1 => (t2 & 1) != 0 ? 19 : 1,
                2 => (t2 & 2) != 0 ? 26 : 2, _ => (t2 & 2) != 0 ? 27 : 3 };
            if (g == pin2) return new(Role.Timer, 2, ch);
            int pin3 = t3 == 3 ? 38 + ch : ch < 2 ? (t3 == 2 ? 20 : 6) + ch : 14 + ch;
            if (t3 != 1 && g == pin3) return new(Role.Timer, 3, ch);
            if (g == (((mapr & (1u << 12)) != 0 ? 60 : 22) + ch)) return new(Role.Timer, 4, ch);
        }
        return default;
    }

    private bool ChannelEnabled(PinFunction t) =>
        t.Unit >= 1 && t.Unit <= _timers.Length && _timers[t.Unit - 1] is { } r && ((r[3] >> (4 * t.Channel)) & 1) != 0;

    /// <summary>El PWM del pin si lo lleva un canal de temporizador (null si no es de ninguno).</summary>
    public PwmDescriptor? Pwm(int gpio)
    {
        var f = _functions[gpio];
        if (f.Role != Role.Timer) return null;
        int index = _f1 ? f.Unit - 1 : f.Unit <= 5 ? f.Unit - 1 : f.Unit - 4;
        var r = index >= 0 && index < _timers.Length ? _timers[index] : null;
        if (r is null) return new PwmDescriptor(gpio, f.Channel, false, 0, 0, 0, 16, 0);
        uint cr1 = r[0], ccmr = f.Channel < 2 ? r[1] : r[2], ccer = r[3], psc = r[4], arr = r[5], ccr = r[6 + f.Channel], bdtr = r[10];
        uint mode = (ccmr >> (f.Channel % 2 == 0 ? 4 : 12)) & 7;
        bool enabled = ((ccer >> (4 * f.Channel)) & 1) != 0 && (f.Unit != 1 || (bdtr & 0x8000) != 0);
        bool polarity = ((ccer >> (4 * f.Channel + 1)) & 1) != 0;
        bool running = (cr1 & 1) != 0;
        int bits = Math.Max(1, (int)Math.Ceiling(Math.Log2(arr + 1.0)));
        if (!enabled || mode is not (6 or 7 or 4 or 5))
            return new PwmDescriptor(gpio, f.Channel, false, 0, 0, 0, (uint)bits, 0);
        // Forzado (100: inactivo, 101: activo) es un nivel fijo; PWM 1 (110) está alto mientras CNT < CCR, PWM 2 (111) al revés.
        if (mode is 4 or 5 || !running)
        {
            bool high = (mode == 5) ^ polarity;
            if (mode is 6 or 7) high = polarity;
            return new PwmDescriptor(gpio, f.Channel, false, 0, 0, 0, (uint)bits, high ? 2u : 0u);
        }
        double tick = (psc + 1.0) / TimerClockHz * 1e12;
        // RM0008 §14.3.2/§15.3.2: en CMS el contador recorre 0 → ARR → 0 (2·ARR ticks).
        bool centered = (cr1 & 0x60) != 0;
        double counts = centered ? 2.0 * arr : arr + 1.0;
        ulong period = (ulong)Math.Round(counts * tick);
        ulong high1 = (ulong)Math.Round(Math.Min(centered ? 2.0 * ccr : ccr, counts) * tick);
        uint flags = 1u | ((mode == 7) ^ polarity ? 4u : 0u);
        return new PwmDescriptor(gpio, f.Channel, false, period, high1, 0, (uint)bits, flags);
    }

    /// <summary>Los pines que lleva ahora el SPI <paramref name="bus"/> (SCK, MOSI, MISO; −1 si ninguno).</summary>
    public (int Sck, int Mosi, int Miso) SpiPins(int bus)
    {
        int sck = -1, mosi = -1, miso = -1;
        for (int g = 0; g < 64; g++)
        {
            var f = _functions[g];
            if (f.Unit != bus) continue;
            if (f.Role == Role.SpiSck) sck = g;
            else if (f.Role == Role.SpiMosi) mosi = g;
            else if (f.Role == Role.SpiMiso) miso = g;
        }
        return (sck, mosi, miso);
    }

    // ---------------------------------------------------------------- decodificación

    private static readonly int[] UartSignals = [14, 17, 198];

    private (PinState, PinFunction) Decode(int g)
    {
        var regs = _ports[g / 16];
        if (regs is null) return (_states[g], _functions[g]);
        int pin = g % 16;
        return _f1 ? DecodeF1(g, pin, regs) : DecodeF4(g, pin, regs);
    }

    private (PinState, PinFunction) DecodeF1(int g, int pin, uint[] regs)
    {
        uint cr = (pin < 8 ? regs[0] : regs[1]) >> (4 * (pin % 8));
        uint mode = cr & 3, cnf = (cr >> 2) & 3;
        bool odr = ((regs[3] >> pin) & 1) != 0;
        uint mapr = _mapr;
        if (mode == 0)
        {
            if (cnf == 0) return (PinState.Create(g, PinMode.Analog), default);
            var rx = F1Rx(g);
            // El puerto F1 de Renode copia el nivel de la entrada en ODR: con ODR igual a IDR no se sabe si lo escribió el programa, así
            // que el pull sigue el de antes. shortcut: cambiar de pull-down a pull-up con la entrada ya alta no se ve; si hace falta, seguir
            // las escrituras de ODR/BSRR/BRR en el puente.
            bool idr = ((regs[2] >> pin) & 1) != 0;
            var was = _states[g];
            if (cnf == 2 && odr == idr && was.Mode == PinMode.Input && (was.PullUp || was.PullDown)) odr = was.PullUp;
            var input = cnf == 2
                ? PinState.Create(g, PinMode.Input, pullUp: odr, pullDown: !odr, inputEnabled: true, signal: Signal(rx))
                : PinState.Create(g, PinMode.Input, inputEnabled: true, signal: Signal(rx));
            return (input, rx);
        }
        bool openDrain = (cnf & 1) != 0;
        if ((cnf & 2) == 0) return (PinState.Create(g, PinMode.GpioOutput, level: odr, openDrain: openDrain, drive: 2), default);
        var f = F1Alternate(g, openDrain, mapr);
        // El núcleo STM32 pone el MISO también en función alternativa push-pull: con el SCK de su SPI activo, es el MISO.
        var (sck, spi) = g switch { 6 when (mapr & 1) == 0 => (5, 0), 20 when (mapr & 1) != 0 => (19, 0), 30 => (29, 1), _ => (-1, 0) };
        if (!openDrain && sck >= 0 && SpiActive(sck) && !(f.Role == Role.Timer && ChannelEnabled(f))) f = new(Role.SpiMiso, spi);
        if (!openDrain && f.Role != Role.Timer && F1Timer(g, mapr) is { Role: Role.Timer } timer && ChannelEnabled(timer)) f = timer;
        return (Peripheral(g, f, openDrain), f);
    }

    private static (PinState, PinFunction) DecodeF4(int g, int pin, uint[] regs)
    {
        uint mode = (regs[0] >> (2 * pin)) & 3;
        bool openDrain = ((regs[1] >> pin) & 1) != 0;
        uint pupd = (regs[2] >> (2 * pin)) & 3;
        bool odr = ((regs[4] >> pin) & 1) != 0;
        int af = (int)(((pin < 8 ? regs[5] : regs[6]) >> (4 * (pin % 8))) & 0xF);
        bool up = pupd == 1, down = pupd == 2;
        switch (mode)
        {
            case 0: return (PinState.Create(g, PinMode.Input, pullUp: up, pullDown: down, inputEnabled: true), default);
            case 1: return (PinState.Create(g, PinMode.GpioOutput, level: odr, openDrain: openDrain, pullUp: up, pullDown: down, drive: 2), default);
            case 3: return (PinState.Create(g, PinMode.Analog), default);
        }
        var f = F4Alternate(g, af);
        var state = Peripheral(g, f, openDrain);
        if (up || down) state = new PinState(state.Raw | (up ? 1u << 12 : 0) | (down ? 1u << 13 : 0));
        return (state, f);
    }

    private static int Signal(PinFunction f) => f.Role switch
    {
        Role.UartTx or Role.UartRx => UartSignals[f.Unit],
        Role.I2cScl when f.Unit < I2cBus.Signals.Length => I2cBus.Signals[f.Unit].Scl,
        Role.I2cSda when f.Unit < I2cBus.Signals.Length => I2cBus.Signals[f.Unit].Sda,
        _ => PinState.SimpleGpio,
    };

    /// <summary>Un pin en función alternativa: los de entrada del periférico (RX, MISO) son entradas; los demás, salidas del periférico.</summary>
    private static PinState Peripheral(int g, PinFunction f, bool openDrain) => f.Role switch
    {
        Role.UartRx or Role.SpiMiso => PinState.Create(g, PinMode.Input, inputEnabled: true, signal: Signal(f)),
        // En reposo el TX de la UART y las líneas de I²C están altas.
        Role.UartTx or Role.I2cScl or Role.I2cSda => PinState.Create(g, PinMode.PeripheralOutput, level: true, openDrain: openDrain, inputEnabled: true, drive: 2, signal: Signal(f)),
        _ => PinState.Create(g, PinMode.PeripheralOutput, openDrain: openDrain, inputEnabled: true, drive: 2),
    };

    // RM0008 §9.3, tabla 5 de la hoja del F103: la función alternativa de cada pin sin remapear (y los remapeos del MAPR que usa Arduino).
    private static PinFunction F1Alternate(int g, bool openDrain, uint mapr)
    {
        bool i2c1Remap = (mapr & 2) != 0, usart1Remap = (mapr & 4) != 0, spi1Remap = (mapr & 1) != 0;
        // El I²C va en drenador abierto: así se distingue de un temporizador o una UART en el mismo pin.
        if (openDrain)
        {
            return g switch
            {
                22 when !i2c1Remap => new(Role.I2cScl, 0),
                23 when !i2c1Remap => new(Role.I2cSda, 0),
                24 when i2c1Remap => new(Role.I2cScl, 0),
                25 when i2c1Remap => new(Role.I2cSda, 0),
                26 => new(Role.I2cScl, 1),
                27 => new(Role.I2cSda, 1),
                _ => default,
            };
        }
        return g switch
        {
            9 when !usart1Remap => new(Role.UartTx, 0),
            22 when usart1Remap => new(Role.UartTx, 0),
            2 => new(Role.UartTx, 1),
            26 => new(Role.UartTx, 2),
            5 when !spi1Remap => new(Role.SpiSck, 0),
            7 when !spi1Remap => new(Role.SpiMosi, 0),
            19 when spi1Remap => new(Role.SpiSck, 0),
            21 when spi1Remap => new(Role.SpiMosi, 0),
            29 => new(Role.SpiSck, 1),
            31 => new(Role.SpiMosi, 1),
            _ => F1Timer(g, mapr),
        };
    }

    /// <summary>El RX (o el MISO) de un F1 en un pin de entrada: el de la UART cuyo TX está en función alternativa.</summary>
    private PinFunction F1Rx(int g)
    {
        uint mapr = _mapr;
        bool usart1Remap = (mapr & 4) != 0, spi1Remap = (mapr & 1) != 0;
        return g switch
        {
            10 when !usart1Remap && TxActive(9) => new(Role.UartRx, 0),
            23 when usart1Remap && TxActive(22) => new(Role.UartRx, 0),
            3 when TxActive(2) => new(Role.UartRx, 1),
            27 when TxActive(26) => new(Role.UartRx, 2),
            6 when !spi1Remap && SpiActive(5) => new(Role.SpiMiso, 0),
            20 when spi1Remap && SpiActive(19) => new(Role.SpiMiso, 0),
            30 when SpiActive(29) => new(Role.SpiMiso, 1),
            _ => default,
        };
    }

    private bool TxActive(int tx) => _ports[tx / 16] is not null && F1Alternate(tx, false, _mapr).Role == Role.UartTx && IsAlternatePushPull(tx);

    private bool SpiActive(int sck) => _ports[sck / 16] is not null && IsAlternatePushPull(sck) && F1Alternate(sck, false, _mapr).Role == Role.SpiSck;

    private bool IsAlternatePushPull(int g)
    {
        var regs = _ports[g / 16]!;
        int pin = g % 16;
        uint cr = (pin < 8 ? regs[0] : regs[1]) >> (4 * (pin % 8));
        return (cr & 3) != 0 && ((cr >> 2) & 3) == 2;
    }

    // Tabla 9 de la hoja del STM32F401 (la función de cada AF por pin) para los periféricos que ve la frontera.
    private static PinFunction F4Alternate(int g, int af) => (af, g) switch
    {
        (1, >= 8 and <= 11) => new(Role.Timer, 1, g - 8),
        (1, 0 or 5 or 15) => new(Role.Timer, 2, 0),
        (1, 1 or 19) => new(Role.Timer, 2, 1),
        (1, 2 or 26) => new(Role.Timer, 2, 2),
        (1, 3) => new(Role.Timer, 2, 3),
        (2, 6 or 20 or 38) => new(Role.Timer, 3, 0),
        (2, 7 or 21 or 39) => new(Role.Timer, 3, 1),
        (2, 16 or 40) => new(Role.Timer, 3, 2),
        (2, 17 or 41) => new(Role.Timer, 3, 3),
        (2, >= 22 and <= 25) => new(Role.Timer, 4, g - 22),
        (2, >= 0 and <= 3) => new(Role.Timer, 5, g),
        (3, 2 or 3) => new(Role.Timer, 9, g - 2),
        (3, 24) => new(Role.Timer, 10, 0),
        (3, 25) => new(Role.Timer, 11, 0),
        (4, 22 or 24) => new(Role.I2cScl, 0),
        (4, 23 or 25) => new(Role.I2cSda, 0),
        (4, 26) => new(Role.I2cScl, 1),
        (9, 19) => new(Role.I2cSda, 1),
        (4, 8) => new(Role.I2cScl, 2),
        (4, 41) => new(Role.I2cSda, 2),
        (9, 20) => new(Role.I2cSda, 2),
        (5, 5 or 19) => new(Role.SpiSck, 0),
        (5, 6 or 20) => new(Role.SpiMiso, 0),
        (5, 7 or 21) => new(Role.SpiMosi, 0),
        (5, 29 or 26) => new(Role.SpiSck, 1),
        (5, 30 or 34) => new(Role.SpiMiso, 1),
        (5, 31 or 35) => new(Role.SpiMosi, 1),
        (6, 19 or 42) => new(Role.SpiSck, 2),
        (6, 20 or 43) => new(Role.SpiMiso, 2),
        (6, 21 or 44) => new(Role.SpiMosi, 2),
        // El monitor ve la USART2 como UART 0, la USART1 como 1 y la USART6 como 2.
        (7, 2) => new(Role.UartTx, 0),
        (7, 3) => new(Role.UartRx, 0),
        (7, 9 or 22) => new(Role.UartTx, 1),
        (7, 10 or 23) => new(Role.UartRx, 1),
        (8, 38 or 11) => new(Role.UartTx, 2),
        (8, 39 or 12) => new(Role.UartRx, 2),
        _ => default,
    };
}
