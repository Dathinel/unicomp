using Unicomp.Core.Catalog;
using Unicomp.Core.Code;
using Unicomp.Core.Cosim;

namespace Unicomp.Core.Tests.Code;

/// <summary>F2.9: los avisos de la tarjeta de la placa sobre el código y los pines en el autocompletado.</summary>
public class BoardLintTests
{
    private static readonly McuCard Card = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json")).Get("NodeMCU_32S").Electrical.Mcu!;

    private static IReadOnlyList<CodeDiagnostic> Lint(string sketch) => BoardLint.Check(new Dictionary<string, string> { ["s.ino"] = sketch }, Card);

    [Fact]
    public void ADC2_con_WiFi_avisa_y_dice_que_pines_usar()
    {
        const string sketch = "#include <WiFi.h>\nvoid setup() {\n  WiFi.softAP(\"EstacionMeteo\", \"clave1234\");\n}\nvoid loop() {\n  int v = analogRead(4);\n  int w = analogRead(A0);\n}\n";
        var d = Assert.Single(Lint(sketch));
        Assert.Equal((DiagnosticSeverity.Warning, 5, BoardLint.Source), (d.Severity, d.Start.Line, d.Source));
        Assert.Contains("ADC2 no lee con Wi-Fi encendido", d.Message, StringComparison.Ordinal);
        Assert.Contains("G32–G39", d.Message, StringComparison.Ordinal);
        // Sin Wi-Fi, ADC2 lee bien.
        Assert.Empty(Lint("void loop() { analogRead(4); }"));
    }

    [Fact]
    public void G34_como_salida_es_error_por_numero_por_constante_y_por_nombre_de_Arduino()
    {
        const string sketch = "#define SENSOR 35\nconst int PIN = 36;\nvoid setup() {\n  pinMode(34, OUTPUT);\n  digitalWrite(SENSOR, HIGH);\n  pinMode(A0, OUTPUT); // A0 es G36\n  pinMode(PIN, INPUT);\n}\n";
        var errors = Lint(sketch).Where(x => x.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Equal([3, 4, 5], errors.Select(e => e.Start.Line));
        Assert.All(errors, e => Assert.Contains("solo de entrada", e.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Lo_de_comentarios_y_cadenas_no_cuenta_y_un_pin_desconocido_tampoco()
    {
        Assert.Empty(Lint("// pinMode(34, OUTPUT);\n/* digitalWrite(35, 1); */\nconst char* s = \"pinMode(34, OUTPUT)\";\nvoid setup() { pinMode(miPin, OUTPUT); }\n"));
        Assert.Contains("\"                   \"", BoardLint.Blank("const char* s = \"pinMode(34, OUTPUT)\";"), StringComparison.Ordinal);
    }

    [Fact]
    public void Flash_arranque_UART0_y_LEDC_imposible()
    {
        var d = Lint("void setup() {\n  Serial.begin(115200);\n  pinMode(6, OUTPUT);\n  pinMode(12, INPUT_PULLUP);\n  pinMode(1, OUTPUT);\n  ledcAttach(18, 5000, 20);\n  ledcAttach(19, 5000, 13);\n}\n");
        Assert.Contains(d, x => x.Start.Line == 2 && x.Severity == DiagnosticSeverity.Error && x.Message.Contains("flash", StringComparison.Ordinal));
        Assert.Contains(d, x => x.Start.Line == 3 && x.Message.Contains("1,8 V", StringComparison.Ordinal));
        Assert.Contains(d, x => x.Start.Line == 4 && x.Message.Contains("monitor serie", StringComparison.Ordinal));
        Assert.Contains(d, x => x.Start.Line == 5 && x.Severity == DiagnosticSeverity.Error && x.Message.Contains("LEDC", StringComparison.Ordinal));
        Assert.DoesNotContain(d, x => x.Start.Line == 6);
    }

    [Fact]
    public void Los_pines_de_la_placa_en_el_autocompletado()
    {
        var analog = BoardPins.Complete(Card, "  int v = analogRead(");
        Assert.Contains(analog, i => i.Label == "34" && i.Detail!.Contains("ADC1_CH6", StringComparison.Ordinal) && i.Detail.Contains("solo entrada", StringComparison.Ordinal));
        Assert.DoesNotContain(analog, i => i.Label == "16");
        Assert.Contains(analog, i => i.Label == "4" && i.Detail!.Contains("no con Wi-Fi", StringComparison.Ordinal));
        var output = BoardPins.Complete(Card, "digitalWrite(");
        Assert.DoesNotContain(output, i => i.Label is "34" or "35" or "36" or "39");
        Assert.Contains(output, i => i.Label == "2" && i.Detail!.Contains("LED de la placa", StringComparison.Ordinal));
        Assert.Equal(["A0", "A10", "A11", "A12", "A13", "A14", "A15", "A16", "A17", "A18", "A19", "A3", "A4", "A5", "A6", "A7"],
            BoardPins.Complete(Card, "pinMode(A").Select(i => i.Label).Order(StringComparer.Ordinal));
        Assert.Empty(BoardPins.Complete(Card, "int x = "));
    }

    [Fact]
    public void El_monitor_marca_cada_linea_con_su_instante_virtual()
    {
        var log = new SerialLog(64);
        log.Append(1_000, 100, "hola\nmun".AsSpan());
        log.Append(5_000, 100, "do\n".AsSpan());
        var text = log.Snapshot();
        Assert.Equal([(0L, 1_000UL, "hola"), (1L, 1_500UL, "mundo")], text.Lines().Select(l => (l.Index, l.Time, l.Line)));
        for (int i = 0; i < 40; i++) log.Append(10_000 + (ulong)i, 1, $"línea {i}\n".AsSpan());
        var cut = log.Snapshot();
        Assert.StartsWith("línea", cut.Text, StringComparison.Ordinal);
        Assert.Equal(cut.Text.Count(c => c == '\n'), cut.LineTimes.Count);
        Assert.Equal(42, cut.FirstLine + cut.LineTimes.Count);
    }
}
