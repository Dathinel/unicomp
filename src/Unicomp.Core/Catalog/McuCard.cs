// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;

namespace Unicomp.Core.Catalog;

/// <summary>
/// La tarjeta de capacidades de una placa con micro (diseno-micros-fisica.md §2.7, ronda F2.9): el bloque <c>mcu</c> que
/// <c>build/electrico.json</c> pone en el catálogo. La usan la ficha del inspector, el autocompletado de pines del IDE y los
/// avisos del código (<see cref="Code.BoardLint"/>) y del montaje.
/// </summary>
public sealed record McuCard
{
    /// <summary>Nombre comercial: «NodeMCU-32S».</summary>
    public string Board { get; init; } = "";

    public string Chip { get; init; } = "";

    public string? Module { get; init; }

    public int Cores { get; init; }

    public double ClockMHz { get; init; }

    public double FlashMB { get; init; }

    public double SramKB { get; init; }

    public double PsramMB { get; init; }

    public McuEngine? Engine { get; init; }

    public McuLogic? Logic { get; init; }

    public McuAdcSpec? Adc { get; init; }

    public McuPwm? Pwm { get; init; }

    public McuBuses? Buses { get; init; }

    public McuRadio? Radio { get; init; }

    /// <summary>El pin del LED de la placa («G2»), o null si la variante no lo define.</summary>
    public string? BuiltinLed { get; init; }

    /// <summary>El LED de la placa se enciende con el pin a 0 (el de PC13 de la Blue Pill, entre 3V3 y el pin).</summary>
    public bool BuiltinLedActiveLow { get; init; }

    /// <summary>Cada pin de la placa (nombre del catálogo: «G34», «TX», «CLK») con lo que tiene de especial.</summary>
    public IReadOnlyDictionary<string, McuPin> Pins { get; init; } = new Dictionary<string, McuPin>();

    /// <summary>Lo que el micro emulado no hace («dac», «touch», «ble», «hall-interno»): sale en gris en la ficha.</summary>
    public IReadOnlyList<string> NotEmulated { get; init; } = [];

    /// <summary>El número de un pin de la tarjeta: el GPIO del ESP32 («G34» → 34, «TX» → 1) o el de Arduino del AVR («D13» → 13, «A0» → 14); null si no es ninguno.</summary>
    public static int? Gpio(string pin) => Esp32Pins.Gpio(pin) ?? McuFamily.AvrGpio(pin);

    /// <summary>El número de un pin en esta placa: en la Mega 2560, D0–D53 y A0–A15 = 54–69; en las demás, como <see cref="Gpio"/>.</summary>
    public int? Number(string pin) => Engine?.Machine == "atmega2560" ? McuFamily.MegaGpio(pin) : IsRp2040 ? McuFamily.Rp2040Gpio(pin) : IsStm32 ? McuFamily.Stm32Gpio(pin) : Gpio(pin);

    /// <summary>La placa lleva un STM32 (los pines por su puerto: PA0–PD15).</summary>
    public bool IsStm32 => Engine?.Kind == "stm32";

    /// <summary>La placa lleva un RP2040 (los pines GP0–GP28).</summary>
    public bool IsRp2040 => Engine?.Kind == "rp2040";

    /// <summary>Cómo se llama un GPIO en los avisos de esta placa: «G34» en el ESP32, «GP26» en la Pico.</summary>
    public string Label(int gpio) => IsRp2040 ? $"GP{gpio}" : IsStm32 ? McuFamily.Stm32Label(gpio) : $"G{gpio}";

    /// <summary>La placa lleva un AVR (los pines por su número de Arduino).</summary>
    public bool IsAvr => Engine?.Kind == "avr";

    /// <summary>El pin de la placa que es ese GPIO, o null si la placa no lo saca.</summary>
    public string? PinOf(int gpio) => Pins.Keys.FirstOrDefault(p => Number(p) == gpio);

    public McuPin? PinInfo(int gpio) => PinOf(gpio) is { } p ? Pins[p] : null;

    /// <summary>La unidad del ADC de ese GPIO («ADC1», «ADC2»), o null si no tiene ADC.</summary>
    public McuAdcUnit? AdcUnit(int gpio) => Adc?.Units.FirstOrDefault(u => u.Pins.Any(p => Number(p) == gpio));

    /// <summary>
    /// Los nombres de Arduino que valen cada GPIO («A6» → 34, «LED_BUILTIN» → 2, «SDA» → 21), de la variante de la placa. Los
    /// nombres que la variante usa para varios pines no se resuelven.
    /// </summary>
    public IReadOnlyDictionary<string, int> ArduinoNames()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        var twice = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (pin, info) in Pins)
        {
            if (Number(pin) is not { } g) continue;
            foreach (string name in info.Arduino ?? [])
                if (!map.TryAdd(name, g) && map[name] != g) twice.Add(name);
        }

        foreach (string t in twice) map.Remove(t);
        return map;
    }

    /// <summary>«ADC1: G32–G39» para los avisos: los pines de la unidad sin conflicto con la radio.</summary>
    public string FreeAdcPins()
    {
        var free = Adc?.Units.Where(u => u.Conflict is null).SelectMany(u => u.Pins).ToList() ?? [];
        if (free.Count == 0) return "";
        var gpios = free.Select(Gpio).OfType<int>().Order().ToList();
        // Como lo dice la hoja de datos: «G32–G39» (G37 y G38 no salen en estas placas).
        return gpios.Count > 2 ? $"G{gpios[0]}–G{gpios[^1]}" : string.Join(", ", gpios.Select(g => $"G{g}"));
    }
}

/// <summary>Con qué se emula y para qué placa se compila.</summary>
public sealed record McuEngine
{
    public string Kind { get; init; } = "";

    public string? Machine { get; init; }

    public string? Fqbn { get; init; }

    public string? Micropython { get; init; }
}

/// <summary>Niveles lógicos (umbrales en fracción de Vdd) y límites de corriente (mA).</summary>
public sealed record McuLogic
{
    public double Vdd { get; init; }

    public double Vih { get; init; }

    public double Vil { get; init; }

    public double PinMaxMa { get; init; }

    public double PinTotalMa { get; init; }

    public double PullOhms { get; init; }
}

public sealed record McuAdcSpec
{
    public int Bits { get; init; }

    public IReadOnlyList<McuAdcUnit> Units { get; init; } = [];

    public IReadOnlyList<McuAdcAtten> Atten { get; init; } = [];

    public int NoiseCounts { get; init; }
}

/// <summary>Una unidad del ADC y sus pines; <see cref="Conflict"/> «wifi»: no lee con la radio encendida (ADC2 del ESP32).</summary>
public sealed record McuAdcUnit
{
    public string Id { get; init; } = "";

    public IReadOnlyList<string> Pins { get; init; } = [];

    public string? Conflict { get; init; }
}

/// <summary>Una atenuación del ADC con su rango útil (V) y la curva con que la modela el micro emulado.</summary>
public sealed record McuAdcAtten
{
    public double Db { get; init; }

    public double Min { get; init; }

    public double Max { get; init; }

    public string? Curve { get; init; }
}

/// <summary>El PWM (LEDC del ESP32): canales, bits y reloj; la frecuencia por 2^bits no puede pasar de <see cref="ClockHz"/>.</summary>
public sealed record McuPwm
{
    public string Kind { get; init; } = "";

    public int Channels { get; init; }

    public int MaxBits { get; init; }

    public double ClockHz { get; init; }
}

public sealed record McuBuses
{
    public int I2c { get; init; }

    public int Spi { get; init; }

    public int Uart { get; init; }

    public int I2s { get; init; }

    public int Can { get; init; }

    public string? OneWire { get; init; }
}

public sealed record McuRadio
{
    public bool Wifi { get; init; }

    public bool EspNow { get; init; }

    public bool Ble { get; init; }
}

/// <summary>Lo especial de un pin: solo entrada, de arranque, de la flash, sus canales y sus nombres de Arduino.</summary>
public sealed record McuPin
{
    public bool InputOnly { get; init; }

    /// <summary>Pin de arranque: «boot-mode» (G0, G2), «flash-voltage» (G12), «boot-log» (G15), «sdio-timing» (G5).</summary>
    public string? Strap { get; init; }

    public bool Flash { get; init; }

    public string? Adc { get; init; }

    public string? Touch { get; init; }

    public string? Dac { get; init; }

    public string? Uart { get; init; }

    public IReadOnlyList<string>? Arduino { get; init; }
}
