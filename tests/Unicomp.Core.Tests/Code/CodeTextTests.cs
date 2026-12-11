// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;
using CsCheck;
using Unicomp.Core.Code;

namespace Unicomp.Core.Tests.Code;

/// <summary>F2.1: la tabla de piezas, el documento con deshacer por grupos y la búsqueda (diseno-micros-fisica.md §3.2).</summary>
public sealed class CodeTextTests
{
    private static void SameAs(string expected, TextBuffer buffer)
    {
        Assert.Equal(expected, buffer.GetText());
        var lines = expected.Split('\n');
        Assert.Equal(lines.Length, buffer.LineCount);
        int offset = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            Assert.Equal(offset, buffer.LineStart(i));
            Assert.Equal(lines[i], buffer.GetLine(i));
            Assert.Equal(i, buffer.LineOf(offset));
            Assert.Equal(i, buffer.LineOf(offset + lines[i].Length));
            offset += lines[i].Length + 1;
        }
    }

    [Fact]
    public void La_tabla_de_piezas_inserta_y_borra_como_una_cadena()
    {
        var b = new TextBuffer("void setup() {\n}\n");
        SameAs("void setup() {\n}\n", b);
        b.Insert(15, "  pinMode(2, OUTPUT);\n");
        SameAs("void setup() {\n  pinMode(2, OUTPUT);\n}\n", b);
        b.Delete(0, 5);
        SameAs("setup() {\n  pinMode(2, OUTPUT);\n}\n", b);
        b.Delete(8, 25);
        SameAs("setup() \n", b);
        b.Insert(b.Length, "x");
        SameAs("setup() \nx", b);
        b.Delete(0, b.Length);
        SameAs("", b);
        b.Insert(0, "\n\n");
        SameAs("\n\n", b);
    }

    [Fact]
    public void Con_ediciones_al_azar_coincide_con_un_StringBuilder()
    {
        var op = Gen.Select(Gen.Int[0, 2], Gen.Int[0, 1000], Gen.Int[0, 12], Gen.String[Gen.Char["ab\n{} "], 0, 8]);
        Gen.Select(Gen.String[Gen.Char["xy\n"], 0, 40], op.Array[1, 60]).Sample((start, ops) =>
        {
            var model = new StringBuilder(start);
            var buffer = new TextBuffer(start);
            foreach (var (kind, at, len, text) in ops)
            {
                int offset = model.Length == 0 ? 0 : at % (model.Length + 1);
                if (kind < 2)
                {
                    model.Insert(offset, text);
                    buffer.Insert(offset, text);
                }
                else
                {
                    int n = Math.Min(len, model.Length - offset);
                    model.Remove(offset, n);
                    buffer.Delete(offset, n);
                }
            }

            SameAs(model.ToString(), buffer);
        }, iter: 400);
    }

    [Fact]
    public void Escribir_seguido_no_multiplica_las_piezas()
    {
        var b = new TextBuffer(string.Concat(Enumerable.Repeat("linea\n", 100)));
        int at = b.LineStart(50);
        for (int i = 0; i < 500; i++) b.Insert(at + i, "a");
        Assert.True(b.PieceCount <= 3, $"{b.PieceCount} piezas");
        Assert.Equal(new string('a', 500) + "linea", b.GetLine(50));
    }

    /// <summary>§8.3: un archivo de 10 000 líneas; escribir y localizar líneas tiene que quedar muy por debajo de 16 ms por tecla.</summary>
    [Fact]
    public void Diez_mil_lineas_escribir_y_buscar_lineas_va_holgado()
    {
        var text = new StringBuilder();
        for (int i = 0; i < 10_000; i++) text.Append("  valor = analogRead(G34) * 3.3 / 4095.0; // linea ").Append(i).Append('\n');
        var doc = new CodeDocument(text.ToString());
        var editing = new CodeEditing(doc);
        Assert.Equal(10_001, doc.LineCount);
        editing.SetCaret(doc.LineStart(5000) + 10);
        // Unas teclas antes de medir: en las pruebas el primer uso compila (JIT); en la app publicada (AOT) no hay JIT.
        for (int i = 0; i < 20; i++) editing.Type("w");
        var clock = Stopwatch.StartNew();
        double worst = 0;
        for (int i = 0; i < 2000; i++)
        {
            var key = Stopwatch.StartNew();
            editing.Type(i % 40 == 39 ? "\n" : "x");
            // Lo que pide el pintado tras cada tecla: las 60 líneas de alrededor.
            int line = doc.LineOf(editing.Primary.Active);
            for (int l = Math.Max(0, line - 30); l < Math.Min(doc.LineCount, line + 30); l++) _ = doc.GetLine(l);
            worst = Math.Max(worst, key.Elapsed.TotalMilliseconds);
        }

        double average = clock.Elapsed.TotalMilliseconds / 2000;
        Assert.True(average < 1, $"media {average:0.000} ms por tecla");
        Assert.True(worst < 16, $"peor tecla {worst:0.0} ms");
        Assert.Equal(10_001 + 50, doc.LineCount);
        // Saltar a cualquier línea es inmediato.
        clock.Restart();
        for (int l = 0; l < doc.LineCount; l += 7) _ = doc.LineStart(l);
        Assert.True(clock.ElapsedMilliseconds < 50, $"{clock.ElapsedMilliseconds} ms para 1400 saltos");
    }

    [Fact]
    public void El_archivo_conserva_CRLF_la_marca_y_lo_que_no_es_UTF8()
    {
        byte[] crlf = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("int a;\r\n// año\r\nint b;\r\n")];
        var doc = CodeDocument.FromBytes(crlf);
        Assert.Equal("\r\n", doc.LineEnding);
        Assert.True(doc.Utf8Bom);
        Assert.Equal("// año", doc.GetLine(1));
        Assert.Equal(4, doc.LineCount);
        Assert.Equal(crlf, doc.ToBytes());
        doc.Insert(doc.LineEnd(0), "\nint c;");
        Assert.Equal("int a;\r\nint c;\r\n// año\r\nint b;\r\n", Encoding.UTF8.GetString(doc.ToBytes()[3..]));

        var lf = CodeDocument.FromBytes("x\ny\n"u8);
        Assert.Equal("\n", lf.LineEnding);
        Assert.False(lf.Utf8Bom);
        // Un .ino viejo en Windows-1252: la «ñ» es 0xF1 suelta, que no es UTF-8.
        var old = CodeDocument.FromBytes([(byte)'a', 0xF1, (byte)'o']);
        Assert.Equal("año", old.Text);
    }

    [Fact]
    public void Deshacer_va_por_palabras_y_recupera_la_seleccion()
    {
        var doc = new CodeDocument("");
        var e = new CodeEditing(doc);
        foreach (char c in "int valor = 5;") e.Type(c.ToString());
        Assert.Equal("int valor = 5;", doc.Text);
        Assert.True(e.Undo());
        Assert.Equal("int valor = ", doc.Text);
        Assert.Equal(12, e.Primary.Active);
        Assert.True(e.Undo());
        Assert.Equal("int valor ", doc.Text);
        Assert.True(e.Redo());
        Assert.Equal("int valor = ", doc.Text);
        // Mover el cursor corta el grupo aunque se siga escribiendo en el mismo sitio.
        e.SetCaret(doc.Length);
        e.Type("7");
        e.SetCaret(doc.Length);
        e.Type("8");
        e.Undo();
        Assert.Equal("int valor = 7", doc.Text);
        // Un salto de línea es su propio paso.
        var d2 = new CodeDocument("");
        var e2 = new CodeEditing(d2);
        e2.Type("a");
        e2.NewLine();
        e2.Type("b");
        e2.Undo();
        Assert.Equal("a\n", d2.Text);
        e2.Undo();
        Assert.Equal("a", d2.Text);
    }

    [Fact]
    public void Retroceso_seguido_es_un_paso()
    {
        var doc = new CodeDocument("digitalWrite");
        var e = new CodeEditing(doc);
        e.SetCaret(doc.Length);
        for (int i = 0; i < 5; i++) e.Backspace();
        Assert.Equal("digital", doc.Text);
        e.Undo();
        Assert.Equal("digitalWrite", doc.Text);
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void Modificado_vuelve_a_falso_al_deshacer_hasta_lo_guardado()
    {
        var doc = new CodeDocument("a");
        var e = new CodeEditing(doc);
        Assert.False(doc.Modified);
        e.SetCaret(1);
        e.Type("b");
        Assert.True(doc.Modified);
        doc.MarkSaved();
        Assert.False(doc.Modified);
        e.Type("c");
        Assert.True(doc.Modified);
        e.Undo();
        Assert.False(doc.Modified);
        e.Undo();
        Assert.True(doc.Modified);
        e.Redo();
        Assert.False(doc.Modified);
    }

    [Fact]
    public void Los_cambios_dicen_su_rango_de_antes_para_el_LSP()
    {
        var doc = new CodeDocument("ab\ncd\nef");
        var changes = new List<TextChange>();
        doc.Changed += changes.Add;
        doc.Replace(doc.OffsetOf(new TextPosition(0, 1)), 4, "X");
        var c = Assert.Single(changes);
        Assert.Equal(new TextPosition(0, 1), c.Start);
        Assert.Equal(new TextPosition(1, 2), c.OldEnd);
        Assert.Equal("b\ncd", c.Removed);
        Assert.Equal("aX\nef", doc.Text);
        Assert.Equal(1, c.Version);
        doc.Undo(out _);
        Assert.Equal("ab\ncd\nef", doc.Text);
        Assert.Equal(2, doc.Version);
    }

    [Fact]
    public void Buscar_con_regex_mayusculas_y_palabra_entera()
    {
        var doc = new CodeDocument("int led = 2;\nint LED_ROJO = 4;\nled = led + 1;\n");
        Assert.Equal(4, TextSearch.FindAll(doc, new SearchQuery("led")).Count);
        Assert.Equal(3, TextSearch.FindAll(doc, new SearchQuery("led", MatchCase: true)).Count);
        Assert.Equal(3, TextSearch.FindAll(doc, new SearchQuery("led", MatchCase: true, WholeWord: true)).Count);
        Assert.Equal(3, TextSearch.FindAll(doc, new SearchQuery("led", WholeWord: true)).Count);
        Assert.Equal(2, TextSearch.FindAll(doc, new SearchQuery(@"^int \w+", Regex: true)).Count);
        // Un punto literal sin regex no casa cualquier carácter.
        Assert.Empty(TextSearch.FindAll(doc, new SearchQuery("led.")));
        Assert.Empty(TextSearch.FindAll(doc, new SearchQuery("")));
        Assert.NotNull(new SearchQuery("(sin cerrar", Regex: true).Error());
        Assert.Null(new SearchQuery("(sin cerrar").Error());
    }

    [Fact]
    public void Siguiente_y_anterior_dan_la_vuelta()
    {
        var doc = new CodeDocument("a1 a2 a3");
        var q = new SearchQuery("a");
        Assert.Equal(3, TextSearch.FindNext(doc, q, 1)!.Value.Offset);
        Assert.Equal(0, TextSearch.FindNext(doc, q, 7)!.Value.Offset);
        Assert.Equal(3, TextSearch.FindNext(doc, q, 6, backward: true)!.Value.Offset);
        Assert.Equal(6, TextSearch.FindNext(doc, q, 0, backward: true)!.Value.Offset);
        Assert.Null(TextSearch.FindNext(doc, new SearchQuery("z"), 0));
    }

    [Fact]
    public void Reemplazar_todo_con_grupos_es_un_solo_paso()
    {
        var doc = new CodeDocument("digitalWrite(13, HIGH);\ndigitalWrite(12, LOW);\n");
        int n = TextSearch.ReplaceAll(doc, new SearchQuery(@"digitalWrite\((\d+), (\w+)\)", Regex: true), "escribir($2, $1)");
        Assert.Equal(2, n);
        Assert.Equal("escribir(HIGH, 13);\nescribir(LOW, 12);\n", doc.Text);
        doc.Undo(out _);
        Assert.Equal("digitalWrite(13, HIGH);\ndigitalWrite(12, LOW);\n", doc.Text);
        Assert.False(doc.CanUndo);
        // Sin regex, «$1» es texto.
        TextSearch.ReplaceAll(doc, new SearchQuery("13"), "$1");
        Assert.StartsWith("digitalWrite($1,", doc.Text, StringComparison.Ordinal);
        var m = TextSearch.FindAll(doc, new SearchQuery(@"(\d+), (LOW)", Regex: true))[0];
        Assert.Equal("LOW=12", TextSearch.Expand(doc, new SearchQuery(@"(\d+), (LOW)", Regex: true), m, "$2=$1"));
    }

    [Fact]
    public void Una_coincidencia_vacia_no_cuelga_reemplazar_todo()
    {
        var doc = new CodeDocument("a\nb\n");
        int n = TextSearch.ReplaceAll(doc, new SearchQuery("^", Regex: true), "// ");
        Assert.Equal(3, n);
        Assert.Equal("// a\n// b\n// ", doc.Text);
    }

    [Fact]
    public void Buscar_en_los_archivos_del_proyecto()
    {
        string dir = Directory.CreateTempSubdirectory("unicomp-buscar").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "a.ino"), "void setup() {\n  Wire.begin();\n}\n");
            File.WriteAllText(Path.Combine(dir, "b.h"), "#include <Wire.h>\n");
            var hits = TextSearch.FindInFiles(SketchFiles.Sources(dir), new SearchQuery("Wire", MatchCase: true));
            Assert.Equal(2, hits.Count);
            Assert.Contains(hits, h => h.File.EndsWith("a.ino", StringComparison.Ordinal) && h.Line == 1 && h.Column == 2 && h.Preview == "Wire.begin();");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
