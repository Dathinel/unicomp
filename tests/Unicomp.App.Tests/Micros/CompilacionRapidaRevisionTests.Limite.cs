using System.Diagnostics;
using System.Text;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

public sealed partial class CompilacionRapidaRevisionTests
{
    [ArduinoToolchainFact]
    public async Task La_cabecera_de_fondo_de_un_sketch_cuenta_en_el_limite_de_dos_compiladores()
    {
        const string Ino = "#include <WiFi.h>\n#include <Wire.h>\n#include <SPI.h>\nvoid setup() {\n  Serial.begin(115200);\n}\nvoid loop() {\n  delay(1);\n}\n";
        using var a = new Project("limite_a", ("limite_a.ino", Ino));
        using var b = new Project("limite_b", ("limite_b.ino", Ino));
        var start = DateTime.UtcNow.AddSeconds(-1);
        var (full, _) = await b.CompileAsync();
        Assert.True(full.Success && !full.Quick, full.Error);
        Assert.True(await b.WaitHeaderAsync(start), "la cabecera precompilada de B no se hizo");
        Assert.True(Process.GetProcessesByName("cc1plus").Length == 0, "hay compiladores de otra sesión: la cuenta no vale");

        // Con A, de la que acaba de salir la completa, su cabecera compilándose, se pide la rápida de B.
        var (other, _) = await a.CompileAsync();
        Assert.True(other.Success && !other.Quick, other.Error);
        int peak = 0;
        using var stop = new CancellationTokenSource();
        var counter = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var running = Process.GetProcessesByName("cc1plus");
                peak = Math.Max(peak, running.Length);
                foreach (var r in running) r.Dispose();
                await Task.Delay(15);
            }
        });
        b.Write("limite_b.ino", Ino.Replace("delay(1)", "delay(2)", StringComparison.Ordinal));
        var (quick, log) = await b.CompileAsync();
        output.WriteLine(log);
        Assert.True(quick.Success && quick.Quick, quick.Error);
        await stop.CancelAsync();
        await counter;
        output.WriteLine($"compiladores a la vez como mucho: {peak}");
        Assert.True(peak <= 2, $"hubo {peak} compiladores a la vez");
        await a.WaitHeaderAsync(start);
    }
}
