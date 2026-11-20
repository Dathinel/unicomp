using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    [Fact]
    public void La_huella_de_un_d_sin_dependencias_no_vale()
    {
        string dir = Scratch("huella-vacia"), work = Path.Combine(dir, "rapida");
        Directory.CreateDirectory(work);
        string d = Path.Combine(work, "prefijo.d");
        foreach (string text in new[] { "prefijo.h.gch: \n", "prefijo.h.gch:", "truncado", $"prefijo.h.gch: {work.Replace(Path.DirectorySeparatorChar, '/')}/prefijo-nuevo.h\n" })
        {
            File.WriteAllText(d, text);
            Assert.Null(ArduinoCli.DependencyStamp(d, work, dir));
        }

        Directory.Delete(dir, recursive: true);
    }
}
