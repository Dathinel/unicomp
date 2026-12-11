// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Catalog;
using Unicomp.Core.Schematic;

namespace Unicomp.App.Views.Inspector.Logic;

/// <summary>Lo del inspector que no necesita WinUI: lo común de varias piezas, los dígitos de la edición directa, los modelos intercambiables y los textos.</summary>
public static class InspectorFields
{
    /// <summary>Las notas más largas que esto no van a un cuadro de texto editable (ver <see cref="NotesForBox"/>).</summary>
    public const int MaxEditableNotes = 100_000;

    /// <summary>
    /// Lo que enseña el cuadro de notas y si se puede editar: unas notas de megas (un montaje dañado o pegado sin querer) dejaban la
    /// interfaz decenas de segundos maquetándolas (modo caos, semilla 102); se dice cuántos caracteres son y se conservan sin tocarlas.
    /// </summary>
    public static (string Text, bool Editable) NotesForBox(string notes)
    {
        ArgumentNullException.ThrowIfNull(notes);
        return notes.Length <= MaxEditableNotes
            ? (notes, true)
            : ($"Las notas tienen {notes.Length.ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(",", " ", StringComparison.Ordinal)} caracteres: son demasiadas para editarlas aquí. Se conservan tal cual al guardar.", false);
    }

    /// <summary>Lo que se muestra cuando las piezas seleccionadas no coinciden (diseno.md §3.4).</summary>
    public const string Mixed = "—";

    /// <summary>El valor si todas las piezas lo comparten (null cuenta como vacío), <see cref="Mixed"/> si difieren, vacío sin piezas.</summary>
    public static string Common(IEnumerable<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        string? first = null;
        foreach (string? value in values)
        {
            string text = value ?? "";
            if (first is null) first = text;
            else if (text != first) return Mixed;
        }

        return first ?? "";
    }

    /// <summary>El campo Valor vale para todas: cada pieza tiene valor y todas de la misma magnitud (resistencia y condensador no: «1k» sería 1 kΩ y 1 kF).</summary>
    public static bool ShareMagnitude(IEnumerable<ComponentDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        string? unit = null;
        foreach (ComponentDefinition definition in definitions)
        {
            string u = SymbolShapes.Unit(definition);
            if (u.Length == 0 || (unit is not null && u != unit)) return false;
            unit = u;
        }

        return unit is not null;
    }

    /// <summary>El dígito de una tecla virtual (fila superior o teclado numérico), o null si no es un dígito.</summary>
    public static char? DigitOf(int virtualKey) => virtualKey switch
    {
        >= 0x30 and <= 0x39 => (char)('0' + virtualKey - 0x30),
        >= 0x60 and <= 0x69 => (char)('0' + virtualKey - 0x60),
        _ => null,
    };

    /// <summary>«R1» o «3 piezas: R1, R2, LED1».</summary>
    public static string Describe(IReadOnlyList<string> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        return references.Count == 1 ? references[0] : $"{references.Count} piezas: {string.Join(", ", references)}";
    }

    /// <summary>La pista de la barra de estado al llevar una pieza sin sitio como fantasma (InfoBar e inspector, B10).</summary>
    public static string PlacingHint(string reference) => $"Colocando {reference}: mueve el ratón sobre la protoboard, R gira, clic clava, Esc cancela.";

    /// <summary>Largo estimado de un cable: «4,2 cm» o «8 mm».</summary>
    public static string Length(float meters) =>
        (meters >= 0.01f ? (meters * 100).ToString("0.0", CultureInfo.InvariantCulture) + " cm" : (meters * 1000).ToString("0", CultureInfo.InvariantCulture) + " mm").Replace('.', ',');

    /// <summary>Modelos del catálogo por los que la pieza puede cambiarse sin perder sus cables (<see cref="ComponentCatalog.Compatible"/>), por nombre; la propia incluida.</summary>
    public static IReadOnlyList<ComponentDefinition> Models(ComponentCatalog catalog, ComponentDefinition like)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.Compatible(like).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
