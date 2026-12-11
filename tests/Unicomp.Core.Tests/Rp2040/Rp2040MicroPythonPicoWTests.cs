// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Rp2040;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>Prueba con el UF2 de MicroPython para la Pico W (RPI_PICO_W): omitida si no está en .entorno\micropython.</summary>
public sealed class MicroPythonPicoWFactAttribute : FactAttribute
{
    public const string File = "RPI_PICO_W-20260824-v1.29.0.uf2";

    public static string? Path => FirmwareStore.DevelopmentFolder() is { } dir && System.IO.File.Exists(System.IO.Path.Combine(dir, File))
        ? System.IO.Path.Combine(dir, File)
        : null;

    public MicroPythonPicoWFactAttribute()
    {
        if (Path is null) Skip = $"falta {File} en .entorno\\micropython";
    }
}

/// <summary>
/// MicroPython 1.29 para la Pico W con su CYW43439 emulado: Pin("LED") enciende el LED de la placa por la radio y network.WLAN contesta
/// sin colgarse en un aire sin redes.
/// </summary>
public sealed class Rp2040MicroPythonPicoWTests(ITestOutputHelper output)
{
    private const ulong Ms = 1_000_000_000;

    [Fact]
    public void El_gestor_de_placas_trae_el_MicroPython_de_la_Pico_W()
    {
        var w = FirmwareCatalog.Find("micropython-rpi-pico-w");
        Assert.NotNull(w);
        Assert.Equal("RPI_PICO_W", w!.Board);
        Assert.Equal(MicroPythonPicoWFactAttribute.File, w.FileName);
        Assert.Contains(w, FirmwareCatalog.All);
    }

    private (Rp2040Chip Chip, RpTraceHost Host, Cyw43439 Radio) Boot()
    {
        var host = new RpTraceHost();
        var chip = new Rp2040Chip(host);
        chip.Load(File.ReadAllBytes(MicroPythonPicoWFactAttribute.Path!));
        var radio = chip.AddCyw43();
        chip.Reset();
        for (int i = 0; i < 600 && !chip.Usb.CdcOpen; i++) chip.RunUntil(chip.NowPs + 10 * Ms);
        output.WriteLine($"USB: {chip.Usb.HostLog}; {chip.NowPs / 1e12:0.000} s; avisos: {string.Join(" | ", host.Notices)}");
        Assert.True(chip.Usb.CdcOpen, "el USB no se abrió");
        return (chip, host, radio);
    }

    private string Send(Rp2040Chip chip, RpTraceHost host, string line, string until, double seconds = 10)
    {
        string got = Rp2040MicroPythonTests.Send(chip, host, line, until, seconds);
        output.WriteLine(got.Replace("\r\n", " | ", StringComparison.Ordinal));
        return got;
    }

    [MicroPythonPicoWFact]
    public void Pin_LED_enciende_el_LED_de_la_Pico_W_por_la_radio()
    {
        var (chip, host, radio) = Boot();
        Send(chip, host, "\r\n", ">>> ");
        Send(chip, host, "from machine import Pin; led = Pin('LED', Pin.OUT); led.on()\r", ">>> ");
        Assert.True(radio.Gpio(0));
        Send(chip, host, "led.off()\r", ">>> ");
        Assert.False(radio.Gpio(0));
    }

    [MicroPythonPicoWFact]
    public void WLAN_contesta_sin_redes_y_no_conecta()
    {
        var (chip, host, _) = Boot();
        Send(chip, host, "\r\n", ">>> ");
        string scan = Send(chip, host, "import network; w = network.WLAN(network.STA_IF); w.active(True); print('scan', w.scan())\r", "\r\n>>> ", 30);
        Assert.Contains("scan []", scan, StringComparison.Ordinal);
        string state = Send(chip, host, "import time; w.connect('red', 'clave'); time.sleep(2); print('estado', w.isconnected(), w.status())\r", "\r\n>>> ", 30);
        Assert.Contains("estado False", state, StringComparison.Ordinal);
    }
}
