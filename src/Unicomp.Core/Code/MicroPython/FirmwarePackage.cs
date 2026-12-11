// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Security.Cryptography;
using Unicomp.Core.Progress;

namespace Unicomp.Core.Code.MicroPython;

/// <summary>
/// Un paquete de firmware de MicroPython para una placa (diseno-micros-fisica.md §3.4, ronda F7): el <c>.bin</c> oficial de
/// micropython.org (licencia MIT), que se graba en 0x1000 de la flash. El SHA-256 es el que calculó Unicomp al bajarlo (micropython.org
/// no publica ninguno): se comprueba al instalar y cuando cambian el tamaño o la fecha del archivo.
/// </summary>
public sealed record FirmwarePackage(string Id, string Board, string Version, Uri Url, string FileName, string Sha256, long Size, string License, int FlashOffset, int FlashMiB)
{
    public string Title => $"MicroPython {Version} para {Board}";

    public string LicenseText => $"{License}, de micropython.org";
}

/// <summary>Los paquetes que conoce Unicomp (uno por familia de placa; se amplían al añadir placas).</summary>
public static class FirmwareCatalog
{
    /// <summary>
    /// MicroPython 1.29.0 para <c>ESP32_GENERIC</c> (20-nov-2026): la última versión estable de la página de descargas. El SHA-256 es el
    /// que calculó Unicomp (15-nov y 20-nov, dos descargas con el mismo resultado); la página no publica ningún checksum.
    /// </summary>
    public static readonly FirmwarePackage Esp32Generic = new(
        "micropython-esp32-generic", "ESP32_GENERIC", "1.29.0", new Uri("https://micropython.org/resources/firmware/ESP32_GENERIC-20260824-v1.29.0.bin"),
        "ESP32_GENERIC-20260824-v1.29.0.bin", "e67ad6015a0a504c1fec9aa9bbf589d0432ed28e62546f4f8dd8a147f8bd95f6", 1_790_544, "MIT", 0x1000, 4);

    /// <summary>
    /// MicroPython 1.29.0 para <c>RPI_PICO</c> (la Raspberry Pi Pico, F10): el UF2 oficial de la misma versión. El SHA-256 es el que calculó
    /// Unicomp al bajarlo (22-nov-2026). La flash de la placa es de 2 MiB; el UF2 se desempaqueta en ella al cargarlo.
    /// </summary>
    public static readonly FirmwarePackage RpiPico = new(
        "micropython-rpi-pico", "RPI_PICO", "1.29.0", new Uri("https://micropython.org/resources/firmware/RPI_PICO-20260824-v1.29.0.uf2"),
        "RPI_PICO-20260824-v1.29.0.uf2", "e1160e602e277d85920adb5fe741435edccba9ba6ecadc85fdab75252eeff4e9", 680_960, "MIT", 0, 2);

    /// <summary>
    /// MicroPython 1.29.0 para <c>RPI_PICO_W</c> (la Pico W, con su CYW43439: <c>network</c> y el LED de la placa por la radio): el UF2 oficial
    /// de la misma versión, bajado con permiso de Daniel (23-nov-2026); el SHA-256 lo calculó Unicomp sobre ese archivo.
    /// </summary>
    public static readonly FirmwarePackage RpiPicoW = new(
        "micropython-rpi-pico-w", "RPI_PICO_W", "1.29.0", new Uri("https://micropython.org/resources/firmware/RPI_PICO_W-20260824-v1.29.0.uf2"),
        "RPI_PICO_W-20260824-v1.29.0.uf2", "f918c0a082c6daf53e27998b7f990ba5f065db2e298b21a34024532a20786794", 1_811_456, "MIT", 0, 2);

    public static IReadOnlyList<FirmwarePackage> All { get; } = [Esp32Generic, RpiPico, RpiPicoW];

    public static FirmwarePackage? Find(string id) => All.FirstOrDefault(p => p.Id == id);
}

/// <summary>
/// Dónde están instalados los paquetes de firmware: <c>%LOCALAPPDATA%\Unicomp\firmware\micropython</c> (o la carpeta que se dé) y,
/// solo para leer, el <c>.entorno\micropython</c> del árbol de desarrollo. Instalar baja el <c>.bin</c> con barra de progreso, lo
/// comprueba contra el SHA-256 y lo deja en su sitio; un archivo con otro SHA no cuenta como instalado.
/// </summary>
public sealed class FirmwareStore(string folder, string? extraFolder = null, Func<HttpClient>? http = null)
{
    private readonly Dictionary<string, (long Size, DateTime Modified, string Hash)> _fingerprints = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Threading.Lock FlashGate = new();

    public string Folder { get; } = folder;

    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Unicomp", "firmware", "micropython");

    /// <summary>La carpeta de <c>.entorno\micropython</c> de <c>UNICOMP_ENTORNO</c> o del árbol de desarrollo, si existe.</summary>
    public static string? DevelopmentFolder(string? entorno = null, string? startFolder = null)
    {
        entorno ??= Environment.GetEnvironmentVariable("UNICOMP_ENTORNO");
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(entorno)) roots.Add(entorno.Trim());
        for (var dir = new DirectoryInfo(startFolder ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent) roots.Add(Path.Combine(dir.FullName, ".entorno"));
        return roots.Select(r => Path.Combine(r, "micropython")).FirstOrDefault(Directory.Exists);
    }

    /// <summary>El <c>.bin</c> instalado (con el SHA-256 bueno), o null.</summary>
    public string? Find(FirmwarePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        foreach (string? dir in new[] { Folder, extraFolder })
        {
            if (dir is null) continue;
            string path = Path.Combine(dir, package.FileName);
            var info = new FileInfo(path);
            lock (_fingerprints)
            {
                if (!info.Exists) { _fingerprints.Remove(path); continue; }
                if (info.Length != package.Size) { _fingerprints.Remove(path); continue; }
                if (!_fingerprints.TryGetValue(path, out var cached) || cached.Size != info.Length || cached.Modified != info.LastWriteTimeUtc)
                {
                    using var stream = File.OpenRead(path);
                    cached = (info.Length, info.LastWriteTimeUtc, Convert.ToHexString(SHA256.HashData(stream)));
                    _fingerprints[path] = cached;
                }
                if (string.Equals(cached.Hash, package.Sha256, StringComparison.OrdinalIgnoreCase)) return path;
            }
        }

        return null;
    }

    public bool IsInstalled(FirmwarePackage package) => Find(package) is not null;

    public static bool Matches(string path, FirmwarePackage package)
    {
        using var stream = File.OpenRead(path);
        return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), package.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Las fases de la barra de progreso de instalar.</summary>
    public static readonly IReadOnlyList<ProgressPhase> InstallPlan =
    [
        new("download", "descargando de micropython.org", 6),
        new("verify", "comprobando el SHA-256", 0.3),
        new("save", "guardando", 0.2),
    ];

    /// <summary>Baja el paquete (a un archivo temporal), comprueba el SHA-256 y lo deja en <see cref="Folder"/>; devuelve su ruta.</summary>
    public async Task<string> InstallAsync(FirmwarePackage package, IOperationReporter? reporter = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        reporter ??= SilentReporter.Instance;
        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, package.FileName), part = path + ".part";
        reporter.Phase("download");
        var client = http?.Invoke() ?? new HttpClient();
        try
        {
            using var response = await client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            long total = response.Content.Headers.ContentLength ?? package.Size;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (var target = File.Create(part))
            {
                var buffer = new byte[64 * 1024];
                long done = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                    done += n;
                    reporter.Advance(Math.Min(1, (double)done / Math.Max(1, total)));
                    reporter.Detail($"{done / 1024:N0} de {total / 1024:N0} KB");
                }
            }

            reporter.Phase("verify");
            if (!Matches(part, package))
                throw new InvalidDataException($"El archivo bajado de {package.Url.Host} no tiene el SHA-256 esperado ({package.Sha256[..12]}…): no se instala.");
            reporter.Phase("save");
            File.Move(part, path, overwrite: true);
            return path;
        }
        finally
        {
            if (http is null) client.Dispose();
            try { File.Delete(part); } catch (IOException) { }
        }
    }

    /// <summary>Quita el paquete instalado en <see cref="Folder"/> (no toca <c>.entorno</c>).</summary>
    public void Remove(FirmwarePackage package)
    {
        string path = Path.Combine(Folder, package.FileName);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>
    /// La flash de 4 MiB que se le da al micro emulado: 0xFF con el firmware en su desplazamiento (el gestor de arranque, la tabla de
    /// particiones y la aplicación vienen juntos en el <c>.bin</c> de micropython.org). El sistema de archivos lo crea MicroPython al
    /// arrancar la primera vez.
    /// </summary>
    public string BuildFlashImage(FirmwarePackage package, string destinationFolder)
    {
        lock (FlashGate)
        {
            string source = Find(package) ?? throw new FileNotFoundException($"{package.Title} no está instalado.");
            Directory.CreateDirectory(destinationFolder);
            string target = Path.Combine(destinationFolder, $"{package.Id}-{package.Version}-{package.FlashMiB}mb.bin");
            if (File.Exists(target) && new FileInfo(target).Length == package.FlashMiB * 1024L * 1024 && File.GetLastWriteTimeUtc(target) >= File.GetLastWriteTimeUtc(source)) return target;
            byte[] firmware = File.ReadAllBytes(source);
            byte[] flash;
            // Un UF2 (la Pico) lleva sus direcciones: se desempaqueta en la flash; un .bin va tal cual en su desplazamiento.
            if (Rp2040.Rp2040Image.IsUf2(firmware)) flash = Rp2040.Rp2040Image.FlashOf(firmware, package.FlashMiB * 1024 * 1024);
            else
            {
                flash = new byte[package.FlashMiB * 1024 * 1024];
                Array.Fill(flash, (byte)0xFF);
                if (package.FlashOffset + firmware.Length > flash.Length) throw new InvalidDataException("El firmware no cabe en la flash.");
                firmware.CopyTo(flash, package.FlashOffset);
            }
            string part = target + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                File.WriteAllBytes(part, flash);
                if (File.Exists(target)) File.Replace(part, target, null);
                else File.Move(part, target);
            }
            finally
            {
                File.Delete(part);
            }
            return target;
        }
    }
}
