using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.Versioning;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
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
        if (options is null) { _firmware.TryRemove(reference, out _); _images.TryRemove(reference, out _); _sketches.TryRemove(reference, out _); }
        else _firmware[reference] = options;
    }

    /// <summary>
    /// Carga una imagen compilada en el micro desde el próximo rearmado (F1.7). El micro corre una copia propia, porque el módulo
    /// guarda la NVS en ella; cada carga usa un archivo nuevo (el anterior puede seguir abierto mientras su proceso se cierra).
    /// </summary>
    /// <remarks>Con <paramref name="sketch"/>, el micro solo se emula mientras su programa en el montaje siga siendo ese sketch.</remarks>
    public void Load(string reference, string image, string folder, string? softApPassword = null, string? sketch = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(image);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Directory.CreateDirectory(folder);
        string prefix = $"{Environment.ProcessId}-{reference}-";
        string flash = Path.Combine(folder, prefix + Interlocked.Increment(ref _loads).ToString(CultureInfo.InvariantCulture) + ".bin");
        File.Copy(image, flash, overwrite: true);
        File.SetLastWriteTimeUtc(flash, DateTime.UtcNow);
        // Las copias de antes (de esta sesión, o de otras de hace más de un día) se borran si ya nadie las tiene abiertas.
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles("*.bin"))
        {
            bool mine = old.Name.StartsWith(prefix, StringComparison.Ordinal) && old.FullName != flash;
            if (!mine && old.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-1)) continue;
            try { if (old.FullName != flash) old.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        _images[reference] = image;
        if (sketch is null) _sketches.TryRemove(reference, out _);
        else _sketches[reference] = ArduinoCli.SketchFolder(sketch);
        SetFirmware(reference, new McuOpenOptions(flash) { SoftApPassword = softApPassword });
    }

    /// <summary>La imagen compilada que tiene cargada el micro (la de la caché, no su copia); null si ninguna.</summary>
    public string? Image(string reference) => _images.GetValueOrDefault(reference);

    private readonly ConcurrentDictionary<string, string> _images = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _sketches = new(StringComparer.Ordinal);

    /// <summary>Cargado desde un sketch: vale mientras el componente siga teniendo ese programa (otro montaje con un M1 sin él no lo hereda).</summary>
    private bool Matches(ComponentInstance c) =>
        !_sketches.TryGetValue(c.Reference, out string? sketch)
        || c.Firmware is { } f && string.Equals(ArduinoCli.SketchFolder(f), sketch, StringComparison.OrdinalIgnoreCase);
    private int _loads;

    public IReadOnlySet<string> Emulated(Core.Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        return circuit.Components.Where(c => _firmware.ContainsKey(c.Reference) && Matches(c) && catalog.Find(c.DefinitionId) is { } d && Esp32Pins.IsEsp32(d))
            .Select(c => c.Reference).ToHashSet(StringComparer.Ordinal);
    }

    public IMcuEngine Open(string reference, ComponentDefinition board)
    {
        var options = _firmware[reference];
        // Una MAC por micro (el último byte, del número de la referencia), como el eFuse de placas distintas.
        int n = int.TryParse(new string([.. reference.Where(char.IsAsciiDigit)]), NumberStyles.None, CultureInfo.InvariantCulture, out int k) ? k : 1;
        if (options.Mac == "24:0A:C4:00:00:01") options = options with { Mac = $"24:0A:C4:00:00:{n & 0xFF:X2}" };
        // Rearmar abre otro proceso con la misma imagen: el anterior tiene que haberla soltado (sale en 8–32 ms tras «shutdown»).
        if (_open.TryGetValue(reference, out var previous)) previous.WaitClosed(TimeSpan.FromSeconds(10));
        var micro = new ModuleMcu(reference, Esp32Module, options, _job);
        _open[reference] = micro;
        return micro;
    }

    public void Dispose() => _job.Dispose();
}
