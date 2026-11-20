using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

/// <summary>La revisión ucrev2 (20-nov), hallazgo 4: la huella de dependencias de la cabecera precompilada.</summary>
public sealed partial class CompilacionRapidaRevisionTests
{
    private static string Scratch(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "ucrev2", name);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void La_huella_resuelve_las_dependencias_relativas_contra_la_carpeta_de_la_compilacion()
    {
        string dir = Scratch("huella-relativa"), obra = Path.Combine(dir, "obra"), work = Path.Combine(dir, "rapida");
        Directory.CreateDirectory(Path.Combine(obra, "inc"));
        Directory.CreateDirectory(work);
        string header = Path.Combine(obra, "inc", "x.h"), d = Path.Combine(work, "prefijo.d");
        File.WriteAllText(header, "#pragma once\n");
        File.WriteAllText(d, "prefijo.h.gch: inc/x.h\n");
        string? before = ArduinoCli.DependencyStamp(d, work, obra);
        Assert.NotNull(before);
        File.WriteAllText(header, "#pragma once\n#define CAMBIO 1\n");
        Assert.NotEqual(before, ArduinoCli.DependencyStamp(d, work, obra));
        File.Delete(header);
        Assert.NotEqual(before, ArduinoCli.DependencyStamp(d, work, obra));
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void La_huella_con_un_token_invalido_no_aborta()
    {
        string dir = Scratch("huella-invalida"), work = Path.Combine(dir, "rapida");
        Directory.CreateDirectory(work);
        string d = Path.Combine(work, "prefijo.d");
        // Con .NET 10 los dos puntos de «a:b:c.h» no hacen fallar a Path.GetFullPath (la revisión creía que sí); un NUL o una ruta demasiado larga, sí.
        File.WriteAllText(d, "prefijo.h.gch: C:/uno.h a\0b.h\n");
        Assert.Null(ArduinoCli.DependencyStamp(d, work, dir));
        Directory.Delete(dir, recursive: true);
    }
}
