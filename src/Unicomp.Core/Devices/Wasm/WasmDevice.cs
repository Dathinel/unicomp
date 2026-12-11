// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Devices.Wasm;

/// <summary>
/// Un dispositivo de nivel 3 (diseno-micros-fisica.md §4.3): un módulo WebAssembly aislado en su propio almacén de Wasmtime,
/// sin WASI (ni archivos ni red), con la memoria acotada y <b>combustible por llamada</b>: un bucle sin fin agota el combustible,
/// la llamada acaba en trampa y el dispositivo queda en rojo con el motivo; la simulación sigue.
/// <para>ABI de dispositivo v1. Exporta (todo opcional): <c>memory</c>; <c>dev_init()</c>;
/// <c>dev_i2c(kind i32, data i32, t f64) → i32</c> (kind 0 inicio con <c>data</c> = 1 si es lectura, 1 byte escrito, 2 byte
/// pedido, 3 fin; devuelve 0 = ACK, otro = NACK, y en el 2 el byte o −1 para NACK); <c>dev_spi(mosi i32, t f64) → i32</c>;
/// <c>dev_pin(pin i32, level i32, t f64)</c>; <c>dev_pwm(pin i32, period_ps i64, high_ps i64, t f64)</c>;
/// <c>dev_uart(byte i32, t f64)</c>; <c>dev_timer(tag i32, t f64)</c>. El número de pin es su orden en <c>pins</c> del
/// descriptor. Importa del módulo <c>unicomp</c>: <c>host_time() → f64</c>, <c>host_schedule(t f64, tag i32)</c>,
/// <c>host_set_pin(pin i32, level i32)</c> (1, 0 o −1 para alta impedancia), <c>host_param(ptr, len, fallback f64) → f64</c>,
/// <c>host_quantity(ptr, len) → f64</c>, <c>host_log(ptr, len)</c>, <c>host_visual(ptr, len, value f64)</c>,
/// <c>host_text(ptr, len)</c> y <c>host_framebuffer(ptr, w, h)</c> (RGBA).</para>
/// </summary>
public sealed unsafe class WasmDevice : IDeviceModel, IDisposable
{
    /// <summary>Instrucciones (unidades de combustible) por llamada: de sobra para un modelo y unos milisegundos para un bucle sin fin.</summary>
    public const ulong DefaultFuel = 5_000_000;

    /// <summary>Memoria lineal máxima del módulo (16 MiB).</summary>
    public const long MaxMemory = 16L << 20;

    private readonly DeviceDescriptor _d;
    private readonly nint _module;
    private readonly string[] _pins;
    private readonly Dictionary<string, double> _visual = new(StringComparer.Ordinal);
    private GCHandle _self;
    private nint _store, _context;
    private WasmInstance _instance;
    private IDeviceHost? _host;
    private string? _fault;

    public WasmDevice(DeviceDescriptor descriptor, DeviceCatalogBinding binding, byte[] wasm)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(binding);
        _d = descriptor;
        _module = WasmEngine.Module(wasm);
        _pins = [.. (descriptor.Pins ?? []).Select(p => p.Name)];
        Info = new DeviceInfo(descriptor.Id, descriptor.Name, descriptor.Abi, DeviceLevel.Wasm, DeviceDescriptors.PinsOf(descriptor, binding))
        {
            Supply = descriptor.Supply,
            I2cAddress = descriptor.Bus == "i2c" ? descriptor.AddressByte : null,
            Source = descriptor.Source,
            Quantities = descriptor.Quantities,
        };
    }

    ~WasmDevice() => Release();

    /// <summary>Null si Wasmtime está instalado; si no, el motivo (y los dispositivos de nivel 3 no se cargan).</summary>
    public static string? Unavailable => WasmEngine.Availability;

    /// <summary>De WAT (el texto de WebAssembly) a binario, con el wat2wasm de Wasmtime.</summary>
    public static byte[] FromWat(string wat) => WasmApi.Wat(wat);

    public DeviceInfo Info { get; }

    public ulong FuelPerCall { get; set; } = DefaultFuel;

    /// <summary>Combustible que gastó la última llamada.</summary>
    public ulong LastFuel { get; private set; }

    public string? Fault => _fault;

    internal IDeviceHost Host => _host ?? throw new InvalidOperationException("El dispositivo no está unido a ningún anfitrión.");

    internal string? VisualText { get; set; }

    internal DeviceFramebuffer? Framebuffer { get; set; }

    public DeviceVisual Visual => new(new Dictionary<string, double>(_visual, StringComparer.Ordinal), VisualText, Framebuffer);

    public void Attach(IDeviceHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        // Débil: el almacén no mantiene vivo al dispositivo; el finalizador libera los dos.
        _self = GCHandle.Alloc(this, GCHandleType.Weak);
        _store = WasmApi.StoreNew(WasmEngine.Engine, GCHandle.ToIntPtr(_self), 0);
        WasmApi.StoreLimiter(_store, MaxMemory, 10_000, 1, 4, 1);
        _context = WasmApi.StoreContext(_store);
        WasmApi.Check(WasmApi.ContextSetFuel(_context, FuelPerCall));
        nint trap;
        WasmInstance instance;
        try
        {
            WasmApi.Check(WasmApi.LinkerInstantiate(WasmEngine.Linker, _context, _module, &instance, &trap));
        }
        catch (InvalidDataException e)
        {
            throw new InvalidDataException($"{_d.Name}: el módulo no se puede instanciar ({e.Message}); solo puede importar las funciones host_* de «unicomp».", e);
        }
        if (trap != 0) throw new InvalidDataException($"{_d.Name}: trampa al instanciar ({WasmApi.TakeTrap(trap, out _)}).");
        _instance = instance;
        Call("dev_init", []);
    }

    I2cResponse IDeviceModel.OnI2c(I2cTransaction t)
    {
        int kind = (int)t.Kind, data = t.Kind == I2cEventKind.Start ? (t.ReadMode ? 1 : 0) : t.Data;
        if (Call("dev_i2c", [WasmVal.Int(kind), WasmVal.Int(data), WasmVal.Double(t.Time)], WasmVal.I32) is not { } r) return I2cResponse.Nack;
        if (t.Kind == I2cEventKind.Read) return r.AsI32 is >= 0 and <= 255 ? new I2cResponse(true, (byte)r.AsI32) : I2cResponse.Nack;
        return r.AsI32 == 0 ? I2cResponse.Acked : I2cResponse.Nack;
    }

    byte IDeviceModel.OnSpi(byte mosi, double time) =>
        Call("dev_spi", [WasmVal.Int(mosi), WasmVal.Double(time)], WasmVal.I32) is { } r ? (byte)r.AsI32 : (byte)0xFF;

    void IDeviceModel.OnPin(PinEvent e)
    {
        int i = Array.IndexOf(_pins, e.Pin);
        if (i >= 0) Call("dev_pin", [WasmVal.Int(i), WasmVal.Int(e.Level ? 1 : 0), WasmVal.Double(e.Time)]);
    }

    void IDeviceModel.OnPwm(string pin, PwmDescriptor d)
    {
        int i = Array.IndexOf(_pins, pin);
        if (i >= 0) Call("dev_pwm", [WasmVal.Int(i), WasmVal.Long((long)d.PeriodPs), WasmVal.Long((long)(d.Active ? d.HighPs : 0)), WasmVal.Double(Host.Time)]);
    }

    void IDeviceModel.OnUart(ReadOnlySpan<byte> bytes, double time)
    {
        foreach (byte b in bytes)
            if (Call("dev_uart", [WasmVal.Int(b), WasmVal.Double(time)]) is null && _fault is not null) return;
    }

    void IDeviceModel.OnTimer(int tag, double time) => Call("dev_timer", [WasmVal.Int(tag), WasmVal.Double(time)]);

    public DeviceState Snapshot() => new(new Dictionary<string, double>(_visual, StringComparer.Ordinal), Memory().ToArray());

    public void Restore(DeviceState s)
    {
        ArgumentNullException.ThrowIfNull(s);
        _visual.Clear();
        foreach (var (k, v) in s.Values) _visual[k] = v;
        var mem = Memory();
        if (s.Memory is { } bytes && mem.Length == bytes.Length) bytes.CopyTo(mem);
    }

    internal string? Schedule(double time, int tag)
    {
        Host.Schedule(time, tag);
        return null;
    }

    internal string? SetPin(int pin, int level)
    {
        if (pin < 0 || pin >= _pins.Length) return string.Create(CultureInfo.InvariantCulture, $"host_set_pin con el pin {pin}, que no existe");
        Host.SetPin(_pins[pin], level switch { 1 => true, 0 => false, _ => null });
        return null;
    }

    internal string? SetVisual(string name, double value)
    {
        if (_visual.Count >= 64 && !_visual.ContainsKey(name)) return "host_visual con más de 64 valores";
        _visual[name] = value;
        return null;
    }

    private Span<byte> Memory()
    {
        if (_context == 0) return default;
        byte[] name = "memory"u8.ToArray();
        WasmExtern item;
        var instance = _instance;
        fixed (byte* p = name)
            if (!WasmApi.InstanceExportGet(_context, &instance, p, (nuint)name.Length, &item) || item.Kind != WasmExtern.KindMemory) return default;
        return new Span<byte>(WasmApi.MemoryData(_context, &item.Memory), (int)WasmApi.MemoryDataSize(_context, &item.Memory));
    }

    /// <summary>
    /// Llama a una exportación con su combustible. Null si no la exporta, si el dispositivo ya está en rojo o si acaba en trampa
    /// (y entonces queda en rojo). El resultado, si <paramref name="result"/> dice su tipo.
    /// </summary>
    private WasmVal? Call(string export, ReadOnlySpan<WasmVal> args, byte? result = null)
    {
        if (_fault is not null || _context == 0) return null;
        byte[] name = Encoding.UTF8.GetBytes(export);
        WasmExtern item;
        var instance = _instance;
        fixed (byte* p = name)
            if (!WasmApi.InstanceExportGet(_context, &instance, p, (nuint)name.Length, &item) || item.Kind != WasmExtern.KindFunc) return null;
        WasmApi.Check(WasmApi.ContextSetFuel(_context, FuelPerCall));
        WasmVal value = default;
        nint trap;
        fixed (WasmVal* a = args)
        {
            nint error = WasmApi.FuncCall(_context, &item.Func, a, (nuint)args.Length, &value, result is null ? 0u : 1u, &trap);
            if (error != 0)
            {
                // Firma que no es la de la ABI v1: es un error del módulo, no de Unicomp.
                try { WasmApi.Check(error); }
                catch (InvalidDataException e) { _fault = $"{_d.Name}: {export} no tiene la firma de la ABI v1 ({e.Message})"; }
                return null;
            }
        }
        ulong left;
        WasmApi.Check(WasmApi.ContextGetFuel(_context, &left));
        LastFuel = FuelPerCall - left;
        if (trap != 0)
        {
            string message = WasmApi.TakeTrap(trap, out bool fuel);
            _fault = fuel
                ? string.Create(Unicomp.Core.Mechanics.SpanishNumbers.Culture, $"{_d.Name} se quedó sin combustible en {export} (más de {FuelPerCall:N0} instrucciones en una llamada: ¿un bucle sin fin?)")
                : $"{_d.Name} falló en {export}: {message}";
            return null;
        }
        return value;
    }

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }

    private void Release()
    {
        if (_store != 0) WasmApi.StoreDelete(_store);
        (_store, _context) = (0, 0);
        if (_self.IsAllocated) _self.Free();
    }
}
