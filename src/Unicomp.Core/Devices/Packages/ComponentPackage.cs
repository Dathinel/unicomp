// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices.Wasm;

namespace Unicomp.Core.Devices.Packages;

/// <summary>Un elemento de <c>paquete.json</c>: <c>device</c> (un <c>*.device.json</c>), <c>part</c> (una ficha del catálogo) o <c>model</c> (un GLB).</summary>
public sealed record PackageItem(string Id, string Kind, string Name, string? File = null)
{
    public string? Description { get; init; }
    public string? License { get; init; }
    public string? Preview { get; init; }
}

/// <summary>
/// <c>paquete.json</c> con el formato 1 de Rodaje (<c>externo/rodaje/docs/formato-paquete.md</c>): los mismos campos y reglas,
/// con <c>"kind": "component"</c> (diseno-micros-fisica.md §4.3) y <c>unicomp</c> en <c>apps</c>.
/// </summary>
public sealed record PackageManifest(int FormatVersion, string Id, string Version, string Name, string Author, string License, IReadOnlyList<string> Apps)
{
    public string Kind { get; init; } = "content";
    public string? Description { get; init; }
    public string? Repository { get; init; }
    public IReadOnlyList<PackageItem>? Items { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(PackageManifest))]
internal sealed partial class PackageJsonContext : JsonSerializerContext;

/// <summary>Un dispositivo que trae el paquete: su descriptor y, si es de nivel 3, los bytes de su módulo.</summary>
public sealed record PackageDevice(PackageItem Item, DeviceDescriptor Descriptor, byte[]? Wasm);

/// <summary>
/// Un paquete <c>component</c> leído de su carpeta (§4.3): dispositivos de nivel 2 y 3, fichas del catálogo y modelos.
/// Un paquete de contenido nunca trae código; el <c>.wasm</c> es la única excepción, y la cubren el aislamiento de
/// <see cref="WasmDevice"/> y la firma del índice (Rodaje). Lo instalado desde una carpeta local no está firmado: se avisa.
/// </summary>
public sealed partial record ComponentPackage(PackageManifest Manifest, string Directory, IReadOnlyList<PackageDevice> Devices, IReadOnlyList<ComponentDefinition> Parts)
{
    public const int CurrentFormat = 1;
    public const string App = "unicomp";
    public const string Kind = "component";
    /// <summary>Tope de un descriptor o de una ficha (como el de 1 MB de los JSON de Rodaje) y de un módulo Wasm.</summary>
    public const long MaxJsonBytes = 1 << 20, MaxWasmBytes = 8 << 20;

    private static readonly string[] Reserved = ["con", "prn", "aux", "nul", "com1", "com2", "com3", "com4", "com5", "com6", "com7", "com8", "com9",
        "lpt1", "lpt2", "lpt3", "lpt4", "lpt5", "lpt6", "lpt7", "lpt8", "lpt9", "propios"];

    /// <summary>Lo que no impidió cargarlo pero hay que decir (elementos de un tipo desconocido, sin firma).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public string Id => Manifest.Id;

    /// <summary>Lee y valida un paquete desde su carpeta (la que tiene <c>paquete.json</c>).</summary>
    public static ComponentPackage Load(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        string root = Path.GetFullPath(directory);
        string manifestPath = Path.Combine(root, "paquete.json");
        if (!System.IO.File.Exists(manifestPath)) throw new InvalidDataException($"{root} no tiene paquete.json.");
        var manifest = ReadManifest(ReadJson(manifestPath));
        string who = $"El paquete «{manifest.Id}»";
        var notes = new List<string> { $"{who} no está firmado (instalado desde una carpeta local): su código Wasm corre aislado y con combustible, pero revisa de dónde viene." };
        var devices = new List<PackageDevice>();
        var parts = new List<ComponentDefinition>();
        foreach (var item in manifest.Items ?? [])
        {
            switch (item.Kind)
            {
                case "device":
                    var descriptor = Wrap(who, item, () => DeviceDescriptors.Parse(ReadJson(Inside(root, item))));
                    byte[]? wasm = null;
                    if (descriptor.Mode == "wasm")
                    {
                        string wasmPath = Path.Combine(Path.GetDirectoryName(Inside(root, item))!, descriptor.Wasm!);
                        wasm = Wrap(who, item, () => ReadBytes(Inside(root, Path.GetRelativePath(root, wasmPath)), MaxWasmBytes));
                    }
                    devices.Add(new PackageDevice(item, descriptor, wasm));
                    break;
                case "part":
                    var part = Wrap(who, item, () => JsonSerializer.Deserialize(ReadJson(Inside(root, item)), CatalogJsonContext.Default.ComponentDefinition)
                        ?? throw new InvalidDataException("ficha vacía"));
                    if (part.File is { } glb) part = part with { File = Inside(root, glb) };
                    parts.Add(part);
                    break;
                case "model":
                    Inside(root, item);
                    break;
                default:
                    notes.Add($"{who}: el elemento «{item.Id}» es de un tipo que esta Unicomp no conoce ({item.Kind}) y se omite.");
                    break;
            }
        }
        return new ComponentPackage(manifest, root, devices, parts) { Notes = notes };
    }

    /// <summary>Valida <c>paquete.json</c> con las reglas del formato de Rodaje y las de un paquete de componentes.</summary>
    public static PackageManifest ReadManifest(string json)
    {
        PackageManifest? m;
        try { m = JsonSerializer.Deserialize(json, PackageJsonContext.Default.PackageManifest); }
        catch (JsonException e) { throw new InvalidDataException($"paquete.json no es JSON válido: {e.Message}", e); }
        if (m is null) throw new InvalidDataException("paquete.json vacío.");
        if (m.FormatVersion > CurrentFormat) throw new InvalidDataException($"El paquete «{m.Id}» es de una Unicomp más nueva (formato {m.FormatVersion}): actualiza el programa.");
        if (m.FormatVersion < 1) throw new InvalidDataException("paquete.json no dice su formato.");
        if (m.Id is null || !IdPattern().IsMatch(m.Id) || m.Id.Length > 64 || Reserved.Contains(m.Id.Split('.')[0]))
            throw new InvalidDataException($"«{m.Id}» no vale como id de paquete (minúsculas, dígitos y guiones o puntos sueltos, hasta 64, sin nombres reservados).");
        string who = $"El paquete «{m.Id}»";
        if (m.Version is null || !SemVer().IsMatch(m.Version)) throw new InvalidDataException($"{who}: «{m.Version}» no es una versión semántica (1.2.0).");
        if (m.Kind != Kind) throw new InvalidDataException($"{who} es de tipo «{m.Kind}»: Unicomp solo instala paquetes «component».");
        if (m.Apps is null || !m.Apps.Contains(App)) throw new InvalidDataException($"{who} no es para Unicomp (apps no nombra «unicomp»).");
        Text(who, "name", m.Name, 80);
        Text(who, "author", m.Author, 80);
        Text(who, "license", m.License, 64);
        if (m.Description is { } d) Text(who, "description", d, 500, lines: true);
        if (m.Repository is { } r && (!Uri.TryCreate(r, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length > 0 || !IsAscii(uri.Host) || uri.Host.Contains("xn--", StringComparison.Ordinal)))
            throw new InvalidDataException($"{who}: el repositorio tiene que ser https, sin usuario y con el dominio en ASCII.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in m.Items ?? [])
        {
            if (item.Id is null || !IdPattern().IsMatch(item.Id) || !ids.Add(item.Id)) throw new InvalidDataException($"{who}: el elemento «{item.Id}» no tiene un id válido o está repetido.");
            Text(who, $"{item.Id}.name", item.Name, 80);
            if (item.Kind is "device" or "part" or "model" && string.IsNullOrEmpty(item.File)) throw new InvalidDataException($"{who}: el elemento «{item.Id}» no dice su archivo.");
        }
        return m;
    }

    /// <summary>La ruta del archivo dentro del paquete; fuera de él (<c>..</c>, absoluta, con controles) es un error.</summary>
    private static string Inside(string root, PackageItem item) => Inside(root, item.File!);

    private static string Inside(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Any(c => char.IsControl(c) || IsBidi(c)))
            throw new InvalidDataException($"«{relative}» no es una ruta dentro del paquete.");
        string full = Path.GetFullPath(Path.Combine(root, relative));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"«{relative}» sale de la carpeta del paquete.");
        if (!System.IO.File.Exists(full)) throw new InvalidDataException($"Falta {relative} en el paquete.");
        return full;
    }

    private static T Wrap<T>(string who, PackageItem item, Func<T> read)
    {
        try { return read(); }
        catch (Exception e) when (e is InvalidDataException or JsonException or IOException)
        {
            throw new InvalidDataException($"{who}, elemento «{item.Id}»: {e.Message}", e);
        }
    }

    /// <summary>UTF-8 estricto (con BOM tolerado), como los lectores de Rodaje; hasta 1 MB.</summary>
    private static string ReadJson(string path)
    {
        byte[] bytes = ReadBytes(path, MaxJsonBytes);
        try { return new UTF8Encoding(false, true).GetString(bytes.AsSpan(bytes.AsSpan().StartsWith("﻿"u8) ? 3 : 0)); }
        catch (DecoderFallbackException e) { throw new InvalidDataException($"{Path.GetFileName(path)} no es UTF-8 válido.", e); }
    }

    private static byte[] ReadBytes(string path, long max)
    {
        var info = new FileInfo(path);
        if (info.Length > max) throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{info.Name} pesa más de {max >> 20} MB."));
        return System.IO.File.ReadAllBytes(path);
    }

    private static void Text(string who, string field, string? value, int max, bool lines = false)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException($"{who}: falta {field}.");
        if (value.Length > max) throw new InvalidDataException($"{who}: {field} pasa de {max} caracteres.");
        if (value.Any(c => IsBidi(c) || (char.IsControl(c) && !(lines && c == '\n'))))
            throw new InvalidDataException($"{who}: {field} lleva caracteres de control o marcas de dirección.");
    }

    private static bool IsBidi(char c) => c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or '‎' or '‏' or '؜';

    private static bool IsAscii(string s) => s.All(char.IsAscii);

    [GeneratedRegex("^[a-z0-9]+(?:[-.][a-z0-9]+)*$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$")]
    private static partial Regex SemVer();

    /// <summary>Las fábricas de sus dispositivos (origen = id del paquete), para <see cref="DeviceRegistry.Register"/>.</summary>
    public IEnumerable<DeviceFactory> Factories() => Devices.SelectMany(d => d.Wasm is { } bytes
        ? DeviceRegistry.DescriptorFactories(d.Descriptor, Id, (_, binding) => new WasmDevice(d.Descriptor, binding, bytes))
        : DeviceRegistry.DescriptorFactories(d.Descriptor, Id, (_, binding) => new DescriptorDevice(d.Descriptor, binding)));
}

/// <summary>
/// Los paquetes <c>component</c> instalados en una carpeta (<c>&lt;datos&gt;\complementos\paquetes\&lt;id&gt;\</c>): cada uno se
/// lee aparte, uno roto no impide los demás, y si un id aparece dos veces gana la versión mayor (como en Rodaje).
/// La instalación desde un <c>.paquete</c> (zip, índice y firma) es de Rodaje (P0); aquí, la carga local.
/// </summary>
public static class ComponentPackages
{
    public sealed record LoadResult(IReadOnlyList<ComponentPackage> Packages, IReadOnlyList<string> Errors, IReadOnlyList<string> Notes);

    public static LoadResult LoadFolder(string folder, bool skipContentPackages = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        var packages = new List<ComponentPackage>();
        var errors = new List<string>();
        if (!Directory.Exists(folder)) return new LoadResult([], [], []);
        foreach (string dir in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
        {
            if (!File.Exists(Path.Combine(dir, "paquete.json"))) continue;
            try
            {
                if (skipContentPackages)
                {
                    using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "paquete.json")));
                    if (manifest.RootElement.ValueKind == JsonValueKind.Object && manifest.RootElement.TryGetProperty("kind", out var kind)
                        && kind.ValueKind == JsonValueKind.String && kind.GetString() == "content") continue;
                }
                packages.Add(ComponentPackage.Load(dir));
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or JsonException)
            {
                errors.Add($"{Path.GetFileName(dir)}: {e.Message}");
            }
        }
        var chosen = packages.GroupBy(p => p.Id).Select(g => g.OrderByDescending(p => Version.Parse(p.Manifest.Version.Split('-', '+')[0])).First()).ToList();
        return new LoadResult(chosen, errors, [.. chosen.SelectMany(p => p.Notes)]);
    }

    /// <summary>
    /// Registra los dispositivos de los paquetes y devuelve el catálogo con sus fichas. Lo que choca con la app (un id de pieza
    /// o de modelo que ya existe) no se carga y queda en <paramref name="errors"/>.
    /// </summary>
    public static ComponentCatalog Install(ComponentCatalog catalog, IEnumerable<ComponentPackage> packages, ICollection<string> errors)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(packages);
        ArgumentNullException.ThrowIfNull(errors);
        var parts = catalog.Components.ToList();
        foreach (var p in packages)
        {
            DeviceRegistry.Unregister(p.Id);
            var mine = p.Parts.Where(part =>
            {
                if (parts.All(x => x.Id != part.Id)) return true;
                errors.Add($"El paquete «{p.Id}» trae la pieza {part.Id}, que ya está en el catálogo: no se carga.");
                return false;
            }).ToList();
            var known = parts.Concat(mine).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            var factories = p.Factories().ToList();
            foreach (var f in factories.Where(f => !known.Contains(f.DefinitionId)))
                errors.Add($"El paquete «{p.Id}»: el modelo «{f.Id}» va en la pieza {f.DefinitionId}, que no está en el catálogo.");
            try
            {
                DeviceRegistry.Register(factories.Where(f => known.Contains(f.DefinitionId)));
                parts.AddRange(mine);
            }
            catch (InvalidDataException e)
            {
                DeviceRegistry.Unregister(p.Id);
                errors.Add($"El paquete «{p.Id}»: {e.Message}");
            }
        }
        return catalog with { Components = parts };
    }
}
