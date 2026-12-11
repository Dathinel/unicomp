// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;
using Unicomp.Core.Code;
using Unicomp.Core.Progress;

namespace Unicomp.App.Services.Micros;

/// <summary>Lo que dejó una compilación (F1.7): la imagen unida de 4 MiB, o el error tal como lo dio el compilador.</summary>
/// <see cref="Report"/>: los diagnósticos y el tamaño contra la placa (F2.4), si arduino-cli llegó a compilar.
public sealed record FirmwareBuild(bool Ok, string? Image, string Message, string Log, TimeSpan Elapsed, bool Cached, CompileReport? Report = null);

/// <summary>Una placa que conoce arduino-cli (<c>board listall</c>): su nombre y su FQBN.</summary>
public sealed record BoardInfo(string Name, string Fqbn);

/// <summary>
/// Compila un sketch de Arduino con el <c>arduino-cli</c> que haya en el equipo (diseno-micros-fisica.md §3.3; el del Arduino IDE,
/// con sus núcleos y bibliotecas) y deja la imagen unida en una caché propia, por el contenido del sketch: si nada cambió no se
/// vuelve a compilar. No pasa <c>--output-dir</c>: con él, el núcleo del ESP32 copia sus binarios a <c>build\</c> dentro de la
/// carpeta del sketch; la imagen se lee de la carpeta de compilación que dice el JSON, la misma que usa el Arduino IDE para ese
/// sketch (así una compilación hecha en el IDE ya cuenta como caché).
/// </summary>
public sealed partial class ArduinoCli(string executable, string cacheFolder)
{
    /// <summary>Lo más que se espera a una compilación (en frío, con el ESP32, ~90 s en el equipo de Daniel).</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(10);

    public string Executable { get; } = executable;

    /// <summary>
    /// El <c>arduino-cli.exe</c>: el de Preferencias (el exe o su carpeta), el del Arduino IDE instalado para todos o para el usuario,
    /// o el del PATH. Null si no hay ninguno.
    /// </summary>
    public static string? Find(string? preferred = null, string? programFiles = null, string? localAppData = null, string? path = null) =>
        ArduinoToolchain.Detect(preferred, programFiles, localAppData, path,
            packageFolders: programFiles is null && localAppData is null && path is null ? null : [])?.Cli;

    /// <summary>El archivo de configuración que se pasa a cada orden (<c>--config-file</c>): el del Arduino IDE o el del paquete.</summary>
    public string? ConfigFile { get; init; }

    /// <summary>La placa de Arduino de cada ESP32 del catálogo: la de su tarjeta (§2.7) o, sin ella, la NodeMCU-32S o el ESP32 genérico.</summary>
    public static string Fqbn(ComponentDefinition board, string? chosen = null)
    {
        ArgumentNullException.ThrowIfNull(board);
        if (!string.IsNullOrWhiteSpace(chosen)) return chosen.Trim();
        if (board.Electrical.Mcu?.Engine?.Fqbn is { Length: > 0 } card) return card;
        // Las placas con ATmega328P (F9): la tarjeta no lleva el FQBN porque nombra la marca; sale de aquí.
        if (McuFamily.IsAvr(board))
            return McuFamily.AvrChip(board) == "atmega2560" ? "arduino:avr:mega:cpu=atmega2560" : board.Id == "Placa_Nano" ? "arduino:avr:nano:cpu=atmega328" : "arduino:avr:uno";
        // La Pico (F10): el núcleo rp2040:rp2040 de Arduino-Pico (Earle Philhower).
        if (McuFamily.IsRp2040(board)) return board.Id == "Placa_Pico_W" ? "rp2040:rp2040:rpipicow" : "rp2040:rp2040:rpipico";
        // Los STM32 (F11): el núcleo STMicroelectronics:stm32, siempre con los símbolos (-g) para poder depurar sin recompilar.
        if (McuFamily.IsStm32(board)) return McuFamily.Stm32Chip(board) == "stm32f401" ? Stm32Nucleo : Stm32BluePill;
        return board.Id == "NodeMCU_32S" ? "esp32:esp32:nodemcu-32s" : "esp32:esp32:esp32";
    }

    /// <summary>Lo compilado para esa placa corre en un AVR emulado (el núcleo propio de F9): Uno, Nano con 328P y Mega 2560.</summary>
    public static bool IsAvr(string fqbn) =>
        fqbn is "arduino:avr:uno" or "arduino:avr:mega" or "arduino:avr:mega:cpu=atmega2560"
        || fqbn.StartsWith("arduino:avr:nano", StringComparison.Ordinal) && !fqbn.Contains("atmega168", StringComparison.Ordinal);

    /// <summary>Lo compilado para esa placa corre en el RP2040 emulado (F10): la Pico y la Pico W de Arduino-Pico.</summary>
    public static bool IsRp2040(string fqbn) => fqbn.StartsWith("rp2040:rp2040:rpipico", StringComparison.Ordinal);

    /// <summary>La Blue Pill (STM32F103C8) del núcleo STM32 de Arduino, con los símbolos.</summary>
    public const string Stm32BluePill = "STMicroelectronics:stm32:GenF1:pnum=BLUEPILL_F103C8,dbg=enable_sym";

    /// <summary>La Nucleo F401RE del núcleo STM32 de Arduino, con los símbolos.</summary>
    public const string Stm32Nucleo = "STMicroelectronics:stm32:Nucleo_64:pnum=NUCLEO_F401RE,dbg=enable_sym";

    /// <summary>Lo compilado para esa placa corre en un STM32 de Renode (F11): la Blue Pill y la Nucleo F401RE, con cualquier otra opción.</summary>
    public static bool IsStm32(string fqbn) => fqbn.StartsWith("STMicroelectronics:stm32:", StringComparison.Ordinal)
        && (fqbn.Contains("pnum=BLUEPILL_F103C8", StringComparison.Ordinal) || fqbn.Contains("pnum=NUCLEO_F401RE", StringComparison.Ordinal));

    /// <summary>La familia emulada de lo compilado para esa placa («avr», «rp2040», «stm32», «esp32»), para ver si casa con la pieza.</summary>
    public static string FamilyOf(string fqbn) => IsAvr(fqbn) ? "avr" : IsRp2040(fqbn) ? "rp2040" : IsStm32(fqbn) ? "stm32" : "esp32";

    /// <summary>La imagen de la compilación sirve al micro emulado: el HEX del AVR, el UF2 del RP2040 y el ELF del STM32 siempre; la del ESP32, si es de 4 MiB.</summary>
    private static bool ImageFits(string fqbn, string image) => IsAvr(fqbn) || IsRp2040(fqbn) || IsStm32(fqbn) || new FileInfo(image).Length == McuOpenOptions.FlashBytes;

    /// <summary>El chip emulado de ese FQBN («atmega2560» para la Mega, «atmega328p» para el resto de los AVR).</summary>
    public static string AvrChip(string fqbn) => fqbn.StartsWith("arduino:avr:mega", StringComparison.Ordinal) ? "atmega2560" : "atmega328p";

    /// <summary>Si un micro emulado (QEMU del ESP32 clásico o el ATmega328P propio) puede correr lo compilado para esa placa: el resto solo se verifica.</summary>
    public static bool Emulable(string fqbn) => IsAvr(fqbn) || IsRp2040(fqbn) || IsStm32(fqbn) ||
        fqbn.StartsWith("esp32:esp32:", StringComparison.Ordinal) && fqbn.Split(':')[2] is var b
        && !b.Contains("s2", StringComparison.OrdinalIgnoreCase) && !b.Contains("s3", StringComparison.OrdinalIgnoreCase)
        && !b.Contains("c3", StringComparison.OrdinalIgnoreCase) && !b.Contains("c6", StringComparison.OrdinalIgnoreCase)
        && !b.Contains("h2", StringComparison.OrdinalIgnoreCase) && !b.Contains("p4", StringComparison.OrdinalIgnoreCase)
        && !b.Contains("c5", StringComparison.OrdinalIgnoreCase);

    /// <summary>El nivel de avisos del compilador (<c>--warnings</c>: none, default, more, all), como en Preferencias del Arduino IDE.</summary>
    public string Warnings { get; init; } = "none";

    /// <summary>La carpeta del sketch: la de un <c>.ino</c> o la carpeta misma (Arduino exige que se llamen igual).</summary>
    public static string SketchFolder(string sketch)
    {
        ArgumentException.ThrowIfNullOrEmpty(sketch);
        string full = Path.GetFullPath(sketch);
        return File.Exists(full) ? Path.GetDirectoryName(full)! : full.TrimEnd(Path.DirectorySeparatorChar);
    }

    /// <summary>
    /// La huella del sketch para la caché: la placa y el nombre y contenido de cada archivo fuente de la carpeta (sin <c>build\</c>
    /// ni ocultos), en orden. Las bibliotecas y el núcleo no entran: instalar o quitar desde el gestor invalida toda la caché
    /// (<see cref="PackagesChanged"/>). shortcut: lo instalado fuera de Unicomp (en el Arduino IDE) no la invalida.
    /// </summary>
    public static string Fingerprint(string folder, string fqbn)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(Encoding.UTF8.GetBytes(fqbn + "\n"));
        foreach (string f in Sources(folder))
        {
            sha.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(folder, f).Replace('\\', '/') + "\n"));
            sha.AppendData(File.ReadAllBytes(f));
        }

        return Convert.ToHexStringLower(sha.GetHashAndReset())[..24];
    }

    private static IEnumerable<string> Sources(string folder) => SketchFiles.Sources(folder);

    /// <summary>
    /// La imagen que dejó la última compilación de ese sketch en el Arduino IDE (o en arduino-cli), si es para esa placa, sin
    /// propiedades a mano y más nueva que todos sus fuentes: la carpeta de compilación es la de arduino-cli,
    /// <c>%LOCALAPPDATA%\arduino\sketches\&lt;MD5 de la ruta del sketch&gt;</c>. Así el primer clic tras compilar en el IDE no compila otra vez.
    /// shortcut: supone la caché de compilación por omisión de arduino-cli (no lee su <c>build_cache.path</c>).
    /// </summary>
    public static string? IdeBuild(string folder, string fqbn, string? arduinoCache = null, string? print = null)
    {
        arduinoCache ??= ArduinoCache();
        string build = IdeBuildFolder(arduinoCache, folder);
        string merged = Path.Combine(build, Path.GetFileName(folder) + ".ino.merged.bin"), options = Path.Combine(build, "build.options.json"), stamp = ImageStampFile(build);
        if (!File.Exists(merged) || !File.Exists(options) || !File.Exists(stamp) || new FileInfo(merged).Length != McuOpenOptions.FlashBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(options));
            string? Get(string key) => doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Get("fqbn") != fqbn || !string.Equals(Get("sketchLocation"), folder, StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(Get("customBuildProperties")))
                return null;
            // Una huella que otro proceso tiene abierta o acaba de borrar descarta la imagen, no lanza.
            if (File.ReadAllText(stamp) != (print ?? Fingerprint(folder, fqbn))) return null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }

        // La huella del contenido de los fuentes y los datos (la misma de la caché), no sus fechas: un archivo restaurado de una copia
        // (partitions.csv) lleva una fecha vieja y la imagen de antes parecería al día. La huella tiene que ser posterior a la imagen: una
        // compilación de fuera (el Arduino IDE) que la reescriba después deja una huella que ya no habla de ella.
        return File.GetLastWriteTimeUtc(stamp) >= File.GetLastWriteTimeUtc(merged) ? merged : null;
    }

    /// <summary>
    /// La huella (<see cref="Fingerprint"/>) del sketch con que se hizo la imagen unida de esa carpeta de compilación, que escribe
    /// Unicomp tras cada compilación buena y borra la que falla: la única verdad de «la imagen está al día» (<see cref="IdeBuild"/>).
    /// </summary>
    public static string ImageStampFile(string build) => Path.Combine(build, QuickFolder, "imagen.huella");

    /// <summary>
    /// El archivo que un proceso de Unicomp tiene abierto en exclusiva mientras compila en esa carpeta de compilación: la exclusión
    /// entre procesos. Fuera de la carpeta de compilación, que arduino-cli limpia entera al empezar una compilación completa (y falla si
    /// uno de sus archivos está abierto): en <c>%LOCALAPPDATA%\Unicomp\cerrojos</c>, con la huella de la ruta como nombre.
    /// </summary>
    /// <remarks>Con <c>ARDUINO_BUILD_CACHE_PATH</c> (el modo caos) va dentro de esa caché, junto a las carpetas que guarda.</remarks>
    public static string CompileLockFile(string build, Func<string, string?>? environment = null) => Path.Combine(
        CacheOverride(environment) is { } cache ? Path.Combine(cache, "cerrojos-unicomp") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Unicomp", "cerrojos"),
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(build).ToUpperInvariant())))[..32] + ".cerrojo");

    /// <summary>
    /// La caché de compilación de arduino-cli (sus carpetas <c>sketches\</c>): la de <c>ARDUINO_BUILD_CACHE_PATH</c> si está, que
    /// arduino-cli también lee (el modo caos la lleva a su carpeta), o la suya por omisión.
    /// </summary>
    public static string ArduinoCache(Func<string, string?>? environment = null) =>
        CacheOverride(environment) ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "arduino");

    private static string? CacheOverride(Func<string, string?>? environment) =>
        (environment ?? Environment.GetEnvironmentVariable)("ARDUINO_BUILD_CACHE_PATH") is { Length: > 0 } path ? Path.GetFullPath(path) : null;

    /// <summary>La carpeta de compilación que arduino-cli da a un sketch: el MD5 de su ruta, en mayúsculas.</summary>
    public static string IdeBuildFolder(string arduinoCache, string folder)
    {
#pragma warning disable CA5351 // no protege nada: es como arduino-cli nombra la carpeta
        return Path.Combine(arduinoCache, "sketches", Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(folder))));
#pragma warning restore CA5351
    }

    /// <summary>El ELF con símbolos que va con una imagen de la caché (el depurador lo lee); puede no existir.</summary>
    public static string Elf(string image) => Path.ChangeExtension(image, ".elf");

    private static string ElfSourceFile(string image) => Elf(image) + ".carpeta";

    /// <summary>
    /// La carpeta del sketch con la que se compiló el ELF: sus rutas de depuración (las `#line`) son las de entonces. La caché va por
    /// contenido, así que la misma imagen sirve a una copia del sketch en otra carpeta; el depurador le dice a gdb dónde están ahora.
    /// </summary>
    public static string? ElfSource(string image) => File.Exists(ElfSourceFile(image)) ? File.ReadAllText(ElfSourceFile(image)).Trim() : null;

    /// <summary>La imagen ya compilada de ese sketch tal como está ahora, o null.</summary>
    public string? Cached(string sketch, string fqbn)
    {
        string image = ImagePath(SketchFolder(sketch), fqbn);
        // Sin su ELF y la carpeta de la que salió (cachés de antes de F3) se vuelve a compilar una vez: el depurador los necesita.
        return File.Exists(image) && ImageFits(fqbn, image) && File.Exists(Elf(image)) && File.Exists(ElfSourceFile(image))
            && File.GetLastWriteTimeUtc(image) > PackagesChanged ? image : null;
    }

    /// <summary>
    /// Cuándo se instaló o quitó por última vez una placa o una biblioteca: lo compilado antes no vale, porque un <c>#include</c>
    /// puede resolver ahora a otra biblioteca (o a una que antes no estaba). La caché va por contenido del sketch y no lo vería.
    /// Desde el gestor deja una marca; desde fuera (el Arduino IDE, arduino-cli a mano) se ve en la fecha de las carpetas donde se
    /// instala (<see cref="InstalledFolders"/>).
    /// </summary>
    private DateTime PackagesChanged
    {
        get
        {
            var latest = File.Exists(PackagesStamp) ? File.GetLastWriteTimeUtc(PackagesStamp) : DateTime.MinValue;
            foreach (string dir in InstalledFolders(ConfigFile))
                if (Directory.GetLastWriteTimeUtc(dir) is var t && t > latest) latest = t;
            return latest;
        }
    }

    /// <summary>
    /// Las carpetas cuya fecha cambia al instalar, actualizar o quitar algo: las de bibliotecas del bloc y las integradas, y cada
    /// biblioteca dentro; en <c>packages</c>, cada fabricante y su <c>hardware</c> y <c>tools</c> con cada plataforma y herramienta
    /// (una versión nueva es una carpeta nueva dentro). shortcut: editar a mano un archivo dentro de una biblioteca sin crear ni
    /// borrar ninguno no cambia esas fechas; para eso, recompilar con la caché vacía.
    /// </summary>
    public static IEnumerable<string> InstalledFolders(string? configFile)
    {
        string? data = null, user = null, builtin = null;
        if (configFile is not null && File.Exists(configFile))
        {
            bool inDirectories = false;
            foreach (string raw in File.ReadLines(configFile))
            {
                string line = raw.TrimEnd(), t = line.TrimStart();
                if (line.Length > 0 && !char.IsWhiteSpace(line[0])) inDirectories = line.StartsWith("directories:", StringComparison.Ordinal);
                else if (inDirectories && t.Split(':', 2) is [var key, var value] && value.Trim().Trim('"', '\'') is { Length: > 0 } v)
                    switch (key) { case "data": data = v; break; case "user": user = v; break; case "libraries": builtin = v; break; }
            }
        }
        data ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arduino15");
        user ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Arduino");
        foreach (string? libraries in (string?[])[Path.Combine(user, "libraries"), builtin])
        {
            if (libraries is null || !Directory.Exists(libraries)) continue;
            yield return libraries;
            foreach (string library in Directory.EnumerateDirectories(libraries)) yield return library;
        }
        string packages = Path.Combine(data, "packages");
        if (!Directory.Exists(packages)) yield break;
        yield return packages;
        foreach (string vendor in Directory.EnumerateDirectories(packages))
        {
            yield return vendor;
            foreach (string kind in (string[])["hardware", "tools"])
            {
                string dir = Path.Combine(vendor, kind);
                if (!Directory.Exists(dir)) continue;
                yield return dir;
                foreach (string item in Directory.EnumerateDirectories(dir)) yield return item;
            }
        }
    }

    private string PackagesStamp => Path.Combine(cacheFolder, "paquetes-cambiados");

    private void MarkPackagesChanged()
    {
        Directory.CreateDirectory(cacheFolder);
        File.WriteAllText(PackagesStamp, DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Lo que carga el micro emulado: la imagen unida de 4 MiB del ESP32, el Intel HEX del AVR (sin cargador de arranque) o el UF2 del RP2040.</summary>
    public static string ImageSuffix(string fqbn) => IsAvr(fqbn) ? ".ino.hex" : IsRp2040(fqbn) ? ".ino.uf2" : IsStm32(fqbn) ? ".ino.elf" : ".ino.merged.bin";

    private string ImagePath(string folder, string fqbn, string? print = null) => Path.Combine(cacheFolder, $"{Path.GetFileName(folder)}-{print ?? Fingerprint(folder, fqbn)}{(OptimizeForDebug ? DebugSuffix : "")}.bin");

    private const string DebugSuffix = "-og";

    /// <summary>Con -Og (<c>--optimize-for-debug</c>, el «Optimizar para depurar» del Arduino IDE): otra imagen en la caché y otra carpeta de compilación, así cambiar de una a otra no recompila el núcleo.</summary>
    public bool OptimizeForDebug { get; init; }

    /// <summary>El mismo arduino-cli compilando con -Og.</summary>
    public ArduinoCli ForDebug() => new(Executable, cacheFolder) { ConfigFile = ConfigFile, Warnings = Warnings, OptimizeForDebug = true, UseDaemon = UseDaemon };

    /// <summary>
    /// Compilar por <c>arduino-cli daemon</c> vivo (<see cref="ArduinoDaemon"/>): sin arrancar arduino-cli ni recargar sus índices en
    /// cada compilación. Si el daemon no arranca o falla la llamada, la línea de órdenes de siempre.
    /// </summary>
    public bool UseDaemon { get; init; }

    /// <summary>Compila (o toma de la caché) y devuelve la imagen unida; en el log va la salida del compilador tal cual.</summary>
    public Task<FirmwareBuild> BuildAsync(string sketch, string fqbn, CancellationToken cancellationToken = default) => BuildAsync(sketch, fqbn, null, cancellationToken);

    /// <summary>Con <paramref name="progress"/>, cuenta las fases (<see cref="CompilePlans"/>): preparar, prototipos o bibliotecas, compilar, enlazar, imagen.</summary>
    public async Task<FirmwareBuild> BuildAsync(string sketch, string fqbn, IOperationReporter? progress, CancellationToken cancellationToken = default)
    {
        var clock = Stopwatch.StartNew();
        string folder = SketchFolder(sketch);
        string name = Path.GetFileName(folder);
        if (!File.Exists(Path.Combine(folder, name + ".ino")))
            return new FirmwareBuild(false, null, $"No está «{name}.ino» en «{folder}»", "", clock.Elapsed, false);
        return await InBuildFolderAsync(folder, () => BuildLockedAsync(folder, name, fqbn, clock, progress, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    private async Task<FirmwareBuild> BuildLockedAsync(string folder, string name, string fqbn, Stopwatch clock, IOperationReporter? progress, CancellationToken cancellationToken)
    {
        // La huella del contenido de antes de compilar: con ella se compila y se publica todo (la clave de la caché incluida), nunca con la
        // de después, que puede ser la de una edición guardada mientras compilaba.
        string print = Fingerprint(folder, fqbn);
        if (Cached(folder, fqbn) is { } done)
            return new FirmwareBuild(true, done, $"«{name}» sin cambios: se usa la imagen ya compilada", "", clock.Elapsed, true);
        if (!OptimizeForDebug && IdeBuild(folder, fqbn, null, print) is { } ide && File.GetLastWriteTimeUtc(ide) > PackagesChanged)
            return new FirmwareBuild(true, Keep(ide, folder, fqbn, print), $"«{name}» ya compilado en el Arduino IDE: se usa esa imagen", "", clock.Elapsed, true);

        var (report, log) = await CompileLockedAsync(folder, fqbn, false, print, progress, cancellationToken).ConfigureAwait(false);
        string? merged = report.BuildPath is { } p ? Path.Combine(p, name + ImageSuffix(fqbn)) : null;
        if (!report.Success || merged is null || !File.Exists(merged))
            return new FirmwareBuild(false, null, report.Error ?? "arduino-cli no terminó bien", log, clock.Elapsed, false, report);
        if (!ImageFits(fqbn, merged))
            return new FirmwareBuild(false, null, $"La imagen unida mide {new FileInfo(merged).Length} B y el micro emulado necesita 4 MiB (¿placa sin flash de 4 MB?)", log, clock.Elapsed, false, report);
        return new FirmwareBuild(true, Keep(merged, folder, fqbn, print), report.Size?.Describe() ?? "Compilado", log, clock.Elapsed, false, report);
    }

    /// <summary>
    /// Compila siempre (Verificar de la pestaña Código, F2.4): el informe con diagnósticos y tamaño; si la imagen unida vale para el
    /// micro emulado, queda en la caché para que Simular no vuelva a compilar.
    /// </summary>
    public Task<FirmwareBuild> VerifyAsync(string sketch, string fqbn, CancellationToken cancellationToken = default) => VerifyAsync(sketch, fqbn, null, cancellationToken);

    /// <summary>Con <paramref name="progress"/>, cuenta las fases como <see cref="BuildAsync(string, string, IOperationReporter?, CancellationToken)"/>.</summary>
    public async Task<FirmwareBuild> VerifyAsync(string sketch, string fqbn, IOperationReporter? progress, CancellationToken cancellationToken = default)
    {
        var clock = Stopwatch.StartNew();
        string folder = SketchFolder(sketch);
        string name = Path.GetFileName(folder);
        if (!File.Exists(Path.Combine(folder, name + ".ino")))
            return new FirmwareBuild(false, null, $"No está «{name}.ino» en «{folder}»", "", clock.Elapsed, false);
        return await InBuildFolderAsync(folder, async () =>
        {
            string print = Fingerprint(folder, fqbn);
            var (report, log) = await CompileLockedAsync(folder, fqbn, false, print, progress, cancellationToken).ConfigureAwait(false);
            if (!report.Success) return new FirmwareBuild(false, null, report.Error ?? "arduino-cli no terminó bien", log, clock.Elapsed, false, report);
            string? merged = report.BuildPath is { } p ? Path.Combine(p, name + ImageSuffix(fqbn)) : null;
            string? image = merged is not null && File.Exists(merged) && ImageFits(fqbn, merged) ? Keep(merged, folder, fqbn, print) : null;
            return new FirmwareBuild(true, image, report.Size?.Describe() ?? "Compilado", log, clock.Elapsed, false, report);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>arduino-cli compile --format json</c> y su informe; el log es la salida del compilador tal cual.</summary>
    public Task<(CompileReport Report, string Log)> CompileAsync(string folder, string fqbn, CancellationToken cancellationToken = default) =>
        CompileAsync(folder, fqbn, false, cancellationToken);

    /// <summary>Con <paramref name="dumpProfile"/>, el informe trae el perfil de <c>sketch.yaml</c> de lo usado (F2.5).</summary>
    public Task<(CompileReport Report, string Log)> CompileAsync(string folder, string fqbn, bool dumpProfile, CancellationToken cancellationToken = default) =>
        CompileAsync(folder, fqbn, dumpProfile, null, cancellationToken);

    /// <summary>Con <paramref name="progress"/>, cuenta las fases (<see cref="CompilePlans"/>).</summary>
    public Task<(CompileReport Report, string Log)> CompileAsync(string folder, string fqbn, bool dumpProfile, IOperationReporter? progress, CancellationToken cancellationToken = default) =>
        InBuildFolderAsync(folder, () => CompileLockedAsync(folder, fqbn, dumpProfile, null, progress, cancellationToken), cancellationToken);

    // Un solo cerrojo por carpeta de compilación para TODO lo que la toca (la rápida, arduino-cli y el daemon, el borrado de lo que
    // falla y la copia de la imagen a la caché): sin él, el borrado de una compilación que acaba mal se llevaba la imagen buena que otra
    // del mismo sketch acababa de dejar. Va por fuera de s_quick y de los sitios de compilador: nada que los tenga espera por este.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> s_folders = new(StringComparer.OrdinalIgnoreCase);

    private async Task<T> InBuildFolderAsync<T>(string folder, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        string build = BuildFolderFor(folder);
        var gate = s_folders.GetOrAdd(build, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Y entre procesos (dos Unicomp, el de la autoprueba): un archivo abierto en exclusiva mientras dura. Sin Mutex con nombre porque
            // este tiene dueño de hilo y aquí se continúa en otro; un archivo se suelta con el proceso si se cae.
            using var disk = await LockOnDiskAsync(build, cancellationToken).ConfigureAwait(false);
            return await work().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private static async Task<FileStream?> LockOnDiskAsync(string build, CancellationToken cancellationToken)
    {
        string path = CompileLockFile(build);
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Otro proceso la tiene (o la carpeta no se puede crear): se espera un rato y, pasado el máximo de una compilación, se sigue sin ella.
                if (clock.Elapsed > Timeout)
                {
                    Trace.WriteLine($"Unicomp: sin cerrojo de la carpeta de compilación ({e.Message}); se sigue sin él.");
                    return null;
                }

                await Task.Delay(200, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<(CompileReport Report, string Log)> CompileLockedAsync(string folder, string fqbn, bool dumpProfile, string? print, IOperationReporter? progress, CancellationToken cancellationToken)
    {
        progress ??= SilentReporter.Instance;
        bool built = false;
        string? reported = null;
        try
        {
            // La huella de los fuentes de antes de compilar: si cambian durante la compilación, la imagen no vale para los nuevos.
            print ??= Fingerprint(folder, fqbn);
            DropImage(folder, null, imageToo: false);
            var result = await CompileCoreAsync(folder, fqbn, dumpProfile, progress, cancellationToken).ConfigureAwait(false);
            (built, reported) = (result.Report.Success, result.Report.BuildPath);
            if (built) WriteStamp(reported ?? BuildFolderFor(folder), print);
            return result;
        }
        finally
        {
            // Lo que no acaba bien (un fallo de tamaño, una cancelación, el tiempo agotado, una excepción) puede haber dejado ya su
            // merged.bin, más nuevo que los fuentes: IdeBuild lo daría por la imagen buena de la siguiente llamada.
            if (!built) DropImage(folder, reported);
        }
    }

    private void DropImage(string folder, string? reported, bool imageToo = true)
    {
        foreach (string build in new[] { BuildFolderFor(folder), reported }.OfType<string>().Distinct())
        {
            if (imageToo) TryDelete(Path.Combine(build, Path.GetFileName(folder) + ".ino.merged.bin"));
            TryDelete(ImageStampFile(build));
        }
    }

    private static void TryDelete(string file)
    {
        // Sin la carpeta (la huella vive en una que puede no existir todavía) File.Delete lanza: no puede impedir borrar lo demás.
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine($"Unicomp: no se borró «{file}»: {e.Message}"); }
    }

    private static void WriteStamp(string build, string print)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ImageStampFile(build))!);
            // Atómica: un lector no ve media huella ni la de otra ejecución a medio escribir.
            string temp = ImageStampFile(build) + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, print);
            File.Move(temp, ImageStampFile(build), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine($"Unicomp: no se guardó la huella de la imagen: {e.Message}"); }
    }

    private async Task<(CompileReport Report, string Log)> CompileCoreAsync(string folder, string fqbn, bool dumpProfile, IOperationReporter progress, CancellationToken cancellationToken)
    {
        progress.Phase(CompilePlans.Prepare.Key);
        if (!dumpProfile && await TryQuickAsync(folder, fqbn, progress, cancellationToken).ConfigureAwait(false) is { } quick) return quick;
        // La completa: arduino-cli no cuenta lo que hace por dentro, así que sus fases se leen de lo que va dejando en la carpeta de compilación.
        progress.Phase(CompilePlans.Full[0].Key);
        using var watch = new BuildWatcher(BuildFolderFor(folder), Path.GetFileName(folder), progress);
        string? debugBuild = OptimizeForDebug ? BuildFolderFor(folder) : null;
        // Siempre con -v: de su salida sale la receta de la compilación rápida; el log se queda con lo de sin -v.
        if (UseDaemon && !dumpProfile && OperatingSystem.IsWindows() && await ArduinoDaemon.GetAsync(Executable, ConfigFile, cancellationToken).ConfigureAwait(false) is { } daemon)
        {
            try
            {
                await s_compilers.WaitAsync(cancellationToken).ConfigureAwait(false);
                CompileReport viaDaemon;
                try
                {
                    viaDaemon = await daemon.CompileAsync(folder, fqbn, Warnings, OptimizeForDebug, debugBuild, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    s_compilers.Release();
                }

                SaveRecipe(folder, fqbn, viaDaemon);
                return (viaDaemon, (QuietOutput(viaDaemon.CompilerOut) + viaDaemon.CompilerErr).Trim());
            }
            catch (Exception e) when (e is HttpRequestException or IOException or FormatException or ObjectDisposedException || (e is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                Trace.WriteLine($"Unicomp: arduino-cli daemon falló ({e.Message}); se compila por la línea de órdenes.");
            }
        }
        string[] debug = debugBuild is not null ? ["--optimize-for-debug", "--build-path", debugBuild] : [];
        string[] args = ["compile", "--fqbn", fqbn, "--format", "json", "-v", "--warnings", Warnings, .. debug, .. dumpProfile ? new[] { "--dump-profile" } : [], folder];
        var (json, errors, exit) = await InCompilerSlotAsync(() => RunAsync(args, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (exit is null) return (new CompileReport(false, null, [], null, "", "", $"arduino-cli no terminó en {Timeout.TotalMinutes:0} min"), "");
        var report = CompileReport.Parse(json);
        SaveRecipe(folder, fqbn, report);
        string log = (QuietOutput(report.CompilerOut) + report.CompilerErr + errors).Trim();
        if (!report.Success && report.Error is null) report = report with { Error = CompileReport.FirstErrorLine(errors) ?? $"arduino-cli salió con {exit}" };
        return (report, log);
    }

    /// <summary>Las placas instaladas (<c>board listall</c>), por nombre; vacía si arduino-cli falla.</summary>
    public async Task<IReadOnlyList<BoardInfo>> ListBoardsAsync(CancellationToken cancellationToken = default)
    {
        var (json, _, exit) = await RunAsync(["board", "listall", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ParseBoards(json) : [];
    }

    public static IReadOnlyList<BoardInfo> ParseBoards(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("boards", out var boards) || boards.ValueKind != JsonValueKind.Array) return [];
            return [.. boards.EnumerateArray()
                .Select(b => (Name: b.TryGetProperty("name", out var n) ? n.GetString() : null, Fqbn: b.TryGetProperty("fqbn", out var q) ? q.GetString() : null))
                .Where(b => !string.IsNullOrEmpty(b.Name) && !string.IsNullOrEmpty(b.Fqbn))
                .Select(b => new BoardInfo(b.Name!, b.Fqbn!)).DistinctBy(b => b.Fqbn).OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Lanza arduino-cli sin ventana y espera; <c>Exit</c> null si pasó <see cref="Timeout"/> (lo mata con sus hijos).</summary>
    private Task<(string Stdout, string Stderr, int? Exit)> RunAsync(string[] arguments, CancellationToken cancellationToken) =>
        RunProcessAsync(Executable, ConfigFile is null ? arguments : ["--config-file", ConfigFile, .. arguments], null, cancellationToken);

    /// <summary>
    /// Donde van las órdenes de arduino-cli (compilar, placas, bibliotecas, subir): mueren con Unicomp. Sin él, una compilación en
    /// marcha al cerrar seguía sola, huérfana (modo caos, semilla 103).
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static McuJobObject Job { get; } = new();

    /// <summary>Lanza un programa sin ventana y espera; <c>Exit</c> null si pasó <see cref="Timeout"/> (lo mata con sus hijos).</summary>
    internal static async Task<(string Stdout, string Stderr, int? Exit)> RunProcessAsync(string file, IEnumerable<string> arguments, string? workingDirectory, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(file)
        {
            WorkingDirectory = workingDirectory ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string a in arguments) start.ArgumentList.Add(a);
        using var temp = ProcessTemp.Give(start, "cli");
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"No se pudo lanzar {Path.GetFileName(file)}.");
        temp.Process = process;
        if (OperatingSystem.IsWindows()) Job.TryAssign(process);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (cancellationToken.IsCancellationRequested) throw;
            return ("", "", null);
        }

        return (await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false), process.ExitCode);
    }

    private static readonly object s_keep = new();

    /// <summary>
    /// Guarda la imagen en la caché por la huella del sketch; las viejas del mismo sketch se borran. Se prepara entera (imagen, ELF y
    /// carpeta) en una carpeta temporal única de la caché y se publica de una vez: el ELF y la carpeta primero y la imagen la última,
    /// que es lo que <see cref="Cached"/> mira para darla por hecha. Dos copias del mismo sketch (otra carpeta de compilación, mismo
    /// contenido) publican por turnos y no comparten ningún temporal.
    /// </summary>
    private string Keep(string merged, string folder, string fqbn, string print)
    {
        Directory.CreateDirectory(cacheFolder);
        string image = ImagePath(folder, fqbn, print);
        string stage = Path.Combine(cacheFolder, ".tmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            File.Copy(merged, Path.Combine(stage, "imagen"));
            // El ELF de la misma compilación, con sus símbolos: lo que lee el depurador (F3).
            string elf = Path.Combine(Path.GetDirectoryName(merged)!, Path.GetFileName(folder) + ".ino.elf");
            bool hasElf = File.Exists(elf);
            if (hasElf) File.Copy(elf, Path.Combine(stage, "elf"));
            File.WriteAllText(Path.Combine(stage, "carpeta"), Path.GetFullPath(folder));
            lock (s_keep)
            {
                if (hasElf) File.Move(Path.Combine(stage, "elf"), Elf(image), overwrite: true);
                else File.Delete(Elf(image));
                File.Move(Path.Combine(stage, "carpeta"), ElfSourceFile(image), overwrite: true);
                File.Move(Path.Combine(stage, "imagen"), image, overwrite: true);
            }
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // Las viejas de la misma variante (con -Og o sin él): la otra se queda para no recompilar al cambiar.
        foreach (string old in Directory.EnumerateFiles(cacheFolder, Path.GetFileName(folder) + "-*.bin").Where(f => !string.Equals(f, image, StringComparison.OrdinalIgnoreCase)
                     && Path.GetFileNameWithoutExtension(f).EndsWith(DebugSuffix, StringComparison.Ordinal) == OptimizeForDebug))
            try { File.Delete(old); File.Delete(Elf(old)); File.Delete(ElfSourceFile(old)); } catch (IOException) { }
        return image;
    }
    /// <summary>
    /// La clave del softAP que levanta el sketch (<c>WiFi.softAP("red", "clave")</c>, o con una constante o un <c>#define</c> del
    /// mismo sketch), para que el PC entre en su red WPA2 (parche 0003 del módulo). Null si no la hay o no se puede saber.
    /// shortcut: lee el texto, no compila; una clave que se arma en tiempo de ejecución no se encuentra, y entonces el 3333 de un AP con
    /// clave no responde, hasta que el montaje la fije (§2.5).
    /// </summary>
    public static string? SoftApPassword(string sketchFolder)
    {
        if (!Directory.Exists(sketchFolder)) return null;
        string text = string.Join('\n', Directory.EnumerateFiles(sketchFolder)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ino" or ".h" or ".hpp" or ".cpp")
            .Order(StringComparer.Ordinal).Select(File.ReadAllText));
        text = LineComment().Replace(text, "");
        if (SoftApCall().Match(text) is not { Success: true } call) return null;
        string argument = call.Groups["pass"].Value.Trim();
        string? value = Literal().Match(argument) is { Success: true } lit ? lit.Groups[1].Value
            : Identifier().IsMatch(argument) && Regex.Match(text, $@"(?:#define\s+{argument}\s+|\b{argument}\s*(?:\[\s*\])?\s*=\s*)""([^""\\]*)""", RegexOptions.None, TimeSpan.FromSeconds(1)) is { Success: true } def
                ? def.Groups[1].Value : null;
        return value is { Length: >= 8 and <= 63 } && value.All(c => c is >= ' ' and <= '~') ? value : null;
    }

    /// <summary>
    /// La red a la que se une el sketch en modo estación (<c>WiFi.begin("red", …)</c>, con una constante o un <c>#define</c> del mismo
    /// sketch): el emulador la ofrece como la red del montaje. Null si no hay o no se puede saber (<c>shortcut</c>: lee el texto).
    /// </summary>
    public static string? StationSsid(string sketchFolder)
    {
        if (!Directory.Exists(sketchFolder)) return null;
        string text = string.Join('\n', Directory.EnumerateFiles(sketchFolder)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".ino" or ".h" or ".hpp" or ".cpp")
            .Order(StringComparer.Ordinal).Select(File.ReadAllText));
        text = BlockComment().Replace(LineComment().Replace(text, ""), "");
        if (StationBeginCall().Match(text) is not { Success: true } call) return null;
        string argument = call.Groups["ssid"].Value.Trim();
        string? value = Literal().Match(argument) is { Success: true } lit ? lit.Groups[1].Value
            : Identifier().IsMatch(argument) && Regex.Match(text, $@"(?:#define\s+{argument}\s+|\b{argument}\s*(?:\[\s*\])?\s*=\s*)""([^""\\]*)""", RegexOptions.None, TimeSpan.FromSeconds(1)) is { Success: true } def
                ? def.Groups[1].Value : null;
        return value is { Length: >= 1 and <= 32 } && value.All(c => c is >= ' ' and <= '~') ? value : null;
    }

    [GeneratedRegex(@"WiFi\s*\.\s*begin\s*\(\s*(?<ssid>[^,()]+)")]
    private static partial Regex StationBeginCall();

    [GeneratedRegex(@"//[^\n]*")]
    private static partial Regex LineComment();

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();

    [GeneratedRegex(@"WiFi\s*\.\s*softAP\s*\(\s*[^,()]+,\s*(?<pass>[^,()]+)\s*[,)]")]
    private static partial Regex SoftApCall();

    [GeneratedRegex(@"^""([^""\\]*)""$")]
    private static partial Regex Literal();

    [GeneratedRegex(@"^[A-Za-z_]\w*$")]
    private static partial Regex Identifier();
}
