// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Settings;
using Unicomp.Core.Code;

namespace Unicomp.App.Views.Code.Logic;

/// <summary>
/// Los colores del editor de código para el tema aplicado (ARGB): el fondo es el del lienzo y cada tipo de token parte de una
/// paleta oscura o clara (la de VS Code Dark+ y Light+, que el alumno ya conoce del Arduino IDE 2) y se aleja del fondo hasta
/// 4,5:1. Con Alto contraste todo es texto salvo palabras clave y comentarios.
/// </summary>
public sealed record CodeColors(uint Background, uint Text, uint LineNumber, uint CurrentLineNumber, uint CurrentLine, uint Selection, uint SelectionInactive,
    uint Caret, uint Error, uint Warning, uint Info, uint Guide, uint Match, uint Bracket, uint FoldMarker, uint Breakpoint, uint MinimapView, uint[] Tokens)
{
    private static readonly uint[] Dark =
    [
        0xFFD4D4D4u, // Text
        0xFF569CD6u, // Keyword
        0xFF4EC9B0u, // Type
        0xFFB5CEA8u, // Number
        0xFFCE9178u, // StringLiteral
        0xFFCE9178u, // CharLiteral
        0xFF6A9955u, // Comment
        0xFFC586C0u, // Preprocessor
        0xFFDCDCAAu, // Function
        0xFFE5C07Bu, // ArduinoFunction
        0xFF4FC1FFu, // ArduinoConstant
        0xFFD4D4D4u, // Operator
    ];

    private static readonly uint[] Light =
    [
        0xFF1F1F1Fu,
        0xFF0000FFu,
        0xFF267F99u,
        0xFF098658u,
        0xFFA31515u,
        0xFFA31515u,
        0xFF008000u,
        0xFFAF00DBu,
        0xFF795E26u,
        0xFF8A5A00u,
        0xFF0070C1u,
        0xFF1F1F1Fu,
    ];

    public uint Token(CodeTokenKind kind) => Tokens[(int)kind];

    public static CodeColors For(IReadOnlyDictionary<string, uint> theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        uint bg = theme["CanvasColor"];
        uint text = theme["TextColor"];
        bool light = Themes.IsLight(theme);
        bool contrast = bg == 0xFF000000 && text == 0xFFFFFFFF;
        uint[] tokens;
        if (contrast)
        {
            tokens = [.. Enumerable.Repeat(text, Dark.Length)];
            tokens[(int)CodeTokenKind.Keyword] = theme["AccentColor"];
            tokens[(int)CodeTokenKind.Comment] = 0xFF3FF23F;
        }
        else
        {
            tokens = [.. (light ? Light : Dark).Select(c => ColorMath.EnsureContrast(c, bg, ColorMath.TextContrast).Color)];
            tokens[(int)CodeTokenKind.Text] = text;
            tokens[(int)CodeTokenKind.Operator] = text;
        }

        uint accent = theme["AccentColor"];
        return new CodeColors(
            Background: bg,
            Text: text,
            LineNumber: ColorMath.EnsureContrast(theme["TextMutedColor"], bg, ColorMath.TextContrast).Color,
            CurrentLineNumber: text,
            CurrentLine: light ? 0x0F000000u : 0x14FFFFFFu,
            Selection: ColorMath.WithAlpha(accent, 0x59),
            SelectionInactive: light ? 0x26000000u : 0x26FFFFFFu,
            Caret: text,
            Error: theme["WarningErrorColor"],
            Warning: theme["WarningColor"],
            Info: theme["InfoColor"],
            Guide: light ? 0x24000000u : 0x24FFFFFFu,
            Match: light ? 0x66F2B134u : 0x55F2B134u,
            Bracket: light ? 0x33000000u : 0x40FFFFFFu,
            FoldMarker: theme["TextMutedColor"],
            Breakpoint: theme["WarningErrorColor"],
            MinimapView: light ? 0x1A000000u : 0x1FFFFFFFu,
            Tokens: tokens);
    }
}
