// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Cosim;
using Unicomp.Core.Progress;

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

    /// <summary>Los paquetes de firmware de MicroPython instalados (F7): <c>%LOCALAPPDATA%\Unicomp\firmware</c> y, para desarrollo, <c>.entorno\micropython</c>.</summary>
    public FirmwareStore Firmware { get; set; } = new(FirmwareStore.DefaultFolder(), FirmwareStore.DevelopmentFolder());

    /// <summary>El programa del micro es de MicroPython (una carpeta con <c>.py</c> y sin <c>.ino</c>): se carga el firmware y los archivos suben por el REPL.</summary>
    public bool IsPython(ComponentInstance micro) => micro.Firmware is { } fw && Folder(fw) is { } folder && MicroPythonProject.IsProject(folder);

    /// <summary>La imagen de flash con MicroPython que lleva el micro (el paquete de su placa: el ESP32 o la Pico), o null si no está instalado.</summary>
    public string? PythonImage(ComponentDefinition? board = null) =>
        Package(board) is var p && Firmware.IsInstalled(p) ? Firmware.BuildFlashImage(p, Path.Combine(dataRoot, "micropython")) : null;

    /// <summary>El paquete de MicroPython de la placa: el de la Pico para el RP2040; el ESP32 genérico para el resto.</summary>
    public static FirmwarePackage Package(ComponentDefinition? board) => board is null || !McuFamily.IsRp2040(board) ? FirmwareCatalog.Esp32Generic
        : board.Id == "Placa_Pico_W" ? FirmwareCatalog.RpiPicoW : FirmwareCatalog.RpiPico;

    /// <summary>Carpeta de las imágenes compiladas.</summary>
    public string BuildCache => Path.Combine(dataRoot, "arduino");

    /// <summary>Los micros emulables del montaje (ESP32 y, desde F9, las placas con ATmega328P), en su orden.</summary>
    public static IReadOnlyList<ComponentInstance> Micros(Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        return [.. circuit.Components.Where(c => catalog.Find(c.DefinitionId) is { } d && McuFamily.Of(d) is not null)];
    }

    /// <summary>El micro del que habla la pestaña: el elegido si sigue en el montaje, si no el seleccionado o el primero.</summary>
    public static string? Target(Circuit circuit, ComponentCatalog catalog, string? chosen, string? selected)
    {
        var micros = Micros(circuit, catalog);
        foreach (string? r in new[] { chosen, selected })
            if (r is not null && micros.Any(m => m.Reference == r)) return r;
        return micros.Count > 0 ? micros[0].Reference : null;
    }

    public string? Cli => Toolchain?.Cli;

    /// <summary>La cadena de Arduino detectada (F2.6): Preferencias, el Arduino IDE 2, el paquete de Unicomp o el PATH.</summary>
    public ArduinoToolchain? Toolchain => ArduinoToolchain.Detect(cliPreference());

    /// <summary>Un arduino-cli con la configuración de la cadena (la del IDE si es el del IDE), o null si no hay.</summary>
    public ArduinoCli? CliTool(string warnings = "none") =>
        Toolchain is { } t ? new ArduinoCli(t.Cli, BuildCache) { ConfigFile = t.ConfigFile, Warnings = warnings, UseDaemon = true } : null;

    /// <summary>
    /// La carpeta de verdad del programa de un micro: la del disco si está enlazado, o la de trabajo donde la App saca el sketch de
    /// dentro del montaje (<c>codigo/…</c>, F2.4).
    /// </summary>
    public Func<string, string> Folder { get; set; } = ArduinoCli.SketchFolder;

    /// <summary>La placa con que se compila el micro: la elegida en la pestaña Código o la de su pieza.</summary>
    public static string Fqbn(ComponentInstance micro, ComponentDefinition board) => ArduinoCli.Fqbn(board, micro.Fqbn);

    /// <summary>
    /// Los micros con programa cuya imagen cargada no es la de su sketch tal como está ahora (nunca compilado, o editado desde
    /// entonces): lo que Simular compila antes de arrancar. Un sketch que ya no existe no cuenta (lo dice <see cref="Missing"/>).
    /// </summary>
    public IReadOnlyList<ComponentInstance> Stale(Circuit circuit, ComponentCatalog catalog)
    {
        var stale = new List<ComponentInstance>();
        ArduinoCli? cli = null;
        foreach (var c in Micros(circuit, catalog))
        {
            if (c.Firmware is not { } firmware || Folder(firmware) is not { } sketch || !Directory.Exists(sketch)) continue;
            if (MicroPythonProject.IsProject(sketch))
            {
                if (PythonImage(catalog.Find(c.DefinitionId)) is not { } flash || !string.Equals(flash, host.Image(c.Reference), StringComparison.OrdinalIgnoreCase)) stale.Add(c);
                continue;
            }

            // Con la configuración de arduino-cli: la caché mira sus carpetas de bibliotecas y plataformas.
            cli ??= CliTool() ?? new ArduinoCli(Cli ?? "", BuildCache);
            string? image = cli.Cached(sketch, Fqbn(c, catalog.Get(c.DefinitionId)));
            if (image is null || !string.Equals(image, host.Image(c.Reference), StringComparison.OrdinalIgnoreCase)) stale.Add(c);
        }
        return stale;
    }

    /// <summary>Micros cuyo programa apunta a una carpeta que ya no está.</summary>
    public IReadOnlyList<string> Missing(Circuit circuit, ComponentCatalog catalog) =>
        [.. Micros(circuit, catalog).Where(c => c.Firmware is { } s && !Directory.Exists(Folder(s))).Select(c => c.Reference)];

    /// <summary>Compila el programa del micro (o lo toma de la caché) y lo deja cargado para el próximo rearmado.</summary>
    /// <param name="optimizeForDebug">Con -Og (el «Optimizar para depurar» del Arduino IDE): las variables locales se ven en el depurador.</param>
    public async Task<FirmwareBuild> BuildAndLoadAsync(ComponentInstance micro, ComponentDefinition board, bool optimizeForDebug = false, IOperationReporter? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(micro);
        ArgumentNullException.ThrowIfNull(board);
        if (micro.Firmware is null)
            return Done(new FirmwareBuild(false, null, $"{micro.Reference} no tiene programa: elige su sketch (.ino) con «Programa…»", "", TimeSpan.Zero, false));
        string sketch = Folder(micro.Firmware), name = Path.GetFileName(sketch), fqbn = Fqbn(micro, board);
        if (MicroPythonProject.IsProject(sketch))
        {
            // MicroPython no se compila: se carga su firmware (el del paquete instalado) y el programa sube por el REPL en crudo.
            var package = Package(board);
            string? flash = PythonImage(board);
            if (flash is null)
                return Done(new FirmwareBuild(false, null, $"{package.Title} no está instalado: Proyecto › Gestor de placas › MicroPython", "", TimeSpan.Zero, false));
            progress?.Phase(CompilePlans.Load.Key);
            host.Load(micro.Reference, flash, Path.Combine(dataRoot, "micros"), null, micro.Firmware);
            return Done(new FirmwareBuild(true, flash, $"{name} en {micro.Reference}: {package.Title} cargado; el programa sube por el REPL.", "", TimeSpan.Zero, false));
        }

        if (!ArduinoCli.Emulable(fqbn))
            return Done(new FirmwareBuild(false, null, $"{micro.Reference} se compila para «{fqbn}», que no se emula (ESP32 clásico, Uno, Nano, Mega, Pico, Blue Pill o Nucleo F401RE): elige su placa en la pestaña Código", "", TimeSpan.Zero, false));
        if (ArduinoCli.FamilyOf(fqbn) != (McuFamily.IsAvr(board) ? "avr" : McuFamily.IsRp2040(board) ? "rp2040" : McuFamily.IsStm32(board) ? "stm32" : "esp32"))
            return Done(new FirmwareBuild(false, null, $"{micro.Reference} es {board.Name} y su programa se compila para «{fqbn}»: elige la placa de la pieza en la pestaña Código", "", TimeSpan.Zero, false));
        // Una imagen ya compilada de ese sketch tal como está vale sin arduino-cli.
        var builder = CliTool() ?? new ArduinoCli("", BuildCache);
        if (optimizeForDebug) builder = builder.ForDebug();
        if (builder.Executable.Length == 0 && Directory.Exists(sketch) && builder.Cached(sketch, fqbn) is null)
            return Done(new FirmwareBuild(false, null, "No encuentro arduino-cli: instala el Arduino IDE 2 (lo trae dentro) o indica dónde está en Preferencias › Micros y física", "", TimeSpan.Zero, false));
        Busy = true;
        Status = $"Compilando {name} para {micro.Reference}…";
        try
        {
            var build = await builder.BuildAsync(sketch, fqbn, progress, cancellationToken).ConfigureAwait(false);
            progress?.Phase(CompilePlans.Load.Key);
            if (build.Ok) host.Load(micro.Reference, build.Image!, Path.Combine(dataRoot, "micros"), ArduinoCli.SoftApPassword(sketch), micro.Firmware);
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
