using System.Diagnostics;
using System.Text;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    [Fact]
    public void Las_dependencias_de_un_d_de_gcc_se_leen_con_sus_continuaciones_y_espacios()
    {
        Assert.Equal([@"C:/a b/x.h", "C:/y.h", "C:/z.h"], ArduinoCli.Dependencies("C:/t/prefijo-nuevo.h.gch: C:/t/prefijo-nuevo.h C:/a\\ b/x.h \\\r\n C:/y.h \\\n  C:/z.h\n").Skip(1));
        Assert.Empty(ArduinoCli.Dependencies("sin dos puntos"));
    }

    [ArduinoToolchainFact]
    public async Task Cambiar_un_encabezado_de_la_cabecera_precompilada_la_deja_de_usar()
    {
        // El encabezado de una biblioteca (el del sketch no llega aquí: arduino-cli lo copia con un #line delante y la rápida lo rechaza).
        const string Ino = "#include <MiLib.h>\nvoid setup() {\n  Serial.begin(115200);\n  Serial.println(MARCA);\n}\nvoid loop() {\n  delay(1);\n}\n";
        using var p = new Project("cabecera", ("cabecera.ino", Ino));
        string library = Path.Combine(p.User, "libraries", "MiLib"), header = Path.Combine(library, "src", "MiLib.h");
        Directory.CreateDirectory(Path.GetDirectoryName(header)!);
        File.WriteAllText(Path.Combine(library, "library.properties"), "name=MiLib\nversion=1.0.0\nauthor=prueba\nmaintainer=prueba\nsentence=prueba\nparagraph=prueba\ncategory=Other\nurl=http://localhost\narchitectures=*\n");
        static string Header(int n) => $"#pragma once\n#define MARCA \"marca-{n:00}\"\n";
        File.WriteAllText(header, Header(1));
        var start = DateTime.UtcNow.AddSeconds(-1);
        var (first, _) = await p.CompileAsync();
        Assert.True(first.Success && !first.Quick, first.Error);
        Assert.True(await p.WaitHeaderAsync(start), "la cabecera precompilada de la primera compilación no se hizo");
        string elf = Path.Combine(p.Build, "cabecera.ino.elf");
        Assert.True(Contains(elf, "marca-01"));

        // Otra constante en el encabezado y un cambio solo del cuerpo del .ino: la rápida no puede volver a la constante vieja. Si
        // con la cabecera precompilada falla («PCH allocation failure») gana la compilación sin ella y se prueba otra vez.
        for (int n = 2; n <= 5; n++)
        {
            File.WriteAllText(header, Header(n));
            File.SetLastWriteTimeUtc(header, DateTime.UtcNow.AddSeconds(10 * n));
            p.Write("cabecera.ino", Ino.Replace("delay(1)", $"delay({n})", StringComparison.Ordinal));
            start = DateTime.UtcNow;
            var (quick, log) = await p.CompileAsync();
            output.WriteLine($"{n}: {log}");
            Assert.True(quick.Success && quick.Quick, quick.Error);
            Assert.True(Contains(elf, $"marca-{n:00}"), "la rápida enlazó el sketch con la constante vieja del encabezado");
            Assert.False(Contains(elf, $"marca-{n - 1:00}"), "la rápida enlazó el sketch con la constante vieja del encabezado");
            if (log.Contains("(con cabecera precompilada)", StringComparison.Ordinal)) return;
            await p.WaitHeaderAsync(start);
        }

        // Y con el encabezado quieto, la cabecera rehecha se vuelve a usar (si no, la huella nunca casaría y se perdería lo que se ganó).
        for (int n = 6; n <= 9; n++)
        {
            p.Write("cabecera.ino", Ino.Replace("delay(1)", $"delay({n})", StringComparison.Ordinal));
            start = DateTime.UtcNow;
            var (quick, log) = await p.CompileAsync();
            output.WriteLine($"{n}: {log}");
            Assert.True(quick.Success && quick.Quick, quick.Error);
            if (log.Contains("(con cabecera precompilada)", StringComparison.Ordinal)) return;
            await p.WaitHeaderAsync(start);
        }

        Assert.Fail("la cabecera precompilada rehecha no se volvió a usar");
    }
}
