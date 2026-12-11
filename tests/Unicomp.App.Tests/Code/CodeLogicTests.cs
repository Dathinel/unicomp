// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services.Shortcuts;
using Unicomp.App.Services.Micros;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Shortcuts;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;

namespace Unicomp.App.Tests.Code;

/// <summary>F2.2 y F2.4 sin WinUI: lo que Narrador pide al editor, los colores por tema, los diagnósticos de un archivo, los proyectos y las teclas.</summary>
public sealed class CodeLogicTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("unicomp-codigo-app").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void Narrador_lee_la_linea_la_palabra_y_el_caracter()
    {
        var doc = new CodeDocument("void setup() {\n  Serial.begin(115200);\n}\n");
        int caret = doc.OffsetOf(new TextPosition(1, 5));
        var (s, e) = TextUnits.Enclosing(doc, caret, TextUnitKind.Line);
        Assert.Equal("  Serial.begin(115200);\n", doc.GetText(s, e - s));
        (s, e) = TextUnits.Enclosing(doc, caret, TextUnitKind.Word);
        Assert.Equal("Serial", doc.GetText(s, e - s));
        (s, e) = TextUnits.Enclosing(doc, caret, TextUnitKind.Character);
        Assert.Equal("i", doc.GetText(s, e - s));
        (s, e) = TextUnits.Enclosing(doc, caret, TextUnitKind.Document);
        Assert.Equal(doc.Length, e - s);

        // Bajar una línea desde el principio de la segunda lleva al principio de la tercera; subir dos se queda en la primera.
        int point = doc.LineStart(1);
        Assert.Equal(1, TextUnits.Move(doc, ref point, TextUnitKind.Line, 1));
        Assert.Equal(doc.LineStart(2), point);
        Assert.Equal(-2, TextUnits.Move(doc, ref point, TextUnitKind.Line, -5));
        Assert.Equal(0, point);
        point = 0;
        Assert.Equal(1, TextUnits.Move(doc, ref point, TextUnitKind.Word, 1));
        Assert.Equal("setup", doc.GetText(point, 5));
        Assert.Equal(1, TextUnits.Move(doc, ref point, TextUnitKind.Word, 1));
        Assert.Equal('(', doc[point]); // los signos son su propia palabra, como en los cuadros de texto de Windows
        point = doc.Length;
        Assert.Equal(0, TextUnits.Move(doc, ref point, TextUnitKind.Character, 3));
    }

    [Fact]
    public void Los_colores_del_codigo_se_leen_en_todos_los_temas()
    {
        foreach (var theme in new[] { Themes.Graphite, Themes.Light, Themes.HighContrast, Themes.Cream, Themes.Midnight })
        {
            var colors = CodeColors.For(theme);
            foreach (CodeTokenKind kind in Enum.GetValues<CodeTokenKind>())
                Assert.True(ColorMath.Contrast(colors.Token(kind), colors.Background) >= ColorMath.TextContrast, $"{kind} en {theme["PanelColor"]:X8}");
            Assert.True(ColorMath.Contrast(colors.LineNumber, colors.Background) >= ColorMath.TextContrast);
            Assert.True(ColorMath.Contrast(colors.Caret, colors.Background) >= ColorMath.TextContrast);
        }

        // En Alto contraste, las palabras clave van en el acento y el resto en el texto.
        var hc = CodeColors.For(Themes.HighContrast);
        Assert.Equal(Themes.HighContrast["AccentColor"], hc.Token(CodeTokenKind.Keyword));
        Assert.Equal(Themes.HighContrast["TextColor"], hc.Token(CodeTokenKind.Function));
    }

    [Fact]
    public void Los_diagnosticos_se_corren_con_su_linea_y_subrayan_la_palabra()
    {
        string path = Path.Combine(_folder, "a.ino");
        File.WriteAllText(path, "void setup() {\n  int x = ;\n}\n");
        var f = CodeFile.Load(path);
        var error = new CodeDiagnostic(path, new TextPosition(1, 6), null, DiagnosticSeverity.Error, "expected primary-expression", "arduino-cli");
        f.SetDiagnostics("arduino-cli", [error, error with { File = Path.Combine(_folder, "otro.h") }]);
        Assert.Single(f.Diagnostics);
        Assert.Equal((1, 6, 7), f.Span(f.Diagnostics[0]));
        Assert.Same(f.Diagnostics[0], f.DiagnosticAt(new TextPosition(1, 6)));
        f.Document.Insert(0, "// cabecera\n");
        Assert.Equal(2, f.Diagnostics[0].Start.Line);
        // El LSP pone los suyos sin quitar los del compilador.
        f.SetDiagnostics("lsp", [new CodeDiagnostic(path, new TextPosition(0, 0), new TextPosition(0, 2), DiagnosticSeverity.Warning, "x", "lsp")]);
        Assert.Equal(2, f.Diagnostics.Count);
        Assert.Equal(new TextPosition(0, 0), f.NextDiagnostic(new TextPosition(2, 9))!.Start);
        Assert.Equal(new TextPosition(2, 6), f.NextDiagnostic(new TextPosition(0, 0))!.Start);
        // Borrar la línea se lleva su diagnóstico.
        f.Document.Delete(f.Document.LineStart(2), f.Document.LineLength(2) + 1);
        Assert.Single(f.Diagnostics);
    }

    [Fact]
    public async Task CodeFile_guardar_respeta_el_final_de_linea_y_la_marca()
    {
        string path = Path.Combine(_folder, "b.ino");
        byte[] original = [0xEF, 0xBB, 0xBF, .. "a\r\nb\r\n"u8];
        File.WriteAllBytes(path, original);
        var f = CodeFile.Load(path);
        f.Editing.SetCaret(f.Document.Length);
        f.Editing.Type("c");
        Assert.True(f.Document.Modified);
        await f.SaveAsync();
        Assert.False(f.Document.Modified);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "a\r\nb\r\nc"u8], File.ReadAllBytes(path));
    }

    [Fact]
    public void Proyecto_dentro_del_montaje_enlazado_y_sacado_a_carpeta()
    {
        var w = new CodeWorkspace();
        string firmware = CodeProject.CreateEmbedded(w, "U1");
        Assert.Equal("codigo/U1/programa_u1", firmware);
        string work = Path.Combine(_folder, "trabajo");
        string folder = CodeProject.Folder(firmware, work, w);
        Assert.True(File.Exists(Path.Combine(folder, "programa_u1.ino")));
        Assert.Equal("programa_u1 (dentro del montaje)", CodeProject.Describe(firmware));

        string extracted = CodeProject.Extract(w, firmware, _folder, "Mi blink");
        Assert.True(File.Exists(Path.Combine(extracted, "Mi_blink.ino")));
        Assert.Throws<IOException>(() => CodeProject.Extract(w, firmware, _folder, "Mi blink"));
        Assert.Equal(extracted, CodeProject.Folder(extracted, work, w));
        string back = CodeProject.Embed(w, "U2", extracted);
        Assert.Equal("codigo/U2/Mi_blink", back);
        Assert.Single(w.Files(back));

        Assert.Null(CodeProject.NewFileError(extracted, "pines.h"));
        Assert.NotNull(CodeProject.NewFileError(extracted, "pines.txt"));
        Assert.NotNull(CodeProject.NewFileError(extracted, "mis pines.h"));
        Assert.NotNull(CodeProject.NewFileError(extracted, "Mi_blink.ino"));
    }

    [Fact]
    public void Solo_el_ESP32_clasico_y_los_AVR_de_Uno_Nano_y_Mega_se_cargan_en_el_micro_emulado()
    {
        Assert.True(ArduinoCli.Emulable("esp32:esp32:esp32"));
        Assert.True(ArduinoCli.Emulable("esp32:esp32:nodemcu-32s"));
        Assert.False(ArduinoCli.Emulable("esp32:esp32:esp32s3"));
        Assert.False(ArduinoCli.Emulable("esp32:esp32:esp32c3"));
        // Desde F9 el Uno y el Nano (ATmega328P) y la Mega (ATmega2560) también; el Leonardo (32U4) no.
        Assert.True(ArduinoCli.Emulable("arduino:avr:uno"));
        Assert.True(ArduinoCli.Emulable("arduino:avr:mega"));
        Assert.False(ArduinoCli.Emulable("arduino:avr:leonardo"));
        var boards = ArduinoCli.ParseBoards("""{"boards":[{"name":"Arduino Uno","fqbn":"arduino:avr:uno"},{"name":"ESP32 Dev Module","fqbn":"esp32:esp32:esp32"},{"name":"sin fqbn"}]}""");
        Assert.Equal(["Arduino Uno", "ESP32 Dev Module"], boards.Select(b => b.Name));
        Assert.Empty(ArduinoCli.ParseBoards("no"));
    }

    [Fact]
    public void En_el_editor_las_teclas_de_texto_son_suyas_y_pasan_las_de_la_ventana()
    {
        var router = new ShortcutRouter(ShortcutCatalog.CreateRegistry());
        var fired = new List<string>();
        foreach (var a in ShortcutCatalog.All) router.Bind(a.Id, () => fired.Add(a.Id));
        // Una letra sola, Ctrl+Z, Ctrl+F, Esc y F8 no son atajos dentro del editor.
        Assert.False(router.Dispatch(new KeyChord('W', KeyModifiers.None), false, KeyFocus.Code));
        Assert.False(router.Dispatch(new KeyChord('Z', KeyModifiers.Control), false, KeyFocus.Code));
        Assert.False(router.Dispatch(new KeyChord('F', KeyModifiers.Control), false, KeyFocus.Code));
        Assert.False(router.Dispatch(new KeyChord(0x1B, KeyModifiers.None), false, KeyFocus.Code));
        Assert.False(router.Dispatch(new KeyChord(0x77, KeyModifiers.None), false, KeyFocus.Code));
        // Guardar, compilar, simular y cambiar de pestaña sí.
        Assert.True(router.Dispatch(new KeyChord('S', KeyModifiers.Control), false, KeyFocus.Code));
        Assert.True(router.Dispatch(new KeyChord('R', KeyModifiers.Control), false, KeyFocus.Code));
        Assert.True(router.Dispatch(new KeyChord(0x74, KeyModifiers.None), false, KeyFocus.Code));
        Assert.True(router.Dispatch(new KeyChord('5', KeyModifiers.Control), false, KeyFocus.Code));
        Assert.Equal(["file.save", "sim.compile", "sim.toggle", "view.code"], fired);
    }

    [Fact]
    public async Task Clang_format_da_formato_si_esta_el_Arduino_IDE()
    {
        string? exe = ClangFormat.Find(ArduinoCli.Find());
        if (exe is null) return; // sin Arduino IDE 2 no hay clang-format: la prueba no tiene qué probar
        string? result = await ClangFormat.FormatAsync(exe, "void setup(){\nint a=1;\nif(a){a++;}\n}\n", "x.ino", null);
        Assert.Equal("void setup() {\n  int a = 1;\n  if (a) { a++; }\n}\n", result?.Replace("\r\n", "\n", StringComparison.Ordinal));
    }
}
