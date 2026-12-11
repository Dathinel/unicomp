// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using Unicomp.Core.Code;

namespace Unicomp.Core.Tests.Code;

/// <summary>
/// Pruebas de libro del núcleo de texto: CppLexer.Tokenize, TextSearch, CodeEditing y verificación de la tabla ArduinoWords.
/// </summary>
public sealed partial class CodeLibroTests
{
    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*$")]
    private static partial Regex IdentifierRegex();

    // «|» marca el cursor; «[…]» una selección (ancla a la izquierda). Puede haber varios.
    private static CodeEditing Make(string marked, bool insertSpaces = true, int tabSize = 2)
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

        var e = new CodeEditing(new CodeDocument(text.ToString()), tabSize, insertSpaces);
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

    private static List<(string Text, CodeTokenKind Kind)> Lex(string line, LexState state = LexState.Normal)
    {
        var tokens = new List<CodeToken>();
        CppLexer.Tokenize(line, state, tokens);
        return [.. tokens.Select(t => (line.Substring(t.Start, t.Length), t.Kind))];
    }

    // =========================================================================
    // 1. CppLexer.Tokenize: 25+ líneas de C++ de Arduino con token y tipo esperado
    // =========================================================================

    [Theory]
    // Cadenas con escapes
    [InlineData("const char* s = \"hola \\\"mundo\\\"\";", "\"hola \\\"mundo\\\"\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("const char* salto = \"linea 1\\nlinea 2\";", "\"linea 1\\nlinea 2\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("const char* tab = \"columna1\\tcolumna2\";", "\"columna1\\tcolumna2\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("const char* barra = \"ruta\\\\archivo.txt\";", "\"ruta\\\\archivo.txt\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    // Cadenas crudas R"(...)"
    [InlineData("const char* raw = R\"(cadena cruda sin \\n escapes)\";", "R\"(cadena cruda sin \\n escapes)\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("const char* json = R\"({\"temperatura\": 24.5})\";", "R\"({\"temperatura\": 24.5})\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("const char* html = R\"(<div>texto</div>)\";", "R\"(<div>texto</div>)\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    // Números binarios, con separadores, exponentes y sufijos
    [InlineData("int b = 0b1010;", "0b1010", CodeTokenKind.Number, LexState.Normal)]
    [InlineData("int binSep = 0b1100'1010;", "0b1100'1010", CodeTokenKind.Number, LexState.Normal)]
    [InlineData("int millon = 1'000'000;", "1'000'000", CodeTokenKind.Number, LexState.Normal)]
    [InlineData("float exp1 = 1.5e+3;", "1.5e+3", CodeTokenKind.Number, LexState.Normal)]
    [InlineData("float exp2 = 2.0e-5f;", "2.0e-5f", CodeTokenKind.Number, LexState.Normal)]
    [InlineData("uint32_t hex = 0xFFu;", "0xFFu", CodeTokenKind.Number, LexState.Normal)]
    [InlineData("unsigned long hexL = 0xABCD1234UL;", "0xABCD1234UL", CodeTokenKind.Number, LexState.Normal)]
    [InlineData("double pi = 3.14159;", "3.14159", CodeTokenKind.Number, LexState.Normal)]
    // Comentarios dentro de cadenas (no deben tokenizarse como comentarios)
    [InlineData("const char* url = \"http://arduino.cc/help\";", "\"http://arduino.cc/help\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("const char* c1 = \"/* esto no es comentario */\";", "\"/* esto no es comentario */\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("const char* c2 = \"// tampoco es comentario\";", "\"// tampoco es comentario\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    // #define con continuación
    [InlineData("#define MAX_BUFFER 1024 \\", "#define", CodeTokenKind.Preprocessor, LexState.Normal)]
    [InlineData("  (1024 * 2)", "  (1024 * 2)", CodeTokenKind.Preprocessor, LexState.PreprocessorContinued)]
    [InlineData("#define PIN_LED 13 \\", "#define", CodeTokenKind.Preprocessor, LexState.Normal)]
    [InlineData("  digitalWrite(PIN_LED, HIGH)", "  digitalWrite(PIN_LED, HIGH)", CodeTokenKind.Preprocessor, LexState.PreprocessorContinued)]
    // #include "x.h" y <x.h>
    [InlineData("#include \"x.h\"", "#include", CodeTokenKind.Preprocessor, LexState.Normal)]
    [InlineData("#include \"x.h\"", "\"x.h\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("#include <WiFi.h>", "#include", CodeTokenKind.Preprocessor, LexState.Normal)]
    [InlineData("#include <WiFi.h>", "<WiFi.h>", CodeTokenKind.StringLiteral, LexState.Normal)]
    [InlineData("#include \"modulo/sensor.h\"", "\"modulo/sensor.h\"", CodeTokenKind.StringLiteral, LexState.Normal)]
    // Operadores -> y ::
    [InlineData("p->valor = 10;", "->", CodeTokenKind.Operator, LexState.Normal)]
    [InlineData("client->connected();", "->", CodeTokenKind.Operator, LexState.Normal)]
    [InlineData("WiFi::mode(WIFI_STA);", "::", CodeTokenKind.Operator, LexState.Normal)]
    [InlineData("std::vector<int> v;", "::", CodeTokenKind.Operator, LexState.Normal)]
    // Palabras clave, constantes, funciones y tipos de Arduino/ESP32
    [InlineData("pinMode(LED_BUILTIN, OUTPUT);", "pinMode", CodeTokenKind.ArduinoFunction, LexState.Normal)]
    [InlineData("pinMode(LED_BUILTIN, OUTPUT);", "LED_BUILTIN", CodeTokenKind.ArduinoConstant, LexState.Normal)]
    [InlineData("pinMode(LED_BUILTIN, OUTPUT);", "OUTPUT", CodeTokenKind.ArduinoConstant, LexState.Normal)]
    [InlineData("analogReadMilliVolts(34);", "analogReadMilliVolts", CodeTokenKind.ArduinoFunction, LexState.Normal)]
    [InlineData("ledcAttach(2, 5000, 8);", "ledcAttach", CodeTokenKind.ArduinoFunction, LexState.Normal)]
    [InlineData("WiFiClient client;", "WiFiClient", CodeTokenKind.Type, LexState.Normal)]
    [InlineData("Preferences prefs;", "Preferences", CodeTokenKind.Type, LexState.Normal)]
    [InlineData("esp_sleep_enable_timer_wakeup(1000);", "esp_sleep_enable_timer_wakeup", CodeTokenKind.ArduinoFunction, LexState.Normal)]
    public void CppLexer_reconoce_tokens_de_libro(string line, string expectedToken, CodeTokenKind expectedKind, LexState state)
    {
        var tokens = Lex(line, state);
        Assert.Contains((expectedToken, expectedKind), tokens);
    }

    [Theory]
    [InlineData("const char* u = \"http://arduino.cc\";")]
    [InlineData("const char* m = \"/* bloque en cadena */\";")]
    [InlineData("const char* l = \"// linea en cadena\";")]
    public void CppLexer_comentarios_en_cadenas_no_son_tokens_de_comentario(string line)
    {
        var tokens = Lex(line);
        Assert.DoesNotContain(tokens, t => t.Kind == CodeTokenKind.Comment);
    }

    // =========================================================================
    // 2. TextSearch: 12+ casos (regex con anclas, ${n}, palabra entera con _/cifras, acentos, saltos \n)
    // =========================================================================

    [Theory]
    // Regex con anclas ^ y $ (Multiline)
    [InlineData("^void \\w+\\(\\)", "void setup()\n{\n}\nvoid loop()\n{\n}", 2, true, false, false)]
    [InlineData("\\d+$", "pin 13\nvalor 255\nsin_numero", 2, true, false, false)]
    [InlineData("^#define \\w+", "#define A 1\nint x = 2;\n#define B 3", 2, true, false, false)]
    // Palabra entera junto a _ y cifras (no debe coincidir si va unida a _ o cifras)
    [InlineData("pin", "pin pin_1 1pin pin1 _pin (pin)", 2, false, false, true)]
    [InlineData("led", "led LED_ROJO led_1 2led led (led)", 3, false, false, true)]
    [InlineData("temp", "temp temp_c 0temp temp1 temp", 2, false, false, true)]
    // Mayúsculas con acentos Año/año (MatchCase: true vs false)
    [InlineData("año", "Feliz Año nuevo en este año", 2, false, false, false)]
    [InlineData("año", "Feliz Año nuevo en este año", 1, false, true, false)]
    [InlineData("Año", "Feliz Año nuevo en este año", 1, false, true, false)]
    [InlineData("diseño", "Diseño de circuito y diseño de PCB", 2, false, false, false)]
    [InlineData("diseño", "Diseño de circuito y diseño de PCB", 1, false, true, false)]
    [InlineData("señal", "SEÑAL analógica y señal digital", 2, false, false, false)]
    [InlineData("señal", "SEÑAL analógica y señal digital", 1, false, true, false)]
    // Coincidencias que cruzan líneas con \n
    [InlineData("void setup\\(\\)\\s*\\{\\n\\s*\\}", "void setup() {\n}\nvoid loop() {\n}\n", 1, true, false, false)]
    [InlineData("/\\*[\\s\\S]*?\\*/", "/* linea 1\nlinea 2\nlinea 3 */\nint x = 0;", 1, true, false, false)]
    [InlineData("(?s)Wire\\.begin\\(\\);.*?Wire\\.end\\(\\);", "Wire.begin();\nint a = 1;\nWire.end();", 1, true, false, false)]
    [InlineData("Serial\\.print\\(\"([^\"\\n]*\\n[^\"\\n]*)\"\\);", "Serial.print(\"primera\nsegunda\");", 1, true, false, false)]
    public void TextSearch_FindAll_casos_de_libro(string pattern, string documentText, int expectedMatches, bool isRegex, bool matchCase, bool wholeWord)
    {
        var doc = new CodeDocument(documentText);
        var query = new SearchQuery(pattern, Regex: isRegex, MatchCase: matchCase, WholeWord: wholeWord);
        var matches = TextSearch.FindAll(doc, query);
        Assert.Equal(expectedMatches, matches.Count);
    }

    [Theory]
    // Reemplazo con grupos con nombre ${n}
    [InlineData("pinMode\\((?<pin>\\d+), (?<mode>\\w+)\\);", "configPin(${mode}, ${pin});", "pinMode(13, OUTPUT);", "configPin(OUTPUT, 13);")]
    [InlineData("(?<var>\\w+) = analogRead\\((?<pin>\\d+)\\);", "${var} = leer(${pin});", "sensor = analogRead(34);", "sensor = leer(34);")]
    [InlineData("(?<tipo>int|float) (?<nom>\\w+) = (?<val>\\d+);", "${nom}: ${tipo} = ${val};", "int led = 2;", "led: int = 2;")]
    [InlineData("(?<reg>\\w+) \\+= (?<inc>\\d+);", "sumar(${reg}, ${inc});", "contador += 5;", "sumar(contador, 5);")]
    public void TextSearch_ReplaceAll_con_grupos_nombrados(string pattern, string replacement, string documentText, string expectedText)
    {
        var doc = new CodeDocument(documentText);
        var query = new SearchQuery(pattern, Regex: true);
        int replaced = TextSearch.ReplaceAll(doc, query, replacement);
        Assert.True(replaced > 0);
        Assert.Equal(expectedText, doc.Text);
    }

    // =========================================================================
    // 3. CodeEditing: 15+ casos de órdenes de edición en texto marcado
    // =========================================================================

    [Theory]
    // Type: pares automáticos, envolturas, saltos sobre cierre y sangría de '}'
    [InlineData("Type", "|", "(", "(|)")]
    [InlineData("Type", "|", "{", "{|}")]
    [InlineData("Type", "|", "\"", "\"|\"")]
    [InlineData("Type", "[valor]", "(", "([valor])")]
    [InlineData("Type", "[nombre]", "\"", "\"[nombre]\"")]
    [InlineData("Type", "foo(|)", ")", "foo()|")]
    [InlineData("Type", "int | = 0;", "x", "int x| = 0;")]
    [InlineData("Type", "  |", "}", "}|")]
    // NewLine: tras llave abre sangría y baja cierre; dentro de sangría; con selección
    [InlineData("NewLine", "void loop() {|}", "", "void loop() {\n  |\n}")]
    [InlineData("NewLine", "  int a = 1;|", "", "  int a = 1;\n  |")]
    [InlineData("NewLine", "a[bc]d", "", "a\n|d")]
    // Backspace: par vacío entero, paradas de sangría, selección
    [InlineData("Backspace", "(|)", "", "|")]
    [InlineData("Backspace", "\"|\"", "", "|")]
    [InlineData("Backspace", "    |x", "", "  |x")]
    [InlineData("Backspace", "  |x", "", "|x")]
    [InlineData("Backspace", "a[bc]d", "", "a|d")]
    // DeleteWord: palabra atrás (-1) y adelante (+1)
    [InlineData("DeleteWord", "int pin| = 1;", "-1", "int | = 1;")]
    [InlineData("DeleteWord", "int pin =| 1;", "-1", "int pin | 1;")]
    [InlineData("DeleteWord", "|int led = 1;", "1", "| led = 1;")]
    [InlineData("DeleteWord", "int [pin] = 1;", "-1", "int | = 1;")]
    // Indent con tabuladores (insertSpaces: false)
    [InlineData("IndentTab", "|linea", "", "\t|linea")]
    [InlineData("IndentTab", "[linea1\nlinea2]", "", "[\tlinea1\n\tlinea2]")]
    // Outdent con tabuladores (insertSpaces: false)
    [InlineData("OutdentTab", "\t|linea", "", "|linea")]
    [InlineData("OutdentTab", "[\tlinea1\n\tlinea2]", "", "[linea1\nlinea2]")]
    // ToggleLineComment con líneas en blanco intercaladas (no deben comentarse)
    [InlineData("ToggleLineComment", "[a();\n\nb();]", "", "[// a();\n\n// b();]")]
    [InlineData("ToggleLineComment", "[// a();\n\n// b();]", "", "[a();\n\nb();]")]
    // Paste con CRLF (normalizado a \n) y distribución con múltiples cursores
    [InlineData("Paste", "|", "linea1\r\nlinea2\r\n", "linea1\nlinea2\n|")]
    [InlineData("Paste", "a|\nb|", "1\r\n2", "a1|\nb2|")]
    public void CodeEditing_ordenes_de_libro(string orden, string input, string arg, string expected)
    {
        bool insertSpaces = !orden.EndsWith("Tab", StringComparison.Ordinal);
        var e = Make(input, insertSpaces: insertSpaces);
        switch (orden)
        {
            case "Type":
                e.Type(arg);
                break;
            case "NewLine":
                e.NewLine();
                break;
            case "Backspace":
                e.Backspace();
                break;
            case "DeleteWord":
                e.DeleteWord(int.Parse(arg, CultureInfo.InvariantCulture));
                break;
            case "IndentTab":
                e.Indent();
                break;
            case "OutdentTab":
                e.Outdent();
                break;
            case "ToggleLineComment":
                e.ToggleLineComment();
                break;
            case "Paste":
                e.Paste(arg);
                break;
            default:
                throw new ArgumentException($"Orden desconocida: {orden}");
        }

        Assert.Equal(expected, Show(e));
    }

    // =========================================================================
    // 4. ArduinoWords: sin duplicados y todos identificadores válidos de C++
    // =========================================================================

    [Fact]
    public void ArduinoWords_no_tiene_duplicados_entre_conjuntos_y_todos_son_identificadores_validos()
    {
        var sets = new Dictionary<string, FrozenSet<string>>
        {
            ["Keywords"] = ArduinoWords.Keywords,
            ["Types"] = ArduinoWords.Types,
            ["Constants"] = ArduinoWords.Constants,
            ["Functions"] = ArduinoWords.Functions,
        };

        var identifierRegex = IdentifierRegex();

        // 1. Cada palabra debe ser un identificador válido de C++
        foreach (var (setName, set) in sets)
        {
            foreach (var word in set)
            {
                Assert.True(identifierRegex.IsMatch(word), $"La palabra '{word}' en {setName} no es un identificador válido de C++.");
            }
        }

        // 2. Ninguna palabra debe estar en más de un conjunto
        var setPairs = new[]
        {
            ("Keywords", ArduinoWords.Keywords, "Types", ArduinoWords.Types),
            ("Keywords", ArduinoWords.Keywords, "Constants", ArduinoWords.Constants),
            ("Keywords", ArduinoWords.Keywords, "Functions", ArduinoWords.Functions),
            ("Types", ArduinoWords.Types, "Constants", ArduinoWords.Constants),
            ("Types", ArduinoWords.Types, "Functions", ArduinoWords.Functions),
            ("Constants", ArduinoWords.Constants, "Functions", ArduinoWords.Functions),
        };

        foreach (var (nameA, setA, nameB, setB) in setPairs)
        {
            var intersect = setA.Intersect(setB).ToList();
            Assert.True(intersect.Count == 0, $"Palabras duplicadas entre {nameA} y {nameB}: {string.Join(", ", intersect)}");
        }
    }
}
