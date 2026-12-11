// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;

namespace Unicomp.Core.Collab;

/// <summary>
/// Quién es quien en el trabajo en grupo (ronda E0, diseno-equipo-animacion-plataformas.md §8.1 y §8.8): un alias, un color
/// y unas iniciales, sin correo ni cuenta. Lo guarda Preferencias › Equipo; comentarios (E1) e historial (E2) lo firman así.
/// </summary>
public sealed record TeamIdentity(string Alias, string Color, string Initials)
{
    public const int MaxAlias = 40;

    /// <summary>Los colores de las chinchetas y del historial, con nombre para quien no distinga el color.</summary>
    public static readonly IReadOnlyList<(string Name, string Hex)> Palette =
    [
        ("Azul", "#2F6FDE"), ("Verde", "#2E9E4F"), ("Naranja", "#E07B1F"), ("Morado", "#8A4FD1"),
        ("Rojo", "#D2383C"), ("Turquesa", "#1A9C9C"), ("Rosa", "#D2468F"), ("Marrón", "#8C5A2B"),
    ];

    /// <summary>El alias limpio (sin espacios de más ni caracteres de control, hasta 40), o el motivo por el que no vale.</summary>
    public static (string? Alias, string? Problem) CleanAlias(string? text)
    {
        string alias = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (alias.Length == 0) return (null, null);
        if (alias.Any(char.IsControl)) return (null, "El alias no puede llevar caracteres de control.");
        // Privacidad (§8.8): un alias, nunca un correo.
        if (alias.Contains('@', StringComparison.Ordinal)) return (null, "Pon un alias, no un correo: los demás solo ven el alias.");
        if (alias.Length <= MaxAlias) return (alias, null);
        // Sin partir un emoji (par sustituto) por la mitad.
        return (alias[..(char.IsHighSurrogate(alias[MaxAlias - 1]) ? MaxAlias - 1 : MaxAlias)].TrimEnd(), null);
    }

    /// <summary>Iniciales de las dos primeras palabras («Ana María» → «AM»; «Ana» → «AN»).</summary>
    public static string InitialsOf(string alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        var words = alias.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => new StringInfo(w)).Where(w => w.LengthInTextElements > 0).ToList();
        if (words.Count == 0) return "";
        string initials = words.Count == 1
            ? words[0].SubstringByTextElements(0, Math.Min(2, words[0].LengthInTextElements))
            : words[0].SubstringByTextElements(0, 1) + words[1].SubstringByTextElements(0, 1);
        return initials.ToUpper(CultureInfo.CurrentCulture);
    }

    /// <summary>Un color de la paleta que sale siempre igual para el mismo alias.</summary>
    public static string ColorFor(string alias)
    {
        ArgumentNullException.ThrowIfNull(alias);
        uint hash = 2166136261;
        foreach (char c in alias.ToUpperInvariant()) hash = (hash ^ c) * 16777619;
        return Palette[(int)(hash % (uint)Palette.Count)].Hex;
    }

    /// <summary>La identidad desde lo que escribió la persona: sin alias no hay identidad; sin color ni iniciales, los que salen del alias.</summary>
    public static TeamIdentity? From(string? alias, string? color, string? initials)
    {
        if (CleanAlias(alias).Alias is not { } clean) return null;
        string hex = Palette.Any(p => string.Equals(p.Hex, color?.Trim(), StringComparison.OrdinalIgnoreCase)) ? color!.Trim().ToUpperInvariant() : ColorFor(clean);
        string mine = string.Concat((initials ?? "").Where(char.IsLetterOrDigit)).ToUpper(CultureInfo.CurrentCulture);
        return new TeamIdentity(clean, hex, mine.Length is > 0 and <= 3 ? mine : InitialsOf(clean));
    }
}
