// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoprueba del corto (D-013): un LED con su 1 kΩ a 12 V y un interruptor KCD11 entre los dos bornes de la fuente. Simula, cierra
/// el interruptor en marcha y la simulación se detiene sola: la barra dice «Detenida por corto», el aviso trae «Ir al corto» y
/// «Reintentar», F5 no la vuelve a arrancar y el camino queda resaltado en las dos vistas. Deja <c>autoprueba-corto.png</c> (Dividido,
/// tras «Ir al corto»).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task<string> SelfTestShortAsync(string dist)
    {
        var session = Session!;
        // Los avisos de la prueba anterior (el LED quemado, la 330 Ω al rojo) esperan en la cola: fuera, para ver el del corto.
        for (int i = 0; i < 10 && Notification.IsOpen; i++) CloseNotification();
        session.Clear();
        var views = session.Views;
        string supply = views.AddComponent("Fuente_12V_5A");
        string resistor = views.AddComponent("Resistencia_1k", anchor3D: new Hole("c", 20));
        string led = views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", 30));
        string toggle = views.AddComponent("Interruptor_fusible_KCD11");
        views.Connect(new(supply, "+V1"), new(resistor, "1"), "rojo");
        views.Connect(new(resistor, "2"), new(led, "A"), "amarillo");
        views.Connect(new(led, "K"), new(supply, "-V1"), "negro");
        views.Connect(new(supply, "+V1"), new(toggle, "1"), "rojo");
        views.Connect(new(toggle, "2"), new(supply, "-V1"), "negro");
        session.ViewsChanged();
        session.Analysis.Wait();

        Invoke("view.split");
        Invoke("sim.toggle");
        await Task.Delay(300);
        bool ranBefore = session.Live.Running && session.Live.Fault is null;
        session.Live.SetClosed(toggle, true);
        for (int i = 0; i < 40 && session.Live.Fault is null; i++) await Task.Delay(50);
        Refresh();
        var fault = session.Live.Fault;
        string bar = SimulationText.Text;
        bool notice = Notification.IsOpen && Notification.Title == "Simulación detenida por corto";
        bool buttons = ShortGoButton.Visibility == Visibility.Visible && ShortRetryButton.Visibility == Visibility.Visible;
        bool highlighted = session.HighlightedNet().Contains(new PinRef(toggle, "1"));
        Invoke("sim.toggle");
        bool held = !session.Live.Running;
        Invoke("sim.goToShort");
        Canvas.Assembly.Invalidate();
        await Task.Delay(400);
        byte[] pixels = CaptureWindow(out int w, out int h);
        File.WriteAllBytes(Path.Combine(dist, "autoprueba-corto.png"), await PngImage.EncodeAsync(pixels, w, h));
        if (!ranBefore || fault is null || fault.Culprit != toggle || !bar.StartsWith('⛔') || !notice || !buttons || !highlighted || !held)
        {
            throw new InvalidDataException($"Autoprueba: corto «{fault?.Message}» lo cierra {fault?.Culprit}; antes simulaba {ranBefore}, barra «{bar}», aviso {notice} («{Notification.Title}»), botones {buttons}, resaltado {highlighted}, F5 no arranca {held}.");
        }

        string message = fault.Message;
        CloseNotification();
        session.Clear();
        Invoke("view.assembly");
        Refresh();
        return $"corto: el interruptor cerrado en marcha detiene la simulación («{message[..Math.Min(120, message.Length)]}…»), barra «{bar}», Ir al corto y Reintentar, F5 no arranca, camino resaltado; captura autoprueba-corto.png {w}x{h}\n";
    }
}
