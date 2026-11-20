using System.Runtime.Versioning;
using Unicomp.App.Services.Micros;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// Depurar rearma el circuito (<c>Reset</c>) y espera al micro nuevo: hasta que el hilo del mundo lo abre, <c>host.Micro</c> sigue dando
/// el de antes, ya cerrado. La autoprueba de la línea micro fallaba con «el depurador no arrancó» cuando esa ventana era larga (CPU cargada).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class McuDebugSessionEsperaTests
{
    private static ModuleMcu Faulted(string reference, string? exe)
    {
        var micro = new ModuleMcu(reference, exe, new McuOpenOptions(Path.Combine(Path.GetTempPath(), "no-existe.bin")));
        Assert.False(micro.WaitReady());
        return micro;
    }

    [Fact]
    public async Task El_micro_de_antes_del_rearmado_no_se_toma_por_el_nuevo()
    {
        var stale = Faulted("M1", null);
        var fresh = Faulted("M1", typeof(McuDebugSessionEsperaTests).Assembly.Location);
        int calls = 0;
        ModuleMcu Current() => ++calls < 4 ? stale : fresh;

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => McuDebugSession.WaitForMicroAsync(Current, "M1", stale));

        Assert.StartsWith("La imagen de M1 no vale", e.Message, StringComparison.Ordinal);
        Assert.True(calls >= 4, "esperó al micro nuevo");
        // Sin saber cuál era el de antes, el cerrado se toma por el de ahora: lo que fallaba.
        calls = 0;
        var wrong = await Assert.ThrowsAsync<InvalidOperationException>(() => McuDebugSession.WaitForMicroAsync(Current, "M1", null));
        Assert.StartsWith("Falta el módulo", wrong.Message, StringComparison.Ordinal);
    }
}
