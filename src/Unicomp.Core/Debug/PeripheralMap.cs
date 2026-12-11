// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Debug;

/// <summary>Un campo de un registro: bits [<see cref="Lsb"/>, <see cref="Lsb"/> + <see cref="Width"/>), acceso y valor de reinicio.</summary>
public sealed record PeripheralField(string Name, int Lsb, int Width, string Access, string Reset, string Description)
{
    public uint Extract(uint value) => Width >= 32 ? value : (value >> Lsb) & ((1u << Width) - 1);
}

/// <summary>
/// Un registro: dirección, campos y cuántos bytes ocupa (4 en el ESP32, 1 en el AVR); <see cref="Readable"/> es false si leerlo tiene
/// efectos (una FIFO de datos, UDRn o SPDR).
/// </summary>
public sealed record PeripheralRegister(string Name, string Address, bool Readable, IReadOnlyList<PeripheralField> Fields, int Bytes = 4)
{
    [JsonIgnore]
    public uint Addr => (uint)(MiValue.ParseAddress(Address) ?? 0);
}

/// <summary>Un periférico (GPIO, IO_MUX, I2C0… del ESP32; PORTB, TC1, USART0… del AVR) con sus registros por dirección.</summary>
public sealed record Peripheral(string Name, string Title, string Base, IReadOnlyList<PeripheralRegister> Registers);

/// <summary>El mapa completo de una familia (el del ESP32 sale de las cabeceras del núcleo de Arduino).</summary>
public sealed record PeripheralMapFile(string Chip, string Source, IReadOnlyList<Peripheral> Peripherals);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PeripheralMapFile))]
internal sealed partial class PeripheralJsonContext : JsonSerializerContext;

/// <summary>
/// El panel «Periféricos» del depurador (diseno-micros-fisica.md §3.6): qué registros hay, cuáles se pueden leer sin efectos y
/// cómo se parte cada valor en sus campos. Van dentro de Unicomp: <c>build\perifericos-esp32.json</c> y los del ATmega328P y el
/// ATmega2560 (<c>build\generar-perifericos-avr.py</c>, de las cabeceras de avr-libc) y el del RP2040 (<c>build\generar-perifericos-rp2040.py</c>,
/// del RP2040.svd del pico-sdk) y los de los STM32 (<c>build\generar-perifericos-stm32.py</c>, de las cabeceras CMSIS del núcleo STM32 de Arduino).
/// </summary>
public static class PeripheralMap
{
    private static readonly Lazy<PeripheralMapFile> s_esp32 = new(() => Load("perifericos-esp32.json"));
    private static readonly Lazy<PeripheralMapFile> s_avr328p = new(() => Load("perifericos-avr328p.json"));
    private static readonly Lazy<PeripheralMapFile> s_avr2560 = new(() => Load("perifericos-avr2560.json"));
    private static readonly Lazy<PeripheralMapFile> s_rp2040 = new(() => Load("perifericos-rp2040.json"));
    private static readonly Lazy<PeripheralMapFile> s_stm32f103 = new(() => Load("perifericos-stm32f103.json"));
    private static readonly Lazy<PeripheralMapFile> s_stm32f401 = new(() => Load("perifericos-stm32f401.json"));

    private static PeripheralMapFile Load(string name)
    {
        using var s = typeof(PeripheralMap).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"Falta el recurso {name}.");
        return JsonSerializer.Deserialize(s, PeripheralJsonContext.Default.PeripheralMapFile) ?? throw new InvalidDataException($"{name} vacío.");
    }

    public static PeripheralMapFile Esp32 => s_esp32.Value;

    /// <summary>El mapa de la familia del micro depurado.</summary>
    public static PeripheralMapFile For(Cosim.McuFamily family) =>
        family == Cosim.McuFamily.Mega ? s_avr2560.Value : family == Cosim.McuFamily.Avr ? s_avr328p.Value
        : family == Cosim.McuFamily.Rp2040 ? s_rp2040.Value : family == Cosim.McuFamily.Stm32F1 ? s_stm32f103.Value
        : family == Cosim.McuFamily.Stm32F4 ? s_stm32f401.Value : s_esp32.Value;

    /// <summary>
    /// Los tramos de memoria que hay que leer para un periférico: registros legibles contiguos juntos (un tramo por cada hueco o
    /// registro con efectos), para leerlo entero en pocas peticiones a gdb.
    /// </summary>
    public static IReadOnlyList<(uint Address, int Bytes)> ReadRanges(Peripheral peripheral)
    {
        ArgumentNullException.ThrowIfNull(peripheral);
        var ranges = new List<(uint Address, int Bytes)>();
        foreach (var r in peripheral.Registers.Where(r => r.Readable).OrderBy(r => r.Addr))
        {
            if (ranges.Count > 0 && ranges[^1].Address + (uint)ranges[^1].Bytes == r.Addr) ranges[^1] = (ranges[^1].Address, ranges[^1].Bytes + r.Bytes);
            else ranges.Add((r.Addr, r.Bytes));
        }
        return ranges;
    }

    /// <summary>El valor de cada registro legible (little-endian, con sus <see cref="PeripheralRegister.Bytes"/>) a partir de los tramos leídos.</summary>
    public static Dictionary<uint, uint> Values(Peripheral peripheral, IEnumerable<(uint Address, byte[] Data)> read)
    {
        ArgumentNullException.ThrowIfNull(peripheral);
        ArgumentNullException.ThrowIfNull(read);
        var bytes = new Dictionary<uint, byte>();
        foreach (var (address, data) in read)
            for (int i = 0; i < data.Length; i++) bytes[address + (uint)i] = data[i];
        var values = new Dictionary<uint, uint>();
        foreach (var r in peripheral.Registers.Where(r => r.Readable))
        {
            uint v = 0;
            int k = 0;
            for (; k < r.Bytes && bytes.TryGetValue(r.Addr + (uint)k, out byte b); k++) v |= (uint)b << (8 * k);
            if (k == r.Bytes) values[r.Addr] = v;
        }
        return values;
    }

    /// <summary>Los campos de un registro con su valor (en el orden de sus bits).</summary>
    public static IReadOnlyList<(PeripheralField Field, uint Value)> Decode(PeripheralRegister register, uint value)
    {
        ArgumentNullException.ThrowIfNull(register);
        return [.. register.Fields.OrderBy(f => f.Lsb).Select(f => (f, f.Extract(value)))];
    }
}
