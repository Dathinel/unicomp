// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Cad;
using Unicomp.Core.Devices;

namespace Unicomp.Core.Cosim;

/// <summary>
/// Dónde va el dispositivo dentro de una pieza del catálogo: la pieza y los nombres de sus pines de alimentación y bus;
/// <see cref="Pins"/> lleva los demás pines del descriptor (su nombre → el pin de la pieza).
/// </summary>
public sealed record DeviceCatalogBinding(string Id, string Vdd, string Gnd, string? Sda = null, string? Scl = null)
{
    public IReadOnlyDictionary<string, string>? Pins { get; init; }
}

public sealed record DeviceSupply(double Min, double Max);

/// <summary>Una magnitud física que el dispositivo mide (la temperatura, la presión), con su rango y su valor de fábrica.</summary>
public sealed record DeviceQuantity(string Name, string Label, string Unit, double Min, double Max, double Default)
{
    /// <summary>La magnitud de la física que la fija cuando la pieza va acoplada (<c>acceleration.x</c>, en el SI); null si solo se fija a mano.</summary>
    public string? Physics { get; init; }
}

/// <summary>
/// Una cuenta cruda que se despeja de la ley que usa el firmware: el entero de [Min, Max] cuya <c>law</c> queda más cerca de
/// <c>target</c> (la ley es monótona; <c>decreasing</c> si baja al subir la cuenta). Así la compensación del firmware da la magnitud.
/// </summary>
public sealed record DeviceSolve(string Name, long Min, long Max, string Law, string Target, bool Decreasing = false);

/// <summary>Un campo de bits de un registro: nombre y bits («7:5» o «3»).</summary>
public sealed record DeviceRegisterField(string Name, string Bits);

/// <summary>
/// Un registro (modo <c>registers</c>): dirección, bytes y orden, acceso (<c>r</c>, <c>w</c>, <c>rw</c> o <c>w1c</c>: escribir un 1
/// borra ese bit), valor de reinicio, valor al leer (expresión), lo que cambia al escribir (<c>v</c> es el byte) y sus campos.
/// </summary>
public sealed record DeviceRegister(string Address, int Bytes = 1, string Order = "be", string Access = "r", string? Value = null, string? Name = null,
    IReadOnlyDictionary<string, string>? Set = null)
{
    public string? Reset { get; init; }
    public IReadOnlyList<DeviceRegisterField>? Fields { get; init; }
}

/// <summary>Un comando (modo <c>stream</c>): los bytes que lo escriben y lo que cambia.</summary>
public sealed record DeviceCommand(IReadOnlyList<string> Bytes, IReadOnlyDictionary<string, string>? Set = null);

/// <summary>Un campo de la respuesta (modo <c>stream</c>): <c>bits</c> de una expresión, o un CRC de lo anterior (<c>crc8-31</c>).</summary>
public sealed record DeviceField(int Bits = 0, string? Value = null, string? Crc = null);

/// <summary>Un pin más del dispositivo (fuera de alimentación y bus) con su papel: <c>input</c>, <c>output</c>, <c>pwm</c>, <c>cs</c>…</summary>
public sealed record DeviceDescriptorPin(string Name, string Role);

/// <summary>El pin que cambia la dirección I²C: a nivel alto, la dirección pasa a <see cref="High"/> (SDO del BMP280, AD0 del MPU6050).</summary>
public sealed record DeviceAddressPin(string Pin, string High);

/// <summary>
/// Descriptor de dispositivo, nivel 2 (diseno-micros-fisica.md §4.3, adelantado en F1.4): un periférico por registros o por
/// comandos escrito como dato, sin código. Lo evalúa <see cref="DescriptorDevice"/> con el evaluador de expresiones del CAD.
/// Con <c>mode: "wasm"</c> es la ficha de un dispositivo de nivel 3: pines, bus y dirección, y el módulo en <see cref="Wasm"/>.
/// </summary>
public sealed record DeviceDescriptor(int FormatVersion, string Id, string Name, string Bus, string Address, string Mode, DeviceSupply Supply,
    IReadOnlyList<DeviceCatalogBinding> Catalog, IReadOnlyList<DeviceQuantity> Quantities)
{
    /// <summary>Formato 1 desde F1.4; F4 añade campos opcionales (pines, campos, reinicio, w1c, SPI, Wasm) sin subirlo: una Unicomp de F1 los ignora.</summary>
    public const int CurrentFormat = 1;

    public string? Source { get; init; }
    public IReadOnlyDictionary<string, double>? Constants { get; init; }
    public IReadOnlyDictionary<string, double>? State { get; init; }
    public IReadOnlyDictionary<string, string>? Definitions { get; init; }
    public IReadOnlyList<DeviceSolve>? Solve { get; init; }
    public IReadOnlyList<DeviceRegister>? Registers { get; init; }
    public IReadOnlyList<DeviceCommand>? Commands { get; init; }
    public IReadOnlyList<DeviceField>? Read { get; init; }
    public IReadOnlyList<DeviceDescriptorPin>? Pins { get; init; }
    public DeviceAddressPin? AddressPin { get; init; }

    /// <summary>SPI en modo <c>registers</c>: el bit del primer byte que pide lectura (0x80 en el BMP280 y el MPU6050).</summary>
    public string? SpiReadBit { get; init; }

    /// <summary>Nivel 3: el archivo <c>.wasm</c> junto al descriptor y la versión de su ABI.</summary>
    public string? Wasm { get; init; }
    public int Abi { get; init; }

    [JsonIgnore]
    public byte AddressByte => Bus == "i2c" ? DeviceDescriptors.Hex(Address) : (byte)0;

    [JsonIgnore]
    public bool Registered => Mode == "registers";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(DeviceDescriptor))]
internal sealed partial class DeviceJsonContext : JsonSerializerContext;

/// <summary>Los descriptores que trae Unicomp (recursos <c>devices.*.device.json</c>) y la lectura validada de uno.</summary>
public static class DeviceDescriptors
{
    /// <summary>La ABI de dispositivo Wasm que entiende esta Unicomp (<see cref="Unicomp.Core.Devices.Wasm.WasmDevice"/>).</summary>
    public const int CurrentAbi = 1;

    private static readonly Lazy<IReadOnlyList<DeviceDescriptor>> s_builtIn = new(() =>
    {
        var asm = typeof(DeviceDescriptors).Assembly;
        return [.. asm.GetManifestResourceNames().Where(n => n.StartsWith("devices.", StringComparison.Ordinal)).Order(StringComparer.Ordinal)
            .Select(n => { using var s = asm.GetManifestResourceStream(n)!; return Parse(s); })];
    });

    public static IReadOnlyList<DeviceDescriptor> BuiltIn => s_builtIn.Value;

    /// <summary>Los dispositivos de descriptor que trae Unicomp dentro de una pieza del catálogo (el AHT20 y el BMP280 en <c>AHT20_BMP280</c>).</summary>
    public static IEnumerable<(DeviceDescriptor Device, DeviceCatalogBinding Pins)> For(string definitionId) =>
        BuiltIn.SelectMany(d => d.Catalog.Where(c => c.Id == definitionId).Select(c => (d, c)));

    public static DeviceDescriptor Parse(Stream json)
    {
        DeviceDescriptor? d;
        try { d = JsonSerializer.Deserialize(json, DeviceJsonContext.Default.DeviceDescriptor); }
        catch (JsonException e) { throw new InvalidDataException($"El descriptor no es JSON válido: {e.Message}", e); }
        Validate(d ?? throw new InvalidDataException("Descriptor vacío."));
        return d;
    }

    public static DeviceDescriptor Parse(string json)
    {
        DeviceDescriptor? d;
        try { d = JsonSerializer.Deserialize(json, DeviceJsonContext.Default.DeviceDescriptor); }
        catch (JsonException e) { throw new InvalidDataException($"El descriptor no es JSON válido: {e.Message}", e); }
        Validate(d ?? throw new InvalidDataException("Descriptor vacío."));
        return d;
    }

    /// <summary>Lo que hace inservible un descriptor, dicho con su id: formato, modo, bus, dirección, pines y expresiones que no se leen.</summary>
    public static void Validate(DeviceDescriptor d)
    {
        ArgumentNullException.ThrowIfNull(d);
        string who = $"El descriptor «{d.Id}»";
        try { ValidateFields(d, who); }
        catch (InvalidDataException e) when (!e.Message.StartsWith(who, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{who}: {e.Message}", e);
        }
    }

    private static void ValidateFields(DeviceDescriptor d, string who)
    {
        if (d.FormatVersion > DeviceDescriptor.CurrentFormat) throw new InvalidDataException($"{who} es de una Unicomp más nueva (formato {d.FormatVersion}).");
        if (d.FormatVersion < 1) throw new InvalidDataException($"{who} no dice su formato.");
        if (string.IsNullOrWhiteSpace(d.Id) || d.Catalog is null || d.Quantities is null || d.Supply is null)
            throw new InvalidDataException($"{who} no trae id, pieza del catálogo, magnitudes o alimentación.");
        if (d.Bus is not ("i2c" or "spi" or "none")) throw new InvalidDataException($"{who}: bus «{d.Bus}» sin soporte en esta versión (i2c, spi o none).");
        if (d.Mode is not ("registers" or "stream" or "wasm")) throw new InvalidDataException($"{who}: modo «{d.Mode}» (registers, stream o wasm).");
        if (d.Mode == "stream" && d.Bus != "i2c") throw new InvalidDataException($"{who}: el modo stream es de I²C.");
        if (d.Mode == "registers" && d.Bus == "none") throw new InvalidDataException($"{who}: un mapa de registros necesita bus.");
        if (d.Mode == "wasm")
        {
            if (string.IsNullOrWhiteSpace(d.Wasm) || d.Wasm.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(d.Wasm))
                throw new InvalidDataException($"{who}: falta el archivo .wasm junto al descriptor.");
            if (d.Abi > CurrentAbi) throw new InvalidDataException($"{who} usa la ABI de dispositivo {d.Abi}: es de una Unicomp más nueva.");
            if (d.Abi < 1) throw new InvalidDataException($"{who} no dice su ABI de dispositivo.");
        }
        if (d.Bus == "i2c" && d.AddressByte > 0x7F) throw new InvalidDataException($"{who}: dirección de 7 bits fuera de rango.");
        if (d.AddressPin is { } ap && (d.Bus != "i2c" || Hex(ap.High) > 0x7F)) throw new InvalidDataException($"{who}: pin de dirección mal descrito.");
        if (d.SpiReadBit is { } rb) Hex(rb);
        foreach (var p in d.Pins ?? [])
            if (Role(p.Role) is null) throw new InvalidDataException($"{who}: el pin {p.Name} tiene un papel desconocido «{p.Role}».");
        foreach (var r in d.Registers ?? [])
        {
            if (r.Bytes is < 1 or > 8 || r.Order is not ("be" or "le") || r.Access is not ("r" or "w" or "rw" or "w1c"))
                throw new InvalidDataException($"{who}: registro {r.Address} mal descrito.");
            Hex(r.Address);
            if (r.Reset is { } reset) Hex(reset);
            foreach (var f in r.Fields ?? [])
                if (FieldBits(f.Bits) is not var (hi, lo) || hi >= r.Bytes * 8 || lo < 0 || hi < lo)
                    throw new InvalidDataException($"{who}: el campo {f.Name} del registro {r.Address} tiene bits «{f.Bits}» fuera del registro.");
        }
        foreach (var c in d.Commands ?? []) foreach (string b in c.Bytes) Hex(b);
        var expressions = (d.Definitions?.Values ?? []).Concat((d.Solve ?? []).SelectMany(s => new[] { s.Law, s.Target }))
            .Concat((d.Registers ?? []).SelectMany(r => (r.Value is { } v ? [v] : Array.Empty<string>()).Concat(r.Set?.Values ?? [])))
            .Concat((d.Commands ?? []).SelectMany(c => c.Set?.Values ?? [])).Concat((d.Read ?? []).Where(f => f.Value is not null).Select(f => f.Value!));
        foreach (string e in expressions)
        {
            try { Expression.Parse(e); }
            catch (ExpressionException x) { throw new InvalidDataException($"{who}: {x.Message}", x); }
        }
        foreach (var f in d.Read ?? [])
            if (f.Crc is not (null or "crc8-31") || (f.Crc is null && f.Bits is < 1 or > 32)) throw new InvalidDataException($"{who}: campo de lectura mal descrito.");
    }

    /// <summary>«7:5» → (7, 5); «3» → (3, 3); null si no se lee.</summary>
    public static (int High, int Low)? FieldBits(string bits)
    {
        ArgumentNullException.ThrowIfNull(bits);
        var parts = bits.Split(':');
        var inv = CultureInfo.InvariantCulture;
        if (parts.Length == 1 && int.TryParse(parts[0], NumberStyles.Integer, inv, out int b)) return (b, b);
        if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, inv, out int h) && int.TryParse(parts[1], NumberStyles.Integer, inv, out int l)) return (h, l);
        return null;
    }

    /// <summary>El papel de un pin escrito en el descriptor.</summary>
    public static DevicePinRole? Role(string role) => role switch
    {
        "input" => DevicePinRole.Input,
        "output" => DevicePinRole.Output,
        "pwm" => DevicePinRole.Pwm,
        "cs" => DevicePinRole.SpiCs,
        "sck" => DevicePinRole.SpiSck,
        "mosi" => DevicePinRole.SpiMosi,
        "miso" => DevicePinRole.SpiMiso,
        "rx" => DevicePinRole.UartRx,
        "tx" => DevicePinRole.UartTx,
        "onewire" => DevicePinRole.OneWire,
        _ => null,
    };

    /// <summary>Los pines del modelo para una pieza: alimentación, bus y los que declare el descriptor.</summary>
    public static IReadOnlyList<DevicePin> PinsOf(DeviceDescriptor d, DeviceCatalogBinding b)
    {
        ArgumentNullException.ThrowIfNull(d);
        ArgumentNullException.ThrowIfNull(b);
        var pins = new List<DevicePin> { new("VDD", DevicePinRole.Power, b.Vdd), new("GND", DevicePinRole.Ground, b.Gnd) };
        if (b.Sda is not null) pins.Add(new("SDA", DevicePinRole.I2cSda, b.Sda));
        if (b.Scl is not null) pins.Add(new("SCL", DevicePinRole.I2cScl, b.Scl));
        foreach (var p in d.Pins ?? [])
            pins.Add(new(p.Name, Role(p.Role)!.Value, b.Pins?.GetValueOrDefault(p.Name)));
        if (d.AddressPin is { } ap && pins.All(p => p.Name != ap.Pin)) pins.Add(new(ap.Pin, DevicePinRole.Input, b.Pins?.GetValueOrDefault(ap.Pin)));
        return pins;
    }

    /// <summary>«0x77» o «119».</summary>
    public static byte Hex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        bool ok = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? byte.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)
            : byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out b);
        return ok ? b : throw new InvalidDataException($"«{text}» no es un byte.");
    }
}

/// <summary>
/// Un dispositivo vivo hecho de un <see cref="DeviceDescriptor"/>: la cara digital del modelo (§4.2) contra las transacciones de
/// I²C y SPI. En modo <c>registers</c> el primer byte escrito es el puntero (en SPI, con el bit de lectura) y las lecturas siguen
/// con autoincremento desde él; los valores de una lectura se toman todos en el instante del inicio (una ráfaga es un solo
/// instante, como la del BMP280). En modo <c>stream</c> lo escrito es un comando que se aplica al terminar, y lo leído es la
/// respuesta calculada al empezar a leer. Las magnitudes son las de la pieza (las comparten los chips de un mismo módulo).
/// </summary>
public sealed class DescriptorDevice : IDeviceModel
{
    private readonly DeviceDescriptor _d;
    private IDictionary<string, double> _quantities;
    private readonly Dictionary<string, double> _state;
    private readonly Dictionary<string, Expression> _parsed = new(StringComparer.Ordinal);
    private readonly byte[] _stored = new byte[256];
    private readonly (DeviceRegister Register, int Byte)?[] _map = new (DeviceRegister, int)?[256];
    private readonly List<byte> _command = [];
    private readonly byte[] _image = new byte[256];
    private readonly HashSet<int> _lastWritten = [];
    private byte[] _response = [];
    private int _pointer, _read;
    private double _now;
    // Una transacción de escritura nueva: la primera escritura de datos olvida las resaltadas de la anterior.
    private bool _newWrite;
    private bool _first, _reading, _addressHigh, _spiSelected, _spiFirst, _spiRead;

    public DescriptorDevice(DeviceDescriptor descriptor, string component, IDictionary<string, double> quantities)
        : this(descriptor, descriptor is { Catalog.Count: > 0 } ? descriptor.Catalog[0] : new DeviceCatalogBinding("", "VDD", "GND"))
    {
        ArgumentNullException.ThrowIfNull(quantities);
        Component = component;
        _quantities = quantities;
        foreach (var q in descriptor!.Quantities) quantities.TryAdd(q.Name, q.Default);
    }

    public DescriptorDevice(DeviceDescriptor descriptor, DeviceCatalogBinding binding)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(binding);
        _d = descriptor;
        _quantities = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var q in descriptor.Quantities) _quantities.TryAdd(q.Name, q.Default);
        _state = new Dictionary<string, double>(descriptor.State ?? new Dictionary<string, double>(), StringComparer.Ordinal);
        foreach (var r in descriptor.Registers ?? [])
        {
            int a = DeviceDescriptors.Hex(r.Address);
            for (int i = 0; i < r.Bytes && a + i < 256; i++) _map[a + i] = (r, i);
        }
        ResetRegisters();
        Info = new DeviceInfo(descriptor.Id, descriptor.Name, descriptor.FormatVersion, DeviceLevel.Descriptor, DeviceDescriptors.PinsOf(descriptor, binding))
        {
            Supply = descriptor.Supply,
            I2cAddress = descriptor.Bus == "i2c" ? descriptor.AddressByte : null,
            Source = descriptor.Source,
            Quantities = descriptor.Quantities,
        };
    }

    public DeviceDescriptor Descriptor => _d;

    public DeviceInfo Info { get; }

    public string Component { get; private set; } = "";

    /// <summary>La dirección de ahora: la del pin de dirección si está alto.</summary>
    public byte Address => _addressHigh && _d.AddressPin is { } ap ? DeviceDescriptors.Hex(ap.High) : _d.AddressByte;

    int? IDeviceModel.CurrentAddress => _d.Bus == "i2c" ? Address : null;

    public void Attach(IDeviceHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        Component = host.Component;
        _quantities = host.Quantities;
        foreach (var q in _d.Quantities) _quantities.TryAdd(q.Name, q.Default);
    }

    /// <summary>Con la pieza acoplada a la física, cada magnitud con <see cref="DeviceQuantity.Physics"/> sale de ella (la aceleración del MPU6050).</summary>
    public void Physics(IPhysicsContext ctx, double dt)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        foreach (var q in _d.Quantities)
            if (q.Physics is { } name && ctx.TryRead(name, out double si)) _quantities[q.Name] = PhysicsUnits.To(q.Unit, si);
    }

    public void OnPin(PinEvent e)
    {
        if (_d.AddressPin is { } ap && e.Pin == ap.Pin) _addressHigh = e.Level;
        if (Info.Pin(DevicePinRole.SpiCs) is { } cs && e.Pin == cs.Name)
        {
            // CS activo a nivel bajo: al bajar empieza una transacción y el primer byte es la dirección.
            _spiSelected = !e.Level;
            (_spiFirst, _spiRead) = (_spiSelected, false);
            if (_spiSelected) _newWrite = true;
        }
    }

    I2cResponse IDeviceModel.OnI2c(I2cTransaction t)
    {
        switch (t.Kind)
        {
            case I2cEventKind.Start: Start(t.ReadMode, t.Time); return I2cResponse.Acked;
            case I2cEventKind.Write: Write(t.Data, t.Time); return I2cResponse.Acked;
            case I2cEventKind.Read: return new I2cResponse(true, Read());
            default: Stop(t.Time); return I2cResponse.Acked;
        }
    }

    byte IDeviceModel.OnSpi(byte mosi, double time)
    {
        if (!_d.Registered || !_spiSelected) return 0xFF;
        if (_spiFirst)
        {
            byte readBit = _d.SpiReadBit is { } rb ? DeviceDescriptors.Hex(rb) : (byte)0x80;
            (_spiRead, _pointer, _spiFirst) = ((mosi & readBit) != 0, mosi & ~readBit & 0xFF, false);
            if (_spiRead) Capture(new Context(this, time));
            return 0xFF;
        }
        if (_spiRead) return Read();
        Store(mosi, time);
        return 0xFF;
    }

    public IReadOnlyList<RegisterView> Registers
    {
        get
        {
            if (_d.Registers is not { } regs) return [];
            var ctx = new Context(this, _now);
            var rows = new List<RegisterView>(regs.Count);
            foreach (var r in regs)
            {
                int a = DeviceDescriptors.Hex(r.Address);
                ulong value = 0;
                for (int i = 0; i < r.Bytes && a + i < 256; i++)
                {
                    int shift = r.Order == "le" ? 8 * i : 8 * (r.Bytes - 1 - i);
                    byte b;
                    try { b = ByteAt(ctx, a + i); }
                    catch (ExpressionException) { b = 0xFF; }
                    value |= (ulong)b << shift;
                }
                var fields = (r.Fields ?? []).Select(f => DeviceDescriptors.FieldBits(f.Bits) is var (h, l) ? new RegisterField(f.Name, h, l) : null).OfType<RegisterField>().ToList();
                bool written = Enumerable.Range(a, r.Bytes).Any(_lastWritten.Contains);
                rows.Add(new RegisterView(a, r.Name ?? "", r.Bytes, r.Access, value, fields) { LastWritten = written });
            }
            return rows;
        }
    }

    public DeviceState Snapshot() => new(new Dictionary<string, double>(_state, StringComparer.Ordinal), (byte[])_stored.Clone());

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        _state.Clear();
        foreach (var (k, v) in s.Values) _state[k] = v;
        s.Memory?.CopyTo(_stored, 0);
    }

    /// <summary>Empieza una transacción (o un inicio repetido) hacia el dispositivo.</summary>
    public void Start(bool read, double t)
    {
        _now = t;
        if (!_d.Registered && _command.Count > 0) Apply(t);
        (_reading, _first, _read) = (read, !read, 0);
        if (!read)
        {
            _newWrite = true;
            return;
        }
        var ctx = new Context(this, t);
        if (_d.Registered) Capture(ctx);
        else _response = Response(ctx);
    }

    // Solo hacen falta los registros que la ráfaga puede leer: desde el puntero hasta el final del mapa.
    private void Capture(Context ctx)
    {
        for (int a = _pointer; a < 256; a++) _image[a] = ByteAt(ctx, a);
    }

    public void Write(byte value, double t)
    {
        if (!_d.Registered)
        {
            _command.Add(value);
            return;
        }
        if (_first)
        {
            (_pointer, _first) = (value, false);
            return;
        }
        Store(value, t);
    }

    private void Store(byte value, double t)
    {
        if (_map[_pointer] is { Register: var reg } && reg.Access is "w" or "rw" or "w1c")
        {
            if (_newWrite) _lastWritten.Clear();
            _newWrite = false;
            _stored[_pointer] = reg.Access == "w1c" ? (byte)(_stored[_pointer] & ~value) : value;
            _lastWritten.Add(_pointer);
            if (reg.Set is { } set) Assign(set, new Context(this, t, value));
        }
        _pointer = (_pointer + 1) & 0xFF;
    }

    public byte Read()
    {
        if (_d.Registered)
        {
            byte b = _image[_pointer];
            _pointer = (_pointer + 1) & 0xFF;
            return b;
        }
        return _read < _response.Length ? _response[_read++] : (byte)0xFF;
    }

    public void Stop(double t)
    {
        if (!_d.Registered && _command.Count > 0) Apply(t);
        _reading = false;
    }

    private void ResetRegisters()
    {
        foreach (var r in _d.Registers ?? [])
        {
            if (r.Reset is not { } reset) continue;
            int a = DeviceDescriptors.Hex(r.Address);
            _stored[a] = DeviceDescriptors.Hex(reset);
        }
    }

    private void Apply(double t)
    {
        foreach (var c in _d.Commands ?? [])
        {
            if (c.Bytes.Count > _command.Count) continue;
            bool match = true;
            for (int i = 0; i < c.Bytes.Count && match; i++) match = DeviceDescriptors.Hex(c.Bytes[i]) == _command[i];
            if (!match) continue;
            if (c.Set is { } set) Assign(set, new Context(this, t));
            break;
        }
        _command.Clear();
    }

    private void Assign(IReadOnlyDictionary<string, string> set, Context ctx)
    {
        // Todas las asignaciones ven el estado de antes.
        var values = set.Select(kv => (kv.Key, ctx.Eval(kv.Value))).ToList();
        foreach (var (name, value) in values) _state[name] = value;
    }

    private byte ByteAt(Context ctx, int address)
    {
        if (_map[address] is not { } entry) return 0xFF;
        var (reg, index) = entry;
        if (reg.Value is null) return reg.Access == "w" ? (byte)0 : _stored[address];
        long raw = (long)Math.Round(ctx.Eval(reg.Value));
        int shift = reg.Order == "le" ? 8 * index : 8 * (reg.Bytes - 1 - index);
        return (byte)(raw >> shift);
    }

    private byte[] Response(Context ctx)
    {
        var bytes = new List<byte>();
        ulong acc = 0;
        int bits = 0;
        foreach (var f in _d.Read ?? [])
        {
            if (f.Crc is not null)
            {
                bytes.Add(Crc8(bytes));
                continue;
            }
            ulong v = (ulong)Math.Max(0, Math.Round(ctx.Eval(f.Value!))) & ((1ul << f.Bits) - 1);
            acc = acc << f.Bits | v;
            bits += f.Bits;
            while (bits >= 8)
            {
                bytes.Add((byte)(acc >> (bits - 8)));
                bits -= 8;
            }
        }
        if (bits > 0) bytes.Add((byte)(acc << (8 - bits)));
        return [.. bytes];
    }

    /// <summary>CRC-8 del AHT20 (polinomio 0x31, inicio 0xFF).</summary>
    public static byte Crc8(IEnumerable<byte> data)
    {
        ArgumentNullException.ThrowIfNull(data);
        byte crc = 0xFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (crc & 0x80) != 0 ? (byte)(crc << 1 ^ 0x31) : (byte)(crc << 1);
        }
        return crc;
    }

    /// <summary>El valor de una cuenta despejada o de una definición con las magnitudes de ahora (para la pestaña y las pruebas).</summary>
    public double Evaluate(string expression, double t = 0) => new Context(this, t).Eval(expression);

    private Expression Parsed(string text)
    {
        if (!_parsed.TryGetValue(text, out var e)) _parsed[text] = e = Expression.Parse(text);
        return e;
    }

    /// <summary>Un instante de evaluación: <c>t</c>, <c>v</c>, estado, magnitudes, constantes, cuentas despejadas y definiciones (con caché).</summary>
    private sealed class Context(DescriptorDevice device, double t, double? v = null, Context? parent = null, string? boundName = null, double bound = 0)
    {
        private readonly Dictionary<string, double> _cache = new(StringComparer.Ordinal);
        private readonly HashSet<string> _busy = new(StringComparer.Ordinal);

        public double Eval(string expression) => device.Parsed(expression).Evaluate(Lookup).Value;

        private Quantity? Lookup(string name)
        {
            if (name == boundName) return new Quantity(bound);
            if (name == "t") return new Quantity(t);
            if (name == "v" && v is double written) return new Quantity(written);
            var d = device._d;
            if (device._state.TryGetValue(name, out double s)) return new Quantity(s);
            if (device._quantities.TryGetValue(name, out double q) && d.Quantities.Any(x => x.Name == name)) return new Quantity(q);
            if (d.Constants?.TryGetValue(name, out double c) == true) return new Quantity(c);
            if (_cache.TryGetValue(name, out double cached)) return new Quantity(cached);
            // Lo despejado o definido fuera de esta variable ligada lo da el contexto padre, que lo guarda.
            if (parent is not null && d.Solve?.Any(x => x.Name == name) == true) return new Quantity(parent.Value(name));
            if (d.Solve?.FirstOrDefault(x => x.Name == name) is { } solve) return new Quantity(Remember(name, () => Solve(solve)));
            if (d.Definitions?.TryGetValue(name, out string? def) == true) return new Quantity(Remember(name, () => Eval(def)));
            return null;
        }

        private double Value(string name) => Lookup(name)?.Value ?? throw new ExpressionException($"No existe la variable «{name}».");

        private double Remember(string name, Func<double> compute)
        {
            if (!_busy.Add(name)) throw new ExpressionException($"«{name}» depende de sí misma.");
            double value = compute();
            _busy.Remove(name);
            _cache[name] = value;
            return value;
        }

        /// <summary>Bisección sobre los enteros: la primera cuenta cuya ley pasa del objetivo, y de ella y la anterior la más cercana.</summary>
        private double Solve(DeviceSolve s)
        {
            double target = Eval(s.Target);
            double Law(long x) => new Context(device, t, v, this, s.Name, x).Eval(s.Law);
            bool Past(long x) => s.Decreasing ? Law(x) <= target : Law(x) >= target;
            long lo = s.Min, hi = s.Max;
            if (!Past(hi)) return hi;
            while (lo < hi)
            {
                long mid = lo + (hi - lo) / 2;
                if (Past(mid)) hi = mid;
                else lo = mid + 1;
            }
            return lo > s.Min && Math.Abs(Law(lo - 1) - target) < Math.Abs(Law(lo) - target) ? lo - 1 : lo;
        }
    }
}
