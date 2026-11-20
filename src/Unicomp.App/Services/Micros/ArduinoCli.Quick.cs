using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Code;

namespace Unicomp.App.Services.Micros;

// Recompilación rápida (diseno-micros-fisica.md §8.3, «compilar la estación incremental en < 10 s»). Con un cambio dentro del .ino
// que no toca ni los #include ni las firmas, arduino-cli pierde ~25 s en volver a buscar bibliotecas (cinco pasadas del preprocesador),
// generar prototipos (otra pasada y ctags) y comprobar el núcleo precompilado. Aquí se rehace solo lo que cambia, con las mismas
// órdenes que dejó la última compilación completa: el .ino.cpp (sus prototipos, de los de arduino-cli movidos de línea), el .o del
// sketch con la orden de compile_commands.json y, tal cual, el enlace y lo que viene detrás (imagen, merged.bin, tamaño). Si algo
// no encaja o falla, se compila por arduino-cli como siempre.
public sealed partial class ArduinoCli
{
    private const string QuickFolder = "unicomp-rapida";
    private const string RecipeHeader = "unicomp-receta 2";
    private static readonly SemaphoreSlim s_quick = new(1, 1);

    // Los compiladores en marcha como mucho (la norma de 2 núcleos con el equipo cargado): los del sketch, los de la cabecera precompilada
    // y los pasos de después (enlace, imagen, tamaño). Nadie espera un sitio con otro en la mano: cada proceso toma uno y lo suelta al acabar.
    private static readonly SemaphoreSlim s_compilers = new(2, 2);

    public static Task<(string Stdout, string Stderr, int? Exit)> RunCompilerAsync(string file, IEnumerable<string> arguments, string? workingDirectory, CancellationToken cancel) =>
        InCompilerSlotAsync(() => RunProcessAsync(file, arguments, workingDirectory, cancel), cancel);

    /// <summary>
    /// Un sitio de los dos: lo que lanza Unicomp y pesa (cada compilador, el enlace, la cabecera de fondo y también una compilación completa
    /// de arduino-cli o del daemon, que cuenta como uno aunque por dentro lance varios: su paralelismo es suyo, no se puede repartir desde
    /// aquí). Nadie pide un segundo sitio con uno en la mano, así que no hay bloqueo mutuo.
    /// </summary>
    private static async Task<T> InCompilerSlotAsync<T>(Func<Task<T>> work, CancellationToken cancel)
    {
        await s_compilers.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            s_compilers.Release();
        }
    }

    /// <summary>La carpeta de compilación de ese sketch: la de arduino-cli (la del IDE) o, con -Og, la propia.</summary>
    private string BuildFolderFor(string folder) => OptimizeForDebug
        ? Path.Combine(cacheFolder, "build-og", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(folder)))[..32])
        : IdeBuildFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "arduino"), folder);

    /// <summary>
    /// Tras una compilación completa con <c>-v</c>: guarda en la carpeta de compilación lo que la rápida repite (ctags, el enlace y lo
    /// de detrás, los límites de tamaño y qué vigilar). Sin enlace reconocible no guarda nada.
    /// </summary>
    private void SaveRecipe(string folder, string fqbn, CompileReport report)
    {
        if (report.BuildPath is not { } build) return;
        string recipe = Path.Combine(build, QuickFolder, "receta.txt");
        try
        {
            // Una compilación que falla (un error del sketch) deja la receta de la última buena: el enlace y lo de detrás no cambian, y
            // arreglar el error vuelve por la vía rápida (que comprueba otra vez placa, avisos, bibliotecas, directivas y firmas).
            if (!report.Success) return;
            if (File.Exists(recipe)) File.Delete(recipe);
            var commands = report.CompilerOut.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => Command(l) is not null).ToList();
            string elf = Path.GetFileName(folder) + ".ino.elf";
            int link = commands.FindIndex(l => Command(l) is { } a && a.Any(t => t.EndsWith(elf, StringComparison.OrdinalIgnoreCase)) && a.Contains("-o"));
            string? ctags = commands.FirstOrDefault(l => Command(l) is { } a && Path.GetFileNameWithoutExtension(a[0]) == "ctags");
            if (link < 0 || ctags is null) return;
            var text = new StringBuilder(RecipeHeader + "\n");
            text.Append("fqbn\t").Append(fqbn).Append("\nwarnings\t").Append(Warnings).Append('\n');
            if (report.Size is { } size) text.Append(CultureInfo.InvariantCulture, $"size\t{size.ProgramMax}\t{size.DataMax}\n");
            if (report.Platform?.Folder is { } platform && File.Exists(Path.Combine(platform, "platform.txt")))
                foreach (string line in File.ReadLines(Path.Combine(platform, "platform.txt")))
                    if (line.StartsWith("recipe.size.regex=", StringComparison.Ordinal) || line.StartsWith("recipe.size.regex.data=", StringComparison.Ordinal))
                        text.Append(line.Split('=', 2)[0]).Append('\t').Append(line.Split('=', 2)[1]).Append('\n');
            // Lo que cambiaría las órdenes o los objetos ya compilados sin que lo diga el sketch: la plataforma y cada biblioteca usada.
            foreach (string? watched in report.Libraries.Select(l => l.Folder is { } f ? Path.Combine(f, "library.properties") : null)
                         .Append(report.Platform?.Folder is { } p ? Path.Combine(p, "platform.txt") : null))
                if (watched is not null && File.Exists(watched)) text.Append(CultureInfo.InvariantCulture, $"watch\t{File.GetLastWriteTimeUtc(watched).Ticks}\t{watched}\n");
            // Los fuentes de entonces: si falta uno, su objeto sigue en la carpeta de compilación y el enlace lo recogería. Los archivos
            // de datos (partitions.csv, sketch.yaml…) llevan su huella: los pasos que los leen están antes del enlace y la rápida no los repite.
            foreach (string source in SketchFiles.Sources(folder))
                text.Append("source\t").Append(IsData(source) ? DataHash(source) : "-").Append('\t').Append(Path.GetRelativePath(folder, source)).Append('\n');
            text.Append("ctags\t").Append(ctags).Append('\n');
            foreach (string c in commands.Skip(link)) text.Append("cmd\t").Append(c).Append('\n');
            Directory.CreateDirectory(Path.GetDirectoryName(recipe)!);
            File.WriteAllText(recipe, text.ToString());
            string cpp = Path.Combine(build, "sketch", Path.GetFileName(folder) + ".ino.cpp");
            if (File.Exists(cpp) && SketchCompile(build, cpp) is var (cwd, args)) _ = StartPrecompiledHeader(Path.GetDirectoryName(recipe)!, File.ReadAllText(cpp), cwd, args);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.WriteLine($"Unicomp: no se guardó la receta de la compilación rápida: {e.Message}");
        }
    }

    // Lo que arduino-cli lee en pasos de antes del enlace (la tabla de particiones, el perfil): si cambia, la rápida no sirve.
    private static bool IsData(string path) => Path.GetExtension(path).ToLowerInvariant() is ".csv" or ".txt" or ".yaml" or ".json";

    private static string DataHash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))[..16];

    /// <summary>La compilación rápida, o null si no se puede (y entonces compila arduino-cli).</summary>
    private async Task<(CompileReport Report, string Log)?> TryQuickAsync(string folder, string fqbn, CancellationToken cancel)
    {
        await s_quick.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            return await QuickAsync(folder, fqbn, cancel).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Trace.WriteLine($"Unicomp: compilación rápida descartada ({e.Message}); compila arduino-cli.");
            return null;
        }
        finally
        {
            s_quick.Release();
        }
    }

    private async Task<(CompileReport Report, string Log)?> QuickAsync(string folder, string fqbn, CancellationToken cancel)
    {
        string name = Path.GetFileName(folder), build = BuildFolderFor(folder), recipeFile = Path.Combine(build, QuickFolder, "receta.txt");
        if (!File.Exists(recipeFile) || File.GetLastWriteTimeUtc(recipeFile) <= PackagesChanged) return null;
        var recipe = File.ReadAllLines(recipeFile).Select(l => l.Split('\t', 2)).ToList();
        string? Get(string key) => recipe.FirstOrDefault(r => r[0] == key && r.Length == 2)?[1];
        if (recipe.Count == 0 || recipe[0][0] != RecipeHeader || Get("fqbn") != fqbn || Get("warnings") != Warnings) return null;
        foreach (var w in recipe.Where(r => r[0] == "watch").Select(r => r[1].Split('\t', 2)))
            if (!File.Exists(w[1]) || File.GetLastWriteTimeUtc(w[1]).Ticks.ToString(CultureInfo.InvariantCulture) != w[0]) return null;

        var known = recipe.Where(r => r[0] == "source" && r.Length == 2).Select(r => r[1].Split('\t', 2)).Where(s => s.Length == 2).ToList();
        if (known.Any(s => !File.Exists(Path.Combine(folder, s[1])))) return null;
        if (SketchFiles.Sources(folder).Where(IsData).Any(f => !known.Any(s => s[1] == Path.GetRelativePath(folder, f) && s[0] == DataHash(f)))) return null;

        // Solo el .ino principal puede haber cambiado: el resto de código tiene que ser la copia que arduino-cli dejó en build\sketch.
        string ino = Path.Combine(folder, name + ".ino"), sketchBuild = Path.Combine(build, "sketch");
        foreach (string f in SketchFiles.CodeFiles(folder).Where(f => !string.Equals(f, ino, StringComparison.OrdinalIgnoreCase)))
        {
            string copy = Path.Combine(sketchBuild, Path.GetRelativePath(folder, f));
            if (Path.GetExtension(f).Equals(".ino", StringComparison.OrdinalIgnoreCase) || !File.Exists(copy) || !File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(f))) return null;
        }

        string cppPath = Path.Combine(sketchBuild, name + ".ino.cpp"), mergedPath = cppPath + ".merged";
        if (!File.Exists(cppPath) || !File.Exists(mergedPath)) return null;
        // arduino-cli pone un salto de línea tras cada .ino al unirlos.
        string merged = File.ReadAllText(mergedPath), newIno = File.ReadAllText(ino) + "\n";
        int second = merged.IndexOf('\n', merged.IndexOf('\n', StringComparison.Ordinal) + 1);
        if (second < 0) return null;
        string oldIno = merged[(second + 1)..];
        if (!Directives(oldIno).SequenceEqual(Directives(newIno))) return null;

        string work = Path.Combine(build, QuickFolder);
        var clock = Stopwatch.StartNew();
        var ctags = Command(Get("ctags") ?? "");
        if (ctags is null) return null;
        var oldTags = await TagsAsync(ctags, work, "antes.cpp", oldIno, cancel).ConfigureAwait(false);
        var newTags = await TagsAsync(ctags, work, "ahora.cpp", newIno, cancel).ConfigureAwait(false);
        if (oldTags is null || newTags is null || RemapPrototypes(File.ReadAllText(cppPath), oldIno, newIno, oldTags, newTags) is not { } cpp) return null;

        // El .o del sketch con la orden exacta de la última compilación.
        if (SketchCompile(build, cppPath) is not var (cwd, compile)) return null;
        File.WriteAllText(cppPath, cpp);
        File.WriteAllText(mergedPath, merged[..(second + 1)] + newIno);
        var prototypes = clock.Elapsed;
        if (await CompileSketchAsync(work, cpp, cwd, compile, cancel).ConfigureAwait(false) is not { } how) return null;
        _ = StartPrecompiledHeader(work, cpp, cwd, compile);
        var sketch = clock.Elapsed;
        TimeSpan? link = null;

        string sizeOut = "";
        foreach (string line in recipe.Where(r => r[0] == "cmd").Select(r => r[1]))
        {
            var argv = Command(line);
            if (argv is null) return null;
            if (UpToDate(argv)) continue;
            var (stdout, _, exit) = await RunCompilerAsync(argv[0], argv[1..], cwd, cancel).ConfigureAwait(false);
            if (exit != 0) return null;
            sizeOut = stdout;
            link ??= clock.Elapsed;
        }

        // El tamaño como arduino-cli: la suma de las secciones que casan con las expresiones de la plataforma, en la salida de la última orden.
        SketchSize? size = null;
        if (Get("size")?.Split('\t') is [var pm, var dm] && Get("recipe.size.regex") is { } re && Get("recipe.size.regex.data") is { } reData)
            size = new SketchSize(SumSections(sizeOut, re), long.Parse(pm, CultureInfo.InvariantCulture), SumSections(sizeOut, reData), long.Parse(dm, CultureInfo.InvariantCulture));
        // Como arduino-cli tras enlazar: un programa o unas globales que pasan del máximo de la placa no son una compilación buena.
        string? tooBig = size is { Level: DiagnosticSeverity.Error }
            ? string.Create(CultureInfo.CurrentCulture, $"{(size.ProgramFraction > 1 ? "El programa no cabe en la partición de la aplicación" : "Las variables globales no caben en la memoria")} ({size.Describe()})")
            : null;
        var report = new CompileReport(tooBig is null, build, [], size, "", "", tooBig) { Quick = true };
        var linked = link ?? clock.Elapsed;
        string phases = string.Create(CultureInfo.CurrentCulture,
            $"Compilación rápida en {clock.Elapsed.TotalSeconds:0.0} s: prototipos {prototypes.TotalSeconds:0.00} s, sketch {(sketch - prototypes).TotalSeconds:0.00} s ({how}), enlace {(linked - sketch).TotalSeconds:0.00} s, imagen y tamaño {(clock.Elapsed - linked).TotalSeconds:0.00} s.");
        return (report, (phases + "\n" + (size?.Describe() ?? "")).Trim());
    }

    /// <summary>La orden que compiló el .ino.cpp en la última compilación completa (compile_commands.json): [compilador, …, fuente, -o, objeto].</summary>
    private static (string? Cwd, string[] Args)? SketchCompile(string build, string cppPath)
    {
        string path = Path.Combine(build, "compile_commands.json");
        if (!File.Exists(path)) return null;
        using var db = JsonDocument.Parse(File.ReadAllText(path));
        var entry = db.RootElement.EnumerateArray().FirstOrDefault(e => e.TryGetProperty("file", out var file) && string.Equals(file.GetString(), cppPath, StringComparison.OrdinalIgnoreCase));
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("arguments", out var arguments)) return null;
        string? cwd = entry.TryGetProperty("directory", out var d) && Directory.Exists(d.GetString()) ? d.GetString() : null;
        string[] args = [.. arguments.EnumerateArray().Select(a => a.GetString() ?? "")];
        return args.Length >= 4 && args[^2] == "-o" && string.Equals(args[^3], cppPath, StringComparison.OrdinalIgnoreCase) ? (cwd, args) : null;
    }

    /// <summary>
    /// Compila el .ino.cpp: con la cabecera precompilada de su principio si ya está (de ~4 s a ~0,5 s: casi todo es leer las
    /// cabeceras del núcleo y de WiFi), si no con la orden tal cual. Devuelve cómo («con cabecera precompilada»…), o null si falla o
    /// avisa de algo: los diagnósticos los da arduino-cli.
    /// </summary>
    private static async Task<string?> CompileSketchAsync(string work, string cpp, string? cwd, string[] args, CancellationToken cancel)
    {
        static bool Clean((string Stdout, string Stderr, int? Exit) r) => r.Exit == 0 && r.Stderr.Trim().Length == 0;
        if (PrecompiledSource(work, cpp, cwd, args) is not { } source)
            return Clean(await RunCompilerAsync(args[0], args[1..], cwd, cancel).ConfigureAwait(false)) ? "sin cabecera precompilada todavía" : null;

        // El GCC de MinGW no siempre puede poner la cabecera precompilada en la dirección donde se hizo (depende de cómo quedó la
        // memoria del proceso): falla a ratos, a los ~2 s («PCH allocation failure», tras 4 esperas de 0,5 s). Así que se lanzan a la
        // vez una sin ella y una con ella (dos procesos como mucho: la norma de 2 núcleos con el equipo cargado), otra con ella por
        // cada una que falla así mientras la de sin ella sigue, y vale la primera que acabe bien.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var running = new Dictionary<Task<(string Stdout, string Stderr, int? Exit)>, string>();
        string withoutObj = Path.Combine(work, "sin-prefijo.o");
        int tries = 0;
        void Start(bool header)
        {
            string obj = header ? Path.Combine(work, $"con-prefijo-{++tries}.o") : withoutObj;
            string[] a = header ? [.. args[..^3], source, "-o", obj] : [.. args[..^1], obj];
            running.Add(RunCompilerAsync(a[0], a[1..], cwd, stop.Token), obj);
        }

        Start(false);
        Start(true);
        try
        {
            while (running.Count > 0)
            {
                var done = await Task.WhenAny(running.Keys).ConfigureAwait(false);
                string obj = running[done];
                running.Remove(done);
                var r = await done.ConfigureAwait(false);
                if (Clean(r))
                {
                    // Ganó la de sin cabecera: las de con ella fallaron todas, y esa dirección choca a menudo; se rehace (otra dirección).
                    if (obj == withoutObj) File.Delete(Path.Combine(work, "prefijo.clave"));
                    File.Move(obj, args[^1], overwrite: true);
                    return obj == withoutObj ? "sin cabecera precompilada" : "con cabecera precompilada";
                }
                if (obj == withoutObj || !r.Stderr.Contains("PCH allocation failure", StringComparison.Ordinal)) return null;
                if (tries < 6 && running.ContainsValue(withoutObj)) Start(true);
            }
            return null;
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            foreach (var t in running.Keys)
                try { await t.ConfigureAwait(false); } catch (OperationCanceledException) { }
        }
    }

    /// <summary>
    /// Cuántas líneas del principio del .ino.cpp se pueden precompilar (solo directivas, comentarios y blancos, con los <c>#if</c>
    /// cerrados) y su clave (esas líneas sin comentarios). Null si ninguna más que la cabecera de arduino-cli o si es todo el archivo.
    /// </summary>
    public static (int Lines, string Key)? PrecompilablePrefix(string cpp)
    {
        string[] lines = cpp.Split('\n');
        var key = new StringBuilder();
        bool comment = false, continued = false;
        int depth = 0, cut = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            var code = new StringBuilder();
            string line = lines[i];
            for (int k = 0; k < line.Length; k++)
            {
                if (comment) { if (line[k] == '*' && k + 1 < line.Length && line[k + 1] == '/') { comment = false; k++; } continue; }
                if (line[k] == '/' && k + 1 < line.Length && line[k + 1] == '/') break;
                if (line[k] == '/' && k + 1 < line.Length && line[k + 1] == '*') { comment = true; k++; continue; }
                code.Append(line[k]);
            }
            string t = code.ToString().Trim();
            if (!continued && t.Length > 0 && !t.StartsWith('#')) break;
            if (!continued && t.StartsWith("#if", StringComparison.Ordinal)) depth++;
            else if (!continued && t.StartsWith("#endif", StringComparison.Ordinal)) depth--;
            continued = t.EndsWith('\\');
            key.Append(t).Append('\n');
            if (depth == 0 && !continued && !comment) cut = i + 1;
        }
        return cut > 2 && cut < lines.Length ? (cut, string.Join('\n', key.ToString().Split('\n').Take(cut))) : null;
    }

    private static string PrecompiledKey(string prefixKey, string[] args) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(prefixKey + "\n" + string.Join('\n', args))));

    /// <summary>
    /// La clave que vale hoy para esa cabecera: las líneas y la orden (<paramref name="wanted"/>) y, con ellas, la huella de todo lo
    /// que leyó el compilador al hacerla (<c>prefijo.d</c>). Null si no hay lista de dependencias.
    /// </summary>
    private static string? PrecompiledStamp(string work, string wanted, string? cwd) =>
        DependencyStamp(Path.Combine(work, "prefijo.d"), work, cwd) is { } stamp ? wanted + "\n" + stamp : null;

    /// <summary>
    /// La huella (ruta, fecha y tamaño) de cada archivo que lista el <c>.d</c> del compilador: los encabezados del núcleo, de las
    /// bibliotecas y los del sketch, con los que incluyen estos. Cambia si cambia o falta cualquiera (menos los de <paramref name="work"/>,
    /// que son la propia cabecera, y <paramref name="skip"/>, el archivo que genera la propia rápida: el .ino.cpp). shortcut: un encabezado que cambia mientras se hace la cabecera cuenta como el de antes si el
    /// cambio cae tras leerlo y antes de esta huella; se arregla en la siguiente compilación completa.
    /// </summary>
    public static string? DependencyStamp(string dFile, string work, string? cwd, string? skip = null)
    {
        if (!File.Exists(dFile)) return null;
        using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        int count = 0;
        try
        {
            // Las rutas relativas del .d lo son al directorio donde corrió el compilador (compile_commands.json), no al de este proceso.
            string root = Path.GetFullPath(cwd ?? Environment.CurrentDirectory), own = Path.GetFullPath(work), generated = skip is null ? "" : Path.GetFullPath(skip, root);
            foreach (string dependency in Dependencies(File.ReadAllText(dFile)))
            {
                string path = Path.GetFullPath(dependency, root);
                if (string.Equals(Path.GetDirectoryName(path), own, StringComparison.OrdinalIgnoreCase) || string.Equals(path, generated, StringComparison.OrdinalIgnoreCase)) continue;
                var info = new FileInfo(path);
                sha.AppendData(Encoding.UTF8.GetBytes(info.Exists ? $"{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}\n" : $"{path}|falta\n"));
                count++;
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
        {
            // Una ruta que no es una ruta (un NUL, una de más de 32 K): la huella no vale y la cabecera queda como fallida.
            Trace.WriteLine($"Unicomp: huella de dependencias descartada ({e.Message}).");
            return null;
        }

        // Un .d truncado o sin dependencias (el de un compilador sano lista siempre los encabezados del núcleo) no vigila nada: no vale.
        return count == 0 ? null : Convert.ToHexString(sha.GetHashAndReset());
    }

    /// <summary>Las dependencias de un <c>.d</c> de GCC (formato de make: <c>objetivo: dep dep \ ...</c>, con los espacios de una ruta como <c>\ </c>).</summary>
    public static IEnumerable<string> Dependencies(string d)
    {
        string text = d.Replace("\\\r\n", " ", StringComparison.Ordinal).Replace("\\\n", " ", StringComparison.Ordinal);
        int colon = text.IndexOf(": ", StringComparison.Ordinal);
        if (colon < 0) yield break;
        var token = new StringBuilder();
        for (int i = colon + 2; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == ' ') { token.Append(' '); i++; }
            else if (char.IsWhiteSpace(text[i]))
            {
                if (token.Length > 0) yield return token.ToString();
                token.Clear();
            }
            else token.Append(text[i]);
        }

        if (token.Length > 0) yield return token.ToString();
    }

    /// <summary>
    /// El .ino.cpp que empieza por <c>#include "prefijo.h"</c> (la cabecera precompilada de las primeras líneas) y sigue igual, con
    /// su <c>#line</c>; null si no está la cabecera de esas líneas y esa orden.
    /// </summary>
    private static string? PrecompiledSource(string work, string cpp, string? cwd, string[] args)
    {
        if (PrecompilablePrefix(cpp) is not var (cut, key)) return null;
        string keyFile = Path.Combine(work, "prefijo.clave");
        if (!File.Exists(Path.Combine(work, "prefijo.h.gch")) || !File.Exists(keyFile) || File.ReadAllText(keyFile) != PrecompiledStamp(work, PrecompiledKey(key, args), cwd)) return null;
        string[] lines = cpp.Split('\n');
        string source = Path.Combine(work, Path.GetFileName(args[^3]));
        File.WriteAllText(source, $"#include \"prefijo.h\"\n#line {cut - 1} {lines[1]["#line 1 ".Length..]}\n" + string.Join('\n', lines[cut..]));
        return source;
    }

    private static readonly HashSet<string> s_precompiling = [];

    /// <summary>
    /// La marca de una cabecera que no se pudo hacer: las líneas y la orden y la huella de los encabezados que leyó el compilador del
    /// sketch en la compilación completa (su <c>.d</c>, de <c>-MMD</c>), para que un cambio en uno de ellos la reintente.
    /// </summary>
    private static string FailedKey(string work, string wanted, string? cwd, string[] args) =>
        "fallo " + wanted + "\n" + DependencyStamp(Path.ChangeExtension(args[^1], ".d"), work, cwd, args[^3]);

    /// <summary>
    /// Precompila de fondo el principio del .ino.cpp (~5 s de una CPU) si cambió, para la próxima compilación rápida; no espera.
    /// Si falla, no se vuelve a intentar con las mismas líneas y encabezados.
    /// </summary>
    public static Task? StartPrecompiledHeader(string work, string cpp, string? cwd, string[] args)
    {
        if (PrecompilablePrefix(cpp) is not var (cut, key)) return null;
        string keyFile = Path.Combine(work, "prefijo.clave"), wanted = PrecompiledKey(key, args);
        if (File.Exists(keyFile) && File.ReadAllText(keyFile) is var done && (done == PrecompiledStamp(work, wanted, cwd) || done == FailedKey(work, wanted, cwd, args))) return null;
        lock (s_precompiling) if (!s_precompiling.Add(work)) return null;
        string header = string.Join('\n', cpp.Split('\n')[..cut]) + "\n";
        return Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(work);
                string next = Path.Combine(work, "prefijo-nuevo.h");
                File.WriteAllText(next, header);
                // -MD -MF: la lista de todo lo que leyó, para que un encabezado que cambie (el del núcleo, el de una biblioteca) la invalide.
                string[] pch = [args[0], "-x", "c++-header", .. args[1..^3].Where(a => a is not "-MMD" and not "-c"), "-MD", "-MF", Path.ChangeExtension(next, ".d"), next, "-o", next + ".gch"];
                var (_, err, exit) = await RunCompilerAsync(pch[0], pch[1..], cwd, CancellationToken.None).ConfigureAwait(false);
                if (exit == 0 && err.Trim().Length == 0 && File.Exists(Path.ChangeExtension(next, ".d")))
                {
                    File.Move(next, Path.Combine(work, "prefijo.h"), overwrite: true);
                    File.Move(next + ".gch", Path.Combine(work, "prefijo.h.gch"), overwrite: true);
                    File.Move(Path.ChangeExtension(next, ".d"), Path.Combine(work, "prefijo.d"), overwrite: true);
                    File.WriteAllText(keyFile, PrecompiledStamp(work, wanted, cwd) ?? FailedKey(work, wanted, cwd, args));
                }
                else
                {
                    File.WriteAllText(keyFile, FailedKey(work, wanted, cwd, args));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Trace.WriteLine($"Unicomp: no se precompiló la cabecera del sketch: {e.Message}");
            }
            finally
            {
                lock (s_precompiling) s_precompiling.Remove(work);
            }
        });
    }

    /// <summary>
    /// Si una orden de herramienta (no <c>cmd</c>) ya está hecha, como en make: su salida (lo que sigue a <c>-o</c>, o el último
    /// argumento) es más nueva que todos los archivos de entrada que nombra, y nombra alguno. Con la estación se salta
    /// <c>gen_esp32part</c> (la tabla de particiones no cambió); el enlace, la imagen y el tamaño leen archivos nuevos y corren siempre.
    /// </summary>
    public static bool UpToDate(string[] argv)
    {
        if (argv[0] == "cmd") return false;
        int o = Array.IndexOf(argv, "-o");
        string output = o > 0 && o + 1 < argv.Length ? argv[o + 1] : argv[^1];
        if (!File.Exists(output)) return false;
        var inputs = argv.Skip(1).Where((a, i) => a != output && Path.IsPathFullyQualified(a) && File.Exists(a)).ToList();
        DateTime made = File.GetLastWriteTimeUtc(output);
        return inputs.Count > 0 && inputs.All(i => File.GetLastWriteTimeUtc(i) < made);
    }

    private static long SumSections(string output, string pattern)
    {
        var re = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        long sum = 0;
        foreach (string line in output.Split('\n'))
            foreach (Match m in re.Matches(line.TrimEnd('\r')))
                if (m.Groups.Count > 1 && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long v)) sum += v;
        return sum;
    }

    private static async Task<List<string>?> TagsAsync(string[] ctags, string work, string file, string text, CancellationToken cancel)
    {
        Directory.CreateDirectory(work);
        string path = Path.Combine(work, file);
        File.WriteAllText(path, text);
        // La última es el archivo que leyó arduino-cli (sin comillas: una ruta con espacios llega partida).
        int end = Array.IndexOf(ctags, "--line-directives");
        var (stdout, _, exit) = await RunProcessAsync(ctags[0], [.. end > 0 ? ctags[1..(end + 1)] : ctags[1..^1], path], null, cancel).ConfigureAwait(false);
        return exit == 0 ? [.. stdout.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0)] : null;
    }

    /// <summary>Las líneas de preprocesador del sketch: si cambian (un #include, un #define), puede cambiar todo y compila arduino-cli.</summary>
    public static IEnumerable<string> Directives(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('#'));

    /// <summary>
    /// El .ino.cpp nuevo a partir del que hizo arduino-cli con el .ino anterior: mismas líneas de cabecera, mismos prototipos en el
    /// mismo sitio (antes de la primera función), con sus <c>#line</c> movidos a donde quedan las funciones en el .ino nuevo. Vale
    /// si las etiquetas de ctags de los dos .ino son las mismas salvo el número de línea (las de funciones, con su línea de código
    /// entera; las de variables, sin ella). Null si no.
    /// shortcut: ctags corre sobre el .ino sin preprocesar; con las directivas iguales solo difiere si una macro de una línea normal
    /// crea o quita una función; entonces falta (o sobra) un prototipo y, si hace falta, el compilador falla y compila arduino-cli.
    /// </summary>
    public static string? RemapPrototypes(string oldCpp, string oldIno, string newIno, IReadOnlyList<string> oldTags, IReadOnlyList<string> newTags)
    {
        string[] c = oldCpp.Split('\n'), o = oldIno.Split('\n'), n = newIno.Split('\n');
        if (c.Length < 2 || !c[1].StartsWith("#line 1 ", StringComparison.Ordinal)) return null;
        string file = c[1]["#line 1 ".Length..];
        if (oldTags.Count != newTags.Count || !oldTags.Select(TagKey).SequenceEqual(newTags.Select(TagKey))) return null;
        var lines = new Dictionary<int, int>();
        for (int t = 0; t < oldTags.Count; t++)
            if (TagLine(oldTags[t]) is int before && TagLine(newTags[t]) is int after) lines.TryAdd(before, after);

        int p = 0;
        while (p < o.Length && 2 + p < c.Length && c[2 + p] == o[p]) p++;
        var block = new List<(int Line, string Prototype)>();
        int j = 2 + p;
        if (j == c.Length)
        {
            if (p != o.Length) return null;
        }
        else
        {
            while (true)
            {
                if (j >= c.Length || !c[j].StartsWith("#line ", StringComparison.Ordinal) || !c[j].EndsWith(" " + file, StringComparison.Ordinal)
                    || !int.TryParse(c[j].AsSpan(6, c[j].Length - 7 - file.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int at)) return null;
                if (at == p + 1 && c.Length - (j + 1) == o.Length - p && c.AsSpan(j + 1).SequenceEqual(o.AsSpan(p))) break;
                if (j + 1 >= c.Length) return null;
                block.Add((at, c[j + 1]));
                j += 2;
            }
        }

        var cpp = new StringBuilder();
        cpp.Append(c[0]).Append('\n').Append(c[1]).Append('\n');
        if (j == c.Length)
        {
            cpp.Append(newIno);
            return cpp.ToString();
        }

        if (!lines.TryGetValue(p + 1, out int first) || first - 1 > n.Length) return null;
        foreach (string line in n.AsSpan(0, first - 1)) cpp.Append(line).Append('\n');
        foreach (var (at, prototype) in block)
        {
            if (!lines.TryGetValue(at, out int moved)) return null;
            cpp.Append(CultureInfo.InvariantCulture, $"#line {moved} {file}\n").Append(prototype).Append('\n');
        }
        cpp.Append(CultureInfo.InvariantCulture, $"#line {first} {file}\n").AppendJoin('\n', n.AsSpan(first - 1).ToArray());
        return cpp.ToString();
    }

    // Una etiqueta de ctags (nombre, archivo, patrón, campos) sin su archivo ni su línea; el patrón solo cuenta en funciones y prototipos.
    private static string TagKey(string tag)
    {
        string[] f = tag.Split('\t');
        bool code = f.Any(x => x is "kind:function" or "kind:prototype");
        return string.Join('\t', f.Where((x, i) => i != 1 && (i != 2 || code) && !x.StartsWith("line:", StringComparison.Ordinal)));
    }

    private static int? TagLine(string tag) =>
        tag.Split('\t').FirstOrDefault(x => x.StartsWith("line:", StringComparison.Ordinal)) is { } l && int.TryParse(l.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int v) ? v : null;

    /// <summary>
    /// Una orden tal como la escribe arduino-cli con <c>-v</c> (cada argumento con espacios, comillas o barras entre comillas y con
    /// <c>\\</c> y <c>\"</c> escapados), partida en argumentos; null si la línea no es una orden (el primer argumento no es
    /// <c>cmd</c> ni un archivo que exista).
    /// </summary>
    public static string[]? Command(string line)
    {
        var args = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            if (line[i] == ' ') { i++; continue; }
            var arg = new StringBuilder();
            if (line[i] == '"')
            {
                for (i++; i < line.Length && line[i] != '"'; i++)
                {
                    if (line[i] == '\\' && i + 1 < line.Length && line[i + 1] is '\\' or '"') i++;
                    arg.Append(line[i]);
                }
                if (i >= line.Length) return null;
                i++;
            }
            else
            {
                while (i < line.Length && line[i] != ' ') arg.Append(line[i++]);
            }
            args.Add(arg.ToString());
        }
        if (args.Count == 0) return null;
        bool tool = args[0] == "cmd" || (args[0].IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathFullyQualified(args[0]) && (File.Exists(args[0]) || File.Exists(args[0] + ".exe")));
        return tool ? [.. args] : null;
    }

    /// <summary>La salida de arduino-cli sin lo que añade <c>-v</c>: lo que sigue a la última orden (el tamaño), como sin él.</summary>
    public static string QuietOutput(string verbose)
    {
        var lines = verbose.Split('\n');
        int last = Array.FindLastIndex(lines, l => Command(l.TrimEnd('\r')) is not null);
        return string.Join('\n', lines.Skip(last + 1));
    }
}
