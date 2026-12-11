// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Code;
using Unicomp.Core.Code.Lsp;
using Unicomp.Core.Cosim;
using Xunit;

namespace Unicomp.Core.Tests.Code;

/// <summary>
/// Pruebas de libro del núcleo del IDE (ronda F2): BoardLint, BoardPins, SerialPlot,
/// SketchYaml/ArduinoPackages, SerialLog/SerialText y LspClient/JsonRpcConnection/DiagnosticBaseline.
/// </summary>
public sealed class CodeLibro2Tests
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
    private static readonly McuCard Card = Catalog.Get("NodeMCU_32S").Electrical.Mcu!;

    private static IReadOnlyList<CodeDiagnostic> Lint(string sketch) =>
        BoardLint.Check(new Dictionary<string, string> { ["sketch.ino"] = sketch }, Card);

    // =========================================================================
    // 1. BoardLint.Check: 25+ casos de libro con la tarjeta de la NodeMCU-32S
    // =========================================================================

    [Theory]
    // Salida en G34–G39 (G34, G35, G36, G39)
    [InlineData("pinMode(34, OUTPUT);", 0, DiagnosticSeverity.Error, "G34 es solo de entrada (G34–G39 no tienen salida)")]
    [InlineData("pinMode(A6, OUTPUT);", 0, DiagnosticSeverity.Error, "G34 es solo de entrada (G34–G39 no tienen salida)")]
    [InlineData("#define SENSOR 35\nvoid setup() {\n  digitalWrite(SENSOR, HIGH);\n}", 2, DiagnosticSeverity.Error, "G35 es solo de entrada")]
    [InlineData("const int PIN = 36;\nvoid setup() {\n  digitalWrite(PIN, HIGH);\n}", 2, DiagnosticSeverity.Error, "G36 es solo de entrada")]
    [InlineData("constexpr uint8_t P = 39;\nvoid setup() {\n  pinMode(P, OUTPUT);\n}", 2, DiagnosticSeverity.Error, "G39 es solo de entrada")]
    [InlineData("pinMode(34, INPUT_PULLUP);", 0, DiagnosticSeverity.Warning, "G34 no tiene pull-up ni pull-down internos")]
    [InlineData("pinMode(35, INPUT_PULLDOWN);", 0, DiagnosticSeverity.Warning, "G35 no tiene pull-up ni pull-down internos")]
    // analogRead en ADC2 (G4, G25, A10) con WiFi -> aviso
    [InlineData("void setup() {\n  WiFi.begin(\"red\", \"clave\");\n  analogRead(4);\n}", 2, DiagnosticSeverity.Warning, "ADC2 no lee con Wi-Fi encendido")]
    [InlineData("void setup() {\n  WiFi.softAP(\"ap\");\n  analogRead(25);\n}", 2, DiagnosticSeverity.Warning, "ADC2 no lee con Wi-Fi encendido")]
    [InlineData("void setup() {\n  WiFi.begin(\"red\", \"clave\");\n  analogRead(A10);\n}", 2, DiagnosticSeverity.Warning, "ADC2 no lee con Wi-Fi encendido")]
    // analogRead en pin sin ADC (G16) -> error
    [InlineData("void setup() {\n  analogRead(16);\n}", 1, DiagnosticSeverity.Error, "G16 no tiene ADC: analogRead siempre da 0")]
    // Pines de la flash (G6–G11)
    [InlineData("void setup() {\n  pinMode(6, OUTPUT);\n}", 1, DiagnosticSeverity.Error, "(G6) es de la flash del módulo (G6–G11)")]
    [InlineData("void setup() {\n  pinMode(11, OUTPUT);\n}", 1, DiagnosticSeverity.Error, "(G11) es de la flash del módulo (G6–G11)")]
    // GPIO que la placa no saca (G20)
    [InlineData("void setup() {\n  pinMode(20, OUTPUT);\n}", 1, DiagnosticSeverity.Error, "no saca el GPIO 20")]
    // G12 con INPUT_PULLUP (pin de arranque)
    [InlineData("void setup() {\n  pinMode(12, INPUT_PULLUP);\n}", 1, DiagnosticSeverity.Warning, "G12 es pin de arranque: si está en alto al encender, la flash arranca a 1,8 V")]
    // pinMode(1, OUTPUT) con y sin Serial.begin
    [InlineData("void setup() {\n  Serial.begin(115200);\n  pinMode(1, OUTPUT);\n}", 2, DiagnosticSeverity.Warning, "la UART0 del puente USB: el sketch usa Serial, así que usar G1 choca con el monitor serie")]
    // LEDC imposible vs exceso de bits
    [InlineData("void setup() {\n  ledcAttach(18, 5000, 20);\n}", 1, DiagnosticSeverity.Error, "80 MHz")]
    [InlineData("void setup() {\n  ledcAttach(18, 1000, 21);\n}", 1, DiagnosticSeverity.Error, "LEDC admite de 1 a")]
    // DAC (G25 emulado no disponible, G4 sin DAC)
    [InlineData("void setup() {\n  dacWrite(25, 128);\n}", 1, DiagnosticSeverity.Information, "el micro emulado no emula el DAC")]
    [InlineData("void setup() {\n  dacWrite(4, 1);\n}", 1, DiagnosticSeverity.Error, "G4 no tiene DAC: dacWrite solo vale en G25 y G26")]
    // touchRead
    [InlineData("void setup() {\n  touchRead(T0);\n}", 1, DiagnosticSeverity.Information, "el micro emulado no emula los pines táctiles")]
    [InlineData("void setup() {\n  touchRead(16);\n}", 1, DiagnosticSeverity.Error, "G16 no es táctil: touchRead no lee nada ahí")]
    // BLE include
    [InlineData("#include <BLEDevice.h>\nvoid setup() {\n}", 0, DiagnosticSeverity.Information, "El micro emulado no emula Bluetooth (BLE)")]
    // Botón BOOT (G0) como salida
    [InlineData("void setup() {\n  pinMode(0, OUTPUT);\n}", 1, DiagnosticSeverity.Information, "G0 es el botón BOOT")]
    // analogWrite en solo entrada (G34)
    [InlineData("void setup() {\n  analogWrite(34, 128);\n}", 1, DiagnosticSeverity.Error, "G34 es solo de entrada (G34–G39 no tienen salida)")]
    public void BoardLint_diagnosticos_esperados_de_libro(string sketch, int expectedLine, DiagnosticSeverity expectedSeverity, string messageSnippet)
    {
        var diags = Lint(sketch);
        Assert.Contains(diags, d => d.Start.Line == expectedLine && d.Severity == expectedSeverity && d.Message.Contains(messageSnippet, StringComparison.Ordinal));
    }

    [Theory]
    // analogRead en ADC2 sin WiFi -> nada
    [InlineData("void setup() {\n  analogRead(4);\n}")]
    [InlineData("void setup() {\n  analogRead(25);\n}")]
    // analogRead en ADC1 con WiFi -> nada
    [InlineData("void setup() {\n  WiFi.begin(\"red\", \"clave\");\n  analogRead(32);\n}")]
    [InlineData("void setup() {\n  WiFi.begin(\"red\", \"clave\");\n  analogRead(A0);\n}")]
    // pinMode(1, OUTPUT) sin Serial.begin -> nada
    [InlineData("void setup() {\n  pinMode(1, OUTPUT);\n}")]
    // ledcAttach(18, 5000, 13) bien -> nada
    [InlineData("void setup() {\n  ledcAttach(18, 5000, 13);\n}")]
    // Comentarios // y /* */
    [InlineData("// pinMode(34, OUTPUT);\nvoid setup() {\n}")]
    [InlineData("/*\n pinMode(34, OUTPUT);\n*/\nvoid setup() {\n}")]
    // Cadenas
    [InlineData("void setup() {\n  const char* s = \"pinMode(34, OUTPUT)\";\n}")]
    // Pin que no se puede resolver
    [InlineData("void setup() {\n  int pinDeVariable = 34;\n  pinMode(pinDeVariable, OUTPUT);\n}")]
    public void BoardLint_casos_que_no_deben_avisar(string sketch)
    {
        var diags = Lint(sketch);
        Assert.Empty(diags);
    }

    // =========================================================================
    // 2. BoardPins.Complete: 8+ casos de autocompletado de pines
    // =========================================================================

    [Fact]
    public void BoardPins_analogRead_propone_solo_pines_adc()
    {
        var items = BoardPins.Complete(Card, "  analogRead(");
        Assert.NotEmpty(items);
        // Debe contener pines con ADC como G34, G36, G4, A0...
        Assert.Contains(items, i => i.Label == "34");
        Assert.Contains(items, i => i.Label == "4");
        Assert.Contains(items, i => i.Label == "A0");
        // No debe contener pines sin ADC como G16
        Assert.DoesNotContain(items, i => i.Label == "16");
    }

    [Fact]
    public void BoardPins_digitalWrite_no_propone_pines_solo_entrada()
    {
        var items = BoardPins.Complete(Card, "  digitalWrite(");
        Assert.NotEmpty(items);
        Assert.Contains(items, i => i.Label == "2");
        Assert.Contains(items, i => i.Label == "4");
        // No debe incluir los de solo entrada G34–G39
        Assert.DoesNotContain(items, i => i.Label == "34");
        Assert.DoesNotContain(items, i => i.Label == "35");
        Assert.DoesNotContain(items, i => i.Label == "36");
        Assert.DoesNotContain(items, i => i.Label == "39");
    }

    [Fact]
    public void BoardPins_touchRead_propone_solo_pines_tactiles()
    {
        var items = BoardPins.Complete(Card, "  touchRead(");
        Assert.NotEmpty(items);
        Assert.Contains(items, i => i.Label == "4"); // T0
        Assert.Contains(items, i => i.Label == "T0");
        Assert.DoesNotContain(items, i => i.Label == "16");
        Assert.DoesNotContain(items, i => i.Label == "34");
    }

    [Fact]
    public void BoardPins_dacWrite_propone_solo_pines_dac()
    {
        var items = BoardPins.Complete(Card, "  dacWrite(");
        Assert.NotEmpty(items);
        // En ESP32 solo G25 y G26 tienen DAC
        Assert.All(items, i => Assert.True(i.Label is "25" or "26" or "DAC1" or "DAC2" or "A18" or "A19"));
        Assert.Contains(items, i => i.Label == "25");
        Assert.Contains(items, i => i.Label == "26");
        Assert.DoesNotContain(items, i => i.Label == "4");
    }

    [Fact]
    public void BoardPins_pinMode_con_prefijo_A_filtra_por_letra_A()
    {
        var items = BoardPins.Complete(Card, "  pinMode(A");
        Assert.NotEmpty(items);
        Assert.All(items, i => Assert.StartsWith("A", i.Label, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(items, i => i.Label == "A0");
        Assert.Contains(items, i => i.Label == "A6");
    }

    [Fact]
    public void BoardPins_nunca_propone_pines_de_la_flash()
    {
        var items = BoardPins.Complete(Card, "  pinMode(");
        Assert.NotEmpty(items);
        for (int gpio = 6; gpio <= 11; gpio++)
        {
            Assert.DoesNotContain(items, i => i.Label == gpio.ToString(CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void BoardPins_ledcAttach_como_salida_no_propone_solo_entrada()
    {
        var items = BoardPins.Complete(Card, "  ledcAttach(");
        Assert.NotEmpty(items);
        Assert.Contains(items, i => i.Label == "18");
        Assert.DoesNotContain(items, i => i.Label == "34");
        Assert.DoesNotContain(items, i => i.Label == "35");
    }

    [Theory]
    [InlineData("int x = 1;")]
    [InlineData("foo(")]
    [InlineData("pinMode")]
    [InlineData("digitalWrite(2, ")]
    public void BoardPins_fuera_de_llamada_o_en_segundo_argumento_no_propone_nada(string line)
    {
        var items = BoardPins.Complete(Card, line);
        Assert.Empty(items);
    }

    // =========================================================================
    // 3. SerialPlot: 15+ casos del trazador serie
    // =========================================================================

    [Fact]
    public void SerialPlot_tres_valores_separados_por_espacio()
    {
        var p = new SerialPlot();
        p.AddLine("1 2 3", 0.5);
        Assert.Equal(3, p.Series.Count);
        Assert.Equal(["valor 1", "valor 2", "valor 3"], p.Series.Select(s => s.Name));
        Assert.Equal([(0.5, 1.0)], p.Series[0].Points);
        Assert.Equal([(0.5, 2.0)], p.Series[1].Points);
        Assert.Equal([(0.5, 3.0)], p.Series[2].Points);
    }

    [Fact]
    public void SerialPlot_tres_valores_separados_por_coma()
    {
        var p = new SerialPlot();
        p.AddLine("1,2,3", 1.0);
        Assert.Equal(3, p.Series.Count);
        Assert.Equal([1.0, 2.0, 3.0], p.Series.Select(s => s.Points[0].Y));
    }

    [Fact]
    public void SerialPlot_nombre_valor_separados_por_espacio()
    {
        var p = new SerialPlot();
        p.AddLine("a:1 b:2", 0.0);
        Assert.Equal(2, p.Series.Count);
        Assert.Equal(["a", "b"], p.Series.Select(s => s.Name));
        Assert.Equal([1.0, 2.0], p.Series.Select(s => s.Points[0].Y));
    }

    [Fact]
    public void SerialPlot_nombre_valor_separados_por_coma()
    {
        var p = new SerialPlot();
        p.AddLine("a:1,b:2", 0.0);
        Assert.Equal(2, p.Series.Count);
        Assert.Equal(["a", "b"], p.Series.Select(s => s.Name));
        Assert.Equal([1.0, 2.0], p.Series.Select(s => s.Points[0].Y));
    }

    [Fact]
    public void SerialPlot_espacio_tras_dos_puntos_se_fusiona()
    {
        var p = new SerialPlot();
        p.AddLine("temp: 21.5", 0.0);
        Assert.Single(p.Series);
        Assert.Equal("temp", p.Series[0].Name);
        Assert.Equal(21.5, p.Series[0].Points[0].Y);
    }

    [Fact]
    public void SerialPlot_valores_con_tabuladores()
    {
        var p = new SerialPlot();
        p.AddLine("10\t20\t30", 0.0);
        Assert.Equal(3, p.Series.Count);
        Assert.Equal([10.0, 20.0, 30.0], p.Series.Select(s => s.Points[0].Y));
    }

    [Fact]
    public void SerialPlot_negativos_y_exponentes()
    {
        var p = new SerialPlot();
        p.AddLine("-1.5e-3 -42 1.2e+4", 0.0);
        Assert.Equal(3, p.Series.Count);
        Assert.Equal(-0.0015, p.Series[0].Points[0].Y, 6);
        Assert.Equal(-42.0, p.Series[1].Points[0].Y);
        Assert.Equal(12000.0, p.Series[2].Points[0].Y);
    }

    [Fact]
    public void SerialPlot_valor_nan()
    {
        var p = new SerialPlot();
        p.AddLine("nan", 0.0);
        Assert.Single(p.Series);
        Assert.True(double.IsNaN(p.Series[0].Points[0].Y));
    }

    [Fact]
    public void SerialPlot_lineas_con_almohadilla_no_trazan()
    {
        var p = new SerialPlot();
        p.AddLine("# comentario de calibración", 0.0);
        p.AddLine("# 1 2 3", 0.0);
        Assert.Empty(p.Series);
    }

    [Fact]
    public void SerialPlot_linea_de_texto_suelta_sin_numeros_no_agrega_puntos()
    {
        var p = new SerialPlot();
        p.AddLine("error: conexion perdida", 0.0);
        Assert.Empty(p.Series);
    }

    [Fact]
    public void SerialPlot_csv_con_encabezado_estacion_convierte_tiempo()
    {
        var p = new SerialPlot();
        p.AddLine("t_ms,T,P,h", 0.0);
        p.AddLine("1000,21.5,1013.2,12.3", 0.0);
        Assert.True(p.TimeFromData);
        Assert.Equal(3, p.Series.Count);
        Assert.Equal(["T", "P", "h"], p.Series.Select(s => s.Name));
        // t_ms = 1000 ms -> 1.0 segundo
        Assert.Equal((1.0, 21.5), p.Series[0].Points[0]);
        Assert.Equal((1.0, 1013.2), p.Series[1].Points[0]);
        Assert.Equal((1.0, 12.3), p.Series[2].Points[0]);
    }

    [Fact]
    public void SerialPlot_mas_de_ocho_series_solo_ocho_visibles()
    {
        var p = new SerialPlot();
        p.AddLine("s1:1 s2:2 s3:3 s4:4 s5:5 s6:6 s7:7 s8:8 s9:9 s10:10", 0.0);
        Assert.Equal(10, p.Series.Count);
        for (int i = 0; i < 8; i++) Assert.True(p.Series[i].Visible);
        Assert.False(p.Series[8].Visible);
        Assert.False(p.Series[9].Visible);
    }

    [Fact]
    public void SerialPlot_SetVisible_no_deja_pasar_de_ocho_visibles()
    {
        var p = new SerialPlot();
        p.AddLine("s1:1 s2:2 s3:3 s4:4 s5:5 s6:6 s7:7 s8:8 s9:9", 0.0);
        Assert.False(p.SetVisible(8, true)); // ya hay 8 visibles
        Assert.True(p.SetVisible(0, false)); // ocultamos la 0
        Assert.True(p.SetVisible(8, true));  // ahora sí cabe la 8
    }

    [Fact]
    public void SerialPlot_Paused_no_agrega_puntos()
    {
        var p = new SerialPlot { Paused = true };
        p.AddLine("1 2 3", 1.0);
        Assert.Empty(p.Series);
    }

    [Fact]
    public void SerialPlot_Clear_limpia_todo()
    {
        var p = new SerialPlot();
        p.AddLine("t_ms,T", 0.0);
        p.AddLine("1000,20.0", 0.0);
        Assert.Single(p.Series);
        Assert.True(p.TimeFromData);

        p.Clear();
        Assert.Empty(p.Series);
        Assert.False(p.TimeFromData);
    }

    [Fact]
    public void SerialPlot_YRange_con_serie_plana_aplica_margen_minimo()
    {
        var p = new SerialPlot();
        p.AddLine("5", 0.0);
        p.AddLine("5", 1.0);
        var (min, max) = p.YRange(0.0, 1.0);
        // Math.Max(5 * 0.05, 0.5) = 0.5 -> (4.5, 5.5)
        Assert.Equal(4.5, min, 3);
        Assert.Equal(5.5, max, 3);
    }

    [Fact]
    public void SerialPlot_ToCsv_emite_columnas_y_filas_exactas()
    {
        var p = new SerialPlot();
        p.AddLine("t_ms,T,P,h", 0.0);
        p.AddLine("1000,21.5,1013.2,12.3", 0.0);
        p.AddLine("2000,22.0,1013.0,12.5", 0.0);
        string csv = p.ToCsv();
        string expected = "t_s,T,P,h\n1,21.5,1013.2,12.3\n2,22,1013,12.5\n";
        Assert.Equal(expected, csv.Replace("\r", "", StringComparison.Ordinal));
    }

    // =========================================================================
    // 4. SketchYaml y ArduinoPackages: ida y vuelta, Mismatches, CompareVersions
    // =========================================================================

    [Fact]
    public void SketchYaml_Parse_y_ToYaml_ida_y_vuelta_con_perfil_real()
    {
        string realProfileYaml = """
            profiles:
              nodemcu-32s:
                fqbn: esp32:esp32:nodemcu-32s
                platforms:
                  - platform: esp32:esp32 (3.3.12)
                    platform_index_url: https://raw.githubusercontent.com/espressif/arduino-esp32/gh-pages/package_esp32_index.json
                libraries:
                  - RF24 (1.6.2)

            """.Replace("\r", "", StringComparison.Ordinal);

        var parsed = SketchYaml.Parse(realProfileYaml);
        Assert.Single(parsed.Profiles);
        var p = parsed.Profiles[0];
        Assert.Equal("nodemcu-32s", p.Name);
        Assert.Equal("esp32:esp32:nodemcu-32s", p.Fqbn);
        Assert.Single(p.Platforms);
        Assert.Equal("esp32:esp32", p.Platforms[0].Name);
        Assert.Equal("3.3.12", p.Platforms[0].Version);
        Assert.Equal("https://raw.githubusercontent.com/espressif/arduino-esp32/gh-pages/package_esp32_index.json", p.Platforms[0].IndexUrl);
        Assert.Single(p.Libraries);
        Assert.Equal("RF24", p.Libraries[0].Name);
        Assert.Equal("1.6.2", p.Libraries[0].Version);

        string roundTrip = parsed.ToYaml().Replace("\r", "", StringComparison.Ordinal);
        Assert.Equal(realProfileYaml, roundTrip);
    }

    [Fact]
    public void SketchYaml_comentarios_comillas_y_multiples_perfiles()
    {
        string complexYaml = """
            # Configuración de compilación
            default_fqbn: "esp32:esp32:nodemcu-32s" # placa
            default_port: 'COM3'
            default_profile: nodemcu-32s

            profiles:
              nodemcu-32s:
                notes: "Perfil ESP32"
                fqbn: esp32:esp32:nodemcu-32s
                platforms:
                  - platform: esp32:esp32 (3.3.12)
                libraries:
                  - RF24 (1.6.2)
              uno:
                notes: 'Perfil AVR'
                fqbn: arduino:avr:uno
                platforms:
                  - arduino:avr (1.8.6)
                libraries:
                  - Wire
            """;

        var parsed = SketchYaml.Parse(complexYaml);
        Assert.Equal("esp32:esp32:nodemcu-32s", parsed.DefaultFqbn);
        Assert.Equal("COM3", parsed.DefaultPort);
        Assert.Equal("nodemcu-32s", parsed.DefaultProfile);
        Assert.Equal(2, parsed.Profiles.Count);

        var p1 = parsed.Profile("nodemcu-32s");
        Assert.NotNull(p1);
        Assert.Equal("Perfil ESP32", p1.Notes);

        var p2 = parsed.Profile("uno");
        Assert.NotNull(p2);
        Assert.Equal("Perfil AVR", p2.Notes);
        Assert.Equal("arduino:avr:uno", p2.Fqbn);
        Assert.Equal("Wire", p2.Libraries[0].Name);
        Assert.Equal("", p2.Libraries[0].Version);
    }

    [Fact]
    public void SketchYaml_Mismatches_detecta_diferencias_y_omite_no_usadas()
    {
        var pinned = new SketchProfile("nodemcu-32s", "esp32:esp32:nodemcu-32s",
            [new PackageVersion("esp32:esp32", "3.3.12")],
            [new PackageVersion("RF24", "1.6.2"), new PackageVersion("Wire", "1.0")]);

        var report = new CompileReport(true, null, [], null, "", "", null)
        {
            Platform = new PackageVersion("esp32:esp32", "3.3.11"),
            Libraries = [new PackageVersion("RF24", "1.7.0")]
        };

        var mismatches = SketchYaml.Mismatches(pinned, report);
        Assert.Equal(2, mismatches.Count);
        Assert.Contains("esp32:esp32: el proyecto fija 3.3.12 y se compiló con 3.3.11", mismatches);
        Assert.Contains("RF24: el proyecto fija 1.6.2 y está instalada la 1.7.0", mismatches);

        // Sin perfil -> vacío
        Assert.Empty(SketchYaml.Mismatches(null, report));
    }

    [Theory]
    // 12+ pares de versiones semánticas de libro
    [InlineData("1.6.10", "1.6.2", 1)]
    [InlineData("2.0.0-rc1", "2.0.0", -1)]
    [InlineData("v1.2", "1.2.0", 0)]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("1.2", "1.2.1", -1)]
    [InlineData("2.1.0", "2.0.9", 1)]
    [InlineData("1.0.0-alpha", "1.0.0-beta", -1)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("v2.0", "2.0", 0)]
    [InlineData("3.3.12", "3.3.2", 1)]
    [InlineData("0.9.9", "1.0.0", -1)]
    [InlineData("1.0.0", "1.0.0", 0)]
    [InlineData(null, "1.0", -1)]
    [InlineData("1.0", null, 1)]
    [InlineData(null, null, 0)]
    public void ArduinoPackages_CompareVersions_casos_de_libro(string? a, string? b, int expectedSign)
    {
        int res = ArduinoPackages.CompareVersions(a, b);
        Assert.Equal(expectedSign, Math.Sign(res));
    }

    [Fact]
    public void ArduinoPackages_ParsePlatforms_json_ejemplo_vacio_y_roto()
    {
        string json = """
            {
              "platforms": [
                {
                  "id": "esp32:esp32",
                  "installed_version": "3.3.11",
                  "latest_version": "3.3.12",
                  "maintainer": "Espressif Systems",
                  "releases": {
                    "3.3.11": {
                      "name": "esp32",
                      "boards": [ { "name": "NodeMCU-32S" } ]
                    },
                    "3.3.12": {
                      "name": "esp32",
                      "boards": [ { "name": "NodeMCU-32S" } ]
                    }
                  }
                }
              ]
            }
            """;

        var list = ArduinoPackages.ParsePlatforms(json);
        Assert.Single(list);
        var p = list[0];
        Assert.Equal("esp32:esp32", p.Id);
        Assert.Equal("esp32", p.Name);
        Assert.Equal("3.3.11", p.Installed);
        Assert.Equal("3.3.12", p.Latest);
        Assert.True(p.UpdateAvailable);
        Assert.Equal(["3.3.11", "3.3.12"], p.Versions);
        Assert.Equal(["NodeMCU-32S"], p.Boards);

        Assert.Empty(ArduinoPackages.ParsePlatforms(""));
        Assert.Empty(ArduinoPackages.ParsePlatforms("{ json roto"));
    }

    [Fact]
    public void ArduinoPackages_ParseLibrarySearch_json_ejemplo_vacio_y_roto()
    {
        string json = """
            {
              "libraries": [
                {
                  "name": "RF24",
                  "latest": {
                    "author": "TMRh20",
                    "version": "1.6.2",
                    "sentence": "Driver RF24",
                    "paragraph": "Descripcion detallada",
                    "category": "Communication",
                    "website": "https://github.com/nRF24/RF24",
                    "architectures": ["avr", "esp32"]
                  },
                  "available_versions": ["1.6.0", "1.6.1", "1.6.2"]
                }
              ]
            }
            """;

        var list = ArduinoPackages.ParseLibrarySearch(json);
        Assert.Single(list);
        var lib = list[0];
        Assert.Equal("RF24", lib.Name);
        Assert.Equal("TMRh20", lib.Author);
        Assert.Equal("1.6.2", lib.Latest);
        Assert.Equal(["1.6.0", "1.6.1", "1.6.2"], lib.Versions);
        Assert.Equal(["avr", "esp32"], lib.Architectures);

        Assert.Empty(ArduinoPackages.ParseLibrarySearch(""));
        Assert.Empty(ArduinoPackages.ParseLibrarySearch("[]"));
    }

    [Fact]
    public void ArduinoPackages_ParseInstalledLibraries_json_ejemplo_vacio_y_roto()
    {
        string json = """
            {
              "installed_libraries": [
                {
                  "library": {
                    "name": "RF24",
                    "version": "1.6.2",
                    "location": "user",
                    "install_dir": "C:\\libraries\\RF24",
                    "author": "TMRh20",
                    "sentence": "Driver",
                    "paragraph": "Driver nRF24L01+",
                    "category": "Communication"
                  },
                  "release": {
                    "version": "1.7.0"
                  }
                }
              ]
            }
            """;

        var list = ArduinoPackages.ParseInstalledLibraries(json);
        Assert.Single(list);
        var lib = list[0];
        Assert.Equal("RF24", lib.Name);
        Assert.Equal("1.6.2", lib.Installed);
        Assert.Equal("1.7.0", lib.Latest);
        Assert.True(lib.UpdateAvailable);
        Assert.Equal("user", lib.Location);
        Assert.Equal(@"C:\libraries\RF24", lib.Folder);

        Assert.Empty(ArduinoPackages.ParseInstalledLibraries(""));
        Assert.Empty(ArduinoPackages.ParseInstalledLibraries("null"));
    }

    [Fact]
    public void ArduinoPackages_ParsePorts_json_ejemplo_vacio_y_roto()
    {
        string json = """
            {
              "detected_ports": [
                {
                  "port": {
                    "address": "COM3",
                    "label": "COM3",
                    "protocol": "serial",
                    "properties": {
                      "vid": "0x10C4",
                      "pid": "EA60",
                      "serialNumber": "0001"
                    }
                  },
                  "matching_boards": [
                    {
                      "name": "NodeMCU-32S",
                      "fqbn": "esp32:esp32:nodemcu-32s"
                    }
                  ]
                },
                {
                  "port": {
                    "address": "COM4",
                    "label": "COM4",
                    "protocol": "serial",
                    "properties": {
                      "vid": "0x1A86"
                    }
                  }
                }
              ]
            }
            """;

        var list = ArduinoPackages.ParsePorts(json);
        Assert.Equal(2, list.Count);

        var p1 = list[0];
        Assert.Equal("COM3", p1.Address);
        Assert.Equal("NodeMCU-32S", p1.BoardName);
        Assert.Equal("CP210x (Silicon Labs)", p1.Bridge);
        Assert.Equal("COM3 · NodeMCU-32S", p1.Describe());

        var p2 = list[1];
        Assert.Equal("COM4", p2.Address);
        Assert.Null(p2.BoardName);
        Assert.Equal("CH340/CH9102 (WCH)", p2.Bridge);
        Assert.Equal("COM4 · CH340/CH9102 (WCH)", p2.Describe());

        Assert.Empty(ArduinoPackages.ParsePorts(""));
        Assert.Empty(ArduinoPackages.ParsePorts("{ roto"));
    }

    [Fact]
    public void ArduinoPackages_ParseExamples_json_ejemplo_vacio_y_roto()
    {
        string json = """
            {
              "examples": [
                {
                  "library": { "name": "RF24" },
                  "examples": [ "GettingStarted", "Scanner" ]
                }
              ]
            }
            """;

        var map = ArduinoPackages.ParseExamples(json);
        Assert.True(map.ContainsKey("RF24"));
        Assert.Equal(["GettingStarted", "Scanner"], map["RF24"]);

        Assert.Empty(ArduinoPackages.ParseExamples(""));
        Assert.Empty(ArduinoPackages.ParseExamples("{ no-json"));
    }

    // =========================================================================
    // 5. SerialLog y SerialText.Lines: marcas, recorte y líneas enteras
    // =========================================================================

    [Fact]
    public void SerialLog_marcas_por_linea_con_varios_trozos()
    {
        var log = new SerialLog(1000);
        // Trozo 1: empieza la línea 0 a 1000 ns
        log.Append(1000, 100, "Hola ");
        // Trozo 2: completa la línea 0 (la marca debe ser 1000 ns, el primer carácter)
        log.Append(5000, 100, "Mundo\n");
        // Trozo 3: empieza la línea 1 a 9000 ns
        log.Append(9000, 100, "Segunda\n");

        var snap = log.Snapshot();
        Assert.Equal([1000UL, 9000UL], snap.LineTimes);
        var lines = snap.Lines(complete: true).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal((0L, 1000UL, "Hola Mundo"), lines[0]);
        Assert.Equal((1L, 9000UL, "Segunda"), lines[1]);
    }

    [Fact]
    public void SerialLog_recorte_por_lineas_enteras_sube_FirstLine()
    {
        // keep = 15; recortará cuando length > 2 * 15 = 30
        var log = new SerialLog(15);
        log.Append(100, 10, "linea 1\n"); // 8 chars
        log.Append(200, 10, "linea 2\n"); // 8 chars
        log.Append(300, 10, "linea 3\n"); // 8 chars
        log.Append(400, 10, "linea 4\n"); // 8 chars -> total 32 > 30

        var snap = log.Snapshot();
        // Debe recortar lineas enteras hasta dejar <= 15 chars
        Assert.True(snap.FirstLine > 0);
        var lines = snap.Lines(complete: true).ToList();
        Assert.All(lines, l => Assert.True(l.Index >= snap.FirstLine));
        Assert.EndsWith("linea 4\n", snap.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void SerialLog_linea_enorme_sin_salto_se_recorta_sin_subir_FirstLine()
    {
        var log = new SerialLog(10);
        string big = new string('x', 25);
        log.Append(500, 10, big); // 25 chars > 20

        var snap = log.Snapshot();
        Assert.Equal(0, snap.FirstLine);
        Assert.Equal(10, snap.Text.Length);
        Assert.Single(snap.LineTimes);
        Assert.Equal(500UL, snap.LineTimes[0]);
    }

    [Fact]
    public void SerialText_Lines_complete_true_vs_false()
    {
        var text = new SerialText("linea 1\nlinea 2 a medias", [100UL, 200UL], FirstLine: 5);

        var completeLines = text.Lines(complete: true).ToList();
        Assert.Single(completeLines);
        Assert.Equal((5L, 100UL, "linea 1"), completeLines[0]);

        var allLines = text.Lines(complete: false).ToList();
        Assert.Equal(2, allLines.Count);
        Assert.Equal((5L, 100UL, "linea 1"), allLines[0]);
        Assert.Equal((6L, 200UL, "linea 2 a medias"), allLines[1]);
    }

    // =========================================================================
    // 6. LspClient, JsonRpcConnection y DiagnosticBaseline
    // =========================================================================

    [Theory]
    [InlineData("file:///d%3A/proyectos/sketch.ino", @"D:\proyectos\sketch.ino")]
    [InlineData("file:///C:/mis%20proyectos/sketch.ino", @"C:\mis proyectos\sketch.ino")]
    [InlineData("file://servidor/carpeta/archivo.txt", @"\\servidor\carpeta\archivo.txt")]
    public void LspClient_FromUri_convierte_correctamente(string uri, string expectedPath)
    {
        string path = LspClient.FromUri(uri);
        Assert.Equal(expectedPath, path, ignoreCase: true);
    }

    [Fact]
    public void LspClient_ToUri_convierte_ruta_a_uri()
    {
        string fullPath = Path.GetFullPath(@"C:\proyecto\sketch.ino");
        string uri = LspClient.ToUri(fullPath);
        Assert.StartsWith("file:///", uri, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(fullPath, LspClient.FromUri(uri), ignoreCase: true);
    }

    [Fact]
    public void LspClient_ParseCompletion_lista_y_CompletionList_con_firma_clangd14()
    {
        // 1. CompletionList con etiqueta y firma en detalle
        using var doc1 = JsonDocument.Parse("""
            {
              "isIncomplete": false,
              "items": [
                {
                  "label": "pinMode",
                  "kind": 3,
                  "detail": "void pinMode(uint8_t pin, uint8_t mode)",
                  "documentation": "Configura el pin"
                }
              ]
            }
            """);

        var items1 = LspClient.ParseCompletion(doc1.RootElement);
        Assert.Single(items1);
        Assert.Equal("pinMode", items1[0].Label);
        Assert.Equal(CompletionKind.Function, items1[0].Kind);
        Assert.Equal("void pinMode(uint8_t pin, uint8_t mode)", items1[0].Detail);
        Assert.Equal("Configura el pin", items1[0].Documentation);

        // 2. Lista con firma de clangd 14 embebida en la etiqueta (" begin(…)" con filterText "begin") y textEdit
        using var doc2 = JsonDocument.Parse("""
            [
              {
                "label": " begin(uint32_t baud)",
                "filterText": "begin",
                "kind": 2,
                "detail": "void",
                "textEdit": {
                  "newText": "begin()",
                  "range": {
                    "start": { "line": 2, "character": 9 },
                    "end": { "line": 2, "character": 14 }
                  }
                }
              }
            ]
            """);

        var items2 = LspClient.ParseCompletion(doc2.RootElement);
        Assert.Single(items2);
        Assert.Equal("begin", items2[0].Label);
        Assert.Equal(CompletionKind.Method, items2[0].Kind);
        Assert.Equal("(uint32_t baud) → void", items2[0].Detail);
        Assert.Equal("begin()", items2[0].InsertText);
        Assert.Equal(9, items2[0].ReplaceStart);
    }

    [Fact]
    public void LspClient_Text_cadena_MarkupContent_y_lista()
    {
        using var strDoc = JsonDocument.Parse("\"cadena llana\"");
        Assert.Equal("cadena llana", LspClient.Text(strDoc.RootElement));

        using var markupDoc = JsonDocument.Parse("{\"kind\": \"markdown\", \"value\": \"# Titulo\"}");
        Assert.Equal("# Titulo", LspClient.Text(markupDoc.RootElement));

        using var listDoc = JsonDocument.Parse("[\"uno\", {\"value\": \"dos\"}]");
        Assert.Equal("uno\n\ndos", LspClient.Text(listDoc.RootElement));

        Assert.Null(LspClient.Text(null));
    }

    [Fact]
    public void LspClient_ParseSignature_por_desplazamiento_y_por_texto()
    {
        // 1. Por desplazamiento [inicio, fin]
        using var docOffsets = JsonDocument.Parse("""
            {
              "signatures": [
                {
                  "label": "void pinMode(uint8_t pin, uint8_t mode)",
                  "parameters": [
                    { "label": [13, 24] },
                    { "label": [26, 38] }
                  ],
                  "activeParameter": 1
                }
              ],
              "activeSignature": 0
            }
            """);
        var help1 = docOffsets.RootElement.Deserialize(LspJsonContext.Default.LspSignatureHelp);
        var sig1 = LspClient.ParseSignature(help1);
        Assert.NotNull(sig1);
        Assert.Equal("void pinMode(uint8_t pin, uint8_t mode)", sig1.Label);
        Assert.Equal(2, sig1.Parameters.Count);
        Assert.Equal((13, 11), sig1.Parameters[0]);
        Assert.Equal((26, 12), sig1.Parameters[1]);
        Assert.Equal(1, sig1.ActiveParameter);

        // 2. Por texto ("pin", "val")
        using var docText = JsonDocument.Parse("""
            {
              "signatures": [
                {
                  "label": "digitalWrite(pin, val)",
                  "parameters": [
                    { "label": "pin" },
                    { "label": "val" }
                  ],
                  "activeParameter": 0
                }
              ]
            }
            """);
        var help2 = docText.RootElement.Deserialize(LspJsonContext.Default.LspSignatureHelp);
        var sig2 = LspClient.ParseSignature(help2);
        Assert.NotNull(sig2);
        Assert.Equal((13, 3), sig2.Parameters[0]);
        Assert.Equal((18, 3), sig2.Parameters[1]);
        Assert.Equal(0, sig2.ActiveParameter);
    }

    [Fact]
    public void LspClient_DecodeTokens_convierte_deltas_relativas()
    {
        var legend = new[] { "type", "function", "variable" };
        // data: [lineDelta, colDelta, length, typeIndex, modifiers]
        // Token 1: linea 0, col 5, len 4, type 0 ("type")
        // Token 2: linea 0+1=1, col 2, len 3, type 1 ("function")
        // Token 3: linea 1+0=1, col 2+6=8, len 4, type 2 ("variable")
        int[] data = [0, 5, 4, 0, 0, 1, 2, 3, 1, 0, 0, 6, 4, 2, 0];

        var tokens = LspClient.DecodeTokens(data, legend);
        Assert.Equal(3, tokens.Count);
        Assert.Equal(new SemanticToken(0, 5, 4, CodeTokenKind.Type), tokens[0]);
        Assert.Equal(new SemanticToken(1, 2, 3, CodeTokenKind.Function), tokens[1]);
        Assert.Equal(new SemanticToken(1, 8, 4, CodeTokenKind.Text), tokens[2]);
    }

    [Fact]
    public void LspClient_ToDiagnostic_gravedades_fix_available_y_notas()
    {
        using var doc = JsonDocument.Parse("""
            {
              "range": {
                "start": { "line": 5, "character": 2 },
                "end": { "line": 5, "character": 8 }
              },
              "severity": 1,
              "message": "variable no declarada (fix available)\nnote: quiza quiso decir 'led'",
              "source": "clangd"
            }
            """);
        var lspDiag = doc.RootElement.Deserialize(LspJsonContext.Default.LspDiagnostic)!;
        var diag = LspClient.ToDiagnostic(@"C:\sketch.ino", lspDiag);

        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Equal("variable no declarada", diag.Message);
        Assert.Equal("note: quiza quiso decir 'led'", diag.Context);
        Assert.Equal(new TextPosition(5, 2), diag.Start);
        Assert.Equal(new TextPosition(5, 8), diag.End);
    }

    [Fact]
    public void LspClient_Edits_extrae_changes_y_documentChanges()
    {
        using var doc = JsonDocument.Parse("""
            {
              "changes": {
                "file:///C:/test.ino": [
                  {
                    "range": {
                      "start": { "line": 0, "character": 0 },
                      "end": { "line": 0, "character": 3 }
                    },
                    "newText": "int"
                  }
                ]
              }
            }
            """);
        var wsEdit = doc.RootElement.Deserialize(LspJsonContext.Default.LspWorkspaceEdit);
        var edits = LspClient.Edits(wsEdit);
        Assert.Single(edits);
        Assert.Equal(@"C:\test.ino", edits[0].File, ignoreCase: true);
        Assert.Equal("int", edits[0].NewText);
        Assert.Equal(new TextPosition(0, 0), edits[0].Start);
        Assert.Equal(new TextPosition(0, 3), edits[0].End);
    }

    [Fact]
    public async Task JsonRpcConnection_ReadMessageAsync_dos_mensajes_minusculas_headers_extra_y_errores()
    {
        // 1. Dos mensajes seguidos, uno con cabecera en minúsculas y otro con Content-Type extra
        string payload = "content-length: 5\r\n\r\nmsg 1"
                       + "Content-Type: application/vscode-jsonrpc; charset=utf-8\r\nContent-Length: 5\r\n\r\nmsg 2";
        using var stream = new MemoryStream(Encoding.ASCII.GetBytes(payload));

        var msg1 = await JsonRpcConnection.ReadMessageAsync(stream, CancellationToken.None);
        Assert.NotNull(msg1);
        Assert.Equal("msg 1", Encoding.ASCII.GetString(msg1));

        var msg2 = await JsonRpcConnection.ReadMessageAsync(stream, CancellationToken.None);
        Assert.NotNull(msg2);
        Assert.Equal("msg 2", Encoding.ASCII.GetString(msg2));

        // Fin de flujo
        var eof = await JsonRpcConnection.ReadMessageAsync(stream, CancellationToken.None);
        Assert.Null(eof);

        // 2. Content-Length que excede el límite máximo (64 MB)
        using var badStreamMax = new MemoryStream(Encoding.ASCII.GetBytes("Content-Length: 70000000\r\n\r\n"));
        await Assert.ThrowsAsync<InvalidDataException>(() => JsonRpcConnection.ReadMessageAsync(badStreamMax, CancellationToken.None));

        // 3. Cabecera demasiado larga (> 1024 bytes)
        string longHeader = "X-Long: " + new string('a', 1030) + "\r\nContent-Length: 0\r\n\r\n";
        using var badStreamHeader = new MemoryStream(Encoding.ASCII.GetBytes(longHeader));
        await Assert.ThrowsAsync<InvalidDataException>(() => JsonRpcConnection.ReadMessageAsync(badStreamHeader, CancellationToken.None));
    }

    [Fact]
    public async Task JsonRpcConnection_ReadMessageAsync_content_length_negativo_debe_lanzar_InvalidDataException()
    {
        using var badStream = new MemoryStream(Encoding.ASCII.GetBytes("Content-Length: -10\r\n\r\n"));
        await Assert.ThrowsAsync<InvalidDataException>(() => JsonRpcConnection.ReadMessageAsync(badStream, CancellationToken.None));
        // Lo que no es un número (o no cabe en un int) también cierra la conexión, en vez de dejar el lector muerto con las peticiones colgadas.
        using var notNumber = new MemoryStream(Encoding.ASCII.GetBytes("Content-Length: abc\r\n\r\n"));
        await Assert.ThrowsAsync<InvalidDataException>(() => JsonRpcConnection.ReadMessageAsync(notNumber, CancellationToken.None));
        using var huge = new MemoryStream(Encoding.ASCII.GetBytes("Content-Length: 99999999999\r\n\r\n"));
        await Assert.ThrowsAsync<InvalidDataException>(() => JsonRpcConnection.ReadMessageAsync(huge, CancellationToken.None));
    }

    [Fact]
    public void DiagnosticBaseline_lo_aceptado_no_sale_lo_nuevo_si_aunque_se_mueva_de_linea()
    {
        var baseline = new DiagnosticBaseline();
        var doc1 = new CodeDocument("void setup() {\n  errorClangd();\n}\n");
        var d1 = new CodeDiagnostic("sketch.ino", new TextPosition(1, 2), new TextPosition(1, 13), DiagnosticSeverity.Error, "errorClangd", "clangd");

        Assert.False(baseline.Has("sketch.ino"));
        baseline.Accept("sketch.ino", [d1], doc1);
        Assert.True(baseline.Has("sketch.ino"));

        // Lo aceptado no sale
        var f1 = baseline.Filter("sketch.ino", [d1], doc1);
        Assert.Empty(f1);

        // Si se inserta una línea arriba, se mueve de la línea 1 a la 2 pero conserva el texto
        var doc2 = new CodeDocument("// comentario arriba\nvoid setup() {\n  errorClangd();\n}\n");
        var d1Moved = new CodeDiagnostic("sketch.ino", new TextPosition(2, 2), new TextPosition(2, 13), DiagnosticSeverity.Error, "errorClangd", "clangd");
        var f2 = baseline.Filter("sketch.ino", [d1Moved], doc2);
        Assert.Empty(f2);

        // Un error nuevo sí sale
        var dNew = new CodeDiagnostic("sketch.ino", new TextPosition(0, 0), null, DiagnosticSeverity.Error, "error nuevo", "clangd");
        var f3 = baseline.Filter("sketch.ino", [d1Moved, dNew], doc2);
        Assert.Single(f3);
        Assert.Equal("error nuevo", f3[0].Message);

        // Olvidar archivo
        baseline.Forget("sketch.ino");
        Assert.False(baseline.Has("sketch.ino"));
        var f4 = baseline.Filter("sketch.ino", [d1], doc1);
        Assert.Single(f4);
    }
}
