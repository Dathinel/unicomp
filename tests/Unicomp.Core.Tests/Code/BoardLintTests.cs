// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
        // Un nombre que acaba en L o U no se toma por un sufijo de literal (100UL).
        Assert.Equal(2, Lint("const int LED_AZUL = 34;\n#define PANEL 0x23UL\nvoid setup() {\n  pinMode(LED_AZUL, OUTPUT);\n  pinMode(PANEL, OUTPUT);\n}\n").Count(x => x.Severity == DiagnosticSeverity.Error));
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

    /// <summary>El registro de arranque del ESP32 antes del encabezado no deja series basura que tapen las de la estación (visto en la autoprueba).</summary>
    [Fact]
    public void El_trazador_olvida_el_arranque_del_ESP32_al_llegar_el_encabezado()
    {
        var plot = new SerialPlot();
        foreach (string l in new[] { "rst:0x1 (POWERON_RESET),boot:0x13 (SPI_FAST_FLASH_BOOT)", "configsip: 0, SPIWP:0xee", "mode:DIO, clock div:1", "load:0x3fff0030,len:4980", "# Estacion", "t_ms,T_C,P_hPa", "1000,21.5,1013.2", "2000,21.6,1013.1" })
            plot.AddLine(l, 0.5);
        Assert.Equal(["T_C", "P_hPa"], plot.Series.Select(s => s.Name));
        Assert.Equal([(1.0, 21.5), (2.0, 21.6)], plot.Series[0].Points);
        Assert.True(plot.Series.All(s => s.Visible));
    }

    [Fact]
    public void Un_mensaje_de_texto_entre_datos_no_borra_las_series()
    {
        var plot = new SerialPlot();
        plot.AddLine("temp:21.5 hum:40", 1);
        plot.AddLine("Leyendo sensores", 2);
        plot.AddLine("temp:21.7 hum:41", 3);
        plot.AddLine("WiFi conectado ok", 4);
        plot.AddLine("temp:21.9 hum:42", 5);
        Assert.Equal(["temp", "hum"], plot.Series.Select(s => s.Name));
        Assert.Equal([21.5, 21.7, 21.9], plot.Series[0].Points.Select(p => p.Y));
        Assert.False(plot.TimeFromData);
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
