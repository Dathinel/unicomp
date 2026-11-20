using System.Diagnostics;
using System.Globalization;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Code;
using Unicomp.Core.Code.MicroPython;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba de MicroPython (ronda F7): un NodeMCU-32S con un programa de MicroPython se carga con la misma acción que Ctrl+R, el micro
/// llega a su REPL, el REPL en crudo contesta <c>print(1 + 1)</c>, un archivo sube a su flash y baja igual, y Jedi completa
/// <c>machine.</c> con los stubs. Sin módulo, firmware instalado o Jedi, la línea dice qué falta y no falla.
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestMicroPythonAsync(string dist)
    {
        var store = new FirmwareStore(FirmwareStore.DefaultFolder(), FirmwareStore.DevelopmentFolder());
        string? missing = McuModuleLocator.FindEsp32(_settings.Current.Esp32ModuleFolder) is null ? "el módulo del ESP32 (build\\compilar-qemu-esp32.ps1)"
            : !store.IsInstalled(FirmwareCatalog.Esp32Generic) ? "el firmware de MicroPython (.entorno\\micropython o el gestor de placas)"
            : null;
        if (missing is not null) return $"micropython: omitida, falta {missing}\n";

        var session = Session!;
        session.Clear();
        string micro = session.Views.AddComponent("NodeMCU_32S");
        string folder = MicroPythonProject.Create(Path.Combine(dist, "autoprueba-micropython"));
        session.SetFirmware(micro, folder);
        session.Analysis.Wait();
        EnsureMicros(session);
        var clock = Stopwatch.StartNew();
        bool running = await CompileAndRunAsync(micro);
        if (!running || _microBench!.LastBuild is not { Ok: true })
            throw new InvalidDataException($"Autoprueba (MicroPython): el micro no arrancó con el firmware: {_microBench!.Status}");
        var live = session.Live;
        while (!live.Serial(micro).Contains(">>> ", StringComparison.Ordinal))
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(120)) throw new InvalidDataException($"Autoprueba (MicroPython): sin REPL a los 120 s.\n{live.Serial(micro)}");
            await Task.Delay(50);
        }

        double toRepl = clock.Elapsed.TotalSeconds;
        string sum = "", back = "";
        var upload = Stopwatch.StartNew();
        await Task.Run(() =>
        {
            using var link = new SimulationReplLink(live, micro, drive: false);
            var repl = new RawRepl(link) { Timeout = 60 };
            repl.Enter();
            sum = repl.Execute("print(1 + 1)").Output.Trim();
            var files = new ReplFiles(repl);
            const string text = "VALOR = 42  # ñandú °C\n";
            files.Put("/autoprueba.py", text);
            back = files.GetText("/autoprueba.py");
            if (back != text) throw new InvalidDataException("Autoprueba (MicroPython): el archivo bajado no es el subido.");
            files.Delete("/autoprueba.py");
            repl.Leave();
        });
        if (sum != "2") throw new InvalidDataException($"Autoprueba (MicroPython): print(1 + 1) dio «{sum}».");
        double repl2 = upload.Elapsed.TotalSeconds;

        string jedi = "sin Jedi (pip install --target .entorno\\python-lsp jedi-language-server micropython-esp32-stubs)";
        if (PythonToolchain.Detect() is { } toolchain)
        {
            await using var server = await JediLanguageServer.StartAsync(toolchain, folder);
            string main = Path.Combine(folder, "main.py");
            var doc = CodeDocument.FromBytes(File.ReadAllBytes(main));
            server.Client.Open(main, doc);
            doc.Insert(doc.Text.Length, "\nimport machine\nmachine.");
            var at = new TextPosition(doc.LineCount - 1, "machine.".Length);
            bool found = false;
            var wait = Stopwatch.StartNew();
            while (!found && wait.Elapsed < TimeSpan.FromSeconds(30))
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { found = (await server.Client.CompleteAsync(doc, main, at, cts.Token)).Any(i => i.Label == "Pin"); }
                catch (OperationCanceledException) { }
                if (!found) await Task.Delay(300);
            }

            if (!found) throw new InvalidDataException("Autoprueba (MicroPython): Jedi no completó «machine.» con Pin.");
            jedi = string.Create(CultureInfo.InvariantCulture, $"Jedi completa machine. con Pin ({server.StartupTime.TotalSeconds:0.0} s en arrancar)");
        }

        live.Pause();
        session.Clear();
        return string.Create(CultureInfo.InvariantCulture, $"micropython: {FirmwareCatalog.Esp32Generic.Title} en {micro}: REPL a los {toRepl:0.0} s del clic, print(1 + 1) = 2, un archivo sube y baja igual ({repl2:0.0} s); {jedi}\n");
    }
}
