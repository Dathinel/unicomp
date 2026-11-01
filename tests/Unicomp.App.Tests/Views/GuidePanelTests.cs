using Unicomp.App.Views.Guide.Logic;
using Unicomp.Core.Guides;

namespace Unicomp.App.Tests.Views;

/// <summary>Panel Guía (diseno.md §3.5): contador, barra, pines con la referencia del alumno, color y avisos del paso «comprobar».</summary>
public sealed class GuidePanelTests
{
    private static readonly GuideProgress Progress = new([true, true, false, false], new Dictionary<string, string> { ["R1"] = "R3", ["V1"] = "V1" }, ["c"], []);

    [Fact]
    public void Counter_and_fraction()
    {
        Assert.Equal("Paso 3 de 9", GuidePanel.Counter(2, 9));
        Assert.Equal(0.5, GuidePanel.Fraction(Progress));
        Assert.Equal(0, GuidePanel.Fraction(new GuideProgress([], new Dictionary<string, string>(), [], [])));
    }

    [Fact]
    public void Connect_text_uses_the_student_reference_and_names_the_color()
    {
        var step = new GuideStep(GuideStepKind.Connect, "cable", From: "V1.+V1", To: "R1.2", Color: "rojo");
        Assert.Equal("Une V1.+V1 con R3.2 (R1).", GuidePanel.ConnectText(step, Progress));
        Assert.Equal("Une D1.K con V1.-V1.", GuidePanel.ConnectText(step with { From = "D1.K", To = "V1.-V1" }, Progress));
        Assert.Equal("Cable rojo: la guía lo exige.", GuidePanel.ColorText(step));
        Assert.Equal("Cualquier color.", GuidePanel.ColorText(step with { Color = null }));
    }

    [Fact]
    public void Check_and_status_texts()
    {
        Assert.Equal("Sin avisos: el montaje está bien.", GuidePanel.CheckText(0, 0));
        Assert.Equal("1 error por arreglar: con errores no se puede terminar.", GuidePanel.CheckText(3, 1));
        Assert.Equal("2 avisos sin errores: se puede terminar.", GuidePanel.CheckText(2, 0));
        Assert.Equal("Paso cumplido: pulsa Siguiente (Ctrl+→).", GuidePanel.StatusText(Progress, 1));
        Assert.StartsWith("Pendiente", GuidePanel.StatusText(Progress, 2), StringComparison.Ordinal);
        Assert.Equal("Sobra R9.", GuidePanel.StatusText(Progress with { Extra = ["Sobra R9."] }, 2));
    }
}
