using System.Diagnostics;
using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Code;
using Unicomp.Core.Editor;
using Xunit.Abstractions;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// §8.3, «compilar la estación (incremental) en &lt; 10 s»: la compilación rápida de <see cref="ArduinoCli"/> (el .ino.cpp con los
/// prototipos de arduino-cli movidos de línea, el .o del sketch y el enlace con las órdenes de la última compilación completa).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class CompilacionRapidaTests(ITestOutputHelper output)
{
    private const string P = "\"C:\\\\s\\\\s.ino\"";

    private static string Tag(string name, int line, string code, string kind = "function", string signature = "()", string type = "void") =>
        kind == "function" ? $"{name}\tC:\\t\\x.cpp\t/^{code}$/;\"\tkind:function\tline:{line}\tsignature:{signature}\treturntype:{type}"
            : $"{name}\tC:\\t\\x.cpp\t/^{code}$/;\"\tkind:{kind}\tline:{line}";

    [Fact]
    public void La_orden_de_arduino_cli_se_parte_como_la_escribe()
    {
        Assert.Equal(["cmd", "/c", "copy", "/y", @"D:\a b\x.bin", @"C:\y"], ArduinoCli.Command(@"cmd /c copy /y ""D:\\a b\\x.bin"" ""C:\\y""")!);
        Assert.Equal(["cmd", "-w", "-DARDUINO_BOARD=\"NODEMCU_32S\""],
            ArduinoCli.Command(@"cmd -w ""-DARDUINO_BOARD=\""NODEMCU_32S\""""")!);
        // Lo que no es una orden: la salida de las herramientas y lo que escribe arduino-cli.
        Assert.Null(ArduinoCli.Command("esptool v5.3.1"));
        Assert.Null(ArduinoCli.Command("Linking everything together..."));
        Assert.Null(ArduinoCli.Command(@"""C:\\no\\existe.exe"" -c"));
        Assert.Null(ArduinoCli.Command(@"cmd /c ""sin cerrar"));
        Assert.Equal("Sketch uses 10 bytes.\nGlobal variables use 2 bytes.",
            ArduinoCli.QuietOutput("Compiling sketch...\ncmd /c echo hola\nUsing library Wire\ncmd /c type nul\nSketch uses 10 bytes.\nGlobal variables use 2 bytes."));
    }

    [Fact]
    public void Los_prototipos_se_mueven_con_las_funciones()
    {
        const string oldIno = "#include <Wire.h>\nint a = 1;\nvoid setup() {\n}\nvoid loop() { f(); }\nint f() { return a; }\n";
        string oldCpp = $"#include <Arduino.h>\n#line 1 {P}\n#include <Wire.h>\nint a = 1;\n#line 3 {P}\nvoid setup();\n#line 5 {P}\nvoid loop();\n" +
                        $"#line 6 {P}\nint f();\n#line 3 {P}\nvoid setup() {{\n}}\nvoid loop() {{ f(); }}\nint f() {{ return a; }}\n";
        string[] oldTags = [Tag("a", 2, "int a = 1;", "variable"), Tag("setup", 3, "void setup() {"), Tag("loop", 5, "void loop() { f(); }"), Tag("f", 6, "int f() { return a; }", type: "int")];

        // Una línea más dentro de setup y otro valor de la variable global: setup no se mueve, loop y f bajan una.
        const string newIno = "#include <Wire.h>\nint a = 2;\nvoid setup() {\n  delay(1);\n}\nvoid loop() { f(); }\nint f() { return a; }\n";
        string[] newTags = [Tag("a", 2, "int a = 2;", "variable"), Tag("setup", 3, "void setup() {"), Tag("loop", 6, "void loop() { f(); }"), Tag("f", 7, "int f() { return a; }", type: "int")];
        Assert.Equal($"#include <Arduino.h>\n#line 1 {P}\n#include <Wire.h>\nint a = 2;\n#line 3 {P}\nvoid setup();\n#line 6 {P}\nvoid loop();\n" +
                     $"#line 7 {P}\nint f();\n#line 3 {P}\nvoid setup() {{\n  delay(1);\n}}\nvoid loop() {{ f(); }}\nint f() {{ return a; }}\n",
            ArduinoCli.RemapPrototypes(oldCpp, oldIno, newIno, oldTags, newTags));
        // Con el .ino de antes sale el .ino.cpp de arduino-cli tal cual.
        Assert.Equal(oldCpp, ArduinoCli.RemapPrototypes(oldCpp, oldIno, oldIno, oldTags, oldTags));

        // Otra firma, una función nueva o un .ino.cpp que no es el de ese .ino: no se sabe, compila arduino-cli.
        Assert.Null(ArduinoCli.RemapPrototypes(oldCpp, oldIno, newIno, oldTags, [.. newTags[..3], Tag("f", 7, "int f() { return a + 1; }", type: "int")]));
        Assert.Null(ArduinoCli.RemapPrototypes(oldCpp, oldIno, newIno, oldTags, [.. newTags, Tag("g", 9, "void g() {")]));
        Assert.Null(ArduinoCli.RemapPrototypes(oldCpp, oldIno.Replace("a = 1", "a = 3", StringComparison.Ordinal), newIno, oldTags, newTags));
        Assert.Null(ArduinoCli.RemapPrototypes(oldCpp.Replace("#line 5 ", "#line 4 ", StringComparison.Ordinal), oldIno, newIno, oldTags, newTags));

        // Sin funciones no hay prototipos: el .ino va entero tras la cabecera.
        Assert.Equal($"#include <Arduino.h>\n#line 1 {P}\nint b;\n", ArduinoCli.RemapPrototypes($"#include <Arduino.h>\n#line 1 {P}\nint a;\n", "int a;\n", "int b;\n", [], []));
        Assert.NotEqual(ArduinoCli.Directives(oldIno), ArduinoCli.Directives(oldIno.Replace("Wire", "SPI", StringComparison.Ordinal)));
    }

    [Fact]
    public void Una_orden_con_la_salida_mas_nueva_que_sus_entradas_no_se_repite()
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-rapida-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string File_(string name, int minutes)
            {
                string path = Path.Combine(dir, name);
                File.WriteAllText(path, name);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(minutes));
                return path;
            }

            string tool = File_("gen.exe", -10), csv = File_("p.csv", -5), bin = File_("p.bin", -1), elf = File_("a.elf", 0), image = File_("a.bin", -3);
            Assert.True(ArduinoCli.UpToDate([tool, "-q", csv, bin]));
            // La imagen sale del ELF recién enlazado: se repite, aunque el ELF sea el último argumento.
            Assert.False(ArduinoCli.UpToDate([tool, "elf2image", "-o", image, elf]));
            // Sin entradas (el tamaño), sin la salida, o por cmd: siempre.
            Assert.False(ArduinoCli.UpToDate([tool, "-A", elf]));
            Assert.False(ArduinoCli.UpToDate([tool, "-q", csv, Path.Combine(dir, "no-esta.bin")]));
            Assert.False(ArduinoCli.UpToDate(["cmd", "/c", "copy", csv, bin]));
            File.SetLastWriteTimeUtc(csv, DateTime.UtcNow);
            Assert.False(ArduinoCli.UpToDate([tool, "-q", csv, bin]));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Se_precompila_el_principio_hasta_la_primera_linea_de_codigo()
    {
        string head = $"#include <Arduino.h>\n#line 1 {P}\n/*\n int x = 1; dentro del comentario\n */\n#ifndef A // uno\n#define A 0\n#endif\n#include <Wire.h>\n";
        Assert.Equal((9, $"#include <Arduino.h>\n#line 1 {P}\n\n\n\n#ifndef A\n#define A 0\n#endif\n#include <Wire.h>"),
            ArduinoCli.PrecompilablePrefix(head + "int y = 2;\nvoid setup() {}\n"));
        // Un #if que sigue abierto en la primera línea de código se deja fuera; una macro de dos líneas entra entera.
        Assert.Equal(9, ArduinoCli.PrecompilablePrefix(head + "#if A\nint y;\n#endif\n")?.Lines);
        Assert.Equal(11, ArduinoCli.PrecompilablePrefix(head + "#define B \\\n  1\nint y;\n")?.Lines);
        Assert.Null(ArduinoCli.PrecompilablePrefix($"#include <Arduino.h>\n#line 1 {P}\nint y;\n"));
    }

    [QemuFact]
    public async Task La_estacion_recompila_un_cambio_de_una_linea_por_la_via_rapida()
    {
        string folder = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "rapida", "estacion_meteo");
        Directory.CreateDirectory(folder);
        foreach (string f in Directory.EnumerateFiles(QemuBench.Sketch!)) File.Copy(f, Path.Combine(folder, Path.GetFileName(f)), overwrite: true);
        string ino = Path.Combine(folder, "estacion_meteo.ino"), original = File.ReadAllText(ino);
        string build = ArduinoCli.IdeBuildFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "arduino"), folder);
        if (Directory.Exists(Path.Combine(build, "unicomp-rapida"))) Directory.Delete(Path.Combine(build, "unicomp-rapida"), recursive: true);
        var toolchain = ArduinoToolchain.Detect()!;
        string cache = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "rapida-cache");
        var cli = new ArduinoCli(toolchain.Cli, cache) { ConfigFile = toolchain.ConfigFile, UseDaemon = true };
        const string fqbn = "esp32:esp32:nodemcu-32s";

        var clock = Stopwatch.StartNew();
        var (full, _) = await cli.CompileAsync(folder, fqbn);
        output.WriteLine($"completa (daemon): {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.True(full.Success && !full.Quick, full.Error);
        // Lo que tarda en editar: la cabecera precompilada se hace de fondo tras la compilación completa.
        string work = Path.Combine(build, "unicomp-rapida"), key = Path.Combine(work, "prefijo.clave");
        clock.Restart();
        while (!File.Exists(key) && clock.Elapsed < TimeSpan.FromMinutes(2)) await Task.Delay(200);
        output.WriteLine($"cabecera precompilada: {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.False(File.ReadAllText(key).StartsWith("fallo", StringComparison.Ordinal));

        // Una línea nueva dentro de setup() que se ve por el serie: todo lo de debajo baja una línea, y con ello los #line de sus prototipos.
        string nl = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        const string Begin = "  Serial.begin(115200);";
        Assert.Contains(Begin + nl, original, StringComparison.Ordinal);
        File.WriteAllText(ino, original.Replace(Begin + nl, Begin + nl + "  Serial.println(\"# compilado por la via rapida\");" + nl, StringComparison.Ordinal));
        CompileReport quick;
        string log;
        // Si las dos con la cabecera precompilada fallan («PCH allocation failure») gana la de sin ella y la cabecera se rehace: otra vez.
        for (int attempt = 0; ; attempt++)
        {
            clock.Restart();
            (quick, log) = await cli.CompileAsync(folder, fqbn);
            output.WriteLine($"rápida con la cabecera precompilada: {clock.Elapsed.TotalSeconds:0.0} s; {log}");
            Assert.True(quick.Success && quick.Quick, quick.Error);
            if (log.Contains("(con cabecera precompilada)", StringComparison.Ordinal) || attempt == 3) break;
            clock.Restart();
            while ((!File.Exists(key) || File.ReadAllText(key).StartsWith("fallo", StringComparison.Ordinal)) && clock.Elapsed < TimeSpan.FromMinutes(2)) await Task.Delay(200);
        }
        Assert.Contains("(con cabecera precompilada)", log, StringComparison.Ordinal);
        string cpp = Path.Combine(build, "sketch", "estacion_meteo.ino.cpp"), elf = Path.Combine(build, "estacion_meteo.ino.elf");
        string strippedWithHeader = Stripped(build, elf, "con-cabecera");
        string imageWithHeader = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "rapida", "con-cabecera.bin");
        File.Copy(Path.Combine(build, "estacion_meteo.ino.merged.bin"), imageWithHeader, overwrite: true);

        // Lo mismo sin ella (una clave que no casa).
        File.WriteAllText(key, "otra");
        clock.Restart();
        var (bare, _) = await cli.CompileAsync(folder, fqbn);
        output.WriteLine($"rápida sin la cabecera precompilada: {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.True(bare.Success && bare.Quick, bare.Error);
        string quickCpp = File.ReadAllText(cpp);
        byte[] quickImage = File.ReadAllBytes(Path.Combine(build, "estacion_meteo.ino.merged.bin"));

        // arduino-cli, con lo mismo, deja el mismo .ino.cpp, la misma imagen y el mismo tamaño; con la cabecera precompilada solo
        // cambia la información de depuración (el ELF sin ella es el mismo byte a byte).
        File.Delete(Path.Combine(work, "receta.txt"));
        File.Delete(cpp + ".o");
        var plain = new ArduinoCli(toolchain.Cli, cache) { ConfigFile = toolchain.ConfigFile };
        var (again, _) = await plain.CompileAsync(folder, fqbn);
        Assert.True(again.Success && !again.Quick, again.Error);
        Assert.Equal(File.ReadAllText(cpp), quickCpp);
        Assert.True(File.ReadAllBytes(Path.Combine(build, "estacion_meteo.ino.merged.bin")).AsSpan().SequenceEqual(quickImage), "la imagen de la vía rápida no es la de arduino-cli");
        Assert.Equal(again.Size, quick.Size);
        Assert.True(File.ReadAllBytes(Stripped(build, elf, "arduino")).AsSpan().SequenceEqual(File.ReadAllBytes(strippedWithHeader)), "con la cabecera precompilada cambió algo más que la depuración");

        // La imagen de la vía rápida con la cabecera precompilada, en el ESP32 emulado con la estación: arranca e imprime la línea nueva.
        using (var host = new ModuleMcuHost(() => QemuBench.Module))
        {
            host.Load("M1", imageWithHeader, Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "flash-rapida"), ArduinoCli.SoftApPassword(folder));
            using var live = new LiveSimulation(QemuBench.Catalog) { Micros = host };
            live.Set(QemuBench.Station());
            QemuBench.UntilFrames(live, "M1", 1);
            Assert.Contains("# compilado por la via rapida", live.Serial("M1"), StringComparison.Ordinal);
            Assert.Null(host.Micro("M1")!.Fault);
        }

        // Una función nueva cambia los prototipos: compila arduino-cli (y deja otra vez la receta).
        File.AppendAllText(ino, "\nint nueva() { return 1; }\n");
        var (added, _) = await cli.CompileAsync(folder, fqbn);
        Assert.True(added.Success && !added.Quick, added.Error);

        // Un error dentro de setup(), como el de la autoprueba: lo cuenta arduino-cli, con su línea.
        string good = File.ReadAllText(ino);
        File.WriteAllText(ino, good.Replace(Begin + nl, Begin + " int x = ;" + nl, StringComparison.Ordinal));
        var (broken, _) = await cli.CompileAsync(folder, fqbn);
        Assert.False(broken.Success);
        Assert.Contains(broken.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && Path.GetFileName(d.File) == "estacion_meteo.ino");
        // Arreglarlo vuelve por la vía rápida: la compilación que falló no se llevó la receta.
        File.WriteAllText(ino, good);
        clock.Restart();
        var (repaired, repairedLog) = await cli.CompileAsync(folder, fqbn);
        output.WriteLine($"arreglado: {clock.Elapsed.TotalSeconds:0.0} s; {repairedLog}");
        Assert.True(repaired.Success && repaired.Quick, repaired.Error);
        ArduinoDaemon.CloseAll();
    }

    /// <summary>Una copia del ELF sin la información de depuración (objcopy de la misma cadena que compiló).</summary>
    private static string Stripped(string build, string elf, string tag)
    {
        using var db = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(build, "compile_commands.json")));
        string gpp = db.RootElement[0].GetProperty("arguments")[0].GetString()!;
        string objcopy = Path.Combine(Path.GetDirectoryName(gpp)!, Path.GetFileName(gpp).Replace("g++", "objcopy", StringComparison.Ordinal));
        string output = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "rapida", $"sin-depuracion-{tag}.elf");
        using var p = Process.Start(new ProcessStartInfo(objcopy, ["--strip-debug", elf, output]) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return output;
    }
}
