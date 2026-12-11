// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Code;
using Unicomp.App.Views.Bench.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;

namespace Unicomp.App.Tests.Micros;

/// <summary>F1.6–F1.7 sin QEMU ni compilador: dónde está arduino-cli, la caché por contenido, lo que se lee de su JSON y del serie, y los textos de la pestaña Micro.</summary>
[SupportedOSPlatform("windows")]
public sealed class ArduinoCliTests : IDisposable
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "unicomp-cli-" + Guid.NewGuid().ToString("N"));

    public ArduinoCliTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Touch(params string[] parts)
    {
        string path = Path.Combine([_folder, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    [Fact]
    public void Arduino_cli_se_busca_en_Preferencias_en_el_IDE_y_en_el_PATH()
    {
        string pf = Path.Combine(_folder, "pf"), local = Path.Combine(_folder, "local"), bin = Path.Combine(_folder, "bin");
        string ide = Path.Combine("Arduino IDE", "resources", "app", "lib", "backend", "resources", "arduino-cli.exe");
        Assert.Null(ArduinoCli.Find(null, pf, local, bin));
        string onPath = Touch("bin", "arduino-cli.exe");
        Assert.Equal(onPath, ArduinoCli.Find(null, pf, local, $"{Path.Combine(_folder, "nada")};\"{bin}\""));
        string user = Touch("local", "Programs", ide);
        Assert.Equal(user, ArduinoCli.Find(null, pf, local, bin));
        string all = Touch("pf", ide);
        Assert.Equal(all, ArduinoCli.Find(null, pf, local, bin));
        string mine = Touch("mio", "arduino-cli.exe");
        Assert.Equal(mine, ArduinoCli.Find(Path.Combine(_folder, "mio"), pf, local, bin));
        Assert.Equal(mine, ArduinoCli.Find(mine, pf, local, bin));
        Assert.Equal(all, ArduinoCli.Find(Path.Combine(_folder, "no-existe"), pf, local, bin));
    }

    [Fact]
    public void La_placa_de_cada_ESP32_y_la_carpeta_del_sketch()
    {
        Assert.Equal("esp32:esp32:nodemcu-32s", ArduinoCli.Fqbn(Catalog.Get("NodeMCU_32S")));
        Assert.Equal("esp32:esp32:esp32", ArduinoCli.Fqbn(Catalog.Get("ESP32_DevKit_38P")));
        string ino = Touch("blink", "blink.ino");
        Assert.Equal(Path.Combine(_folder, "blink"), ArduinoCli.SketchFolder(ino));
        Assert.Equal(Path.Combine(_folder, "blink"), ArduinoCli.SketchFolder(Path.Combine(_folder, "blink") + "\\"));
    }

    [Fact]
    public async Task La_cache_sigue_al_contenido_del_sketch_y_no_a_build()
    {
        string ino = Touch("blink", "blink.ino");
        string folder = Path.GetDirectoryName(ino)!;
        string fp = ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32");
        Assert.NotEqual(fp, ArduinoCli.Fingerprint(folder, "esp32:esp32:nodemcu-32s"));
        Touch("blink", "build", "esp32.esp32.esp32", "blink.ino.bin");
        Touch("blink", ".vscode", "settings.json");
        Assert.Equal(fp, ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32"));
        File.WriteAllText(ino, "void setup() {}");
        string edited = ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32");
        Assert.NotEqual(fp, edited);
        Touch("blink", "pines.h");
        Assert.NotEqual(edited, ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32"));

        // Con la imagen de esa huella en la caché no se compila: no hace falta ni arduino-cli.
        var cli = new ArduinoCli(Path.Combine(_folder, "no-hay-cli.exe"), Path.Combine(_folder, "cache"));
        Assert.Null(cli.Cached(ino, "esp32:esp32:esp32"));
        Directory.CreateDirectory(Path.Combine(_folder, "cache"));
        string image = Path.Combine(_folder, "cache", $"blink-{ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32")}.bin");
        using (var f = File.Create(image)) f.SetLength(McuOpenOptions.FlashBytes);
        // Sin el ELF (una caché de antes de F3) no vale: el depurador lo necesita y se compila una vez.
        Assert.Null(cli.Cached(folder, "esp32:esp32:esp32"));
        File.WriteAllText(ArduinoCli.Elf(image), "");
        // Ni sin la carpeta de la que salió el ELF: gdb busca los fuentes por sus rutas de entonces.
        Assert.Null(cli.Cached(folder, "esp32:esp32:esp32"));
        File.WriteAllText(ArduinoCli.Elf(image) + ".carpeta", folder);
        Assert.Equal(folder, ArduinoCli.ElfSource(image));
        Assert.Equal(image, cli.Cached(folder, "esp32:esp32:esp32"));
        var build = await cli.BuildAsync(ino, "esp32:esp32:esp32");
        Assert.True(build.Ok && build.Cached && build.Image == image, build.Message);
        File.AppendAllText(ino, "\n");
        Assert.Null(cli.Cached(ino, "esp32:esp32:esp32"));
    }

    [Fact]
    public async Task Instalar_o_quitar_desde_el_gestor_invalida_lo_compilado()
    {
        // Un sketch compilado sin una biblioteca seguía usando su imagen vieja después de instalarla: la caché va por el contenido.
        string ino = Touch("blink", "blink.ino");
        string folder = Path.GetDirectoryName(ino)!, cache = Path.Combine(_folder, "cache");
        string fake = Path.Combine(_folder, "falso-cli.cmd");
        File.WriteAllText(fake, "@echo off\r\nexit /b 0\r\n");
        var cli = new ArduinoCli(fake, cache);
        string Image()
        {
            Directory.CreateDirectory(cache);
            string image = Path.Combine(cache, $"blink-{ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32")}.bin");
            using (var f = File.Create(image)) f.SetLength(McuOpenOptions.FlashBytes);
            File.WriteAllText(ArduinoCli.Elf(image), "");
            File.WriteAllText(ArduinoCli.Elf(image) + ".carpeta", folder);
            File.SetLastWriteTimeUtc(image, DateTime.UtcNow.AddMinutes(-1));
            return image;
        }

        string image = Image();
        Assert.Equal(image, cli.Cached(folder, "esp32:esp32:esp32"));
        // Actualizar los índices no cambia lo instalado.
        Assert.True((await cli.UpdateIndexesAsync()).Ok);
        Assert.Equal(image, cli.Cached(folder, "esp32:esp32:esp32"));
        Assert.True((await cli.InstallLibraryAsync("RF24", "1.6.2")).Ok);
        Assert.Null(cli.Cached(folder, "esp32:esp32:esp32"));
        // Lo compilado después vale otra vez; quitar una plataforma lo invalida igual.
        File.SetLastWriteTimeUtc(Image(), DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(image, cli.Cached(folder, "esp32:esp32:esp32"));
        File.SetLastWriteTimeUtc(image, DateTime.UtcNow.AddMinutes(-1));
        Assert.True((await cli.UninstallPlatformAsync("esp32:esp32")).Ok);
        Assert.Null(cli.Cached(folder, "esp32:esp32:esp32"));
    }

    [Fact]
    public void Lo_instalado_fuera_de_Unicomp_tambien_invalida_lo_compilado()
    {
        // Desde el Arduino IDE o con arduino-cli a mano no pasa por el gestor: se ve en la fecha de las carpetas donde se instala.
        string ino = Touch("blink", "blink.ino");
        string folder = Path.GetDirectoryName(ino)!, cache = Path.Combine(_folder, "cache");
        string data = Path.Combine(_folder, "datos"), user = Path.Combine(_folder, "bloc");
        string arch = Path.Combine(data, "packages", "esp32", "hardware", "esp32"), libraries = Path.Combine(user, "libraries");
        Directory.CreateDirectory(Path.Combine(arch, "3.3.12"));
        Directory.CreateDirectory(Path.Combine(libraries, "RF24"));
        string config = Path.Combine(_folder, "arduino-cli.yaml");
        File.WriteAllText(config, $"board_manager:\n    additional_urls: []\ndirectories:\n    data: {data}\n    user: \"{user}\"\nlocale: es\n");
        var past = DateTime.UtcNow.AddHours(-1);
        foreach (string dir in ArduinoCli.InstalledFolders(config)) Directory.SetLastWriteTimeUtc(dir, past);
        Assert.Contains(arch, ArduinoCli.InstalledFolders(config));
        Assert.Contains(Path.Combine(libraries, "RF24"), ArduinoCli.InstalledFolders(config));

        var cli = new ArduinoCli("no-hay-cli.exe", cache) { ConfigFile = config };
        Directory.CreateDirectory(cache);
        string image = Path.Combine(cache, $"blink-{ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32")}.bin");
        using (var f = File.Create(image)) f.SetLength(McuOpenOptions.FlashBytes);
        File.WriteAllText(ArduinoCli.Elf(image), "");
        File.WriteAllText(ArduinoCli.Elf(image) + ".carpeta", folder);
        void Built() => File.SetLastWriteTimeUtc(image, DateTime.UtcNow.AddMinutes(-1));
        Built();
        Assert.Equal(image, cli.Cached(folder, "esp32:esp32:esp32"));

        // Una biblioteca nueva en el bloc.
        Directory.CreateDirectory(Path.Combine(libraries, "Adafruit_BMP280"));
        Assert.Null(cli.Cached(folder, "esp32:esp32:esp32"));
        foreach (string dir in ArduinoCli.InstalledFolders(config)) Directory.SetLastWriteTimeUtc(dir, past);
        Assert.Equal(image, cli.Cached(folder, "esp32:esp32:esp32"));

        // Una versión nueva de la plataforma.
        Built();
        Directory.CreateDirectory(Path.Combine(arch, "3.4.0"));
        Assert.Null(cli.Cached(folder, "esp32:esp32:esp32"));
        foreach (string dir in ArduinoCli.InstalledFolders(config)) Directory.SetLastWriteTimeUtc(dir, past);

        // Una biblioteca actualizada en su sitio (archivos nuevos dentro).
        File.WriteAllText(Path.Combine(libraries, "RF24", "library.properties"), "version=1.6.3");
        Assert.Null(cli.Cached(folder, "esp32:esp32:esp32"));
    }

    /// <summary>Ucrev4, hallazgo 2: una huella que otro proceso tiene abierta o acaba de borrar descarta la caché, no lanza.</summary>
    [Fact]
    public void Una_huella_que_no_se_puede_leer_descarta_la_imagen_en_vez_de_lanzar()
    {
        string ino = Touch("blink", "blink.ino");
        string folder = Path.GetDirectoryName(ino)!, cache = Path.Combine(_folder, "arduino");
        string build = ArduinoCli.IdeBuildFolder(cache, folder);
        Directory.CreateDirectory(Path.GetDirectoryName(ArduinoCli.ImageStampFile(build))!);
        using (var f = File.Create(Path.Combine(build, "blink.ino.merged.bin"))) f.SetLength(McuOpenOptions.FlashBytes);
        File.WriteAllText(Path.Combine(build, "build.options.json"),
            $$"""{"fqbn": "esp32:esp32:esp32", "customBuildProperties": "", "sketchLocation": "{{folder.Replace("\\", "\\\\", StringComparison.Ordinal)}}"}""");
        File.WriteAllText(ArduinoCli.ImageStampFile(build), ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32"));
        Assert.NotNull(ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
        using var held = new FileStream(ArduinoCli.ImageStampFile(build), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Null(ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
    }

    [Fact]
    public void Lo_compilado_vale_si_la_huella_de_la_imagen_es_la_del_contenido_del_sketch()
    {
        string ino = Touch("blink", "blink.ino");
        string folder = Path.GetDirectoryName(ino)!, cache = Path.Combine(_folder, "arduino");
        string build = ArduinoCli.IdeBuildFolder(cache, folder);
        Assert.Equal(Path.Combine(cache, "sketches", "08F62613A9437FE3AE941C140E3559E1"),
            ArduinoCli.IdeBuildFolder(cache, @"D:\cosas uni\Sensores\estacion_meteorologica\firmware\estacion_meteo"));
        Directory.CreateDirectory(build);
        string merged = Path.Combine(build, "blink.ino.merged.bin");
        void Options(string fqbn, string custom = "") => File.WriteAllText(Path.Combine(build, "build.options.json"),
            $$"""{"fqbn": "{{fqbn}}", "customBuildProperties": "{{custom}}", "sketchLocation": "{{folder.Replace("\\", "\\\\", StringComparison.Ordinal)}}"}""");
        Assert.Null(ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
        File.SetLastWriteTimeUtc(ino, DateTime.UtcNow.AddMinutes(-5));
        using (var f = File.Create(merged)) f.SetLength(McuOpenOptions.FlashBytes);
        Options("esp32:esp32:esp32");
        // Sin la huella que deja Unicomp tras compilar (la imagen de otro programa, el Arduino IDE): no se puede saber de qué fuentes es.
        Assert.Null(ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
        void Stamp() => File.WriteAllText(ArduinoCli.ImageStampFile(build), ArduinoCli.Fingerprint(folder, "esp32:esp32:esp32"));
        Directory.CreateDirectory(Path.GetDirectoryName(ArduinoCli.ImageStampFile(build))!);
        Stamp();
        Assert.Equal(merged, ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
        Assert.Null(ArduinoCli.IdeBuild(folder, "esp32:esp32:nodemcu-32s", cache));
        Options("esp32:esp32:esp32", "build.extra_flags=-DUSAR_E01=1");
        Assert.Null(ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
        Options("esp32:esp32:esp32");
        // Editado después de compilar (aunque su fecha sea de antes: una copia restaurada): hay que volver a compilar.
        File.AppendAllText(ino, "// cambio\n");
        File.SetLastWriteTimeUtc(ino, DateTime.UtcNow.AddMinutes(-10));
        Assert.Null(ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
        // La imagen reescrita después de la huella (otro programa compiló encima) ya no es de esa huella.
        Stamp();
        Assert.Equal(merged, ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
        File.SetLastWriteTimeUtc(merged, DateTime.UtcNow.AddMinutes(5));
        Assert.Null(ArduinoCli.IdeBuild(folder, "esp32:esp32:esp32", cache));
    }

    [Fact]
    public async Task Sin_ino_con_el_nombre_de_la_carpeta_no_se_compila()
    {
        Touch("mal", "otro.ino");
        var build = await new ArduinoCli("no-importa.exe", _folder).BuildAsync(Path.Combine(_folder, "mal"), "esp32:esp32:esp32");
        Assert.False(build.Ok);
        Assert.StartsWith("No está «mal.ino»", build.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void La_clave_del_softAP_sale_del_sketch()
    {
        string folder = Path.Combine(_folder, "ap");
        Directory.CreateDirectory(folder);
        void Ino(string text) => File.WriteAllText(Path.Combine(folder, "ap.ino"), text);
        Ino("void setup() { WiFi.softAP(\"EstacionMeteo\", \"sensores26\"); }");
        Assert.Equal("sensores26", ArduinoCli.SoftApPassword(folder));
        Ino("const char *CLAVE = \"otra-clave\";\nvoid setup() { WiFi.softAP(\"Red\", CLAVE, 6); }");
        Assert.Equal("otra-clave", ArduinoCli.SoftApPassword(folder));
        Ino("#define PASS \"desde-define\"\nvoid setup() { WiFi.softAP(SSID, PASS); }");
        Assert.Equal("desde-define", ArduinoCli.SoftApPassword(folder));
        Ino("// WiFi.softAP(\"Red\", \"comentada1\");\nvoid setup() { WiFi.softAP(\"Abierta\"); }");
        Assert.Null(ArduinoCli.SoftApPassword(folder));
        Ino("void setup() { WiFi.softAP(\"Red\", \"corta\"); }");
        Assert.Null(ArduinoCli.SoftApPassword(folder));
        Ino("void setup() { WiFi.softAP(\"Red\", leerClave()); }");
        Assert.Null(ArduinoCli.SoftApPassword(folder));
        Assert.Null(ArduinoCli.SoftApPassword(Path.Combine(_folder, "no-existe")));
    }

    [Fact]
    public void Del_JSON_de_arduino_cli_salen_la_carpeta_el_tamano_y_el_error()
    {
        const string ok = """
            {"compiler_out":"El Sketch usa 962356 bytes (73%) del espacio.\n","compiler_err":"",
             "builder_result":{"build_path":"C:\\b\\08F6","executable_sections_size":[{"name":"text","size":962356,"max_size":1310720},{"name":"data","size":49888,"max_size":327680}]},"success":true}
            """;
        var r = CompileReport.Parse(ok);
        Assert.True(r.Success);
        Assert.Equal(@"C:\b\08F6", r.BuildPath);
        Assert.Equal(new SketchSize(962356, 1310720, 49888, 327680), r.Size);
        const string bad = """{"compiler_out":"","compiler_err":"C:\\s\\s.ino:3:1: error: 'x' was not declared in this scope\n","success":false}""";
        var e = CompileReport.Parse(bad);
        Assert.False(e.Success);
        Assert.Equal(@"C:\s\s.ino:3:1: error: 'x' was not declared in this scope", e.Error);
        Assert.False(CompileReport.Parse("no es json").Success);
        Assert.False(CompileReport.Parse("").Success);
        // JSON válido con otra forma: ni la raíz ni builder_result son objetos, o build_path no es un texto.
        Assert.False(CompileReport.Parse("[1, 2]").Success);
        Assert.Null(CompileReport.Parse("""{"success":true,"builder_result":"C:\\b"}""").BuildPath);
        Assert.Null(CompileReport.Parse("""{"success":true,"builder_result":{"build_path":7}}""").BuildPath);
    }
    [Fact]
    public void Las_tramas_del_serie_se_leen_por_su_encabezado()
    {
        const string text = "ets Jul 29 2019\r\n# I2C: 0x38 0x77 \n# AHT20 en 0x38\nt_ms,T_C,P_hPa\n1284,25.05,nan\n2284,25.06,1013.25\n3284,25.0";
        var s = SerialFrames.Parse(text);
        Assert.Equal(["t_ms", "T_C", "P_hPa"], s.Fields);
        Assert.Equal(["I2C: 0x38 0x77", "AHT20 en 0x38"], s.Comments);
        Assert.Equal(2, s.Frames.Count);
        Assert.True(double.IsNaN(s.Frames[0]["P_hPa"]));
        Assert.Equal((2284.0, 25.06, 1013.25), (s.Frames[1]["t_ms"], s.Frames[1]["T_C"], s.Frames[1]["P_hPa"]));
        Assert.Empty(SerialFrames.Parse("1,2,3\n").Frames);
    }

    [Fact]
    public void La_pestana_Micro_dice_el_programa_el_estado_y_el_puerto()
    {
        Assert.Equal("El montaje no tiene ningún ESP32.", SerialMonitorText.Program(null, 0));
        Assert.Null(SerialMonitorText.Silent("M1", TimeSpan.FromMilliseconds(400)));
        Assert.Equal("M1 no responde (sin latido hace 3 s): «Cerrarlo» lo cierra", SerialMonitorText.Silent("M1", TimeSpan.FromSeconds(3)));
        Assert.Equal("Sin programa: elige su sketch (.ino).", SerialMonitorText.Program(null, 1));
        Assert.Equal("Programa: estacion_meteo", SerialMonitorText.Program(@"D:\f\estacion_meteo\", 1));
        Assert.Equal("Compilando… · TCP 127.0.0.1:50616 → 3333 del micro", SerialMonitorText.Status("Compilando…", 50616, true));
        Assert.Equal("", SerialMonitorText.Status(null, 50616, false));
        Assert.Equal("Micro", SerialMonitorText.Tab(null, ""));
        Assert.Equal("Micro · M1 · 2 líneas", SerialMonitorText.Tab("M1", "a\nb\n"));
        string longText = string.Concat(Enumerable.Range(0, 3000).Select(i => $"linea {i:0000}\n"));
        string shown = SerialMonitorText.Shown(longText);
        Assert.True(shown.Length <= SerialMonitorText.ShownChars);
        Assert.StartsWith("linea ", shown, StringComparison.Ordinal);
        Assert.EndsWith("linea 2999\n", shown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task El_micro_de_la_pestana_y_lo_que_hay_que_compilar_al_simular()
    {
        var c = new Circuit();
        Assert.Null(MicroBench.Target(c, Catalog, null, null));
        c.Components.Add(new ComponentInstance("R1", "Resistencia_10k"));
        c.Components.Add(new ComponentInstance("U1", "ESP32_DevKit_38P"));
        c.Components.Add(new ComponentInstance("M1", "NodeMCU_32S"));
        Assert.Equal("U1", MicroBench.Target(c, Catalog, null, "R1"));
        Assert.Equal("M1", MicroBench.Target(c, Catalog, null, "M1"));
        Assert.Equal("U1", MicroBench.Target(c, Catalog, "U1", "M1"));
        Assert.Equal("M1", MicroBench.Target(c, Catalog, "U7", "M1"));

        string ino = Touch("blink", "blink.ino");
        c.Components[2] = c.Components[2] with { Firmware = Path.GetDirectoryName(ino) };
        c.Components[1] = c.Components[1] with { Firmware = Path.Combine(_folder, "borrado") };
        using var host = new ModuleMcuHost(() => null);
        var bench = new MicroBench(host, () => Path.Combine(_folder, "no-hay-cli.exe"), _folder);
        Assert.Equal(["U1"], bench.Missing(c, Catalog));
        Assert.Equal(["M1"], bench.Stale(c, Catalog).Select(m => m.Reference));
        // Compilado y cargado: ya no hace falta; editar el sketch lo vuelve a pedir.
        string image = Path.Combine(bench.BuildCache, $"blink-{ArduinoCli.Fingerprint(Path.GetDirectoryName(ino)!, "esp32:esp32:nodemcu-32s")}.bin");
        Directory.CreateDirectory(bench.BuildCache);
        using (var f = File.Create(image)) f.SetLength(McuOpenOptions.FlashBytes);
        File.WriteAllText(ArduinoCli.Elf(image), "");
        File.WriteAllText(ArduinoCli.Elf(image) + ".carpeta", Path.GetDirectoryName(ino)!);
        var build = await bench.BuildAndLoadAsync(c.Components[2], Catalog.Get("NodeMCU_32S"));
        Assert.True(build is { Ok: true, Cached: true }, build.Message);
        Assert.Equal(image, host.Image("M1"));
        Assert.Equal(["M1"], host.Emulated(c, Catalog));
        // Otro montaje con un M1 sin ese programa (otra guía, otro documento) no hereda la imagen.
        var other = new Circuit();
        other.Components.Add(new ComponentInstance("M1", "NodeMCU_32S"));
        Assert.Empty(host.Emulated(other, Catalog));
        Assert.Empty(bench.Stale(c, Catalog));
        File.AppendAllText(ino, "// cambio\n");
        Assert.Equal(["M1"], bench.Stale(c, Catalog).Select(m => m.Reference));
    }

    [Fact]
    public async Task Sin_arduino_cli_ni_programa_lo_dice()
    {
        using var host = new ModuleMcuHost(() => null);
        var bench = new MicroBench(host, () => Path.Combine(_folder, "nada.exe"), _folder);
        var micro = new ComponentInstance("M1", "NodeMCU_32S");
        var build = await bench.BuildAndLoadAsync(micro, Catalog.Get("NodeMCU_32S"));
        Assert.Equal("M1 no tiene programa: elige su sketch (.ino) con «Programa…»", build.Message);
        if (bench.Cli is null)
        {
            build = await bench.BuildAndLoadAsync(micro with { Firmware = _folder }, Catalog.Get("NodeMCU_32S"));
            Assert.StartsWith("No encuentro arduino-cli", build.Message, StringComparison.Ordinal);
        }
    }

    private sealed class Sink : IProgress<UploadProgress>
    {
        public System.Collections.Concurrent.ConcurrentQueue<UploadProgress> Seen { get; } = new();

        public void Report(UploadProgress value) => Seen.Enqueue(value);
    }

    [Fact]
    public async Task La_subida_avisa_de_BOOT_aunque_esptool_no_acabe_la_linea_de_Connecting()
    {
        // Como esptool sin placa en modo de carga: «Connecting....» sin salto de línea durante unos 10 s (holgura sobre los 4 s del aviso, para cuando el equipo va cargado) y luego el fallo.
        string fake = Path.Combine(_folder, "falso-cli.cmd");
        File.WriteAllText(fake, "@echo off\r\n<nul set /p =Connecting....\r\nping -n 11 127.0.0.1 >nul\r\necho.\r\necho A fatal error occurred: Failed to connect to ESP32: No serial data received.\r\nexit /b 2\r\n");
        var sink = new Sink();
        var result = await new ArduinoCli(fake, _folder).UploadAsync(_folder, "esp32:esp32:nodemcu-32s", "COM9", sink);
        Assert.False(result.Ok);
        Assert.StartsWith("El ESP32 no entró en modo de carga", result.Message, StringComparison.Ordinal);
        Assert.Contains(sink.Seen, p => p.NeedsBoot && p.Line.StartsWith("Connecting", StringComparison.Ordinal));
        Assert.DoesNotContain(sink.Seen.TakeWhile(p => !p.NeedsBoot), p => p.Line.Contains("fatal", StringComparison.Ordinal));
    }

    [Fact]
    public void El_avance_de_esptool_sale_del_porcentaje()
    {
        Assert.Equal(0.37, ArduinoCli.Percent("Writing at 0x00010000... (37 %)"));
        Assert.Equal(1.0, ArduinoCli.Percent("Writing at 0x000f0000... (100 %)"));
        Assert.Null(ArduinoCli.Percent("Connecting...."));
    }

    /// <summary>
    /// Modo caos: con <c>ARDUINO_BUILD_CACHE_PATH</c> (la caché de la corrida) arduino-cli compila allí, pero Unicomp buscaba la imagen y
    /// dejaba el cerrojo en <c>%LOCALAPPDATA%</c>: rastro fuera de la carpeta del caos y una imagen que nunca encontraba.
    /// </summary>
    [Fact]
    public void La_cache_y_los_cerrojos_siguen_a_ARDUINO_BUILD_CACHE_PATH()
    {
        string cache = Path.Combine(Path.GetTempPath(), "unicomp-caos", "7", "arduino");
        Func<string, string?> env = name => name == "ARDUINO_BUILD_CACHE_PATH" ? cache : null;
        Assert.Equal(cache, ArduinoCli.ArduinoCache(env));
        string build = ArduinoCli.IdeBuildFolder(ArduinoCli.ArduinoCache(env), @"D:\x\sketch");
        Assert.StartsWith(cache + Path.DirectorySeparatorChar, ArduinoCli.CompileLockFile(build, env), StringComparison.OrdinalIgnoreCase);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(local, "arduino"), ArduinoCli.ArduinoCache(_ => null));
        Assert.StartsWith(Path.Combine(local, "Unicomp", "cerrojos"), ArduinoCli.CompileLockFile(build, _ => null), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Modo caos, semilla 103: al cerrar con una compilación en marcha, arduino-cli quedaba huérfano (no iba a ningún Job Object).
    /// Lo que lanza ArduinoCli va al suyo, con «matar al cerrar».
    /// </summary>
    [Fact]
    public async Task Lo_que_lanza_arduino_cli_muere_con_Unicomp()
    {
        var running = ArduinoCli.RunProcessAsync("cmd.exe", ["/c", "ping -n 4 127.0.0.1 > nul"], null, CancellationToken.None);
        Unicomp.App.Services.Chaos.ProcessTree.Entry? child = null;
        for (int i = 0; i < 50 && child is null; i++)
        {
            child = Unicomp.App.Services.Chaos.ProcessTree.Descendants(Environment.ProcessId).Find(p => p.Name.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase));
            if (child is null) await Task.Delay(50);
        }

        Assert.NotNull(child);
        using (var process = System.Diagnostics.Process.GetProcessById(child.Value.Id)) Assert.True(ArduinoCli.Job.Contains(process));
        await running;
    }

    /// <summary>
    /// Modo caos, semillas 101-103: arduino-cli deja en TEMP carpetas con nombre de número que solo borra si acaba bien; matado a mitad
    /// se quedaban. Cada orden lleva su TEMP propio y se borra al terminar.
    /// </summary>
    [Fact]
    public async Task Lo_que_arduino_cli_deja_en_TEMP_se_borra_al_terminar()
    {
        string name = Random.Shared.Next(100_000_000, 999_999_999).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var (_, _, exit) = await ArduinoCli.RunProcessAsync("cmd.exe", ["/c", $@"mkdir %TEMP%\{name} && echo x> %TEMP%\{name}\a.txt"], null, CancellationToken.None);
        Assert.Equal(0, exit);
        Assert.False(Directory.Exists(Path.Combine(Path.GetTempPath(), name)), $@"quedó %TEMP%\{name}");
    }
}
