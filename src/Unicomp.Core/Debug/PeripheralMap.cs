using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Debug;

/// <summary>Un campo de un registro: bits [<see cref="Lsb"/>, <see cref="Lsb"/> + <see cref="Width"/>), acceso y valor de reinicio.</summary>
public sealed record PeripheralField(string Name, int Lsb, int Width, string Access, string Reset, string Description)
{
    public uint Extract(uint value) => Width >= 32 ? value : (value >> Lsb) & ((1u << Width) - 1);
}

/// <summary>Un registro: dirección y campos; <see cref="Readable"/> es false si leerlo tiene efectos (una FIFO de datos).</summary>
public sealed record PeripheralRegister(string Name, string Address, bool Readable, IReadOnlyList<PeripheralField> Fields)
{
    [JsonIgnore]
    public uint Addr => (uint)(MiValue.ParseAddress(Address) ?? 0);
}

/// <summary>Un periférico (GPIO, IO_MUX, RTC_IO, SENS, I2C0/1, TIMG0/1, LEDC) con sus registros por dirección.</summary>
public sealed record Peripheral(string Name, string Title, string Base, IReadOnlyList<PeripheralRegister> Registers);

/// <summary>El mapa completo de una familia (el del ESP32 sale de las cabeceras del núcleo de Arduino).</summary>
public sealed record PeripheralMapFile(string Chip, string Source, IReadOnlyList<Peripheral> Peripherals);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PeripheralMapFile))]
internal sealed partial class PeripheralJsonContext : JsonSerializerContext;

/// <summary>
/// El panel «Periféricos» del depurador (diseno-micros-fisica.md §3.6): qué registros hay, cuáles se pueden leer sin efectos y
/// cómo se parte cada valor en sus campos. El del ESP32 va dentro de Unicomp (<c>build\perifericos-esp32.json</c>).
/// </summary>
public static class PeripheralMap
{
    private static readonly Lazy<PeripheralMapFile> s_esp32 = new(() =>
    {
        using var s = typeof(PeripheralMap).Assembly.GetManifestResourceStream("perifericos-esp32.json")
            ?? throw new InvalidOperationException("Falta el recurso perifericos-esp32.json.");
        return JsonSerializer.Deserialize(s, PeripheralJsonContext.Default.PeripheralMapFile) ?? throw new InvalidDataException("perifericos-esp32.json vacío.");
    });

    public static PeripheralMapFile Esp32 => s_esp32.Value;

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
            if (ranges.Count > 0 && ranges[^1].Address + (uint)ranges[^1].Bytes == r.Addr) ranges[^1] = (ranges[^1].Address, ranges[^1].Bytes + 4);
            else ranges.Add((r.Addr, 4));
        }
        return ranges;
    }

    /// <summary>Los campos de un registro con su valor (en el orden de sus bits).</summary>
    public static IReadOnlyList<(PeripheralField Field, uint Value)> Decode(PeripheralRegister register, uint value)
    {
        ArgumentNullException.ThrowIfNull(register);
        return [.. register.Fields.OrderBy(f => f.Lsb).Select(f => (f, f.Extract(value)))];
    }
}
