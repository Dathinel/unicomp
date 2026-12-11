// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code;

/// <summary>
/// Léxico rápido de Python para MicroPython (diseno-micros-fisica.md §3.4): palabras clave, nombres de <c>def</c> y <c>class</c>,
/// comentarios con «#», cadenas (con prefijo r, b, f, u y triples, que pasan de una línea a otra) y números. Los colores de después
/// los pone Jedi si está.
/// </summary>
public static class PythonLexer
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "False", "None", "True", "and", "as", "assert", "async", "await", "break", "class", "continue", "def", "del", "elif", "else",
        "except", "finally", "for", "from", "global", "if", "import", "in", "is", "lambda", "nonlocal", "not", "or", "pass", "raise",
        "return", "try", "while", "with", "yield",
    };

    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "int", "str", "float", "bool", "list", "dict", "tuple", "set", "bytes", "bytearray", "object", "memoryview",
    };

    private static readonly HashSet<string> Builtins = new(StringComparer.Ordinal)
    {
        "print", "len", "range", "open", "abs", "min", "max", "sum", "sorted", "enumerate", "zip", "map", "filter", "isinstance", "input", "round", "const",
    };

    public static LexState Tokenize(string line, LexState state, List<CodeToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(tokens);
        int i = 0, n = line.Length;
        if (state is LexState.TripleDouble or LexState.TripleSingle)
        {
            string close = state == LexState.TripleDouble ? "\"\"\"" : "'''";
            int end = IndexOfClosing(line, 0, close);
            if (end < 0)
            {
                if (n > 0) tokens.Add(new CodeToken(0, n, CodeTokenKind.StringLiteral));
                return state;
            }

            tokens.Add(new CodeToken(0, end + 3, CodeTokenKind.StringLiteral));
            i = end + 3;
        }

        bool afterDef = false;
        while (i < n)
        {
            char c = line[i];
            if (c is ' ' or '\t') { i++; continue; }
            if (c == '#')
            {
                tokens.Add(new CodeToken(i, n - i, CodeTokenKind.Comment));
                return LexState.Normal;
            }

            if (c == '@' && line.AsSpan(0, i).Trim().IsEmpty)
            {
                tokens.Add(new CodeToken(i, n - i, CodeTokenKind.Preprocessor));
                return LexState.Normal;
            }

            if (c is '"' or '\'' || IsStringPrefix(line, i))
            {
                int start = i;
                while (line[i] is not ('"' or '\'')) i++;
                char q = line[i];
                string triple = new(q, 3);
                if (string.CompareOrdinal(line, i, triple, 0, 3) == 0)
                {
                    int end = IndexOfClosing(line, i + 3, triple);
                    if (end < 0)
                    {
                        tokens.Add(new CodeToken(start, n - start, CodeTokenKind.StringLiteral));
                        return q == '"' ? LexState.TripleDouble : LexState.TripleSingle;
                    }

                    i = end + 3;
                }
                else
                {
                    i++;
                    while (i < n && line[i] != q)
                    {
                        if (line[i] == '\\') i++;
                        i++;
                    }

                    i = Math.Min(n, i + 1);
                }

                tokens.Add(new CodeToken(start, i - start, CodeTokenKind.StringLiteral));
                continue;
            }

            if (char.IsAsciiDigit(c) || c == '.' && i + 1 < n && char.IsAsciiDigit(line[i + 1]))
            {
                int start = i;
                while (i < n && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '.' or '_')) i++;
                tokens.Add(new CodeToken(start, i - start, CodeTokenKind.Number));
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < n && (char.IsLetterOrDigit(line[i]) || line[i] == '_')) i++;
                string word = line[start..i];
                var kind = afterDef ? CodeTokenKind.Function
                    : Keywords.Contains(word) ? CodeTokenKind.Keyword
                    : Types.Contains(word) ? CodeTokenKind.Type
                    : Builtins.Contains(word) ? CodeTokenKind.Function
                    : i < n && line[i] == '(' ? CodeTokenKind.Function
                    : CodeTokenKind.Text;
                afterDef = !afterDef && word is "def" or "class";
                if (kind != CodeTokenKind.Text) tokens.Add(new CodeToken(start, i - start, kind));
                continue;
            }

            if ("+-*/%=<>!&|^~".Contains(c, StringComparison.Ordinal)) tokens.Add(new CodeToken(i, 1, CodeTokenKind.Operator));
            i++;
        }

        return LexState.Normal;
    }

    private static int IndexOfClosing(string line, int from, string close)
    {
        for (int i = from; i + 3 <= line.Length; i++)
        {
            if (line[i] == '\\') { i++; continue; }
            if (string.CompareOrdinal(line, i, close, 0, 3) == 0) return i;
        }

        return -1;
    }

    // r"…", b'…', f"…", rb"…", Rb"…": hasta dos letras de prefijo pegadas a una comilla.
    private static bool IsStringPrefix(string line, int i)
    {
        int j = i;
        while (j < line.Length && j - i < 2 && "rRbBfFuU".Contains(line[j], StringComparison.Ordinal)) j++;
        return j > i && j < line.Length && line[j] is '"' or '\'' && (i == 0 || !(char.IsLetterOrDigit(line[i - 1]) || line[i - 1] == '_'));
    }
}
