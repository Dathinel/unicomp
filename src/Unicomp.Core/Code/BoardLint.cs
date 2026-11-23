using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Code;

/// <summary>
/// Los avisos del código contra la tarjeta de la placa (diseno-micros-fisica.md §2.7, ronda F2.9), sin compilar: lee las llamadas
/// de Arduino con un pin que se sabe (un número, un <c>#define</c>, una constante o un nombre de la variante como <c>A6</c>) y
/// avisa de lo que la placa real no hace: salida en un pin de solo entrada, <c>analogRead</c> de ADC2 con Wi-Fi, pines de la flash,
/// de arranque o del puente USB, LEDC imposible y lo que el micro emulado no emula. Fuente <see cref="Source"/>.
/// </summary>
public static partial class BoardLint
{
    public const string Source = "placa";

    private sealed record Call(string File, int Offset, string Name, IReadOnlyList<string> Args);

    /// <summary>Los avisos de los archivos del sketch (ruta → texto) para esa tarjeta.</summary>
    public static IReadOnlyList<CodeDiagnostic> Check(IReadOnlyDictionary<string, string> files, McuCard card)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(card);
        var clean = files.ToDictionary(f => f.Key, f => Blank(f.Value));
        var constants = Constants(clean.Values, card);
        string all = string.Join('\n', clean.Values);
        bool wifi = WifiUse().IsMatch(all);
        bool serial0 = Serial0().IsMatch(all);
        var list = new List<CodeDiagnostic>();
        foreach (var (file, text) in clean)
        {
            var lines = new LineIndex(text);
            foreach (var call in Calls(file, text))
            {
                CodeDiagnostic Diag(DiagnosticSeverity s, string message) => new(file, lines.Position(call.Offset), lines.Position(call.Offset + call.Name.Length), s, message, Source);
                int? pin = call.Args.Count > 0 ? Resolve(call.Args[0], constants) : null;
                switch (call.Name)
                {
                    case "pinMode" when pin is { } g && call.Args.Count > 1:
                        string mode = call.Args[1].Trim();
                        if (Info(card, g, list, Diag) is not { } info) break;
                        if (info.InputOnly && mode.StartsWith("OUTPUT", StringComparison.Ordinal))
                            list.Add(Diag(DiagnosticSeverity.Error, $"{card.Label(g)} es solo de entrada (G34–G39 no tienen salida): pinMode({call.Args[0].Trim()}, {mode}) no saca nada en la placa"));
                        else if (info.InputOnly && mode is "INPUT_PULLUP" or "INPUT_PULLDOWN")
                            list.Add(Diag(DiagnosticSeverity.Warning, $"{card.Label(g)} no tiene pull-up ni pull-down internos (G34–G39): {mode} no hace nada; ponga una resistencia externa"));
                        Strap(g, info, mode, list, Diag);
                        Uart0(g, info, serial0, list, Diag);
                        break;
                    case "digitalWrite" or "analogWrite" or "ledcAttach" or "ledcAttachPin" or "ledcAttachChannel" or "dacWrite" or "tone" when pin is { } g:
                        if (Info(card, g, list, Diag) is not { } w) break;
                        if (w.InputOnly) list.Add(Diag(DiagnosticSeverity.Error, $"{card.Label(g)} es solo de entrada (G34–G39 no tienen salida): {call.Name} no hace nada en la placa"));
                        Uart0(g, w, serial0, list, Diag);
                        if (call.Name == "dacWrite" && w.Dac is null) list.Add(Diag(DiagnosticSeverity.Error, $"{card.Label(g)} no tiene DAC: dacWrite solo vale en G25 y G26"));
                        if (call.Name is "ledcAttach" && call.Args.Count >= 3) Ledc(card, call.Args[1], call.Args[2], constants, list, Diag);
                        break;
                    case "analogRead" or "analogReadMilliVolts" or "adcAttachPin" when pin is { } g0:
                        // En el AVR analogRead(0) es el canal 0, es decir A0 (14 en el 328P, 54 en la Mega).
                        bool mega = card.Engine?.Machine == "atmega2560";
                        int ch = card.IsAvr && g0 < (mega ? 16 : 8) ? g0 + (mega ? 54 : 14) : g0;
                        if (Info(card, ch, list, Diag) is null) break;
                        var unit = card.AdcUnit(ch);
                        if (unit is null) list.Add(Diag(DiagnosticSeverity.Error, card.IsAvr
                            ? $"{card.PinOf(ch)} no tiene ADC: {call.Name} solo lee A0–A{card.Adc?.Units.Sum(u => u.Pins.Count) - 1}"
                            : card.IsRp2040 ? $"{card.Label(ch)} no tiene ADC: {call.Name} solo lee GP26–GP28 (A0–A2)"
                            : card.IsStm32 ? $"{card.Label(ch)} no tiene ADC: {call.Name} solo lee {string.Join(", ", card.Adc?.Units.SelectMany(u => u.Pins) ?? [])}"
                            : $"{card.Label(ch)} no tiene ADC: {call.Name} siempre da 0 (con ADC: {card.FreeAdcPins()} y los de ADC2)"));
                        else if (unit.Conflict == "wifi" && wifi)
                            list.Add(Diag(DiagnosticSeverity.Warning, $"{unit.Id} no lee con Wi-Fi encendido: {call.Name}(G{ch}) falla mientras la radio está activa; use {card.FreeAdcPins()}"));
                        break;
                    case "touchRead" when pin is { } g:
                        if (Info(card, g, list, Diag) is { Touch: null }) list.Add(Diag(DiagnosticSeverity.Error, $"{card.Label(g)} no es táctil: touchRead no lee nada ahí"));
                        break;
                    case "ledcSetup" when call.Args.Count >= 3:
                        Ledc(card, call.Args[1], call.Args[2], constants, list, Diag);
                        break;
                }

                if (NotEmulated(call.Name, card) is { } feature)
                    list.Add(Diag(DiagnosticSeverity.Information, $"{call.Name}: el micro emulado no emula {feature} (en la simulación no hace nada o da 0); en la placa real sí"));
            }

            if (card.NotEmulated.Contains("ble") && Ble().Match(text) is { Success: true } ble)
                list.Add(new CodeDiagnostic(file, lines.Position(ble.Index), null, DiagnosticSeverity.Information,
                    "El micro emulado no emula Bluetooth (BLE): el sketch compila pero en la simulación no anuncia ni conecta", Source));

            // La Pico W: el Wi-Fi y el LED de la placa van por el CYW43439, que no se emula.
            if (card.NotEmulated.Contains("wifi") && WifiUse().Match(text) is { Success: true } w43)
                list.Add(new CodeDiagnostic(file, lines.Position(w43.Index), null, DiagnosticSeverity.Warning, NoRadio, Source));
            if (card.NotEmulated.Contains("led-cyw43") && LedBuiltin().Match(text) is { Success: true } led43)
                list.Add(new CodeDiagnostic(file, lines.Position(led43.Index), null, DiagnosticSeverity.Warning, NoCywLed("LED_BUILTIN"), Source));
        }

        return [.. list.Distinct()];
    }

    private const string NoRadio = "La Pico W emulada no tiene el chip de radio CYW43439: el Wi-Fi no conecta en la simulación (no encuentra redes ni da IP); en la placa real sí";

    private static string NoCywLed(string what) =>
        $"El LED de la Pico W va por el chip de radio CYW43439, que no se emula: {what} no lo enciende en la simulación (en la placa real sí). Para verlo, ponga un LED con su resistencia en un GP";

    /// <summary>
    /// Los avisos de la placa en un programa de MicroPython: en la Pico W, el Wi-Fi (<c>network.WLAN</c>) y el LED de la placa
    /// (<c>Pin("LED")</c>), que van por el CYW43439 y no se emulan.
    /// </summary>
    public static IReadOnlyList<CodeDiagnostic> CheckPython(IReadOnlyDictionary<string, string> files, McuCard card)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(card);
        var list = new List<CodeDiagnostic>();
        foreach (var (file, raw) in files)
        {
            // Los comentarios de Python fuera: de # al final de la línea (sin mirar si va dentro de una cadena).
            string text = PythonComment().Replace(raw, m => new string(' ', m.Length));
            var lines = new LineIndex(text);
            if (card.NotEmulated.Contains("wifi") && PythonWlan().Match(text) is { Success: true } w)
                list.Add(new CodeDiagnostic(file, lines.Position(w.Index), lines.Position(w.Index + w.Length), DiagnosticSeverity.Warning, NoRadio, Source));
            if (card.NotEmulated.Contains("led-cyw43") && PythonLed().Match(text) is { Success: true } l)
                list.Add(new CodeDiagnostic(file, lines.Position(l.Index), lines.Position(l.Index + l.Length), DiagnosticSeverity.Warning, NoCywLed("Pin(\"LED\")"), Source));
        }

        return list;
    }

    private static McuPin? Info(McuCard card, int gpio, List<CodeDiagnostic> list, Func<DiagnosticSeverity, string, CodeDiagnostic> diag)
    {
        if (card.PinOf(gpio) is not { } name)
        {
            list.Add(diag(DiagnosticSeverity.Error, gpio is >= 6 and <= 11
                ? $"G{gpio} es de la flash del módulo (G6–G11): usarlo cuelga el ESP32"
                : $"La placa {card.Board} no saca el GPIO {gpio}"));
            return null;
        }

        var info = card.Pins[name];
        if (info.Flash) list.Add(diag(DiagnosticSeverity.Error, $"{name} (G{gpio}) es de la flash del módulo (G6–G11): usarlo cuelga el ESP32"));
        return info.Flash ? null : info;
    }

    private static void Strap(int gpio, McuPin info, string mode, List<CodeDiagnostic> list, Func<DiagnosticSeverity, string, CodeDiagnostic> diag)
    {
        if (info.Strap == "flash-voltage" && mode is "INPUT_PULLUP" or "OUTPUT")
            list.Add(diag(DiagnosticSeverity.Warning, $"G{gpio} es pin de arranque: si está en alto al encender, la flash arranca a 1,8 V y el ESP32 no arranca; que nada lo suba al reiniciar"));
        else if (info.Strap == "boot-mode" && gpio == 0 && mode.StartsWith("OUTPUT", StringComparison.Ordinal))
            list.Add(diag(DiagnosticSeverity.Information, "G0 es el botón BOOT: en bajo al reiniciar entra en modo de carga; como salida, que no tire a GND al arrancar"));
    }

    private static void Uart0(int gpio, McuPin info, bool serial, List<CodeDiagnostic> list, Func<DiagnosticSeverity, string, CodeDiagnostic> diag)
    {
        if (info.Uart is { } u && serial)
            list.Add(diag(DiagnosticSeverity.Warning, $"{Label(gpio, info)} es {u}, la UART0 del puente USB: el sketch usa Serial, así que usar {Label(gpio, info)} choca con el monitor serie"));
    }

    /// <summary>«G1» en el ESP32; en el AVR, el pin de la placa («D1»), que es lo que lleva la tarjeta de UART.</summary>
    private static string Label(int gpio, McuPin info) => info.Uart is "TXD" or "RXD" ? $"D{gpio}" : $"G{gpio}";

    private static void Ledc(McuCard card, string freqText, string bitsText, IReadOnlyDictionary<string, int> constants, List<CodeDiagnostic> list,
        Func<DiagnosticSeverity, string, CodeDiagnostic> diag)
    {
        if (card.Pwm is not { } pwm || Resolve(freqText, constants) is not { } freq || Resolve(bitsText, constants) is not { } bits) return;
        if (bits < 1 || bits > pwm.MaxBits)
        {
            list.Add(diag(DiagnosticSeverity.Error, $"LEDC admite de 1 a {pwm.MaxBits} bits, no {bits}"));
            return;
        }

        double need = freq * Math.Pow(2, bits);
        if (pwm.ClockHz > 0 && need > pwm.ClockHz)
        {
            int maxBits = (int)Math.Floor(Math.Log2(pwm.ClockHz / Math.Max(1, freq)));
            list.Add(diag(DiagnosticSeverity.Error, string.Create(Unicomp.Core.Mechanics.SpanishNumbers.Culture,
                $"LEDC: {freq:N0} Hz con {bits} bits pide {need / 1e6:N1} MHz y el reloj es de {pwm.ClockHz / 1e6:N0} MHz; a esa frecuencia, {maxBits} bits como mucho")));
        }
    }

    private static string? NotEmulated(string call, McuCard card)
    {
        string? feature = call switch
        {
            "dacWrite" or "dacDisable" => "dac",
            "touchRead" or "touchAttachInterrupt" => "touch",
            "hallRead" => "hall-interno",
            _ => null,
        };
        if (feature is null || !card.NotEmulated.Contains(feature)) return null;
        return feature switch { "dac" => "el DAC", "touch" => "los pines táctiles", _ => "el sensor Hall interno" };
    }

    /// <summary>El número de un argumento: un entero (decimal o 0x), una constante del sketch o un nombre de la variante.</summary>
    private static int? Resolve(string argument, IReadOnlyDictionary<string, int> constants)
    {
        string a = argument.Trim();
        while (a.StartsWith('(') && a.EndsWith(')')) a = a[1..^1].Trim();
        if (Cast().Match(a) is { Success: true } cast) a = cast.Groups[1].Value.Trim();
        // Los sufijos u/l solo en literales: «LED_AZUL» es un nombre y no pierde su «L».
        string num = a.Length > 0 && char.IsAsciiDigit(a[0]) ? a.TrimEnd('u', 'U', 'l', 'L') : a;
        if (num.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && int.TryParse(num[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hex)) return hex;
        if (int.TryParse(num.Replace("'", "", StringComparison.Ordinal), NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return n;
        if (num.EndsWith("e3", StringComparison.Ordinal) && double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double k)) return (int)k;
        return constants.TryGetValue(a, out int c) ? c : null;
    }

    /// <summary>Los <c>#define NOMBRE n</c> y <c>const … NOMBRE = n;</c> del sketch, más los nombres de la variante de la placa.</summary>
    private static Dictionary<string, int> Constants(IEnumerable<string> texts, McuCard card)
    {
        var map = new Dictionary<string, int>(card.ArduinoNames(), StringComparer.Ordinal);
        var pending = new List<(string Name, string Value)>();
        foreach (string text in texts)
        {
            foreach (Match m in Define().Matches(text)) pending.Add((m.Groups[1].Value, m.Groups[2].Value));
            foreach (Match m in ConstDecl().Matches(text)) pending.Add((m.Groups[1].Value, m.Groups[2].Value));
        }

        // Dos pasadas: una constante puede valer otra («#define LED PIN_LED»).
        for (int pass = 0; pass < 2; pass++)
            foreach (var (name, value) in pending)
                if (Resolve(value, map) is { } v) map[name] = v;
        return map;
    }

    private static IEnumerable<Call> Calls(string file, string text)
    {
        foreach (Match m in CallStart().Matches(text))
        {
            int open = m.Index + m.Length - 1, depth = 0, start = open + 1;
            var args = new List<string>();
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (c is '(' or '[' or '{') depth++;
                else if (c is ')' or ']' or '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        args.Add(text[start..i]);
                        break;
                    }
                }
                else if (c == ',' && depth == 1)
                {
                    args.Add(text[start..i]);
                    start = i + 1;
                }
                else if (c == ';' && depth > 0) break;
            }

            if (args.Count == 1 && args[0].Trim().Length == 0) args.Clear();
            yield return new Call(file, m.Groups[1].Index, m.Groups[1].Value, args);
        }
    }

    /// <summary>El texto con comentarios y literales de cadena o carácter en blanco (mismas posiciones y saltos de línea).</summary>
    public static string Blank(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var b = new StringBuilder(text);
        int i = 0;
        while (i < b.Length)
        {
            char c = b[i];
            if (c == '/' && i + 1 < b.Length && b[i + 1] == '/')
            {
                while (i < b.Length && b[i] != '\n') b[i++] = ' ';
            }
            else if (c == '/' && i + 1 < b.Length && b[i + 1] == '*')
            {
                b[i++] = ' ';
                b[i++] = ' ';
                while (i < b.Length && !(b[i] == '*' && i + 1 < b.Length && b[i + 1] == '/'))
                {
                    if (b[i] != '\n') b[i] = ' ';
                    i++;
                }

                for (int k = 0; k < 2 && i < b.Length; k++) b[i++] = ' ';
            }
            else if (c is '"' or '\'')
            {
                // El literal queda con sus comillas y blanco por dentro (para que «'"'» no abra una cadena).
                i++;
                while (i < b.Length && b[i] != c && b[i] != '\n')
                {
                    if (b[i] == '\\' && i + 1 < b.Length) b[i++] = ' ';
                    b[i++] = ' ';
                }

                i++;
            }
            else i++;
        }

        return b.ToString();
    }

    private sealed class LineIndex
    {
        private readonly List<int> _starts = [0];

        public LineIndex(string text)
        {
            for (int i = 0; i < text.Length; i++) if (text[i] == '\n') _starts.Add(i + 1);
        }

        public TextPosition Position(int offset)
        {
            int line = _starts.BinarySearch(offset);
            if (line < 0) line = ~line - 1;
            return new TextPosition(line, offset - _starts[line]);
        }
    }

    [GeneratedRegex(@"\b(pinMode|digitalWrite|analogWrite|analogRead|analogReadMilliVolts|adcAttachPin|ledcAttach|ledcAttachPin|ledcAttachChannel|ledcSetup|dacWrite|dacDisable|touchRead|touchAttachInterrupt|hallRead|tone)\s*\(")]
    private static partial Regex CallStart();

    [GeneratedRegex(@"^[ \t]*#[ \t]*define[ \t]+([A-Za-z_]\w*)[ \t]+([^\n]+?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex Define();

    [GeneratedRegex(@"\b(?:static\s+)?(?:const|constexpr)\s+(?:unsigned\s+)?(?:int|uint8_t|int8_t|uint16_t|int16_t|uint32_t|int32_t|long|byte|gpio_num_t|short)\s+([A-Za-z_]\w*)\s*=\s*([^;,]+)[;,]")]
    private static partial Regex ConstDecl();

    [GeneratedRegex(@"^\(\s*(?:u?int\d+_t|int|byte|gpio_num_t)\s*\)\s*(.+)$")]
    private static partial Regex Cast();

    [GeneratedRegex(@"\bWiFi\s*\.\s*(?:begin|softAP|mode)\s*\(|\besp_now_init\s*\(|\besp_wifi_start\s*\(")]
    private static partial Regex WifiUse();

    [GeneratedRegex(@"\bSerial\s*\.\s*begin\s*\(")]
    private static partial Regex Serial0();

    [GeneratedRegex(@"#\s*include\s*<(?:BLEDevice|NimBLEDevice|BluetoothSerial)\.h>|\bBLEDevice\s*::\s*init\s*\(")]
    private static partial Regex Ble();

    [GeneratedRegex(@"\bLED_BUILTIN\b")]
    private static partial Regex LedBuiltin();

    [GeneratedRegex(@"#[^\n]*")]
    private static partial Regex PythonComment();

    [GeneratedRegex(@"\bnetwork\s*\.\s*WLAN\s*\(|\bimport\s+network\b")]
    private static partial Regex PythonWlan();

    [GeneratedRegex(@"\bPin\s*\(\s*[""']LED[""']")]
    private static partial Regex PythonLed();
}
