// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Shortcuts;

namespace Unicomp.App.Services.Shortcuts;

/// <summary>
/// Una acción que se lanza por teclado, menú o botón: su id estable (el <c>Tag</c> de los menús), el texto, el grupo de
/// la guía de atajos y sus teclas de fábrica escritas como texto («Ctrl+Mayús+S», «Supr»). Mismo patrón que Rodaje, con un
/// solo estilo de teclado.
/// </summary>
public sealed class ShortcutAction
{
    public ShortcutAction(string id, string label, string group, params string[] keys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentException.ThrowIfNullOrWhiteSpace(group);
        ArgumentNullException.ThrowIfNull(keys);
        Id = id;
        Label = label;
        Group = group;
        DefaultKeys = Array.ConvertAll(keys, KeyChord.Parse);
    }

    public string Id { get; }

    /// <summary>Lo que hace, en español, como se ve en menús, pistas y en la página de atajos.</summary>
    public string Label { get; }

    /// <summary>Grupo de la guía: el prefijo del id (<c>file</c>, <c>edit</c>…), ver <see cref="ShortcutGroups"/>.</summary>
    public string Group { get; }

    public IReadOnlyList<KeyChord> DefaultKeys { get; }

    /// <summary>Sigue repitiéndose mientras la tecla está apretada (mover con las flechas, acercar).</summary>
    public bool Repeats { get; init; }

    /// <summary>Puede lanzarse con el foco en un cuadro de texto (solo con Ctrl, Alt o tecla de función: diseno.md §2).</summary>
    public bool WorksInTextInput { get; init; }

    /// <summary>Contexto en que vale la tecla (<c>sketch</c>: solo en el boceto, donde manda sobre la global de la misma tecla); null en todas partes.</summary>
    public string? Context { get; init; }
}
