// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code;

namespace Unicomp.Core.Tests.Code;

/// <summary>F2.1–F2.2: las órdenes de edición del control, sin WinUI (sangría, pares, varios cursores, líneas, portapapeles).</summary>
public sealed class CodeEditingTests
{
    // «|» marca el cursor; «[…]» una selección (ancla a la izquierda). Puede haber varios.
    private static CodeEditing Make(string marked)
    {
        var text = new System.Text.StringBuilder();
        var selections = new List<Selection>();
        int anchor = -1;
        foreach (char c in marked)
        {
            if (c == '|') selections.Add(Selection.Caret(text.Length));
            else if (c == '[') anchor = text.Length;
            else if (c == ']') selections.Add(new Selection(anchor, text.Length));
            else text.Append(c);
        }

        var e = new CodeEditing(new CodeDocument(text.ToString()));
        e.SetSelections(selections);
        return e;
    }

    private static string Show(CodeEditing e)
    {
        var text = e.Document.Text;
        var marks = new List<(int At, string Mark)>();
        foreach (var s in e.Selections)
        {
            if (s.IsEmpty) marks.Add((s.Active, "|"));
            else
            {
                marks.Add((s.Start, "["));
                marks.Add((s.End, "]"));
            }
        }

        foreach (var (at, mark) in marks.OrderByDescending(m => m.At).ThenBy(m => m.Mark == "[" ? 1 : 0)) text = text.Insert(at, mark);
        return text;
    }

    [Fact]
    public void Intro_tras_la_llave_sangra_y_baja_el_cierre()
    {
        var e = Make("void loop() {|}");
        e.NewLine();
        Assert.Equal("void loop() {\n  |\n}", Show(e));
        e.Type("x;");
        e.NewLine();
        Assert.Equal("void loop() {\n  x;\n  |\n}", Show(e));
    }

    [Fact]
    public void La_llave_de_cierre_quita_un_nivel()
    {
        var e = Make("if (a) {\n    |");
        e.Type("}");
        Assert.Equal("if (a) {\n  }|", Show(e));
    }

    [Fact]
    public void Los_pares_se_cierran_se_saltan_y_se_borran_juntos()
    {
        var e = Make("|");
        e.Type("(");
        Assert.Equal("(|)", Show(e));
        e.Type(")");
        Assert.Equal("()|", Show(e));
        var f = Make("x = |;");
        f.Type("\"");
        Assert.Equal("x = \"|\";", Show(f));
        f.Backspace();
        Assert.Equal("x = |;", Show(f));
        // Delante de una palabra no se cierra; tras una letra la comilla tampoco.
        var g = Make("|valor");
        g.Type("(");
        Assert.Equal("(|valor", Show(g));
        var h = Make("don|");
        h.Type("'");
        Assert.Equal("don'|", Show(h));
        // Con selección, el par la rodea.
        var s = Make("[LED_BUILTIN]");
        s.Type("(");
        Assert.Equal("([LED_BUILTIN])", Show(s));
    }

    [Fact]
    public void Retroceso_en_la_sangria_vuelve_a_la_parada_anterior()
    {
        var e = Make("      |x");
        e.Backspace();
        Assert.Equal("    |x", Show(e));
        var f = Make("   |x");
        f.Backspace();
        Assert.Equal("  |x", Show(f));
    }

    [Fact]
    public void Varios_cursores_escriben_y_borran_a_la_vez()
    {
        var e = Make("a|\nb|\nc|");
        e.Type(";");
        Assert.Equal("a;|\nb;|\nc;|", Show(e));
        e.Backspace();
        e.Backspace();
        Assert.Equal("|\n|\n|", Show(e));
        e.Undo();
        Assert.Equal("a|\nb|\nc|", Show(e));
        e.Undo();
        Assert.Equal("a;|\nb;|\nc;|", Show(e));
    }

    [Fact]
    public void Seleccion_en_columna_y_cursores_arriba_y_abajo()
    {
        var e = new CodeEditing(new CodeDocument("int a = 1;\nint bb = 2;\nint c = 3;"));
        e.ColumnSelect(new TextPosition(0, 4), new TextPosition(2, 5));
        Assert.Equal("int [a] = 1;\nint [b]b = 2;\nint [c] = 3;", Show(e));
        e.Type("x");
        Assert.Equal("int x| = 1;\nint x|b = 2;\nint x| = 3;", Show(e));

        var f = Make("ab|c\nd\nefg");
        f.AddCaretVertical(1);
        f.AddCaretVertical(1);
        Assert.Equal("ab|c\nd|\nef|g", Show(f));
        Assert.True(f.CollapseToPrimary());
        Assert.Single(f.Selections);
    }

    [Fact]
    public void Ctrl_D_elige_la_palabra_y_va_anadiendo_las_siguientes()
    {
        var e = Make("int |led = led + led;");
        Assert.True(e.AddNextOccurrence());
        Assert.Equal("int [led] = led + led;", Show(e));
        Assert.True(e.AddNextOccurrence());
        Assert.True(e.AddNextOccurrence());
        Assert.False(e.AddNextOccurrence());
        e.Type("pin");
        Assert.Equal("int pin| = pin| + pin|;", Show(e));
    }

    [Fact]
    public void Comentar_y_descomentar_lineas()
    {
        var e = Make("[  a();\n    b();\n]c();");
        e.ToggleLineComment();
        Assert.Equal("  // a();\n  //   b();\nc();", e.Document.Text);
        e.ToggleLineComment();
        Assert.Equal("  a();\n    b();\nc();", e.Document.Text);
    }

    [Fact]
    public void Sangrar_y_quitar_sangria_a_varias_lineas()
    {
        var e = Make("[a\nb]\nc");
        e.Indent();
        Assert.Equal("  a\n  b\nc", e.Document.Text);
        e.Outdent();
        e.Outdent();
        Assert.Equal("a\nb\nc", e.Document.Text);
        var f = Make("ab|c");
        f.Indent();
        Assert.Equal("ab  |c", Show(f));
    }

    [Fact]
    public void Mover_duplicar_y_borrar_lineas()
    {
        var e = Make("uno\ndo|s\ntres");
        e.MoveLines(-1);
        Assert.Equal("do|s\nuno\ntres", Show(e));
        e.MoveLines(-1);
        Assert.Equal("do|s\nuno\ntres", Show(e));
        e.MoveLines(1);
        e.MoveLines(1);
        Assert.Equal("uno\ntres\ndo|s", Show(e));
        e.DuplicateLines();
        Assert.Equal("uno\ntres\ndos\ndo|s", Show(e));
        e.DeleteLines();
        Assert.Equal("uno\ntres\ndos", e.Document.Text);
        // Cinco pasos: subir (el segundo intento no hizo nada), bajar dos veces, duplicar y borrar.
        for (int i = 0; i < 5; i++) Assert.True(e.Undo());
        Assert.Equal("uno\ndos\ntres", e.Document.Text);
    }

    [Fact]
    public void Copiar_sin_seleccion_copia_la_linea_y_pegar_la_pone_encima()
    {
        var e = Make("a|1\nb2");
        string copied = e.Copy(out bool whole);
        Assert.True(whole);
        Assert.Equal("a1\n", copied);
        e.Move(CaretMove.Down, false);
        e.Paste(copied, whole);
        Assert.Equal("a1\na1\nb|2", Show(e));
        // Tantas líneas como cursores: una en cada uno.
        var f = Make("x|\ny|");
        f.Paste("1\n2");
        Assert.Equal("x1|\ny2|", Show(f));
    }

    [Fact]
    public void Moverse_por_palabras_inicio_listo_y_columna_buscada()
    {
        var e = Make("  digitalWrite(LED, HIGH);|");
        e.Move(CaretMove.WordLeft, false);
        Assert.Equal("  digitalWrite(LED, HIGH|);", Show(e));
        e.Move(CaretMove.WordLeft, false);
        Assert.Equal("  digitalWrite(LED, |HIGH);", Show(e));
        e.Move(CaretMove.LineStart, false);
        Assert.Equal("  |digitalWrite(LED, HIGH);", Show(e));
        e.Move(CaretMove.LineStart, false);
        Assert.Equal("|  digitalWrite(LED, HIGH);", Show(e));
        var f = Make("abcdef|\nab\nabcdefgh");
        f.Move(CaretMove.Down, false);
        f.Move(CaretMove.Down, false);
        Assert.Equal("abcdef\nab\nabcdef|gh", Show(f));
        f.Move(CaretMove.Up, true);
        Assert.Equal("abcdef\nab[\nabcdef]gh", Show(f));
    }

    [Fact]
    public void La_columna_visual_abre_los_tabuladores()
    {
        var e = new CodeEditing(new CodeDocument("\tx\n  y"), tabSize: 4);
        Assert.Equal(4, e.VisualColumn(0, 1));
        Assert.Equal(1, e.ColumnOfVisual(0, 4));
        Assert.Equal(2, e.ColumnOfVisual(1, 2));
    }
}
