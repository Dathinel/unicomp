// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;

namespace Unicomp.App.Services.Sound;

/// <summary>Qué suena dada una instantánea (C3): los zumbadores con corriente. Puro y sin WinUI para probarlo.</summary>
public static class SimulationSoundModel
{
    /// <summary>Corriente a partir de la cual un zumbador suena (1 mA).</summary>
    public const double BuzzAmps = 1e-3;

    /// <summary>Referencias de los zumbadores (<see cref="ComponentDefinition.IsBuzzer"/>) por los que pasa más de <see cref="BuzzAmps"/>; vacía sin instantánea.</summary>
    public static IReadOnlyList<string> Buzzing(SimulationSnapshot? snapshot, Core.Circuit.Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        if (snapshot is null)
        {
            return [];
        }

        var buzzing = new List<string>();
        foreach (var component in circuit.Components)
        {
            if (catalog.Get(component.DefinitionId).IsBuzzer && Math.Abs(snapshot.Current(component.Reference)) > BuzzAmps)
            {
                buzzing.Add(component.Reference);
            }
        }

        return buzzing;
    }
}

/// <summary>
/// Pitidos de la simulación con el beeper de Windows (<see cref="Console.Beep(int, int)"/>, sin dependencias y sin WinUI):
/// un hilo propio repite el zumbido en ráfagas mientras <see cref="Buzz"/> esté activo y cuela los chasquidos de
/// <see cref="Pop"/> antes que él. Si el beeper no existe en el equipo se apaga solo, sin avisar.
/// </summary>
public sealed partial class SimulationSounds(Action<int, int>? beep = null) : IDisposable
{
    /// <summary>Tono del zumbador: 2 kHz en ráfagas de 80 ms.</summary>
    public const int BuzzHertz = 2093;
    /// <summary>Chasquido del LED quemado: dos tonos descendentes (3,3 kHz y 1,1 kHz).</summary>
    public static readonly (int Hertz, int Milliseconds)[] PopTones = [(3297, 40), (1108, 60)];

    private readonly Action<int, int> _beep = beep ?? DefaultBeep;
    private readonly object _gate = new();
    private Thread? _thread;
    private bool _buzzing;
    private int _pops;
    private bool _dead;
    private bool _quit;

    /// <summary>El zumbador está sonando (hasta el siguiente <c>Buzz(false)</c> o si el beeper falla).</summary>
    public bool Buzzing { get { lock (_gate) return _buzzing; } }

    /// <summary>Chasquidos pedidos que el hilo aún no ha tocado (pruebas).</summary>
    public int PendingPops { get { lock (_gate) return _pops; } }

    /// <summary>El hilo arranca al primer uso y se queda dormido el resto; apagar solo cambia la marca.</summary>
    public void Buzz(bool on)
    {
        lock (_gate)
        {
            _buzzing = on;
            if (on) Ensure();
        }
    }

    /// <summary>Un chasquido por LED quemado; los que lleguen seguidos se tocan en orden.</summary>
    public void Pop()
    {
        lock (_gate)
        {
            _pops++;
            Ensure();
        }
    }

    private void Ensure()
    {
        if (_thread is null && !_dead)
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Sonido" };
            _thread.Start();
        }
    }

    private void Loop()
    {
        while (true)
        {
            bool buzz, quit;
            int pops;
            lock (_gate) { buzz = _buzzing; pops = _pops; quit = _quit; }
            if (quit)
            {
                return;
            }

            try
            {
                if (pops > 0)
                {
                    foreach (var (hertz, milliseconds) in PopTones) _beep(hertz, milliseconds);
                    lock (_gate) _pops = Math.Max(0, _pops - 1);
                }
                else if (buzz)
                {
                    _beep(BuzzHertz, 80);
                }
                else
                {
                    Thread.Sleep(25);
                }
            }
            catch (Exception ex) when (ex is PlatformNotSupportedException or IOException or System.Runtime.InteropServices.ExternalException)
            {
                lock (_gate) { _dead = true; _buzzing = false; _pops = 0; }
                return;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate) { _quit = true; _buzzing = false; }
        _thread?.Join(500);
    }

    /// <summary><see cref="Console.Beep(int, int)"/> solo existe en Windows; en otra plataforma (pruebas en CI) solo espera el tiempo del tono.</summary>
    private static void DefaultBeep(int hertz, int milliseconds)
    {
        if (OperatingSystem.IsWindows()) Console.Beep(hertz, milliseconds);
        else Thread.Sleep(milliseconds);
    }
}
