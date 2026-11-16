using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.Versioning;
using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Abre los micros del montaje en su módulo (§2.4.6): uno por proceso, dentro de un Job Object propio, con la imagen que tenga
/// asignada cada uno (<see cref="SetFirmware"/>; la pone la compilación de F1.7). Sin imagen, el micro sigue inerte como hasta
/// ahora. No usa el <c>ModuleManager</c> de Rodaje: su cierre por inactividad mataría un micro en pausa; la vida del proceso la
/// lleva la simulación en vivo (rearmar, editar o cerrar el montaje lo cierran).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class ModuleMcuHost(Func<string?> locateModule) : IMcuHost, IDisposable
{
    private readonly ConcurrentDictionary<string, McuOpenOptions> _firmware = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ModuleMcu> _open = new(StringComparer.Ordinal);
    private readonly McuJobObject _job = new();

    /// <summary>El exe del módulo del ESP32 tal como se busca ahora (en la App, <see cref="McuModuleLocator.FindEsp32"/>); null si falta.</summary>
    public string? Esp32Module => locateModule();

    /// <summary>El último proceso abierto para ese micro (para «Cerrarlo» cuando no responde); null si no hay.</summary>
    public ModuleMcu? Micro(string reference) => _open.GetValueOrDefault(reference);

    /// <summary>La imagen unida de 4 MiB que corre el micro <paramref name="reference"/> desde el próximo rearmado; null la quita.</summary>
    public void SetFirmware(string reference, McuOpenOptions? options)
    {
        ArgumentException.ThrowIfNullOrEmpty(reference);
        if (options is null) _firmware.TryRemove(reference, out _);
        else _firmware[reference] = options;
    }

    public IReadOnlySet<string> Emulated(Core.Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        return circuit.Components.Where(c => _firmware.ContainsKey(c.Reference) && catalog.Find(c.DefinitionId) is { } d && Esp32Pins.IsEsp32(d))
            .Select(c => c.Reference).ToHashSet(StringComparer.Ordinal);
    }

    public IMcuEngine Open(string reference, ComponentDefinition board)
    {
        var options = _firmware[reference];
        // Una MAC por micro (el último byte, del número de la referencia), como el eFuse de placas distintas.
        int n = int.TryParse(new string([.. reference.Where(char.IsAsciiDigit)]), NumberStyles.None, CultureInfo.InvariantCulture, out int k) ? k : 1;
        if (options.Mac == "24:0A:C4:00:00:01") options = options with { Mac = $"24:0A:C4:00:00:{n & 0xFF:X2}" };
        var micro = new ModuleMcu(reference, Esp32Module, options, _job);
        _open[reference] = micro;
        return micro;
    }

    public void Dispose() => _job.Dispose();
}
