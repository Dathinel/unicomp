using System.Text.Json;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Serialization;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

public class StudentGuideTests
{
    [Theory]
    [InlineData("led-basico.json")]
    [InlineData("led-con-pulsador.json")]
    [InlineData("divisor-con-potenciometro.json")]
    [InlineData("esp32-fc51.json")]
    public void Shipped_guide_validates_and_completes_every_step_with_the_same_session(string file)
    {
        string path = Path.Combine(StudentTestSupport.Root, "guias", file);
        var catalog = StudentTestSupport.ExportedCatalog();
        Assert.Empty(GuideValidator.Validate(File.ReadAllText(path), catalog));
        var guide = GuideJson.ReadFile(path);
        var session = new EditorSession(catalog);
        using var live = session.Live;
        session.OpenGuide(guide, path);
        session.Settle();
        Assert.Equal(0, session.GuideProgress!.FirstPending);
        Assert.False(session.GuideProgress.Complete);
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            Assert.Equal(i, session.GuideStep);
            StudentTestSupport.ApplyStep(session, guide.Steps[i], mapping);
            Assert.True(session.GuideProgress!.Done[i], $"{file}, paso {i + 1}: {string.Join("; ", session.GuideProgress.Missing.Concat(session.GuideProgress.Extra))}");
            Assert.Equal(i < guide.Steps.Count - 1, session.GuideNext());
        }
        Assert.True(session.GuideProgress!.Complete);
        Assert.Empty(session.GuideProgress.Missing);
        Assert.Empty(session.GuideProgress.Extra);
        Assert.DoesNotContain(session.Warnings, w => w.Severity == Severity.Error);
        using var archive = new MemoryStream();
        session.Save(archive, null);
        archive.Position = 0;
        var reloaded = new EditorSession(catalog);
        using var reloadedLive = reloaded.Live;
        reloaded.Load(archive);
        reloaded.Settle();
        Assert.Equal(guide.Steps.Count - 1, reloaded.GuideStep);
        Assert.True(reloaded.GuideProgress!.Complete);
        Assert.Equal(AssemblyJson.Write(session.Views.Assembly), AssemblyJson.Write(reloaded.Views.Assembly));
    }

    [Theory]
    [InlineData("{\"title\":\"x\",\"steps\":null}")]
    [InlineData("{\"title\":\"x\",\"steps\":[null]}")]
    public void Guide_reader_rejects_null_steps_with_a_clear_JSON_error(string json)
    {
        // FALLO REAL: GuideJson.Read desreferencia Steps o el paso null; el validador sí los diagnostica.
        var error = Assert.Throws<JsonException>(() => GuideJson.Read(json));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("ANODO")]
    [InlineData("3")]
    public void Validator_identifies_the_exact_unknown_pin_before_runner_use(string pin)
    {
        var guide = new Guide
        {
            Title = "Pin hostil",
            Steps = [new(GuideStepKind.Place, "LED", "D1", "led_5mm_rojo"), new(GuideStepKind.Place, "Fuente", "V1", "fuente_dc"), new(GuideStepKind.Connect, "Cable", From: "D1." + pin, To: "V1.+"), new(GuideStepKind.Check, "Fin")],
        };
        var error = Assert.Single(GuideValidator.Validate(GuideJson.Write(guide), TestCatalog.Create()));
        Assert.Equal($"paso 3: led_5mm_rojo no tiene el pin {pin}.", error.Message);
        Assert.True(error.Line > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repeated_connection_steps_are_diagnosed_even_when_reversed(bool reverse)
    {
        var guide = new Guide
        {
            Title = "Conexión repetida",
            Steps = [new(GuideStepKind.Place, "R", "R1", "resistencia_330"), new(GuideStepKind.Place, "LED", "D1", "led_5mm_rojo"), new(GuideStepKind.Connect, "Primero", From: "R1.2", To: "D1.A"), new(GuideStepKind.Connect, "Otra vez", From: reverse ? "D1.A" : "R1.2", To: reverse ? "R1.2" : "D1.A"), new(GuideStepKind.Check, "Fin")],
        };
        // FALLO REAL: Validate acepta el mismo paso de conexión dos veces; un cable cumple ambos pasos.
        var error = Assert.Single(GuideValidator.Validate(GuideJson.Write(guide), TestCatalog.Create()));
        Assert.Contains("paso 4", error.Message, StringComparison.Ordinal);
        Assert.True(error.Line > 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Unsupported_guide_version_has_a_version_diagnostic(int version)
    {
        var guide = new Guide { Version = version, Title = "Versión hostil", Steps = [new(GuideStepKind.Check, "Fin")] };
        // FALLO REAL: GuideValidator ignora Version y acepta versiones que la app no declara compatibles.
        var error = Assert.Single(GuideValidator.Validate(GuideJson.Write(guide), TestCatalog.Create()));
        Assert.Contains("versión", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Cyclic_forward_dependencies_are_reported_at_each_unplaced_reference()
    {
        const string json = """
            {
              "title": "Ciclo de dependencias",
              "steps": [
                {"kind":"Connect","text":"A necesita B","from":"R1.1","to":"R2.1"},
                {"kind":"Connect","text":"B necesita A","from":"R2.2","to":"R1.2"},
                {"kind":"Place","text":"A","reference":"R1","definitionId":"resistencia_330"},
                {"kind":"Place","text":"B","reference":"R2","definitionId":"resistencia_330"},
                {"kind":"Check","text":"Fin"}
              ]
            }
            """;
        var errors = GuideValidator.Validate(json, TestCatalog.Create());
        Assert.Equal(new[] { 4, 4, 5, 5 }, errors.Select(error => error.Line));
        Assert.Equal(new[] { "paso 1: R1 no se ha colocado en un paso anterior.", "paso 1: R2 no se ha colocado en un paso anterior.", "paso 2: R2 no se ha colocado en un paso anterior.", "paso 2: R1 no se ha colocado en un paso anterior." }, errors.Select(error => error.Message));
    }
}
