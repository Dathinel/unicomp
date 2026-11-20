using System.Diagnostics;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    /// <summary>
    /// La revisión ucrev2 (20-nov), hallazgo 2: el límite de dos compiladores cubre también el enlace de la rápida. Mientras la rápida
    /// de B enlaza, su propia cabecera (que rehace tras cambiar un encabezado) y la de otro sketch (A) están compilándose: con el
    /// enlace fuera del límite son tres <c>g++</c> a la vez (los controladores de la cadena de herramientas, que cubren compilar y enlazar).
    /// </summary>
    [ArduinoToolchainFact]
    public async Task El_enlace_de_la_rapida_cuenta_en_el_limite_de_dos_compiladores()
    {
        const string InoB = "#include <MiLib.h>\nvoid setup() {\n  Serial.begin(115200);\n  Serial.println(MARCA);\n}\nvoid loop() {\n  delay(1);\n}\n";
        // Cabecera pesada (mucha cabecera de la biblioteca estándar y de IDF, sin bibliotecas que compilar): tarda en hacerse.
        const string InoA = "#include <regex>\n#include <map>\n#include <unordered_map>\n#include <algorithm>\n#include <functional>\n#include <memory>\n#include <sstream>\n#include <esp_wifi.h>\n#include <esp_http_server.h>\n#include <esp_netif.h>\n#include <driver/spi_master.h>\n#include <driver/i2c.h>\n#include <mbedtls/ssl.h>\nvoid setup() {\n  Serial.begin(115200);\n}\nvoid loop() {\n  delay(1);\n}\n";
        using var a = new Project("enlace_a", ("enlace_a.ino", InoA));
        using var b = new Project("enlace_b", ("enlace_b.ino", InoB));
        string library = Path.Combine(b.User, "libraries", "MiLib"), header = Path.Combine(library, "src", "MiLib.h");
        Directory.CreateDirectory(Path.GetDirectoryName(header)!);
        File.WriteAllText(Path.Combine(library, "library.properties"), "name=MiLib\nversion=1.0.0\nauthor=prueba\nmaintainer=prueba\nsentence=prueba\nparagraph=prueba\ncategory=Other\nurl=http://localhost\narchitectures=*\n");
        File.WriteAllText(header, "#pragma once\n#define MARCA \"marca\"\n");
        var start = DateTime.UtcNow.AddSeconds(-1);
        var (full, _) = await b.CompileAsync();
        Assert.True(full.Success && !full.Quick, full.Error);
        Assert.True(await b.WaitHeaderAsync(start), "la cabecera precompilada de B no se hizo");
        Assert.True(Gpp() == 0, "hay compiladores de otra sesión: la cuenta no vale");

        // De A sale la completa y su cabecera pesada se está haciendo; B cambia un encabezado (su cabecera ya no vale: la rehará durante el enlace).
        var (other, _) = await a.CompileAsync();
        Assert.True(other.Success && !other.Quick, other.Error);
        File.SetLastWriteTimeUtc(header, DateTime.UtcNow.AddSeconds(30));
        b.Write("enlace_b.ino", InoB.Replace("delay(1)", "delay(2)", StringComparison.Ordinal));
        int peak = 0;
        using var stop = new CancellationTokenSource();
        var counter = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                peak = Math.Max(peak, Gpp());
                await Task.Delay(20);
            }
        });
        var (quick, log) = await b.CompileAsync();
        output.WriteLine(log);
        Assert.True(quick.Success && quick.Quick, quick.Error);
        await stop.CancelAsync();
        await counter;
        output.WriteLine($"g++ de la cadena de herramientas a la vez como mucho: {peak}");
        Assert.True(peak <= 2, $"hubo {peak} g++ a la vez");
        await a.WaitHeaderAsync(start);
        await b.WaitHeaderAsync(start);
    }

    /// <summary>
    /// Los compiladores o enlaces en marcha: un <c>xtensa-esp-elf-g++</c> por cada uno (el <c>xtensa-esp32-elf-g++</c> que lo lanza
    /// no cuenta aparte).
    /// </summary>
    private static int Gpp()
    {
        var all = Process.GetProcessesByName("xtensa-esp-elf-g++");
        foreach (var p in all) p.Dispose();
        return all.Length;
    }
}
