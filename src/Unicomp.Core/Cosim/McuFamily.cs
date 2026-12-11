// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Cosim;

/// <summary>
/// Lo que cambia de una familia de micros en la frontera (§2.4.7): cómo se llaman sus pines y qué número de la frontera es cada uno,
/// su alimentación y su reinicio, qué pines van a la pista analógica, el puente USB de la UART0, los pines solo de entrada y la
/// tensión mínima. El ESP32 (QEMU) y el AVR (núcleo propio, F9) usan la misma frontera con esto distinto.
/// </summary>
public sealed class McuFamily
{
    /// <summary>Fila de la pista analógica que lleva la tensión de alimentación del micro (AVcc del AVR).</summary>
    public const int Supply = -1;

    private readonly Func<string, int?> _gpio;
    private readonly Func<int, bool> _inputOnly;
    private readonly Func<int, string> _label;
    private readonly Func<ComponentDefinition, bool> _is;

    private McuFamily(string name, string supplyPin, string resetPin, int[] analog, int usbTx, int usbRx, double minVdd, double brownout,
        Func<string, int?> gpio, Func<int, bool> inputOnly, Func<int, string> label, Func<ComponentDefinition, bool> isBoard, Func<int, PinState> reset, int pinCount)
    {
        PinCount = pinCount;
        (Name, SupplyPin, ResetPin, AnalogGpios, UsbTx, UsbRx, MinVdd, BrownoutVolts) = (name, supplyPin, resetPin, analog, usbTx, usbRx, minVdd, brownout);
        (_gpio, _inputOnly, _label, _is, ResetState) = (gpio, inputOnly, label, isBoard, reset);
    }

    /// <summary>El ESP32 de QEMU: GPIO del chip, 3V3 y EN, las 18 entradas del ADC.</summary>
    public static readonly McuFamily Esp32 = new("ESP32", "3V3", "EN", [.. CosimLayout.AnalogGpios.ToArray()], 1, 3, 3.0, CircuitMcuPort.BrownoutVolts,
        Esp32Pins.Gpio, CosimLayout.IsInputOnly, g => $"G{g}", Esp32Pins.IsEsp32, PinState.Reset, CosimLayout.Gpios);

    /// <summary>
    /// El ATmega328P de las placas Uno y Nano: los números de Arduino (D0–D13 = 0–13, A0–A7 = 14–21; A6 y A7 solo analógicos), 5V y
    /// RESET, los ocho canales del ADC y AVcc en la fila 8, la UART0 en D1 (TX) y D0 (RX) y el detector de caída de las placas (2,7 V).
    /// </summary>
    public static readonly McuFamily Avr = new("ATmega328P", "5V", "RESET", [14, 15, 16, 17, 18, 19, 20, 21, Supply], 1, 0, 4.5, 2.7,
        AvrGpio, g => g is 20 or 21, g => g < 14 ? $"D{g}" : $"A{g - 14}", IsAvr328, g => PinState.Create(g, PinMode.Input, inputEnabled: true), 22);

    /// <summary>
    /// El ATmega2560 de la placa Mega 2560: D0–D53 = 0–53 y A0–A15 = 54–69 (más de los 40 números del ESP32), 5V y RESET, los 16 canales
    /// del ADC y AVcc en la fila 16, la UART0 en D1/D0.
    /// </summary>
    public static readonly McuFamily Mega = new("ATmega2560", "5V", "RESET", [.. Enumerable.Range(54, 16), Supply], 1, 0, 4.5, 2.7,
        MegaGpio, _ => false, g => g < 54 ? $"D{g}" : $"A{g - 54}", IsMega, g => PinState.Create(g, PinMode.Input, inputEnabled: true), 70);

    /// <summary>
    /// El RP2040 de la Raspberry Pi Pico (núcleo propio, F10): GP0–GP29 = 0–29 (GP23, GP24, GP25 y GP29 son internos de la placa: el
    /// regulador, VBUS, el LED y VSYS/3), 3V3 y RUN, los cuatro canales del ADC (GP26–GP29) y ADC_VREF en la fila 4. El USB es nativo
    /// (no hay puente en pines): el monitor serie lo ve como UART 0 y las UART0 y UART1 como 1 y 2. Al reinicio los pads tienen el
    /// pull-down y la entrada encendidos (§2.19.6.3).
    /// </summary>
    public static readonly McuFamily Rp2040 = new("RP2040", "3V3", "RUN", [26, 27, 28, 29, Supply], -1, -1, 1.62, 1.5,
        Rp2040Gpio, _ => false, g => $"GP{g}", IsRp2040, g => PinState.Create(g, PinMode.Input, pullDown: true, inputEnabled: true), 30);

    /// <summary>
    /// El STM32F103C8 de la Blue Pill (Renode, F11): los pines por su puerto (PA0–PA15 = 0–15, PB0–PB15 = 16–31, PC13–PC15 = 45–47), 3V3 y
    /// RESET, los diez canales del ADC (PA0–PA7, PB0 y PB1) y VDDA en la fila 10. Serial es la USART1 (PA9 TX, PA10 RX), donde va el
    /// adaptador USB-serie; el monitor ve la USART1, la USART2 y la USART3 como UART 0, 1 y 2. Al reinicio, entradas flotantes.
    /// </summary>
    public static readonly McuFamily Stm32F1 = new("STM32F103C8", "3V3", "RESET", [0, 1, 2, 3, 4, 5, 6, 7, 16, 17, Supply], 9, 10, 2.0, 1.9,
        Stm32Gpio, _ => false, Stm32Label, IsStm32F1, g => PinState.Create(g, PinMode.Input, inputEnabled: true), 64);

    /// <summary>
    /// El STM32F401RE de la Nucleo F401RE (Renode, F11): los pines por su puerto (PA0–PD15 = 0–63), 3V3 y RESET, los dieciséis canales del
    /// ADC (PA0–PA7, PB0, PB1 y PC0–PC5) y VDDA en la fila 16. Serial es la USART2 (PA2 TX, PA3 RX), que va al USB del ST-LINK de la placa;
    /// el monitor ve la USART2, la USART1 y la USART6 como UART 0, 1 y 2.
    /// </summary>
    public static readonly McuFamily Stm32F4 = new("STM32F401RE", "3V3", "RESET", [0, 1, 2, 3, 4, 5, 6, 7, 16, 17, 32, 33, 34, 35, 36, 37, Supply], 2, 3, 1.7, 1.6,
        Stm32Gpio, _ => false, Stm32Label, IsStm32F4, g => PinState.Create(g, PinMode.Input, inputEnabled: true), 64);

    /// <summary>Las dos familias STM32 (se emulan con Renode).</summary>
    public bool IsStm32Family => this == Stm32F1 || this == Stm32F4;

    public string Name { get; }

    /// <summary>Cuántos números de pin hay (de 0 a este menos uno).</summary>
    public int PinCount { get; }

    /// <summary>
    /// El maestro I²C de este micro sabe esperar a un esclavo que estira SCL (el bus le contesta «espera»): el AVR y el RP2040 reintentan
    /// en su TWI/DW_apb_i2c; el STM32, en el periférico I2C del puente de Renode (deja el byte pendiente y lo reintenta en la corrida
    /// siguiente, F9). El ESP32 solo con el módulo de QEMU que lo sabe hacer (parche 0014, <see cref="IMcuEngine.SupportsI2cStretch"/>).
    /// </summary>
    public bool I2cMasterWaits => this == Avr || this == Mega || this == Rp2040 || this == Stm32F1 || this == Stm32F4;

    /// <summary>El pin de la placa que alimenta el micro (su VDD).</summary>
    public string SupplyPin { get; }

    /// <summary>El pin de reinicio de la placa (activo bajo, con pull-up).</summary>
    public string ResetPin { get; }

    /// <summary>Qué hay en cada fila de la pista analógica: el número de la frontera del pin, o <see cref="Supply"/>.</summary>
    public IReadOnlyList<int> AnalogGpios { get; }

    /// <summary>Los pines de la UART0 que van al puente USB de la placa (el monitor serie).</summary>
    public int UsbTx { get; }

    public int UsbRx { get; }

    /// <summary>Cuántas UART tiene el chip para el monitor serie (Serial, Serial1…): tres el ESP32, una el 328P, cuatro el 2560.</summary>
    public int Uarts => this == Mega ? 4 : this == Avr ? 1 : 3;

    /// <summary>La UART 0 del monitor es el USB nativo del chip, no una UART en pines con puente (el RP2040).</summary>
    public bool NativeUsb => UsbTx < 0;

    /// <summary>Por debajo de esta alimentación el micro queda fuera de su hoja (aviso).</summary>
    public double MinVdd { get; }

    /// <summary>El detector de caída: por debajo, el micro se queda en reinicio.</summary>
    public double BrownoutVolts { get; }

    /// <summary>
    /// Toda entrada tiene su buffer encendido desde el arranque (el AVR): no se sabe qué pin lee el programa, así que el aviso de pin al
    /// aire no se da (saldría uno por cada pin libre de la placa).
    /// </summary>
    public bool InputsAlwaysOn => this == Avr || this == Mega;

    /// <summary>El estado de un pin al arrancar el chip, antes de que el micro diga nada.</summary>
    public Func<int, PinState> ResetState { get; }

    public int? Gpio(string pin) => _gpio(pin);

    public bool InputOnly(int gpio) => _inputOnly(gpio);

    /// <summary>Cómo se llama el pin en los avisos («G34», «D13», «A0»).</summary>
    public string Label(int gpio) => _label(gpio);

    /// <summary>
    /// Un pin que cruza la frontera con nivel digital (puntos de parada por pin): del ESP32, sin la flash; del AVR, todos menos A6 y A7
    /// del 328P, que solo son del ADC.
    /// </summary>
    public bool IsBoundary(int gpio) => this == Esp32 ? CosimLayout.IsBoundary(gpio) : gpio >= 0 && gpio < PinCount && !InputOnly(gpio);

    /// <summary>La familia del chip AVR emulado por su nombre («ATmega2560» o «ATmega328P»).</summary>
    public static McuFamily OfAvrChip(string chip) => string.Equals(chip, Mega.Name, StringComparison.OrdinalIgnoreCase) ? Mega : Avr;

    /// <summary>La familia de una placa del catálogo; null si no se emula.</summary>
    public static McuFamily? Of(ComponentDefinition board)
    {
        ArgumentNullException.ThrowIfNull(board);
        return Esp32._is(board) ? Esp32 : Avr._is(board) ? Avr : Mega._is(board) ? Mega : Rp2040._is(board) ? Rp2040 : Stm32F1._is(board) ? Stm32F1 : Stm32F4._is(board) ? Stm32F4 : null;
    }

    /// <summary>Los pines de la placa que cruzan la frontera, con su número (uno por número).</summary>
    public IReadOnlyList<(PinDefinition Pin, int Gpio)> Boundary(ComponentDefinition board)
    {
        if (this == Esp32) return Esp32Pins.Boundary(board);
        ArgumentNullException.ThrowIfNull(board);
        var list = new List<(PinDefinition, int)>();
        foreach (var p in board.Pins)
            if (Gpio(p.Name) is int g && list.TrueForAll(x => x.Item2 != g)) list.Add((p, g));
        return list;
    }

    /// <summary>«D13» → 13, «A0» → 14, «A7» → 21 (D0–D13 y A0–A7 del Uno y el Nano).</summary>
    public static int? AvrGpio(string pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (pin.Length < 2 || !int.TryParse(pin.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n)) return null;
        return pin[0] switch
        {
            'D' when n <= 13 => n,
            'A' when n <= 7 => 14 + n,
            _ => null,
        };
    }

    /// <summary>Una placa con un AVR del catálogo (tarjeta con el motor «avr»: ATmega328P o ATmega2560).</summary>
    public static bool IsAvr(ComponentDefinition board)
    {
        ArgumentNullException.ThrowIfNull(board);
        return board.Electrical.Model == ElectricalModel.Microcontroller && board.Electrical.Mcu?.Engine?.Kind == "avr";
    }

    /// <summary>El chip de la placa AVR («atmega328p», «atmega2560»).</summary>
    public static string AvrChip(ComponentDefinition board) => board.Electrical.Mcu?.Engine?.Machine ?? "atmega328p";

    private static bool IsAvr328(ComponentDefinition board) => IsAvr(board) && AvrChip(board) != "atmega2560";

    private static bool IsMega(ComponentDefinition board) => IsAvr(board) && AvrChip(board) == "atmega2560";

    /// <summary>Una placa con un RP2040 (tarjeta con el motor «rp2040»: la Pico).</summary>
    public static bool IsRp2040(ComponentDefinition board)
    {
        ArgumentNullException.ThrowIfNull(board);
        return board.Electrical.Model == ElectricalModel.Microcontroller && board.Electrical.Mcu?.Engine?.Kind == "rp2040";
    }

    /// <summary>«GP0» → 0, «GP28» → 28 (los GPIO del RP2040 con el nombre de la Pico).</summary>
    /// <summary>WL_GPIO0 del CYW43439 de la Pico W (el LED de la placa): no es un pin del RP2040; el motor lo da como este número.</summary>
    public const int Rp2040WlGpio0 = 30;

    public static int? Rp2040Gpio(string pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (pin == "WL_GPIO0") return Rp2040WlGpio0;
        if (pin.Length < 3 || !pin.StartsWith("GP", StringComparison.Ordinal)
            || !int.TryParse(pin.AsSpan(2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n)) return null;
        return n <= 29 ? n : null;
    }

    /// <summary>Una placa con un STM32 (tarjeta con el motor «stm32»: la Blue Pill o la Nucleo F401RE).</summary>
    public static bool IsStm32(ComponentDefinition board)
    {
        ArgumentNullException.ThrowIfNull(board);
        return board.Electrical.Model == ElectricalModel.Microcontroller && board.Electrical.Mcu?.Engine?.Kind == "stm32";
    }

    /// <summary>El chip de la placa STM32 («stm32f103», «stm32f401»).</summary>
    public static string Stm32Chip(ComponentDefinition board) => board.Electrical.Mcu?.Engine?.Machine ?? "stm32f103";

    private static bool IsStm32F1(ComponentDefinition board) => IsStm32(board) && Stm32Chip(board) != "stm32f401";

    private static bool IsStm32F4(ComponentDefinition board) => IsStm32(board) && Stm32Chip(board) == "stm32f401";

    /// <summary>«PA0» → 0, «PB7» → 23, «PC13» → 45, «PD2» → 50 (los puertos A–D del STM32); null para lo demás.</summary>
    public static int? Stm32Gpio(string pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (pin.Length is < 3 or > 4 || pin[0] != 'P' || pin[1] is < 'A' or > 'D'
            || !int.TryParse(pin.AsSpan(2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) || n > 15) return null;
        return (pin[1] - 'A') * 16 + n;
    }

    /// <summary>23 → «PB7».</summary>
    public static string Stm32Label(int gpio) => $"P{(char)('A' + gpio / 16)}{gpio % 16}";

    /// <summary>«D53» → 53, «A0» → 54, «A15» → 69 (la placa Mega 2560).</summary>
    public static int? MegaGpio(string pin)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (pin.Length < 2 || !int.TryParse(pin.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n)) return null;
        return pin[0] switch
        {
            'D' when n <= 53 => n,
            'A' when n <= 15 => 54 + n,
            _ => null,
        };
    }
}
