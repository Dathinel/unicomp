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
    // Mientras se guarda existe la marca; al acabar se escribe un sello nuevo. Quien lee mira los dos antes y después: si hubo
    // un guardado en medio, vuelve a leer. Leer no crea nada (vale en una carpeta de solo lectura) ni espera a otro lector.
    private const string SavingMark = ".unicomp-guardando";
    private const string Seal = ".unicomp-sello";
    // Una marca más vieja que esto es de un guardado que murió a medias: se lee igual.
    private static readonly TimeSpan StaleMark = TimeSpan.FromMinutes(2);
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
    private const string GitIgnore = ".unicomp-cache/\n.unicomp-historial/\nequipo/abierto-por.json\nequipo/*.lock\n.unicomp-guardar.lock\n*.unicomp-tmp\n.unicomp-guardando\n.unicomp-sello\n";
    // E3 añadirá aquí merge=unicomp y diff=unicomp.
    private const string GitAttributes = "*.json text eol=lf\n*.ino text eol=lf\n*.py text eol=lf\n*.h text eol=lf\n*.cpp text eol=lf\n*.stl binary\n*.png binary\n*.brep binary\n";

    private static readonly JsonWriterOptions Canonical = new() { Indented = true, NewLine = "\n" };

    /// <summary>Guarda el montaje en la carpeta (como <see cref="UnicompFile.Save"/> en un zip).</summary>
    public static void Save(string folder, Assembly assembly, byte[]? thumbnailPng, IReadOnlyDictionary<string, byte[]>? extra = null) =>
        Write(folder, UnicompFile.PrepareEntries(assembly, thumbnailPng, extra)());

    /// <summary>Lee la carpeta como el zip que sería: sirve a todo lo que lee un <c>.unicomp</c> (Load, la caché, la miniatura).</summary>
    public static MemoryStream OpenAsZip(string folder)
    {
        var memory = new MemoryStream();
        UnicompFile.WriteZip(memory, Read(folder));
        memory.Position = 0;
        return memory;
    }

    public static Assembly Load(string folder)
    {
        using var zip = OpenAsZip(folder);
        return UnicompFile.Load(zip);
    }

    /// <summary>Convierte un <c>.unicomp</c> en carpeta.</summary>
    public static void FromZip(Stream zip, string folder) => Write(folder, UnicompFile.ReadAll(zip));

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
    public static void Write(string folder, IReadOnlyList<KeyValuePair<string, byte[]>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var files = Split(entries);
        var root = Path.GetFullPath(folder);
        // Dos guardados a la vez (otra instancia): el segundo espera al primero; sin esto, la carpeta quedaba con circuito.json de uno y montaje3d.json del otro.
        Collab.AtomicFile.Exclusive(Path.Combine(root, SaveGate), () =>
        {
            WriteLocked(root, files);
            return 0;
        });
    }

    private static void WriteLocked(string root, List<KeyValuePair<string, byte[]>> files)
    {
        // Guardar borra lo que sobra: en una carpeta con archivos que no es un proyecto eso borraría lo de otro.
        if (Directory.Exists(root) && !File.Exists(Path.Combine(root, IndexFile)) && ProjectFiles(root).Count > 0)
            throw new IOException($"«{root}» ya tiene archivos y no es un proyecto de Unicomp: elige una carpeta nueva o vacía.");
        Directory.CreateDirectory(root);
        string mark = Path.Combine(root, SavingMark);
        File.WriteAllText(mark, DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            WriteFiles(root, files);
            // Con un contador además de la huella: dos guardados que dejan lo mismo (A, B, A) no dan el mismo sello a quien leyó en medio.
            long count = long.TryParse(SealOf(root)?.Split(' ')[0], out long n) ? n + 1 : 1;
            Collab.AtomicFile.Write(Path.Combine(root, Seal), Encoding.UTF8.GetBytes(count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + SealFor(files)));
        }
        finally
        {
            File.Delete(mark);
        }
    }

    /// <summary>El sello de lo escrito: la huella de todos sus archivos (el mismo contenido da el mismo sello; otro, otro).</summary>
    private static string SealFor(List<KeyValuePair<string, byte[]>> files)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        foreach (var (name, data) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(name + "\0"));
            hash.AppendData(data);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void WriteFiles(string root, List<KeyValuePair<string, byte[]>> files)
    {
        foreach (var (name, data) in files)
        {
            string path = Path.GetFullPath(Path.Combine(root, name));
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) continue;
            Collab.AtomicFile.Write(path, data);
        }
        var keep = files.Select(f => f.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in ProjectFiles(root))
            if (!keep.Contains(name) && Owned(name)) File.Delete(Path.Combine(root, name));
        RemoveEmptyFolders(root, root);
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

    /// <summary>Las entradas del zip que la carpeta guarda.</summary>
    public static List<KeyValuePair<string, byte[]>> Read(string folder)
    {
        var root = Path.GetFullPath(folder);
        // Quien abre mientras otra instancia guarda no lee el índice de una y las secciones de otra: sello y marca antes y después.
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (Consistent(root) is { } files) return files;
            Thread.Sleep(50);
        }
        // Un segundo sin poder leer entre dos guardados (otra instancia guarda sin parar): se toma el turno de los que escriben, si se puede.
        try
        {
            return Collab.AtomicFile.Exclusive(Path.Combine(root, SaveGate), () => ReadLocked(root));
        }
        catch (UnauthorizedAccessException)
        {
            // Carpeta de solo lectura: no se puede tomar el turno; se sigue mirando hasta unos 5 s.
        }
        for (int attempt = 0; attempt < 80; attempt++)
        {
            if (Consistent(root) is { } files) return files;
            Thread.Sleep(50);
        }
        throw new IOException($"Otra instancia no deja de guardar en «{root}»: vuelve a abrirlo en un momento.");
    }

    /// <summary>Una lectura entre dos guardados (sin marca, el mismo sello antes y después), o null si hubo uno en medio.</summary>
    private static List<KeyValuePair<string, byte[]>>? Consistent(string root)
    {
        if (Saving(root)) return null;
        string? before = SealOf(root);
        var files = ReadLocked(root);
        return Saving(root) || SealOf(root) != before ? null : files;
    }

    private static bool Saving(string root)
    {
        string mark = Path.Combine(root, SavingMark);
        return File.Exists(mark) && DateTime.UtcNow - File.GetLastWriteTimeUtc(mark) < StaleMark;
    }

    private static string? SealOf(string root)
    {
        string path = Path.Combine(root, Seal);
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return "?";
        }
    }

    private static List<KeyValuePair<string, byte[]>> ReadLocked(string root)
    {
        string index = Path.Combine(root, IndexFile);
        if (!File.Exists(index)) throw new FileNotFoundException($"La carpeta no es un proyecto de Unicomp: falta {IndexFile}.", index);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        // Solo lo del proyecto: un README o los informes del alumno no viajan al .unicomp ni se leen al abrir.
        foreach (var name in ProjectFiles(root).Where(Owned)) files[name] = File.ReadAllBytes(Path.Combine(root, name));
        return Join(files);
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
        if (!Directory.Exists(root)) return result;
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetRelativePath(root, path).Replace('\\', '/');
            string inside = name.StartsWith(CacheFolder, StringComparison.Ordinal) ? name[CacheFolder.Length..] : name;
            if (inside.Split('/').Any(s => s.StartsWith('.')) || name.EndsWith(".unicomp-tmp", StringComparison.Ordinal)) continue;
            if (Path.GetFileName(name) is "Thumbs.db" or "desktop.ini") continue;
            result.Add(name);
        }
        return result;
    }

    private static void RemoveEmptyFolders(string folder, string root)
    {
        foreach (var sub in Directory.EnumerateDirectories(folder))
        {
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
        IsGenerated(name) || name.StartsWith(CacheFolder, StringComparison.Ordinal)
        || OwnedFolders.Any(f => name.StartsWith(f, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] OwnedFolders = [UnicompFile.MeshFolder, CadFolder, Code.CodeWorkspace.Folder, UnicompFile.AnimFolder];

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
