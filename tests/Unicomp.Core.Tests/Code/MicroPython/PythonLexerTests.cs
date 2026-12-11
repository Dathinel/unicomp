// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code;

namespace Unicomp.Core.Tests.Code.MicroPython;

public class PythonLexerTests
{
    private static (List<(string Text, CodeTokenKind Kind)> Tokens, LexState End) Lex(string line, LexState start = LexState.Normal)
    {
        var tokens = new List<CodeToken>();
        var end = PythonLexer.Tokenize(line, start, tokens);
        return ([.. tokens.Select(t => (line.Substring(t.Start, t.Length), t.Kind))], end);
    }

    [Fact]
    public void Colorea_palabras_clave_comentarios_cadenas_y_numeros()
    {
        var (tokens, end) = Lex("def leer(pin):  # temperatura");
        Assert.Equal(LexState.Normal, end);
        Assert.Contains(("def", CodeTokenKind.Keyword), tokens);
        Assert.Contains(("leer", CodeTokenKind.Function), tokens);
        Assert.Contains(("# temperatura", CodeTokenKind.Comment), tokens);
        Assert.Contains(("0x28", CodeTokenKind.Number), Lex("rom = 0x28").Tokens);
        Assert.Contains(("f\"T={t}\"", CodeTokenKind.StringLiteral), Lex("print(f\"T={t}\")").Tokens);
        Assert.Contains(("'a # no es comentario'", CodeTokenKind.StringLiteral), Lex("x = 'a # no es comentario'").Tokens);
    }

    [Fact]
    public void Una_cadena_triple_pasa_de_una_linea_a_otra()
    {
        var (first, state) = Lex("doc = \"\"\"Lee el sensor");
        Assert.Equal(LexState.TripleDouble, state);
        Assert.Equal(CodeTokenKind.StringLiteral, first.Last().Kind);
        var (middle, still) = Lex("sigue # esto no es comentario", state);
        Assert.Equal(LexState.TripleDouble, still);
        Assert.Single(middle);
        var (last, end) = Lex("fin\"\"\" + 'x'", still);
        Assert.Equal(LexState.Normal, end);
        Assert.Equal("fin\"\"\"", last[0].Text);
        Assert.Contains(("'x'", CodeTokenKind.StringLiteral), last);
    }

    [Fact]
    public void Un_nombre_que_acaba_en_r_no_se_toma_por_prefijo_de_cadena()
    {
        var (tokens, _) = Lex("for'x' in ldr");
        Assert.Contains(("for", CodeTokenKind.Keyword), tokens);
        Assert.Contains(("'x'", CodeTokenKind.StringLiteral), tokens);
        Assert.DoesNotContain(tokens, t => t.Kind == CodeTokenKind.StringLiteral && t.Text.StartsWith("for", StringComparison.Ordinal));
    }
}
