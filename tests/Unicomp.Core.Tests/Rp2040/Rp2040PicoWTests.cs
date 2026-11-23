using Unicomp.Core.Code;

namespace Unicomp.Core.Tests.Rp2040;

/// <summary>La Pico W sin su CYW43439: el Wi-Fi y el LED de la placa avisan en español, en Arduino y en MicroPython; la Pico no.</summary>
public sealed class Rp2040PicoWTests
{
    private static Catalog.McuCard Card(string id) => Rp2040CosimTests.Catalog.Value.Get(id).Electrical.Mcu!;

    [Fact]
    public void El_WiFi_y_el_LED_de_la_Pico_W_avisan_en_Arduino()
    {
        var files = new Dictionary<string, string>
        {
            ["sketch.ino"] = "#include <WiFi.h>\nvoid setup() { pinMode(LED_BUILTIN, OUTPUT); WiFi.begin(\"red\", \"clave\"); }\nvoid loop() { digitalWrite(LED_BUILTIN, HIGH); }\n",
        };
        var found = BoardLint.Check(files, Card("Placa_Pico_W"));
        Assert.Contains(found, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("CYW43439", StringComparison.Ordinal) && d.Message.Contains("Wi-Fi", StringComparison.Ordinal) && d.Start.Line == 1);
        Assert.Contains(found, d => d.Message.Contains("LED de la Pico W", StringComparison.Ordinal) && d.Message.Contains("LED_BUILTIN", StringComparison.Ordinal));
        Assert.DoesNotContain(BoardLint.Check(files, Card("Placa_Pico")), d => d.Message.Contains("CYW43439", StringComparison.Ordinal));
    }

    [Fact]
    public void El_WiFi_y_el_LED_de_la_Pico_W_avisan_en_MicroPython()
    {
        var files = new Dictionary<string, string>
        {
            ["main.py"] = "# network.WLAN en un comentario no cuenta\nimport network\nfrom machine import Pin\nled = Pin(\"LED\", Pin.OUT)\nwlan = network.WLAN(network.STA_IF)\n",
        };
        var found = BoardLint.CheckPython(files, Card("Placa_Pico_W"));
        Assert.Equal(2, found.Count);
        Assert.Contains(found, d => d.Message.Contains("Wi-Fi no conecta", StringComparison.Ordinal) && d.Start.Line == 1);
        Assert.Contains(found, d => d.Message.Contains("Pin(\"LED\")", StringComparison.Ordinal) && d.Start.Line == 3);
        Assert.Empty(BoardLint.CheckPython(files, Card("Placa_Pico")));
        Assert.Empty(BoardLint.CheckPython(new Dictionary<string, string> { ["main.py"] = "from machine import Pin\nPin(25, Pin.OUT).on()\n" }, Card("Placa_Pico_W")));
    }
}
