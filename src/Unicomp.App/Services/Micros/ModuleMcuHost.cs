// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

    /// <summary>La red Wi-Fi del montaje: la que ve la estación de todos los micros que se abran (null, las de ejemplo del emulador).</summary>
    public string? WifiSsid { get; set; }

    /// <summary>El micro que se abre con su gdbstub (F3): el de la sesión de depuración; los demás corren sin él.</summary>
    public string? DebugReference { get; set; }

    /// <summary>El Job Object de los micros: gdb va dentro, así muere con Unicomp.</summary>
    public McuJobObject Job => _job;

    private readonly ConcurrentDictionary<string, Core.Avr.AvrMcu> _avr = new(StringComparer.Ordinal);

    /// <summary>La imagen cargada para ese micro es un HEX de AVR (empieza por «:»), no la imagen de 4 MiB del ESP32.</summary>
    public bool IsAvr(string reference)
    {
        // La imagen de la caché (la copia del micro la tiene abierta QEMU sin compartir); un HEX empieza por «:».
        string? image = _images.GetValueOrDefault(reference) ?? _firmware.GetValueOrDefault(reference)?.Flash;
        if (image is null || !File.Exists(image)) return false;
        try
        {
            using var f = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return f.ReadByte() == ':';
        }
        catch (IOException)
        {
            return false;
        }
    }

    private readonly ConcurrentDictionary<string, Core.Rp2040.Rp2040Mcu> _rp2040 = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, McuFamily> _families = new(StringComparer.Ordinal);

    /// <summary>El micro es un RP2040 (lo fue al abrirse, o su imagen es un UF2): se depura con arm-none-eabi-gdb contra su gdbstub.</summary>
    public bool IsRp2040(string reference)
    {
        if (_families.TryGetValue(reference, out var family)) return family == McuFamily.Rp2040;
        string? image = _images.GetValueOrDefault(reference) ?? _firmware.GetValueOrDefault(reference)?.Flash;
        if (image is null || !File.Exists(image)) return false;
        try
        {
            using var f = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[512];
            return f.Read(head) == 512 && Core.Rp2040.Rp2040Image.IsUf2(head);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private readonly ConcurrentDictionary<string, Core.Stm32.RenodeMcu> _stm32 = new(StringComparer.Ordinal);

    /// <summary>El micro es un STM32 (lo fue al abrirse, o su imagen es un ELF): corre en Renode y se depura con su gdbstub.</summary>
    public bool IsStm32(string reference)
    {
        if (_families.TryGetValue(reference, out var family)) return family.IsStm32Family;
        string? image = _images.GetValueOrDefault(reference) ?? _firmware.GetValueOrDefault(reference)?.Flash;
        if (image is null || !File.Exists(image)) return false;
        try
        {
            using var f = new FileStream(image, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[4];
            return f.Read(head) == 4 && head[0] == 0x7F && head[1..].SequenceEqual("ELF"u8);
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>El último STM32 abierto para ese micro (su Renode y su gdbstub); null si no hay.</summary>
    public Core.Stm32.RenodeMcu? Stm32(string reference) => _stm32.GetValueOrDefault(reference);

    /// <summary>El último RP2040 abierto para ese micro (su gdbstub, su chip); null si no hay.</summary>
    public Core.Rp2040.Rp2040Mcu? Rp2040(string reference) => _rp2040.GetValueOrDefault(reference);

    /// <summary>El último AVR abierto para ese micro (su gdbstub, sus contadores); null si no hay.</summary>
    public Core.Avr.AvrMcu? Avr(string reference) => _avr.GetValueOrDefault(reference);

    /// <summary>El último proceso abierto para ese micro (para «Cerrarlo» cuando no responde); null si no hay.</summary>
    public ModuleMcu? Micro(string reference) => _open.GetValueOrDefault(reference);

    /// <summary>Con qué se abre el micro <paramref name="reference"/> en el próximo rearmado; null si no se emula.</summary>
    public McuOpenOptions? Options(string reference) => _firmware.GetValueOrDefault(reference);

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
        // El UF2 del RP2040 se desempaqueta en su flash de 2 MiB: la copia es la flash, que el micro reescribe al cerrar (los archivos de MicroPython).
        byte[] head = new byte[512];
        using (var f = File.OpenRead(image)) _ = f.Read(head);
        if (Core.Rp2040.Rp2040Image.IsUf2(head)) File.WriteAllBytes(flash, Core.Rp2040.Rp2040Image.FlashOf(File.ReadAllBytes(image)));
        else File.Copy(image, flash, overwrite: true);
        File.SetLastWriteTimeUtc(flash, DateTime.UtcNow);
        // Las copias de antes de este micro, y las de sesiones de Unicomp que ya no corren («pid-ref-n.bin»), se borran si ya nadie
        // las tiene abiertas; las de otra sesión viva se quedan (su módulo puede estar usándolas).
        foreach (var old in new DirectoryInfo(folder).EnumerateFiles("*.bin"))
        {
            if (old.FullName == flash) continue;
            bool mine = old.Name.StartsWith(prefix, StringComparison.Ordinal);
            if (!mine && SessionAlive(old.Name)) continue;
            try { old.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        _images[reference] = image;
        if (sketch is null) _sketches.TryRemove(reference, out _);
        else _sketches[reference] = ArduinoCli.SketchFolder(sketch);
        SetFirmware(reference, new McuOpenOptions(flash) { SoftApPassword = softApPassword });
    }

    /// <summary>La copia es de una sesión de Unicomp que sigue abierta (su nombre empieza por el pid; uno que no se lee cuenta como viva).</summary>
    internal static bool SessionAlive(string copy)
    {
        int dash = copy.IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || !int.TryParse(copy.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) return true;
        if (pid == Environment.ProcessId) return true;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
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
        return circuit.Components.Where(c => _firmware.ContainsKey(c.Reference) && Matches(c) && catalog.Find(c.DefinitionId) is { } d && McuFamily.Of(d) is not null)
            .Select(c => c.Reference).ToHashSet(StringComparer.Ordinal);
    }

    public IMcuEngine Open(string reference, ComponentDefinition board)
    {
        var options = _firmware[reference];
        if (McuFamily.Of(board) is { } family) _families[reference] = family;
        // El RP2040 (F10) es un núcleo propio en este proceso, como el AVR: su flash es la copia de la imagen.
        if (McuFamily.IsRp2040(board))
        {
            // El de antes guarda su flash antes de que el nuevo la lea.
            if (_rp2040.TryGetValue(reference, out var was)) was.Dispose();
            var rp = new Core.Rp2040.Rp2040Mcu(reference, new Core.Rp2040.Rp2040McuOptions(options.Flash) { Debug = reference == DebugReference, PersistFlash = true, PicoW = board.Id == "Placa_Pico_W" });
            _rp2040[reference] = rp;
            return rp;
        }
        // El STM32 (F11) corre en Renode, un proceso por micro dentro del Job Object; su imagen es el ELF compilado.
        if (McuFamily.IsStm32(board))
        {
            if (_stm32.TryGetValue(reference, out var before)) before.Dispose();
            var stm = new Core.Stm32.RenodeMcu(reference, new Core.Stm32.RenodeMcuOptions(options.Flash, McuFamily.Of(board)!)
            {
                Debug = reference == DebugReference,
                Started = p => _job.TryAssign(p),
            });
            _stm32[reference] = stm;
            return stm;
        }
        // El AVR (F9) es un núcleo propio en este proceso: lee el HEX y corre en el hilo de la simulación, sin módulo ni Job Object.
        if (McuFamily.IsAvr(board))
        {
            var avr = new Core.Avr.AvrMcu(reference, new Core.Avr.AvrMcuOptions(options.Flash) { Chip = McuFamily.AvrChip(board), Debug = reference == DebugReference });
            if (_avr.TryGetValue(reference, out var old)) old.Dispose();
            _avr[reference] = avr;
            return avr;
        }
        // Una MAC por micro (el último byte, del número de la referencia), como el eFuse de placas distintas.
        int n = int.TryParse(new string([.. reference.Where(char.IsAsciiDigit)]), NumberStyles.None, CultureInfo.InvariantCulture, out int k) ? k : 1;
        if (options.Mac == "24:0A:C4:00:00:01") options = options with { Mac = $"24:0A:C4:00:00:{n & 0xFF:X2}" };
        if (reference == DebugReference) options = options with { Debug = true };
        // La red del montaje: la que se puso a mano o, si no, la que el programa del micro pide con WiFi.begin().
        string? ssid = options.WifiSsid ?? WifiSsid ?? (_sketches.TryGetValue(reference, out string? sketch) ? ArduinoCli.StationSsid(sketch) : null);
        if (ssid is not null) options = options with { WifiSsid = ssid };
        // Rearmar abre otro proceso con la misma imagen: el nuevo espera (en su arranque, no aquí) a que el anterior la suelte.
        var micro = new ModuleMcu(reference, Esp32Module, options, _job, previous: _open.GetValueOrDefault(reference));
        _open[reference] = micro;
        return micro;
    }

    /// <summary>Lo más que el cierre espera a que los micros salgan solos (guardan la NVS en su imagen y borran su eFuse).</summary>
    public static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Cierra los micros con su «shutdown» y espera a que salgan (con tope) antes de cerrar el Job Object, que mata lo que quede: sin
    /// esa espera el módulo moría sin guardar la NVS ni borrar su eFuse.
    /// </summary>
    public void Dispose()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var avr in _avr.Values) avr.Dispose();
        foreach (var rp in _rp2040.Values) rp.Dispose();
        foreach (var stm in _stm32.Values) stm.Dispose();
        foreach (var micro in _open.Values) micro.Dispose();
        foreach (var micro in _open.Values)
        {
            var left = CloseWait - clock.Elapsed;
            if (left <= TimeSpan.Zero || !micro.WaitClosed(left)) break;
        }
        _job.Dispose();
    }
}
