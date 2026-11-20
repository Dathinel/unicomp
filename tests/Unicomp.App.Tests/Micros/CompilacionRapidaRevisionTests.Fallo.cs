using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    /// <summary>
    /// La revisión ucrev2 (20-nov), hallazgo 1: con un «compilador» falso (un .cmd que falla mientras exista <c>falla.marca</c>) la
    /// cabecera precompilada falla una vez; si después cambia un encabezado de los del sketch, se reintenta.
    /// </summary>
    [Fact]
    public async Task Una_cabecera_precompilada_que_falla_se_reintenta_si_cambia_un_encabezado()
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-pruebas", "ucrev2", "fallo");
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        string work = Path.Combine(dir, "rapida"), library = Path.Combine(dir, "MiLib.h"), flag = Path.Combine(dir, "falla.marca"), key = Path.Combine(work, "prefijo.clave");
        Directory.CreateDirectory(work);
        File.WriteAllText(library, "#pragma once\n");
        string obj = Path.Combine(dir, "x.ino.cpp.o");
        static string Slashes(string p) => p.Replace(Path.DirectorySeparatorChar, '/');
        // Lo que arduino-cli deja de la compilación completa del sketch (-MMD): los encabezados de usuario que leyó.
        File.WriteAllText(Path.ChangeExtension(obj, ".d"), $"{Slashes(obj)}: {Slashes(Path.Combine(dir, "x.ino.cpp"))} {Slashes(library)}\n");
        // Lo que el compilador listaría al hacer la cabecera con éxito.
        File.WriteAllText(Path.Combine(dir, "deps.d"), $"{Slashes(work)}/prefijo-nuevo.h.gch: {Slashes(work)}/prefijo-nuevo.h {Slashes(library)}\n");
        string fake = Path.Combine(dir, "gcc-falso.cmd");
        File.WriteAllText(fake, string.Join("\r\n",
            "@echo off", "set \"AQUI=%~dp0\"", "set \"D=\"", "set \"O=\"", ":sigue", "if \"%~1\"==\"\" goto hecho",
            "if \"%~1\"==\"-MF\" set \"D=%~2\"", "if \"%~1\"==\"-o\" set \"O=%~2\"", "shift", "goto sigue", ":hecho",
            "if exist \"%AQUI%falla.marca\" (", "  echo PCH allocation failure 1>&2", "  exit /b 1", ")",
            "echo x>\"%O%\"", "copy /y \"%AQUI%deps.d\" \"%D%\" >nul", "exit /b 0", ""));
        string cpp = "#include <Arduino.h>\n#line 1 \"x.ino\"\n#include <MiLib.h>\nvoid setup() {}\nvoid loop() {}\n";
        string[] args = [fake, "-DPRUEBA", Path.Combine(dir, "x.ino.cpp"), "-o", obj];

        string generated = Path.Combine(dir, "x.ino.cpp");
        File.WriteAllText(generated, "// una versión\n");
        File.WriteAllText(flag, "");
        var first = ArduinoCli.StartPrecompiledHeader(work, cpp, null, args);
        Assert.NotNull(first);
        await first;
        Assert.StartsWith("fallo", File.ReadAllText(key), StringComparison.Ordinal);
        // Con todo igual no se reintenta (cada intento son ~5 s de una CPU). Ucrev3, hallazgo 6: ni cuando la rápida reescribe el .ino.cpp
        // (generado por ella, y que el .d del sketch lista) con otra fecha y otro tamaño, aunque no cambie ningún encabezado.
        File.WriteAllText(generated, "// otra versión, más larga\n");
        File.SetLastWriteTimeUtc(generated, DateTime.UtcNow.AddMinutes(5));
        Assert.Null(ArduinoCli.StartPrecompiledHeader(work, cpp, null, args));

        // Se arregla el encabezado: la cabecera se rehace.
        File.Delete(flag);
        File.WriteAllText(library, "#pragma once\n#define ARREGLADO 1\n");
        var second = ArduinoCli.StartPrecompiledHeader(work, cpp, null, args);
        Assert.NotNull(second);
        await second;
        Assert.DoesNotContain("fallo", File.ReadAllText(key), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(work, "prefijo.h.gch")));
        Directory.Delete(dir, recursive: true);
    }
}
