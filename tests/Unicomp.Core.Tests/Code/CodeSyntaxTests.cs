// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Code;
using Unicomp.Core.Editor;

namespace Unicomp.Core.Tests.Code;

/// <summary>F2.2 y F2.4 sin interfaz: colores, plegado, diagnósticos de arduino-cli y programas dentro del montaje.</summary>
public sealed class CodeSyntaxTests
{
    private static List<(string Text, CodeTokenKind Kind)> Lex(string line, LexState state = LexState.Normal)
    {
        var tokens = new List<CodeToken>();
        CppLexer.Tokenize(line, state, tokens);
        return [.. tokens.Select(t => (line.Substring(t.Start, t.Length), t.Kind))];
    }

    [Fact]
    public void El_lexico_reconoce_lo_de_Arduino()
    {
        var t = Lex("  pinMode(LED_BUILTIN, OUTPUT); // salida");
        Assert.Contains(("pinMode", CodeTokenKind.ArduinoFunction), t);
        Assert.Contains(("LED_BUILTIN", CodeTokenKind.ArduinoConstant), t);
        Assert.Contains(("// salida", CodeTokenKind.Comment), t);
        t = Lex("const float k = 3.3e-3f; uint8_t x = 0x1F; char c = '\\n';");
        Assert.Contains(("const", CodeTokenKind.Keyword), t);
        Assert.Contains(("float", CodeTokenKind.Type), t);
        Assert.Contains(("3.3e-3f", CodeTokenKind.Number), t);
        Assert.Contains(("0x1F", CodeTokenKind.Number), t);
        Assert.Contains(("'\\n'", CodeTokenKind.CharLiteral), t);
        t = Lex("#include <Wire.h>  // bus");
        Assert.Equal(("#include", CodeTokenKind.Preprocessor), t[0]);
        Assert.Equal(("<Wire.h>", CodeTokenKind.StringLiteral), t[1]);
        Assert.Equal(("// bus", CodeTokenKind.Comment), t[2]);
        t = Lex("Serial.printf(\"T=%.1f \\\"C\\\"\", leerTemp());");
        Assert.Contains(("\"T=%.1f \\\"C\\\"\"", CodeTokenKind.StringLiteral), t);
        Assert.Contains(("leerTemp", CodeTokenKind.Function), t);
    }

    [Fact]
    public void Los_estados_pasan_de_una_linea_a_otra()
    {
        var tokens = new List<CodeToken>();
        Assert.Equal(LexState.BlockComment, CppLexer.Tokenize("int a; /* empieza", LexState.Normal, tokens));
        Assert.Equal(LexState.BlockComment, CppLexer.Tokenize("sigue", LexState.BlockComment, tokens));
        Assert.Equal(LexState.Normal, CppLexer.Tokenize("acaba */ int b;", LexState.BlockComment, tokens));
        Assert.Equal(LexState.PreprocessorContinued, CppLexer.Tokenize("#define MAX(a, b) \\", LexState.Normal, tokens));
        Assert.Equal(LexState.Normal, CppLexer.Tokenize("  ((a) > (b) ? (a) : (b))", LexState.PreprocessorContinued, tokens));
        Assert.Equal(LexState.StringContinued, CppLexer.Tokenize("const char* s = \"uno \\", LexState.Normal, tokens));
        Assert.Equal(LexState.Normal, CppLexer.Tokenize("dos\";", LexState.StringContinued, tokens));
        // Una barra dentro de una cadena no abre comentario.
        Assert.DoesNotContain(Lex("url = \"http://x\";"), t => t.Kind == CodeTokenKind.Comment);
    }

    [Fact]
    public void El_resaltado_relexea_desde_la_linea_cambiada()
    {
        var doc = new CodeDocument("int a;\nint b;\nint c;");
        var h = new CodeHighlighter(doc);
        Assert.Equal(LexState.Normal, h.StateAt(2));
        doc.Insert(0, "/*");
        Assert.Equal(LexState.BlockComment, h.StateAt(2));
        doc.Insert(doc.LineEnd(1), "*/");
        Assert.Equal(LexState.Normal, h.StateAt(2));
        var tokens = new List<CodeToken>();
        h.Tokens(1, tokens);
        Assert.Equal(CodeTokenKind.Comment, tokens[0].Kind);
    }

    [Fact]
    public void Plegado_de_llaves_comentarios_y_directivas()
    {
        var doc = new CodeDocument("void setup() {\n  a();\n  b();\n}\n/* uno\n dos\n*/\n#ifdef X\nint x;\n#endif\nvoid loop() { }\n");
        var folding = new CodeFolding(doc);
        folding.Update(new CodeHighlighter(doc));
        Assert.Contains(new FoldRange(0, 2), folding.Ranges);
        Assert.Contains(new FoldRange(4, 6), folding.Ranges);
        Assert.Contains(new FoldRange(7, 8), folding.Ranges);
        Assert.DoesNotContain(folding.Ranges, r => r.StartLine == 10);

        Assert.True(folding.Toggle(0));
        Assert.True(folding.IsHidden(1));
        Assert.False(folding.IsHidden(3));
        Assert.Equal(doc.LineCount - 2, folding.VisibleCount);
        Assert.Equal(3, folding.LineOfRow(1));
        Assert.Equal(0, folding.RowOfLine(2));
        Assert.Equal(3, folding.Step(0, 1));
        Assert.Equal(0, folding.Step(3, -1));
        Assert.True(folding.Reveal(2));
        Assert.False(folding.IsHidden(1));
        folding.SetAll(true);
        Assert.Equal(doc.LineCount - 2 - 2 - 1, folding.VisibleCount);
        // Insertar líneas encima corre los plegados con su texto.
        doc.Insert(0, "// cabecera\n");
        Assert.True(folding.IsHidden(2));
        Assert.False(folding.IsHidden(1));
    }

    [Fact]
    public void Un_error_de_sintaxis_en_la_estacion_sale_en_su_linea_del_ino()
    {
        var report = CompileReport.Parse(File.ReadAllText(Path.Combine("Datos", "arduino-cli", "estacion-error.json")));
        Assert.False(report.Success);
        var error = Assert.Single(report.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.EndsWith("estacion_meteo.ino", error.File, StringComparison.Ordinal);
        Assert.Equal(new TextPosition(480, 9), error.Start);
        Assert.Equal("expected primary-expression before ';' token", error.Message);
        Assert.Equal("In function 'void setup()':", error.Context);
        Assert.Equal("expected primary-expression before ';' token", report.Error);
        Assert.Contains(report.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Start == new TextPosition(480, 5));

        var ok = CompileReport.Parse(File.ReadAllText(Path.Combine("Datos", "arduino-cli", "estacion-ok.json")));
        Assert.True(ok.Success);
        Assert.Empty(ok.Diagnostics);
        Assert.Equal(new SketchSize(962356, 1310720, 49888, 327680), ok.Size);
        Assert.Null(ok.Size!.Level);
        Assert.Equal(DiagnosticSeverity.Warning, new SketchSize(1, 10, 260_000, 327_680).Level);
        Assert.Equal(DiagnosticSeverity.Error, new SketchSize(11, 10, 1, 10).Level);
    }

    [Fact]
    public void Los_programas_de_dentro_van_y_vuelven_con_el_montaje()
    {
        string root = Directory.CreateTempSubdirectory("unicomp-codigo").FullName;
        try
        {
            var session = new EditorSession(TestCatalog.Create());
            string firmware = CodeWorkspace.EmbeddedPath("U1", "blink");
            Assert.Equal("codigo/U1/blink", firmware);
            string folder = Path.Combine(root, "trabajo", "blink");
            Directory.CreateDirectory(Path.Combine(folder, "build"));
            File.WriteAllText(Path.Combine(folder, "blink.ino"), SketchFiles.Template);
            File.WriteAllText(Path.Combine(folder, "pines.h"), "#define LED 2\n");
            File.WriteAllText(Path.Combine(folder, "build", "basura.bin"), "x");
            Assert.True(session.Code.Capture(folder, firmware));
            Assert.False(session.Code.Capture(folder, firmware));
            Assert.Equal(["codigo/U1/blink/blink.ino", "codigo/U1/blink/pines.h"], session.Code.Entries.Keys.Order(StringComparer.Ordinal));

            using var file = new MemoryStream();
            session.Save(file, null);
            var reopened = new EditorSession(TestCatalog.Create());
            file.Position = 0;
            reopened.Load(file);
            string again = reopened.Code.Materialize(Path.Combine(root, "otra"), firmware);
            Assert.Equal(SketchFiles.Template, File.ReadAllText(Path.Combine(again, "blink.ino")));
            Assert.Equal(["blink.ino", "pines.h"], SketchFiles.CodeFiles(again).Select(Path.GetFileName));
            reopened.Clear();
            Assert.Empty(reopened.Code.Entries);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Un_montaje_no_puede_colar_rutas_fuera_de_codigo()
    {
        var w = new CodeWorkspace();
        w.Import(new Dictionary<string, byte[]>
        {
            ["codigo/U1/a/a.ino"] = [1],
            ["codigo/../../malo.ino"] = [2],
            ["codigo/U1\\b.ino"] = [3],
            ["codigo/C:/x.ino"] = [4],
            ["otra/cosa"] = [5],
        });
        Assert.Equal(["codigo/U1/a/a.ino"], w.Entries.Keys);
        Assert.Throws<ArgumentException>(() => w.Materialize(Path.GetTempPath(), "C:/fuera"));
        Assert.Equal("sketch_1_led", SketchFiles.ValidName("1 led"));
        Assert.Equal("Mi_proyecto", SketchFiles.ValidName("Mi proyecto"));
    }

    [Fact]
    public async Task Sin_LSP_completa_Arduino_y_lo_del_archivo_y_va_a_la_definicion()
    {
        var doc = new CodeDocument("float leerTemperatura() { return 1; }\nvoid loop() {\n  leerT\n  digitalW\n}");
        var w = new WordIntelligence();
        var items = await w.CompleteAsync(doc, "a.ino", new TextPosition(2, 7), default);
        Assert.Contains(items, i => i.Label == "leerTemperatura");
        items = await w.CompleteAsync(doc, "a.ino", new TextPosition(3, 10), default);
        Assert.Equal("digitalWrite", items[0].Label);
        var def = await w.DefinitionAsync(doc, "a.ino", new TextPosition(2, 4), default);
        Assert.Null(def); // «leerT» no está declarado
        doc.Insert(doc.OffsetOf(new TextPosition(2, 7)), "emperatura();");
        def = await w.DefinitionAsync(doc, "a.ino", new TextPosition(2, 4), default);
        Assert.Equal(new TextPosition(0, 6), def!.Start);
    }
}
