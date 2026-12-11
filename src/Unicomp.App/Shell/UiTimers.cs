// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Rodaje.App.Services.Crashes;

namespace Unicomp.App.Shell;

/// <summary>
/// Los temporizadores de la interfaz, todos por aquí para pararlos de una vez al cerrar la ventana y para que un tic que lanza no tumbe
/// la app. Tras <c>Closed</c> la cola sigue girando un rato mientras WinUI desmonta el árbol: el tic del osciloscopio (cada 100 ms)
/// tocaba su texto ya desmontado, la excepción salía del manejador de un <see cref="DispatcherQueueTimer"/> y WinUI cerraba con
/// 0xC000027B, siempre (modo caos, semillas 1, 2, 11-13 y 21-24).
/// </summary>
internal static class UiTimers
{
    // Fuertes: un temporizador que solo guarda la cola nativa (uno local) también tiene que pararse.
    // shortcut: la lista no se poda (los de una barra de avance se suman), si crece de verdad, quitar los ya parados que nadie guarda.
    private static readonly List<DispatcherQueueTimer> s_timers = [];
    private static readonly List<DispatcherTimer> s_xamlTimers = [];

    public static DispatcherQueueTimer Create(DispatcherQueue queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        var timer = queue.CreateTimer();
        lock (s_timers) s_timers.Add(timer);
        return timer;
    }

    /// <summary>Un <see cref="DispatcherTimer"/> de XAML también se para al cerrar (la física y el estudio de movimiento van a 60 Hz).</summary>
    public static DispatcherTimer Track(DispatcherTimer timer)
    {
        lock (s_timers) s_xamlTimers.Add(timer);
        return timer;
    }

    /// <summary>
    /// El manejador del tic con lo que lance al informe de fallos: una excepción que sale del tic de un <see cref="DispatcherQueueTimer"/>
    /// no pasa por <c>Application.UnhandledException</c> y cierra la app con 0xC000027B.
    /// </summary>
    public static Windows.Foundation.TypedEventHandler<DispatcherQueueTimer, object> Guarded(Action tick) => (_, _) =>
    {
        try
        {
            tick();
        }
#pragma warning disable CA1031 // Lo que lance un tic va al informe de fallos; la app sigue.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            UiTask.Report(ex);
        }
    };

    /// <summary>
    /// Lo mismo para lo que se pone en la cola con <c>TryEnqueue</c>: lo que lance va al informe de fallos, porque salir de un manejador
    /// de la cola cierra la app con 0xC000027B (como el menú Editar abierto con una ráfaga de Ctrl+Z, semilla 102).
    /// </summary>
    public static DispatcherQueueHandler Guard(Action work) => () =>
    {
        try
        {
            work();
        }
#pragma warning disable CA1031 // Lo que lance la cola va al informe de fallos; la app sigue.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            UiTask.Report(ex);
        }
    };

    /// <summary>Al cerrar la ventana: se paran todos.</summary>
    public static void StopAll()
    {
        lock (s_timers)
        {
            foreach (var timer in s_timers) timer.Stop();
            foreach (var timer in s_xamlTimers) timer.Stop();
        }
    }
}
