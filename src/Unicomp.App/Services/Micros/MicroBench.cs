using System.Runtime.Versioning;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Los micros emulados de la App (F1.6–F1.7): qué ESP32 hay en el montaje, su programa (la carpeta del sketch, guardada en el
/// montaje), compilarlo con arduino-cli y cargarlo en su módulo. La interfaz (pestaña Micro del banco, Simular) lo usa; no sabe
/// nada de WinUI.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MicroBench(ModuleMcuHost host, Func<string?> cliPreference, string dataRoot)
{
    public ModuleMcuHost Host => host;

    /// <summary>Lo que se está haciendo o lo último que pasó («Compilando estacion_meteo…», «estacion_meteo cargado…»).</summary>
    public string Status { get; private set; } = "";

    /// <summary>Hay una compilación en marcha.</summary>
    public bool Busy { get; private set; }

    /// <summary>La última compilación (con su salida, para enseñarla si falló).</summary>
    public FirmwareBuild? LastBuild { get; private set; }

    /// <summary>Carpeta de las imágenes compiladas.</summary>
    public string BuildCache => Path.Combine(dataRoot, "arduino");

    /// <summary>Los ESP32 del montaje, en su orden.</summary>
    public static IReadOnlyList<ComponentInstance> Esp32s(Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        return [.. circuit.Components.Where(c => catalog.Find(c.DefinitionId) is { } d && Esp32Pins.IsEsp32(d))];
    }

    /// <summary>El micro del que habla la pestaña: el elegido si sigue en el montaje, si no el seleccionado o el primero.</summary>
    public static string? Target(Circuit circuit, ComponentCatalog catalog, string? chosen, string? selected)
    {
        var micros = Esp32s(circuit, catalog);
        foreach (string? r in new[] { chosen, selected })
            if (r is not null && micros.Any(m => m.Reference == r)) return r;
        return micros.Count > 0 ? micros[0].Reference : null;
    }

    public string? Cli => ArduinoCli.Find(cliPreference());

    /// <summary>
    /// Los micros con programa cuya imagen cargada no es la de su sketch tal como está ahora (nunca compilado, o editado desde
    /// entonces): lo que Simular compila antes de arrancar. Un sketch que ya no existe no cuenta (lo dice <see cref="Missing"/>).
    /// </summary>
    public IReadOnlyList<ComponentInstance> Stale(Circuit circuit, ComponentCatalog catalog)
    {
        var stale = new List<ComponentInstance>();
        string? cli = null;
        foreach (var c in Esp32s(circuit, catalog))
        {
            if (c.Firmware is not { } sketch || !Directory.Exists(ArduinoCli.SketchFolder(sketch))) continue;
            cli ??= Cli ?? "";
            string? image = new ArduinoCli(cli, BuildCache).Cached(sketch, ArduinoCli.Fqbn(catalog.Get(c.DefinitionId)));
            if (image is null || !string.Equals(image, host.Image(c.Reference), StringComparison.OrdinalIgnoreCase)) stale.Add(c);
        }
        return stale;
    }

    /// <summary>Micros cuyo programa apunta a una carpeta que ya no está.</summary>
    public static IReadOnlyList<string> Missing(Circuit circuit, ComponentCatalog catalog) =>
        [.. Esp32s(circuit, catalog).Where(c => c.Firmware is { } s && !Directory.Exists(ArduinoCli.SketchFolder(s))).Select(c => c.Reference)];

    /// <summary>Compila el programa del micro (o lo toma de la caché) y lo deja cargado para el próximo rearmado.</summary>
    public async Task<FirmwareBuild> BuildAndLoadAsync(ComponentInstance micro, ComponentDefinition board, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(micro);
        ArgumentNullException.ThrowIfNull(board);
        string name = micro.Firmware is { } f ? Path.GetFileName(ArduinoCli.SketchFolder(f)) : "";
        if (micro.Firmware is null)
            return Done(new FirmwareBuild(false, null, $"{micro.Reference} no tiene programa: elige su sketch (.ino) con «Programa…»", "", TimeSpan.Zero, false));
        // Una imagen ya compilada de ese sketch tal como está vale sin arduino-cli.
        var builder = new ArduinoCli(Cli ?? "", BuildCache);
        if (builder.Executable.Length == 0 && Directory.Exists(ArduinoCli.SketchFolder(micro.Firmware)) && builder.Cached(micro.Firmware, ArduinoCli.Fqbn(board)) is null)
            return Done(new FirmwareBuild(false, null, "No encuentro arduino-cli: instala el Arduino IDE 2 (lo trae dentro) o indica dónde está en Preferencias › Micros y física", "", TimeSpan.Zero, false));
        Busy = true;
        Status = $"Compilando {name} para {micro.Reference}…";
        try
        {
            var build = await builder.BuildAsync(micro.Firmware, ArduinoCli.Fqbn(board), cancellationToken).ConfigureAwait(false);
            if (build.Ok) host.Load(micro.Reference, build.Image!, Path.Combine(dataRoot, "micros"), ArduinoCli.SoftApPassword(ArduinoCli.SketchFolder(micro.Firmware)), micro.Firmware);
            return Done(build with
            {
                Message = build.Ok
                    ? $"{name} en {micro.Reference}: {(build.Cached ? "sin cambios desde la última compilación" : $"compilado en {build.Elapsed.TotalSeconds:0.0} s")}. {(build.Cached ? "" : build.Message)}".Trim()
                    : $"{name} no compiló: {build.Message}",
            });
        }
        finally
        {
            Busy = false;
        }
    }

    private FirmwareBuild Done(FirmwareBuild build)
    {
        LastBuild = build;
        Status = build.Message;
        return build;
    }
}
