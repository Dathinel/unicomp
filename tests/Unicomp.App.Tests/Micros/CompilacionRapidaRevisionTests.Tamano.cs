using System.Diagnostics;
using System.Text;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    [ArduinoToolchainFact]
    public async Task Un_programa_que_no_cabe_no_se_da_por_compilado()
    {
        static string Ino(int size) => $"const char grande[{size}] = {{ 1 }};\nvoid setup() {{ Serial.begin(115200); }}\nvoid loop() {{ Serial.println(grande[millis() % sizeof(grande)]); }}\n";
        using var p = new Project("grande", ("grande.ino", Ino(1000)));
        var (first, _) = await p.CompileAsync();
        Assert.True(first.Success && !first.Quick, first.Error);
        Assert.True(first.Size is { } small && small.Program < small.ProgramMax);

        // 1,4 MB de datos constantes: más que la partición de aplicación (1.310.720 B) y aún enlaza y genera la imagen.
        p.Write("grande.ino", Ino(1_400_000));
        var verify = await p.Cli.VerifyAsync(p.Folder, Fqbn);
        output.WriteLine($"{verify.Message}\n{verify.Log}");
        Assert.False(verify.Ok, "Verificar dio por bueno un programa mayor que la partición");
        Assert.True(verify.Report?.Size is { } big && big.Program > big.ProgramMax);
        // Y no queda en la caché una imagen que no cabe como si fuera buena.
        Assert.Null(p.Cli.Cached(p.Folder, Fqbn));
    }
}
