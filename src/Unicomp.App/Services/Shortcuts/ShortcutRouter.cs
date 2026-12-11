// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Shortcuts;

namespace Unicomp.App.Services.Shortcuts;

/// <summary>Dónde está el foco de teclado cuando llega una tecla (reglas en diseno.md §2 «Foco de teclado»).</summary>
public enum KeyFocus
{
    /// <summary>Un botón, una pestaña o nada: todo pasa salvo Espacio, Intro y las teclas de moverse, que son del control.</summary>
    Other,

    /// <summary>En un cuadro de texto: solo Esc y las acciones que lo permiten con Ctrl, Alt o tecla de función.</summary>
    TextInput,

    /// <summary>En un menú abierto con el teclado: las teclas sin Ctrl, Alt ni Win son del menú.</summary>
    KeyboardMenu,

    /// <summary>En una lista (catálogo, avisos, pasos): solo pasan Supr y los acordes con Ctrl.</summary>
    List,

    /// <summary>En el lienzo: pasan todas las teclas del catálogo.</summary>
    Canvas,

    /// <summary>En el editor de código (F2.2): como un cuadro de texto, pero Esc y las teclas que el editor hace suyas (Ctrl+F, F8…) se quedan en él.</summary>
    Code,
}

/// <summary>
/// Lanza las acciones: une cada id del <see cref="ShortcutRegistry"/> con quien lo ejecuta y decide qué hacer con cada
/// combinación que llega de la ventana. Menús y botones también pasan por <see cref="Invoke"/>, así una acción se
/// comporta igual y avisa por <see cref="Invoked"/> venga de donde venga.
/// </summary>
public sealed partial class ShortcutRouter(ShortcutRegistry registry)
{
    private const int Escape = 0x1B;
    private const int Delete = 0x2E;

    private readonly Dictionary<string, (Action Execute, Func<bool>? CanExecute)> _bindings = new(StringComparer.Ordinal);
    private readonly List<Func<ShortcutAction, bool>> _restrictions = [];

    public ShortcutRegistry Registry { get; } = registry ?? throw new ArgumentNullException(nameof(registry));

    /// <summary>Se lanzó una acción, desde el teclado, un menú o un botón.</summary>
    public event EventHandler<string>? Invoked;

    /// <summary>El acorde que está lanzando la acción en curso, o <c>null</c> si viene de un menú o un botón: lo leen las acciones que agrupan varias teclas (mover la selección con las cuatro flechas).</summary>
    public KeyChord? LastChord { get; private set; }

    /// <summary>Une la acción con quien la ejecuta; con <paramref name="canExecute"/> en <c>false</c> la tecla sigue su camino.</summary>
    public void Bind(string actionId, Action execute, Func<bool>? canExecute = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentNullException.ThrowIfNull(execute);
        _bindings[actionId] = (execute, canExecute);
    }

    public bool CanInvoke(string actionId) =>
        _bindings.TryGetValue(actionId, out var binding) && (binding.CanExecute?.Invoke() ?? true);

    /// <summary>Ejecuta la acción si alguien puede; <c>true</c> si se ejecutó.</summary>
    public bool Invoke(string actionId)
    {
        if (!CanInvoke(actionId))
        {
            return false;
        }

        _bindings[actionId].Execute();
        Invoked?.Invoke(this, actionId);
        return true;
    }

    /// <summary>
    /// Una tecla de la ventana. <c>true</c> si es un atajo y se consumió: la ventana la marca como manejada para que
    /// ningún control la use también.
    /// </summary>
    public bool Dispatch(KeyChord chord, bool isRepeat, KeyFocus focus)
    {
        if (Pick(chord) is not { } action || !Passes(chord, action, focus))
        {
            return false;
        }

        string actionId = action.Id;

        if (_restrictions.Exists(allowed => !allowed(action)))
        {
            return false;
        }

        if (isRepeat && !action.Repeats)
        {
            // Se consume para que la repetición no llegue a un control, pero no se lanza otra vez.
            return CanInvoke(actionId);
        }

        LastChord = chord;
        try
        {
            return Invoke(actionId);
        }
        finally
        {
            LastChord = null;
        }
    }

    /// <summary>Contexto de edición activo (<c>sketch</c> en el boceto): sus teclas mandan sobre las globales; null fuera de él.</summary>
    public string? Context { get; set; }

    /// <summary>La acción de esa tecla: la del contexto activo si la hay; si no, la primera global. Las de otro contexto no cuentan.</summary>
    private ShortcutAction? Pick(KeyChord chord)
    {
        ShortcutAction? global = null;
        foreach (string id in Registry.FindActions(chord))
        {
            if (Registry.Find(id) is not { } action)
            {
                continue;
            }

            if (action.Context is not null && action.Context == Context)
            {
                return action;
            }

            if (action.Context is null)
            {
                global ??= action;
            }
        }

        return global;
    }

    /// <summary>Hasta que se libera lo devuelto, el teclado solo lanza las acciones que cumplen <paramref name="allowed"/>; los menús no cambian.</summary>
    public IDisposable Restrict(Func<ShortcutAction, bool> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        _restrictions.Add(allowed);
        return new Lift(this, allowed);
    }

    private static bool Passes(KeyChord chord, ShortcutAction action, KeyFocus focus) => focus switch
    {
        KeyFocus.Canvas => true,
        KeyFocus.TextInput => chord.Key == Escape || (action.WorksInTextInput && (HasControlOrAlt(chord) || IsFunctionKey(chord.Key))),
        KeyFocus.Code => action.WorksInTextInput && (HasControlOrAlt(chord) || IsFunctionKey(chord.Key)) && !CodeOwned.Contains(action.Id),
        KeyFocus.KeyboardMenu => (chord.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Windows)) != 0,
        KeyFocus.List => chord.Key == Delete || chord.Modifiers.HasFlag(KeyModifiers.Control),
        _ => HasControlOrAlt(chord) || !IsNavigationKey(chord.Key),
    };

    // Buscar (Ctrl+F), ir al principio (Ctrl+Inicio), tamaño de letra (Ctrl+0) y siguiente problema (F8) son del editor, como en VS Code.
    private static readonly HashSet<string> CodeOwned = new(StringComparer.Ordinal) { "view.searchCatalog", "view.centerSelection", "view.zoom100", "view.rightPanel" };

    private static bool HasControlOrAlt(KeyChord chord) => (chord.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt)) != 0;

    private static bool IsFunctionKey(int key) => key is >= 0x70 and <= 0x87;

    // Espacio, Intro, Tab, flechas, Inicio, Fin, RePág y AvPág: un botón o una pestaña con el foco las usa para activarse o moverse.
    private static bool IsNavigationKey(int key) => key is 0x20 or 0x0D or 0x09 or (>= 0x21 and <= 0x28);

    // partial: bajo CsWinRT IDisposable es IClosable y el analizador AOT lo exige.
    private sealed partial class Lift(ShortcutRouter router, Func<ShortcutAction, bool> allowed) : IDisposable
    {
        public void Dispose() => router._restrictions.Remove(allowed);
    }
}
