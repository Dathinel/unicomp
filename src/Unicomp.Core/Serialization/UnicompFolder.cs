// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Unicomp.Core.Serialization;

/// <summary>
/// Proyecto en carpeta <c>.unicompdir</c> (ronda E0, diseno-equipo-animacion-plataformas.md §8.1): el mismo contenido que el
/// zip <c>.unicomp</c>, con montaje.json repartido en un JSON canónico por sección (dos espacios, LF, orden fijo de claves)
/// y una pieza del CAD por archivo, para que Git, OneDrive y el comparador vean lo justo. La miniatura y la caché del CAD
/// van a <c>.unicomp-cache/</c>, que Git ignora. Zip → carpeta → zip da el mismo zip byte a byte.
/// </summary>
public static partial class UnicompFolder
{
    public const string Extension = ".unicompdir";
    public const string IndexFile = "unicomp.json";
    public const string CacheFolder = ".unicomp-cache/";
    // El cerrojo de guardar la carpeta (<c>.unicomp-guardar.lock</c>), entre instancias que escriben. Leer no lo toma.
    private const string SaveGate = ".unicomp-guardar";
    // La huella (SHA-256) de cada archivo del proyecto, en unicomp.json, que se escribe el último: quien lee comprueba cada una y, si
    // alguna no cuadra, es que lo está escribiendo otro (o llegó a medias por OneDrive): vuelve a leer. Sin marcas, sin tiempos y
    // sin crear nada al leer.
    private const string HashesKey = "huellas";
    // Inventario de propiedad, no señal para lectores ni plazo: sobrevive a un intento fallido, incluso al reiniciar.
    private const string PendingFiles = ".unicomp-pendientes.json";
    // Lo que dejó la sexta pasada (marca y sello), que ya no se usa: guardar lo borra.
    private static readonly string[] Leftovers = [".unicomp-guardando", ".unicomp-sello"];
    private const int ReadAttempts = 40;
    private static readonly TimeSpan ReadPause = TimeSpan.FromMilliseconds(100);
    private const string CadFolder = "cad/";
    private const string CadCache = "cad/cache/";
    private const string PartDefinitions = "partDefinitions";

    /// <summary>Las secciones de montaje.json que van en su archivo; lo demás (versión, alumno, notas…) queda en unicomp.json.</summary>
    private static readonly (string Key, string File)[] Sections =
    [
        ("circuit", "circuito.json"), ("layout3D", "montaje3d.json"), ("schematic", "esquema.json"),
        ("measurements", "medidas.json"), ("mechanics", "mecanica.json"), ("animation", "animacion.json"),
    ];

    // El historial de E2 son .unicomp enteros: no van al repositorio (con Git, las versiones serán commits, E3).
    // El candado y sus cerrojos son de cada equipo; los comentarios (equipo/comentarios.json) sí viajan: son del grupo (§8.5).
    private const string GitIgnore = ".unicomp-cache/\n.unicomp-historial/\nequipo/abierto-por.json\nequipo/*.lock\n.unicomp-guardar.lock\n*.unicomp-tmp\n.unicomp-pendientes.json\n.unicomp-union/\n";
    // E3 añadirá aquí merge=unicomp y diff=unicomp.
    private const string GitAttributes = "*.json text eol=lf\n*.ino text eol=lf\n*.py text eol=lf\n*.h text eol=lf\n*.cpp text eol=lf\n*.stl binary\n*.png binary\n*.brep binary\n*.hdr binary\n";

    private static readonly JsonWriterOptions Canonical = new() { Indented = true, NewLine = "\n" };

    /// <summary>Guarda el montaje en la carpeta (como <see cref="UnicompFile.Save"/> en un zip).</summary>
    public static void Save(string folder, Assembly assembly, byte[]? thumbnailPng, IReadOnlyDictionary<string, byte[]>? extra = null) =>
        Write(folder, UnicompFile.PrepareEntries(assembly, thumbnailPng, extra)());

    /// <summary>Lee la carpeta como el zip que sería: sirve a todo lo que lee un <c>.unicomp</c> (Load, la caché, la miniatura).</summary>
    public static MemoryStream OpenAsZip(string folder, bool acceptDisk = false)
    {
        var memory = new MemoryStream();
        UnicompFile.WriteZip(memory, Read(folder, acceptDisk));
        memory.Position = 0;
        return memory;
    }

    public static Assembly Load(string folder)
    {
        using var zip = OpenAsZip(folder);
        return UnicompFile.Load(zip);
    }

    /// <summary>Convierte un <c>.unicomp</c> en carpeta.</summary>
    public static void FromZip(Stream zip, string folder, Action<string>? validateWrite = null) => Write(folder, UnicompFile.ReadAll(zip), validateWrite);

    /// <summary>Convierte la carpeta en un <c>.unicomp</c>.</summary>
    public static void ToZip(string folder, Stream zip) => UnicompFile.WriteZip(zip, Read(folder));

    /// <summary>La ruta es una carpeta de proyecto (termina en .unicompdir o trae unicomp.json); acepta también la ruta de su unicomp.json.</summary>
    public static bool IsProject(string path) =>
        Directory.Exists(path) ? path.TrimEnd('\\', '/').EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || File.Exists(Path.Combine(path, IndexFile))
        : string.Equals(Path.GetFileName(path), IndexFile, StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    /// <summary>La carpeta del proyecto a partir de su ruta o de la de su unicomp.json.</summary>
    public static string FolderOf(string path) => File.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path))! : Path.GetFullPath(path);

    /// <summary>
    /// Escribe las entradas del zip como archivos: solo reescribe los que cambian (por el reemplazo atómico de cada uno), borra
    /// los que la versión anterior dejó y ya no están y no toca lo que no es del proyecto (<c>.git</c>, archivos ocultos).
    /// </summary>
    public static void Write(string folder, IReadOnlyList<KeyValuePair<string, byte[]>> entries, Action<string>? validateWrite = null)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var files = Split(entries);
        var root = Path.GetFullPath(folder);
        CheckWriteLinks(root, files);
        validateWrite?.Invoke(root);
        // Dos guardados a la vez (otra instancia): el segundo espera al primero; sin esto, la carpeta quedaba con circuito.json de uno y montaje3d.json del otro.
        Collab.AtomicFile.Exclusive(Path.Combine(root, SaveGate), () =>
        {
            validateWrite?.Invoke(root);
            WriteLocked(root, files);
            return 0;
        });
    }

    private static void WriteLocked(string root, List<KeyValuePair<string, byte[]>> files)
    {
        CheckWriteLinks(root, files);
        Directory.CreateDirectory(root);
        // Cada archivo por temporal y renombrado; unicomp.json, con las huellas, el último (Split lo deja al final).
        WriteFiles(root, files);
        foreach (var leftover in Leftovers)
        {
            try
            {
                File.Delete(Path.Combine(root, leftover));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Un resto de antes que no se deja borrar no estorba: ya nadie lo mira.
            }
        }
    }

    /// <summary>Lo que escribió el guardado anterior, o null si era un índice válido sin huellas. Un índice ilegible impide guardar.</summary>
    private static HashSet<string>? PreviouslyWritten(string root)
    {
        try
        {
            string index = Path.Combine(root, IndexFile);
            if (!File.Exists(index)) return null;
            if (JsonNode.Parse(File.ReadAllBytes(index)) is not JsonObject previous)
                throw new InvalidDataException($"{IndexFile}: no es un objeto JSON; repara el índice o guarda en otra carpeta.");
            if (!previous.TryGetPropertyValue(HashesKey, out var inventory)) return null;
            if (inventory is not JsonObject hashes)
                throw new InvalidDataException($"{IndexFile}: el inventario de huellas no es válido; repara el índice o guarda en otra carpeta.");
            return hashes.Select(h => h.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{IndexFile}: no se puede leer; repara el índice o guarda en otra carpeta.", error);
        }
    }

    private static string HashOf(byte[] data) => ProjectAssets.HashOf(data);

    private static HashSet<string> PendingWritten(string root)
    {
        string path = Path.Combine(root, PendingFiles);
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return result;
        try
        {
            if (JsonNode.Parse(File.ReadAllBytes(path)) is not JsonArray array)
                throw new InvalidDataException($"{PendingFiles}: el inventario pendiente no es válido.");
            foreach (var item in array)
            {
                if (item is not JsonValue value || !value.TryGetValue<string>(out var name) || (!Owned(name) && !StudentAsset(name)))
                    throw new InvalidDataException($"{PendingFiles}: contiene una ruta no válida.");
                if (StudentAsset(name)) continue;
                CheckEntryName(name.StartsWith(CacheFolder, StringComparison.Ordinal) ? name[CacheFolder.Length..] : name);
                result.Add(name);
            }
            return result;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException($"{PendingFiles}: no se puede leer; repara el inventario o guarda en otra carpeta.", error);
        }
    }

    private static void WriteFiles(string root, List<KeyValuePair<string, byte[]>> files)
    {
        var written = PreviouslyWritten(root);
        var pending = PendingWritten(root);
        if (!File.Exists(Path.Combine(root, IndexFile)))
        {
            // Permite reintentar también el primer guardado fallido, sin adoptar archivos ajenos.
            if (ProjectFiles(root).Any(name => !pending.Contains(name)))
                throw new IOException($"«{root}» ya tiene archivos y no es un proyecto de Unicomp: elige una carpeta nueva o vacía.");
            written = new HashSet<string>(pending, StringComparer.OrdinalIgnoreCase);
        }
        written?.UnionWith(pending);
        // Se publica la propiedad ANTES de escribir: un fallo de escritura, borrado o publicación del índice no la pierde.
        pending.UnionWith(files.Select(f => f.Key).Where(Owned));
        var inventory = new JsonArray();
        foreach (string name in pending.Order(StringComparer.Ordinal)) inventory.Add((JsonNode?)JsonValue.Create(name));
        Collab.AtomicFile.Write(Path.Combine(root, PendingFiles), Encoding.UTF8.GetBytes(inventory.ToJsonString()));
        foreach (var (name, data) in files)
        {
            if (name != IndexFile) WriteChanged(name, data);
        }
        // Se borra solo lo que el guardado anterior escribió (lo que nombraban sus huellas) y ya no está; lo que se añadió por fuera
        // (un .h de Git o del editor) se queda. Sin huellas anteriores (proyecto de antes), como siempre: lo propio que sobra.
        var keep = files.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        keep.UnionWith(InventoriedAssets(files));
        foreach (var name in ProjectFiles(root))
            if (!keep.Contains(name) && Owned(name) && (written is null || written.Contains(name) || name.StartsWith(CacheFolder, StringComparison.Ordinal)))
                File.Delete(Path.Combine(root, name));
        RemoveEmptyFolders(root, root);
        // Publicar después de los borrados: si uno falla, el índice anterior sigue diciendo qué debe borrar el reintento.
        var index = files.Single(f => f.Key == IndexFile);
        WriteChanged(index.Key, index.Value);
        File.Delete(Path.Combine(root, PendingFiles));
        foreach (var (name, text) in new[] { (".gitignore", GitIgnore), (".gitattributes", GitAttributes) })
        {
            string path = Path.Combine(root, name);
            if (!File.Exists(path))
            {
                File.WriteAllText(path, text, new UTF8Encoding(false));
                continue;
            }
            // Un proyecto de una versión anterior recibe las líneas que le faltan; las del alumno se quedan.
            string current = File.ReadAllText(path);
            var have = current.Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
            // Solo en el que escribió Unicomp (lleva su primera línea): uno que el alumno hizo a mano no se toca.
            if (!have.Contains(text.Split('\n')[0])) continue;
            var missing = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !have.Contains(l)).ToList();
            if (missing.Count > 0)
                File.AppendAllText(path, (current.Length > 0 && !current.EndsWith('\n') ? "\n" : "") + string.Join("\n", missing) + "\n", new UTF8Encoding(false));
        }

        void WriteChanged(string name, byte[] data)
        {
            string path = Path.GetFullPath(Path.Combine(root, name));
            CheckNoLinks(root, path);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) return;
            Collab.AtomicFile.Write(path, data);
        }
    }

    /// <summary>Cuándo cambió por última vez algún archivo del proyecto (para el autoguardado), o null si no es un proyecto.</summary>
    public static DateTime? LastWriteTime(string folder)
    {
        var root = Path.GetFullPath(folder);
        if (!File.Exists(Path.Combine(root, IndexFile))) return null;
        return ProjectFiles(root).Where(Owned).Select(f => File.GetLastWriteTime(Path.Combine(root, f))).Max();
    }

    /// <summary>La miniatura de la página Inicio, sin leer el montaje; null si no hay.</summary>
    public static byte[]? ReadThumbnail(string folder)
    {
        string path = Path.Combine(folder, CacheFolder, UnicompFile.ThumbnailName);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }

    /// <summary>La ruta es de un proyecto en carpeta (existente, o nuevo porque termina en .unicompdir).</summary>
    public static bool IsFolderPath(string path) => path.TrimEnd('\\', '/').EndsWith(Extension, StringComparison.OrdinalIgnoreCase) || IsProject(path);

    /// <summary>
    /// Las entradas del zip que la carpeta guarda. Con huellas en unicomp.json, lee solo lo que el índice nombra (y la caché) y
    /// comprueba cada huella; si una no cuadra o falta un archivo, lo está guardando otro: vuelve a leer tras una espera corta, y
    /// tras unos 4 s lo dice en vez de devolver una mezcla. Un proyecto sin huellas (de antes) se lee como siempre. No crea nada.
    /// </summary>
    public static List<KeyValuePair<string, byte[]>> Read(string folder) => Read(folder, acceptDisk: false);

    /// <summary>
    /// Lo mismo; con <paramref name="acceptDisk"/> (la persona confirmó tras un <see cref="ProjectMismatchException"/>: una unión de
    /// Git o un cambio a mano), lee lo que haya en disco aunque las huellas no cuadren.
    /// </summary>
    public static List<KeyValuePair<string, byte[]>> Read(string folder, bool acceptDisk)
    {
        var root = Path.GetFullPath(folder);
        string index = Path.Combine(root, IndexFile);
        CheckNoLinks(root, index);
        _ = ProjectFiles(root);
        if (!File.Exists(index)) throw new FileNotFoundException($"La carpeta no es un proyecto de Unicomp: falta {IndexFile}.", index);
        for (int attempt = 1; ; attempt++)
        {
            Dictionary<string, byte[]>? files = null;
            List<string> mismatched = [];
            try
            {
                files = ReadOnce(root, mismatched);
                if (mismatched.Count == 0 || acceptDisk) return Join(files);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException && attempt < ReadAttempts)
            {
                // Un archivo que se estaba renombrando o que otro borró al guardar: se vuelve a leer.
            }
            if (attempt >= ReadAttempts)
            {
                // Un archivo roto o que falta se dice por su nombre (Join). Si todo se entiende pero las huellas no cuadran, no se
                // decide aquí si es un guardado a medio llegar (OneDrive) o una unión de Git: se pregunta a la persona, y nunca se
                // devuelve una mezcla sin que lo confirme (también en Git: una sincronización puede quedarse a medias igual).
                if (files is not null) Join(files);
                throw new ProjectMismatchException(mismatched);
            }
            Thread.Sleep(ReadPause);
        }
    }

    /// <summary>
    /// Una lectura: los archivos, y en <paramref name="mismatched"/> los que no cuadran con su huella o faltan (vacío también sin huellas:
    /// proyecto de antes). Los archivos del proyecto que el índice no nombra también se leen, pero son discrepancias: pueden
    /// venir de un guardado a medio llegar. Solo se incorporan con la confirmación explícita de quien abre.
    /// </summary>
    private static Dictionary<string, byte[]> ReadOnce(string root, List<string> mismatched)
    {
        CheckNoLinks(root, Path.Combine(root, IndexFile));
        _ = ProjectFiles(root);
        // La misma identidad de rutas que al guardar: pines.h y Pines.h son el mismo archivo en Windows.
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        byte[] indexBytes = File.ReadAllBytes(Path.Combine(root, IndexFile));
        files[IndexFile] = indexBytes;
        JsonObject? hashes = null;
        try
        {
            hashes = (JsonNode.Parse(indexBytes) as JsonObject)?[HashesKey] as JsonObject;
        }
        catch (JsonException)
        {
            // Un índice a medio escribir no pasa: Join lo dirá si sigue así.
        }
        if (hashes is null)
        {
            // Solo lo del proyecto: un README o los informes del alumno no viajan al .unicomp ni se leen al abrir.
            foreach (var name in ProjectFiles(root).Where(Owned)) files[name] = File.ReadAllBytes(Path.Combine(root, name));
            return files;
        }
        foreach (var (name, hash) in hashes)
        {
            if (StudentAsset(name)) continue;
            CheckEntryName(name.StartsWith(CacheFolder, StringComparison.Ordinal) ? name[CacheFolder.Length..] : name);
            string path = Path.Combine(root, name);
            CheckNoLinks(root, path);
            if (!File.Exists(path))
            {
                mismatched.Add(name);
                continue;
            }
            byte[] data = File.ReadAllBytes(path);
            files[name] = data;
            if (hash?.GetValue<string>() != HashOf(data)) mismatched.Add(name);
        }
        // La caché es reconstruible. Todo otro archivo no inventariado exige confirmar: puede ser una adición adelantada
        // o un borrado retrasado por la sincronización, aunque las huellas inventariadas sí coincidan.
        foreach (var name in ProjectFiles(root).Where(Owned).Where(n => !files.ContainsKey(n)))
        {
            files[name] = File.ReadAllBytes(Path.Combine(root, name));
            if (!name.StartsWith(CacheFolder, StringComparison.Ordinal)) mismatched.Add(name);
        }
        return files;
    }

    /// <summary>Reparte las entradas del zip en archivos de la carpeta (nombre relativo con «/» y contenido).</summary>
    internal static List<KeyValuePair<string, byte[]>> Split(IReadOnlyList<KeyValuePair<string, byte[]>> entries)
    {
        var result = new List<KeyValuePair<string, byte[]>>();
        var generated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, byte[] data)
        {
            if (!generated.Add(name)) throw new InvalidDataException($"«{name}» sale dos veces al pasar el montaje a carpeta.");
            result.Add(new(name, data));
        }

        byte[]? montaje = null;
        foreach (var (name, data) in entries)
        {
            if (name == UnicompFile.AssemblyName)
            {
                montaje = data;
                continue;
            }
            CheckEntryName(name);
            if (name == UnicompFile.ThumbnailName || name.StartsWith(CadCache, StringComparison.Ordinal)) Add(CacheFolder + name, data);
            else if (IsGenerated(name)) throw new InvalidDataException($"La entrada «{name}» choca con un archivo de la carpeta de proyecto.");
            else Add(name, data);
        }
        if (montaje is null) throw new InvalidDataException($"El montaje no trae {UnicompFile.AssemblyName}.");

        var root = JsonNode.Parse(montaje) as JsonObject ?? throw new InvalidDataException($"{UnicompFile.AssemblyName} no es un objeto JSON.");
        var referencedAssets = new HashSet<string>(StringComparer.Ordinal);
        if (root["lighting"]?["hdriFile"] is JsonValue hdri) referencedAssets.Add(hdri.GetValue<string>());
        if (root["mechanics"]?[PartDefinitions] is JsonArray parts)
            foreach (var part in parts)
                if (part?["surface"] is JsonObject surface)
                    foreach (string key in new[] { "colorTextureFile", "normalTextureFile", "metallicRoughnessTextureFile", "emissionTextureFile" })
                        if (surface[key] is JsonValue texture) referencedAssets.Add(texture.GetValue<string>());
        foreach (var (key, file) in Sections)
        {
            if (root[key] is not { } section) continue;
            if (key == "mechanics" && section is JsonObject mechanics && mechanics[PartDefinitions] is JsonArray definitions)
            {
                var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < definitions.Count; i++)
                {
                    // Un id que no vale como nombre de archivo (o repetido sin distinguir mayúsculas) se queda dentro de mecanica.json.
                    if (definitions[i] is not JsonObject definition || definition["id"]?.GetValueKind() != JsonValueKind.String) continue;
                    string id = definition["id"]!.GetValue<string>();
                    if (!SafeName().IsMatch(id) || Reserved(id) || !used.Add(id)) continue;
                    Add(CadFolder + id + ".json", Text(definition, newline: true));
                    definitions[i] = id;
                }
            }
            Add(file, Text(section, newline: true));
            root[key] = file;
        }
        // Las huellas de todo lo escrito menos la caché, en orden de nombre: quien lee sabe si tiene un guardado entero.
        var hashes = new JsonObject();
        foreach (var (name, data) in result.Where(f => !f.Key.StartsWith(CacheFolder, StringComparison.Ordinal)).OrderBy(f => f.Key, StringComparer.Ordinal))
            hashes[name] = HashOf(data);
        // Una descarga tardía sigue siendo esperada aunque se haya confirmado abrir sin ella.
        foreach (string name in referencedAssets.Where(ProjectAssets.IsValid).Order(StringComparer.Ordinal))
            if (!hashes.ContainsKey(name)) hashes[name] = name.Substring(ProjectAssets.Folder.Length, 64);
        root[HashesKey] = hashes;
        Add(IndexFile, Text(root, newline: true));
        return result;
    }

    /// <summary>El camino de vuelta: los archivos de la carpeta a entradas del zip, con montaje.json rehecho igual que lo escribe <see cref="AssemblyJson.Write"/>.</summary>
    internal static List<KeyValuePair<string, byte[]>> Join(IReadOnlyDictionary<string, byte[]> files)
    {
        byte[] Need(string name) => files.TryGetValue(name, out var data) ? data : throw new FileNotFoundException($"Falta {name} en la carpeta del proyecto.", name);
        JsonNode Parse(string name)
        {
            try
            {
                return JsonNode.Parse(Need(name)) ?? throw new InvalidDataException($"{name} está vacío.");
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"{name}: {e.Message}", e);
            }
        }

        var root = Parse(IndexFile) as JsonObject ?? throw new InvalidDataException($"{IndexFile} no es un objeto JSON.");
        // Las huellas son de la carpeta, no del montaje: el zip sale igual byte a byte.
        root.Remove(HashesKey);
        foreach (var (key, file) in Sections)
        {
            if (root[key] is not JsonValue reference || reference.GetValueKind() != JsonValueKind.String) continue;
            if (reference.GetValue<string>() != file) throw new InvalidDataException($"{IndexFile}: «{key}» apunta a «{reference.GetValue<string>()}» y debía ser «{file}».");
            var section = Parse(file);
            if (key == "mechanics" && section is JsonObject mechanics && mechanics[PartDefinitions] is JsonArray definitions)
            {
                for (int i = 0; i < definitions.Count; i++)
                    if (definitions[i] is JsonValue id && id.GetValueKind() == JsonValueKind.String)
                    {
                        string name = id.GetValue<string>();
                        if (!SafeName().IsMatch(name) || Reserved(name)) throw new InvalidDataException($"{file}: «{name}» no vale como pieza del CAD.");
                        definitions[i] = Parse(CadFolder + name + ".json");
                    }
            }
            root[key] = section;
        }

        var entries = new List<KeyValuePair<string, byte[]>> { new(UnicompFile.AssemblyName, Text(root, newline: false)) };
        foreach (var (name, data) in files)
        {
            if (name.StartsWith(CacheFolder, StringComparison.Ordinal)) entries.Add(new(name[CacheFolder.Length..], data));
            else if (!IsGenerated(name)) entries.Add(new(name, data));
        }
        return entries;
    }

    /// <summary>Lo que el proyecto escribe o lee de la carpeta: todo menos lo oculto (que empieza por punto, salvo la caché) y la basura del sistema.</summary>
    private static List<string> ProjectFiles(string root)
    {
        var result = new List<string>();
        CheckNoLinks(root, root);
        if (!Directory.Exists(root)) return result;
        Visit(root);
        return result;

        void Visit(string folder)
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(folder))
            {
                string name = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (name != CacheFolder.TrimEnd('/'))
                {
                    string inside = name.StartsWith(CacheFolder, StringComparison.Ordinal) ? name[CacheFolder.Length..] : name;
                    if (inside.Split('/').Any(s => s.StartsWith('.')) || name.EndsWith(".unicomp-tmp", StringComparison.Ordinal)) continue;
                }
                if (Path.GetFileName(name) is "Thumbs.db" or "desktop.ini") continue;
                var attributes = File.GetAttributes(path);
                if (new FileInfo(path).LinkTarget is not null)
                {
                    if (Owned(name) || Owned(name + "/")) throw new InvalidDataException($"El archivo o carpeta del proyecto «{name}» es un enlace.");
                    continue;
                }
                if ((attributes & FileAttributes.Directory) != 0) Visit(path);
                else result.Add(name);
            }
        }
    }

    private static void CheckNoLinks(string root, string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if (new FileInfo(current).LinkTarget is not null)
                    throw new InvalidDataException($"El archivo o carpeta del proyecto «{current}» es un enlace.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
        }
    }

    private static void CheckWriteLinks(string root, List<KeyValuePair<string, byte[]>> files)
    {
        _ = ProjectFiles(root);
        foreach (string name in files.Select(f => f.Key).Concat(InventoriedAssets(files)).Concat(new[] { IndexFile, PendingFiles, SaveGate + ".lock", ".gitignore", ".gitattributes" }))
            CheckNoLinks(root, Path.Combine(root, name));
    }

    private static IEnumerable<string> InventoriedAssets(List<KeyValuePair<string, byte[]>> files) =>
        JsonNode.Parse(files.Single(f => f.Key == IndexFile).Value)![HashesKey]!.AsObject().Select(h => h.Key).Where(ProjectAssets.IsValid);

    private static void RemoveEmptyFolders(string folder, string root)
    {
        foreach (var sub in Directory.EnumerateDirectories(folder))
        {
            if (new DirectoryInfo(sub).LinkTarget is not null) continue;
            if (Path.GetFileName(sub).StartsWith('.') && !string.Equals(Path.GetFileName(sub), CacheFolder.TrimEnd('/'), StringComparison.Ordinal)) continue;
            RemoveEmptyFolders(sub, root);
            if (!Directory.EnumerateFileSystemEntries(sub).Any()) Directory.Delete(sub);
        }
    }

    /// <summary>Archivos que fabrica la carpeta (índice, secciones y piezas del CAD); ninguna entrada del zip puede llamarse así.</summary>
    private static bool IsGenerated(string name) =>
        string.Equals(name, IndexFile, StringComparison.OrdinalIgnoreCase)
        || Sections.Any(s => string.Equals(s.File, name, StringComparison.OrdinalIgnoreCase))
        || (name.StartsWith(CadFolder, StringComparison.OrdinalIgnoreCase) && name.IndexOf('/', CadFolder.Length) < 0 && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Lo que Unicomp puede borrar al guardar: lo que fabrica la carpeta, la caché y las carpetas del montaje. Un README, una
    /// licencia o unas notas que el alumno ponga junto al proyecto (es la raíz de su repositorio) no son suyos y se quedan.
    /// </summary>
    // shortcut: una entrada nueva fuera de estas carpetas no se borra cuando sobra; quien la añada al montaje, que añada aquí su carpeta.
    private static bool Owned(string name) =>
        IsGenerated(name) || name.StartsWith(CacheFolder, StringComparison.Ordinal) || ProjectAssets.IsValid(name)
        || OwnedFolders.Any(f => name.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] OwnedFolders = [UnicompFile.MeshFolder, CadFolder, Code.CodeWorkspace.Folder, UnicompFile.AnimFolder];

    private static bool StudentAsset(string name) => name.StartsWith(ProjectAssets.Folder, StringComparison.OrdinalIgnoreCase) && !ProjectAssets.IsValid(name);

    /// <summary>Una entrada del zip que no puede salir de la carpeta ni esconderse en ella.</summary>
    private static void CheckEntryName(string name)
    {
        if (name.Length == 0 || name.Contains('\\') || name.Contains(':') || name.StartsWith('/')
            || name.Split('/').Any(s => s.Length == 0 || s is "." or ".." || s.StartsWith('.') || Reserved(Path.GetFileNameWithoutExtension(s))))
            throw new InvalidDataException($"La entrada «{name}» del montaje no vale como archivo de la carpeta.");
    }

    private static bool Reserved(string name) =>
        name.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or "COM6" or "COM7" or "COM8" or "COM9"
            or "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or "LPT6" or "LPT7" or "LPT8" or "LPT9";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]{0,99}$")]
    private static partial Regex SafeName();

    /// <summary>JSON con la sangría y el escape de <see cref="AssemblyJson.Write"/>; en archivo, con el salto de línea final que espera Git.</summary>
    private static byte[] Text(JsonNode node, bool newline)
    {
        using var memory = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memory, Canonical)) node.WriteTo(writer);
        if (newline) memory.WriteByte((byte)'\n');
        return memory.ToArray();
    }
}
