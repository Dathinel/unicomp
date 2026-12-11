// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using System.Net;
using System.Net.Sockets;
using Unicomp.App.Services.Micros;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;

namespace Unicomp.App.Tests.Micros;

/// <summary>
/// Depurar rearma el circuito (<c>Reset</c>) y espera al micro nuevo: hasta que el hilo del mundo lo abre, <c>host.Micro</c> sigue dando
/// el de antes, ya cerrado. La autoprueba de la línea micro fallaba con «el depurador no arrancó» cuando esa ventana era larga (CPU cargada).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class McuDebugSessionEsperaTests
{
    [Theory]
    [InlineData("esp32")]
    [InlineData("avr")]
    [InlineData("rp2040")]
    [InlineData("stm32")]
    public async Task WaitStopsWhenMicroIsNoLongerEmulated(string family)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        int checks = 0;
        bool Emulated() => ++checks < 3;
        Task Wait() => family switch
        {
            "avr" => McuDebugSession.WaitForAvrAsync(() => null, "M1", null, Emulated, cancel.Token),
            "rp2040" => McuDebugSession.WaitForRp2040Async(() => null, "M1", null, Emulated, cancel.Token),
            "stm32" => McuDebugSession.WaitForStm32Async(() => null, "M1", null, Emulated, cancel.Token),
            _ => McuDebugSession.WaitForMicroAsync(() => null, "M1", null, Emulated, cancel.Token),
        };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(Wait);
        Assert.Contains("M1", error.Message, StringComparison.Ordinal);
        Assert.Contains("ya no se emula", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, checks);
    }

    [Fact]
    public async Task CancelledStartClosesRearmedStubAndClearsDebugReference()
    {
        string hex = Path.Combine(AppContext.BaseDirectory, Guid.NewGuid().ToString("N") + ".hex");
        File.WriteAllText(hex, ":02000000FFCF30\n:00000001FF\n");
        try
        {
            var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f9.json"));
            var circuit = new Circuit();
            circuit.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
            using var host = new ModuleMcuHost(() => null) { DebugReference = "U1" };
            host.SetFirmware("U1", new McuOpenOptions(hex));
            using var live = new LiveSimulation(catalog) { Micros = host };
            live.Set(circuit);
            live.Advance(0.001);
            int port = Assert.IsType<Unicomp.Core.Avr.AvrMcu>(host.Avr("U1")).GdbPort;
            Assert.NotEqual(0, port);
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => McuDebugSession.StartAsync(host, live, "U1", hex, cancel: cancel.Token));
            Assert.Null(host.DebugReference);
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            live.Advance(0.001);
            Assert.Equal(0, host.Avr("U1")!.GdbPort);
        }
        finally
        {
            File.Delete(hex);
        }
    }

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
