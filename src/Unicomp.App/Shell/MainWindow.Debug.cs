using Rodaje.App.Services;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Shell;

/// <summary>
/// Depurar el programa de un micro (F3, diseno-micros-fisica.md §3.6): compila (o toma de la caché, con su ELF), carga, rearma con
/// el gdbstub abierto en ese micro, simula y conecta el gdb de Espressif. La pestaña Código lleva la sesión (barra, paneles, teclas).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<McuDebugSession?> StartDebuggingAsync(string reference, bool optimize)
    {
        if (Session is not { } session) return null;
        EnsureMicros(session);
        var bench = _microBench!;
        if (bench.Busy) return null;
        var micro = MicroBench.Esp32s(session.Views.Circuit, session.Views.Catalog).FirstOrDefault(m => m.Reference == reference);
        if (micro?.Firmware is null)
        {
            Hint($"{reference} no tiene programa: créalo o enlázalo en la pestaña Código.");
            return null;
        }

        session.Live.Pause();
        Refresh($"Compilando {Path.GetFileName(ArduinoCli.SketchFolder(micro.Firmware))} para depurar…");
        var build = await bench.BuildAndLoadAsync(micro, session.Views.Catalog.Get(micro.DefinitionId), optimizeForDebug: optimize);
        if (!build.Ok || _micros!.Image(reference) is not { } image)
        {
            Notify(NotificationSeverity.Error, $"El programa de {reference} no compiló", build.Message);
            return null;
        }

        _micros.DebugReference = reference;
        session.Live.Reset();
        session.Live.Run();
        Refresh($"Conectando el depurador con {reference}…");
        try
        {
            return await McuDebugSession.StartAsync(_micros, session.Live, reference, ArduinoCli.Elf(image));
        }
        catch (Exception e) when (e is InvalidOperationException or TimeoutException or IOException or Unicomp.Core.Debug.MiException or System.ComponentModel.Win32Exception)
        {
            _micros.DebugReference = null;
            Notify(NotificationSeverity.Error, $"No se pudo depurar {reference}", e.Message);
            return null;
        }
    }
}
