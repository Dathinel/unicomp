using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Unicomp.Core.Cad;

namespace Unicomp.Core.Cosim;

/// <summary>Dónde va el dispositivo dentro de una pieza del catálogo: la pieza y los nombres de sus pines de alimentación y bus.</summary>
public sealed record DeviceCatalogBinding(string Id, string Vdd, string Gnd, string? Sda = null, string? Scl = null);

public sealed record DeviceSupply(double Min, double Max);

/// <summary>Una magnitud física que el dispositivo mide (la temperatura, la presión), con su rango y su valor de fábrica.</summary>
public sealed record DeviceQuantity(string Name, string Label, string Unit, double Min, double Max, double Default);

/// <summary>
/// Una cuenta cruda que se despeja de la ley que usa el firmware: el entero de [Min, Max] cuya <c>law</c> queda más cerca de
/// <c>target</c> (la ley es monótona; <c>decreasing</c> si baja al subir la cuenta). Así la compensación del firmware da la magnitud.
/// </summary>
public sealed record DeviceSolve(string Name, long Min, long Max, string Law, string Target, bool Decreasing = false);

/// <summary>Un registro (modo <c>registers</c>): dirección, bytes y orden, acceso, valor al leer (expresión) y lo que cambia al escribir (<c>v</c> es el byte).</summary>
public sealed record DeviceRegister(string Address, int Bytes = 1, string Order = "be", string Access = "r", string? Value = null, string? Name = null,
    IReadOnlyDictionary<string, string>? Set = null);

/// <summary>Un comando (modo <c>stream</c>): los bytes que lo escriben y lo que cambia.</summary>
public sealed record DeviceCommand(IReadOnlyList<string> Bytes, IReadOnlyDictionary<string, string>? Set = null);

/// <summary>Un campo de la respuesta (modo <c>stream</c>): <c>bits</c> de una expresión, o un CRC de lo anterior (<c>crc8-31</c>).</summary>
public sealed record DeviceField(int Bits = 0, string? Value = null, string? Crc = null);

/// <summary>
/// Descriptor de dispositivo, nivel 2 (diseno-micros-fisica.md §4.3, adelantado en F1.4): un periférico por registros o por
/// comandos escrito como dato, sin código. Lo evalúa <see cref="DescriptorDevice"/> con el evaluador de expresiones del CAD.
/// </summary>
public sealed record DeviceDescriptor(int FormatVersion, string Id, string Name, string Bus, string Address, string Mode, DeviceSupply Supply,
    IReadOnlyList<DeviceCatalogBinding> Catalog, IReadOnlyList<DeviceQuantity> Quantities)
{
    public const int CurrentFormat = 1;

    public string? Source { get; init; }
    public IReadOnlyDictionary<string, double>? Constants { get; init; }
    public IReadOnlyDictionary<string, double>? State { get; init; }
    public IReadOnlyDictionary<string, string>? Definitions { get; init; }
    public IReadOnlyList<DeviceSolve>? Solve { get; init; }
    public IReadOnlyList<DeviceRegister>? Registers { get; init; }
    public IReadOnlyList<DeviceCommand>? Commands { get; init; }
    public IReadOnlyList<DeviceField>? Read { get; init; }

    [JsonIgnore]
    public byte AddressByte => DeviceDescriptors.Hex(Address);

    [JsonIgnore]
    public bool Registered => Mode == "registers";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(DeviceDescriptor))]
internal sealed partial class DeviceJsonContext : JsonSerializerContext;

/// <summary>Los descriptores que trae Unicomp (recursos <c>devices.*.device.json</c>) y la lectura validada de uno.</summary>
public static class DeviceDescriptors
{
    private static readonly Lazy<IReadOnlyList<DeviceDescriptor>> s_builtIn = new(() =>
    {
        var asm = typeof(DeviceDescriptors).Assembly;
        return [.. asm.GetManifestResourceNames().Where(n => n.StartsWith("devices.", StringComparison.Ordinal)).Order(StringComparer.Ordinal)
            .Select(n => { using var s = asm.GetManifestResourceStream(n)!; return Parse(s); })];
    });

    public static IReadOnlyList<DeviceDescriptor> BuiltIn => s_builtIn.Value;

    /// <summary>Los dispositivos que lleva dentro una pieza del catálogo (el AHT20 y el BMP280 en <c>AHT20_BMP280</c>).</summary>
    public static IEnumerable<(DeviceDescriptor Device, DeviceCatalogBinding Pins)> For(string definitionId) =>
        BuiltIn.SelectMany(d => d.Catalog.Where(c => c.Id == definitionId).Select(c => (d, c)));

    public static DeviceDescriptor Parse(Stream json)
    {
        var d = JsonSerializer.Deserialize(json, DeviceJsonContext.Default.DeviceDescriptor) ?? throw new InvalidDataException("Descriptor vacío.");
        Validate(d);
        return d;
    }

    public static DeviceDescriptor Parse(string json)
    {
        var d = JsonSerializer.Deserialize(json, DeviceJsonContext.Default.DeviceDescriptor) ?? throw new InvalidDataException("Descriptor vacío.");
        Validate(d);
        return d;
    }

    /// <summary>Lo que hace inservible un descriptor, dicho con su id: formato, modo, bus, dirección y expresiones que no se leen.</summary>
    public static void Validate(DeviceDescriptor d)
    {
        ArgumentNullException.ThrowIfNull(d);
        string who = $"El descriptor «{d.Id}»";
        if (d.FormatVersion > DeviceDescriptor.CurrentFormat) throw new InvalidDataException($"{who} es de una Unicomp más nueva (formato {d.FormatVersion}).");
        if (d.FormatVersion < 1) throw new InvalidDataException($"{who} no dice su formato.");
        if (d.Bus != "i2c") throw new InvalidDataException($"{who}: bus «{d.Bus}» sin soporte en esta versión (i2c).");
        if (d.Mode is not ("registers" or "stream")) throw new InvalidDataException($"{who}: modo «{d.Mode}» (registers o stream).");
        if (d.AddressByte > 0x7F) throw new InvalidDataException($"{who}: dirección de 7 bits fuera de rango.");
        foreach (var r in d.Registers ?? [])
        {
            if (r.Bytes is < 1 or > 8 || r.Order is not ("be" or "le") || r.Access is not ("r" or "w" or "rw"))
                throw new InvalidDataException($"{who}: registro {r.Address} mal descrito.");
            Hex(r.Address);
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
/// I²C. En modo <c>registers</c> el primer byte escrito es el puntero y las lecturas siguen con autoincremento desde él; los
/// valores de una lectura se toman todos en el instante del inicio (una ráfaga es un solo instante, como la del BMP280). En modo
/// <c>stream</c> lo escrito es un comando que se aplica al terminar, y lo leído es la respuesta calculada al empezar a leer.
/// Las magnitudes son las de la pieza (las comparten los chips de un mismo módulo).
/// </summary>
public sealed class DescriptorDevice
{
    private readonly DeviceDescriptor _d;
    private readonly IDictionary<string, double> _quantities;
    private readonly Dictionary<string, double> _state;
    private readonly Dictionary<string, Expression> _parsed = new(StringComparer.Ordinal);
    private readonly byte[] _stored = new byte[256];
    private readonly (DeviceRegister Register, int Byte)?[] _map = new (DeviceRegister, int)?[256];
    private readonly List<byte> _command = [];
    private readonly byte[] _image = new byte[256];
    private byte[] _response = [];
    private int _pointer, _read;
    private bool _first, _reading;

    public DescriptorDevice(DeviceDescriptor descriptor, string component, IDictionary<string, double> quantities)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(quantities);
        (_d, Component, _quantities) = (descriptor, component, quantities);
        foreach (var q in descriptor.Quantities) quantities.TryAdd(q.Name, q.Default);
        _state = new Dictionary<string, double>(descriptor.State ?? new Dictionary<string, double>(), StringComparer.Ordinal);
        foreach (var r in descriptor.Registers ?? [])
        {
            int a = DeviceDescriptors.Hex(r.Address);
            for (int i = 0; i < r.Bytes && a + i < 256; i++) _map[a + i] = (r, i);
        }
    }

    public DeviceDescriptor Descriptor => _d;

    public string Component { get; }

    public byte Address => _d.AddressByte;

    /// <summary>Empieza una transacción (o un inicio repetido) hacia el dispositivo.</summary>
    public void Start(bool read, double t)
    {
        if (!_d.Registered && _command.Count > 0) Apply(t);
        (_reading, _first, _read) = (read, !read, 0);
        if (!read) return;
        var ctx = new Context(this, t);
        if (_d.Registered)
        {
            // Solo hacen falta los registros que la ráfaga puede leer: desde el puntero hasta el final del mapa.
            for (int a = _pointer; a < 256; a++) _image[a] = ByteAt(ctx, a);
        }
        else _response = Response(ctx);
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
        if (_map[_pointer] is { Register: var reg } && reg.Access is "w" or "rw")
        {
            _stored[_pointer] = value;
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
