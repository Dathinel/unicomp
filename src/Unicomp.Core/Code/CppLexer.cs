// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code;

/// <summary>Qué es cada trozo de una línea, para el color (y el tipo que pondrán encima los tokens semánticos del LSP).</summary>
public enum CodeTokenKind : byte
{
    Text,
    Keyword,
    Type,
    Number,
    StringLiteral,
    CharLiteral,
    Comment,
    Preprocessor,
    Function,
    ArduinoFunction,
    ArduinoConstant,
    Operator,
}

public readonly record struct CodeToken(int Start, int Length, CodeTokenKind Kind);

/// <summary>Lo que una línea deja abierto para la siguiente: un comentario de bloque, una cadena o una directiva con «\» al final.</summary>
public enum LexState : byte
{
    Normal,
    BlockComment,
    StringContinued,
    PreprocessorContinued,
    TripleDouble,
    TripleSingle,
}

/// <summary>
/// Léxico rápido de C++ de Arduino (diseno-micros-fisica.md §3.2): colorea en el primer pintado sin esperar al LSP. Línea a línea,
/// con el estado que pasa de una a otra; las palabras de Arduino salen de <see cref="ArduinoWords"/>.
/// </summary>
public static class CppLexer
{
    public static LexState Tokenize(string line, LexState state, List<CodeToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(tokens);
        int i = 0, n = line.Length;
        if (state == LexState.BlockComment)
        {
            int end = line.IndexOf("*/", StringComparison.Ordinal);
            if (end < 0)
            {
                if (n > 0) tokens.Add(new CodeToken(0, n, CodeTokenKind.Comment));
                return LexState.BlockComment;
            }

            tokens.Add(new CodeToken(0, end + 2, CodeTokenKind.Comment));
            i = end + 2;
        }
        else if (state == LexState.PreprocessorContinued)
        {
            if (n > 0) tokens.Add(new CodeToken(0, n, CodeTokenKind.Preprocessor));
            return n > 0 && line[^1] == '\\' ? LexState.PreprocessorContinued : LexState.Normal;
        }
        else if (state == LexState.StringContinued)
        {
            int end = StringEnd(line, 0, '"', out bool continued);
            tokens.Add(new CodeToken(0, end, CodeTokenKind.StringLiteral));
            if (continued) return LexState.StringContinued;
            i = end;
        }

        while (i < n)
        {
            char c = line[i];
            if (c is ' ' or '\t')
            {
                i++;
                continue;
            }

            if (c == '/' && i + 1 < n && line[i + 1] == '/')
            {
                tokens.Add(new CodeToken(i, n - i, CodeTokenKind.Comment));
                return LexState.Normal;
            }

            if (c == '/' && i + 1 < n && line[i + 1] == '*')
            {
                int end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    tokens.Add(new CodeToken(i, n - i, CodeTokenKind.Comment));
                    return LexState.BlockComment;
                }

                tokens.Add(new CodeToken(i, end + 2 - i, CodeTokenKind.Comment));
                i = end + 2;
                continue;
            }

            if (c == '#' && line.AsSpan(0, i).IsWhiteSpace())
            {
                // La directiva entera; un comentario detrás se colorea como comentario. #include <…> va como cadena.
                int comment = CommentStart(line, i);
                int end = comment < 0 ? n : comment;
                int word = i + 1;
                while (word < end && line[word] is ' ' or '\t') word++;
                int wordEnd = word;
                while (wordEnd < end && char.IsLetter(line[wordEnd])) wordEnd++;
                tokens.Add(new CodeToken(i, wordEnd - i, CodeTokenKind.Preprocessor));
                LexRest(line, wordEnd, end, tokens, include: line.AsSpan(word, wordEnd - word).SequenceEqual("include"));
                if (comment >= 0)
                {
                    if (line.IndexOf("/*", comment, StringComparison.Ordinal) == comment && line.IndexOf("*/", comment + 2, StringComparison.Ordinal) < 0)
                    {
                        tokens.Add(new CodeToken(comment, n - comment, CodeTokenKind.Comment));
                        return LexState.BlockComment;
                    }

                    tokens.Add(new CodeToken(comment, n - comment, CodeTokenKind.Comment));
                }

                return comment < 0 && n > 0 && line[^1] == '\\' ? LexState.PreprocessorContinued : LexState.Normal;
            }

            int next = LexOne(line, i, n, tokens, out bool openString);
            if (openString) return LexState.StringContinued;
            i = next;
        }

        return LexState.Normal;
    }

    private static void LexRest(string line, int from, int to, List<CodeToken> tokens, bool include)
    {
        int i = from;
        while (i < to)
        {
            char c = line[i];
            if (c is ' ' or '\t')
            {
                i++;
                continue;
            }

            if (include && c == '<')
            {
                int close = line.IndexOf('>', i);
                int end = close < 0 || close >= to ? to : close + 1;
                tokens.Add(new CodeToken(i, end - i, CodeTokenKind.StringLiteral));
                i = end;
                continue;
            }

            i = LexOne(line, i, to, tokens, out _);
        }
    }

    private static int LexOne(string line, int i, int n, List<CodeToken> tokens, out bool openString)
    {
        openString = false;
        char c = line[i];
        if (c == '"' || ((c is 'R' or 'L' or 'u' or 'U') && i + 1 < n && line[i + 1] == '"'))
        {
            int q = c == '"' ? i : i + 1;
            if (c == 'R')
            {
                // Cadena cruda R"(…)": hasta el cierre en esta línea (las de varias líneas no se siguen).
                int close = line.IndexOf(")\"", q, StringComparison.Ordinal);
                int endRaw = close < 0 ? n : close + 2;
                tokens.Add(new CodeToken(i, endRaw - i, CodeTokenKind.StringLiteral));
                return endRaw;
            }

            int end = StringEnd(line, q + 1, '"', out bool continued);
            tokens.Add(new CodeToken(i, end - i, CodeTokenKind.StringLiteral));
            openString = continued;
            return end;
        }

        if (c == '\'')
        {
            int end = StringEnd(line, i + 1, '\'', out _);
            tokens.Add(new CodeToken(i, end - i, CodeTokenKind.CharLiteral));
            return end;
        }

        if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(line[i + 1])))
        {
            int end = i + 1;
            while (end < n && (char.IsLetterOrDigit(line[end]) || line[end] is '.' or '_' or '\''
                               || (line[end] is '+' or '-' && line[end - 1] is 'e' or 'E' or 'p' or 'P' && !IsHex(line, i)))) end++;
            tokens.Add(new CodeToken(i, end - i, CodeTokenKind.Number));
            return end;
        }

        if (char.IsLetter(c) || c == '_')
        {
            int end = i + 1;
            while (end < n && (char.IsLetterOrDigit(line[end]) || line[end] == '_')) end++;
            string word = line[i..end];
            var kind = Classify(word);
            if (kind == CodeTokenKind.Text)
            {
                int k = end;
                while (k < n && line[k] is ' ' or '\t') k++;
                if (k < n && line[k] == '(') kind = CodeTokenKind.Function;
            }

            tokens.Add(new CodeToken(i, end - i, kind));
            return end;
        }

        int start = i;
        while (i < n && "+-*/%=<>!&|^~?:;,.()[]{}".Contains(line[i], StringComparison.Ordinal))
        {
            if (line[i] == '/' && i + 1 < n && line[i + 1] is '/' or '*') break;
            i++;
        }

        if (i > start)
        {
            tokens.Add(new CodeToken(start, i - start, CodeTokenKind.Operator));
            return i;
        }

        tokens.Add(new CodeToken(i, 1, CodeTokenKind.Text));
        return i + 1;
    }

    private static bool IsHex(string line, int start) => start + 1 < line.Length && line[start] == '0' && line[start + 1] is 'x' or 'X';

    /// <summary>Fin de una cadena o carácter que empieza en <paramref name="from"/>; «\» al final de la línea la deja abierta.</summary>
    private static int StringEnd(string line, int from, char quote, out bool continued)
    {
        continued = false;
        for (int i = from; i < line.Length; i++)
        {
            if (line[i] == '\\')
            {
                if (i + 1 == line.Length)
                {
                    continued = quote == '"';
                    return line.Length;
                }

                i++;
                continue;
            }

            if (line[i] == quote) return i + 1;
        }

        return line.Length;
    }

    // Dónde empieza un comentario en una directiva, fuera de cadenas.
    private static int CommentStart(string line, int from)
    {
        bool str = false;
        for (int i = from; i + 1 < line.Length; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (line[i] == '"') str = !str;
            if (!str && line[i] == '/' && line[i + 1] is '/' or '*') return i;
        }

        return -1;
    }

    public static CodeTokenKind Classify(string word)
    {
        ArgumentNullException.ThrowIfNull(word);
        if (ArduinoWords.Keywords.Contains(word)) return CodeTokenKind.Keyword;
        if (ArduinoWords.Types.Contains(word)) return CodeTokenKind.Type;
        if (ArduinoWords.Constants.Contains(word)) return CodeTokenKind.ArduinoConstant;
        if (ArduinoWords.Functions.Contains(word)) return CodeTokenKind.ArduinoFunction;
        return CodeTokenKind.Text;
    }
}
