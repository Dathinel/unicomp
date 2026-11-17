using Unicomp.Core.Devices;
using Unicomp.Core.Devices.Wasm;

namespace Unicomp.Core.Tests.Devices;

/// <summary>Un anfitrión de mentira para probar un modelo solo: apunta la agenda, las salidas y el registro.</summary>
internal sealed class TestDeviceHost(string component = "U9") : IDeviceHost
{
    public string Component => component;

    public double Time { get; set; }

    public ulong Seed => 42;

    public Dictionary<string, double> Params { get; } = [];

    public IDictionary<string, double> Quantities { get; } = new Dictionary<string, double>();

    public List<(double Time, int Tag)> Scheduled { get; } = [];

    public List<(string Pin, bool? Level)> Pins { get; } = [];

    public List<(string Bus, string Text)> Logged { get; } = [];

    public double Param(string name, double fallback) => Params.TryGetValue(name, out double v) ? v : fallback;

    public void Schedule(double time, int tag) => Scheduled.Add((time, tag));

    public void SetPin(string pin, bool? level) => Pins.Add((pin, level));

    public void Log(string bus, string text) => Logged.Add((bus, text));
}

/// <summary>Prueba contra wasmtime.dll: si no está (build\obtener-wasmtime.ps1), xUnit la da por omitida, no por superada.</summary>
public sealed class WasmFactAttribute : FactAttribute
{
    public WasmFactAttribute() => Skip = WasmDevice.Unavailable;
}
