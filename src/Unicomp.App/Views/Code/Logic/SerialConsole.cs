// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Cosim;

namespace Unicomp.App.Views.Code.Logic;

/// <summary>El fin de línea que añade el monitor al enviar, como en el Arduino IDE.</summary>
public enum LineEnding
{
    None,
    NewLine,
    CarriageReturn,
    Both,
}

/// <summary>
/// Las cuentas del monitor serie de la pestaña Código (diseno-micros-fisica.md §3.5, ronda F2.7), sin WinUI: velocidades, fin de
/// línea, marcas de tiempo virtuales, filtro, envío en texto o en hexadecimal y el aviso de velocidad distinta de la del micro.
/// </summary>
public static class SerialConsole
{
    /// <summary>Las velocidades del monitor del Arduino IDE 2.</summary>
    public static readonly IReadOnlyList<int> Bauds = [300, 600, 750, 1200, 2400, 4800, 9600, 19200, 31250, 38400, 57600, 74880, 115200, 230400, 250000, 460800, 500000, 921600, 1000000, 2000000];

    public static readonly IReadOnlyList<(LineEnding Ending, string Label)> Endings =
        [(LineEnding.None, "Sin fin de línea"), (LineEnding.NewLine, "Nueva línea (LF)"), (LineEnding.CarriageReturn, "Retorno de carro (CR)"), (LineEnding.Both, "LF y CR (CRLF)")];

    /// <summary>Lo más que enseña el monitor (lo demás sigue en la simulación y en «Guardar»).</summary>
    public const int ShownChars = 64 * 1024;

    /// <summary>«00:01:23.456» del tiempo simulado (ns del mundo).</summary>
    public static string Stamp(ulong ns)
    {
        var t = TimeSpan.FromTicks((long)(ns / 100));
        return string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}");
    }

    /// <summary>
    /// El texto que se enseña: las líneas (con su marca virtual si <paramref name="timestamps"/>) que contienen el filtro, sin
    /// distinguir mayúsculas; la última línea a medias también sale. Se corta por el principio a <see cref="ShownChars"/>.
    /// </summary>
    public static string Format(SerialText text, bool timestamps, string? filter, long fromLine = 0)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!timestamps && string.IsNullOrEmpty(filter) && fromLine <= text.FirstLine) return Tail(text.Text);
        var lines = new List<string>();
        foreach (var (index, time, line) in text.Lines(complete: false))
        {
            // «Limpiar» enseña desde la línea siguiente a la última que había.
            if (index < fromLine) continue;
            if (!string.IsNullOrEmpty(filter) && !line.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            lines.Add(timestamps ? Stamp(time) + " → " + line : line);
        }

        // Como el texto: si acaba en «\n», también lo enseñado; la línea a medias va sin él.
        string shown = string.Join('\n', lines);
        return Tail(lines.Count > 0 && text.Text.EndsWith('\n') ? shown + "\n" : shown);
    }

    private static string Tail(string s)
    {
        if (s.Length <= ShownChars) return s;
        int start = s.Length - ShownChars;
        int nl = s.IndexOf('\n', start);
        return nl >= 0 && nl + 1 < s.Length ? s[(nl + 1)..] : s[start..];
    }

    /// <summary>
    /// Los bytes de lo escrito: el texto en UTF-8 con su fin de línea o, en hexadecimal, pares de cifras separados o no por
    /// espacios o comas (<c>01 A0 ff</c>, <c>0x01,0xA0</c>), sin fin de línea. Null y el motivo si el hexadecimal no vale.
    /// </summary>
    public static byte[]? Encode(string input, LineEnding ending, bool hex, out string? error)
    {
        ArgumentNullException.ThrowIfNull(input);
        error = null;
        if (!hex)
        {
            string tail = ending switch { LineEnding.NewLine => "\n", LineEnding.CarriageReturn => "\r", LineEnding.Both => "\r\n", _ => "" };
            return Encoding.UTF8.GetBytes(input + tail);
        }

        var bytes = new List<byte>();
        foreach (string raw in input.Split([' ', ',', '\t', ';'], StringSplitOptions.RemoveEmptyEntries))
        {
            string token = raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
            if (token.Length == 0 || token.Length % 2 != 0)
            {
                error = $"«{raw}» no es hexadecimal por bytes (dos cifras por byte: 0A, FF)";
                return null;
            }

            for (int i = 0; i < token.Length; i += 2)
            {
                if (!byte.TryParse(token.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b))
                {
                    error = $"«{raw}» no es hexadecimal";
                    return null;
                }

                bytes.Add(b);
            }
        }

        if (bytes.Count == 0) error = "Nada que enviar";
        return bytes.Count == 0 ? null : [.. bytes];
    }

    /// <summary>
    /// El aviso si la velocidad del monitor no es a la que escribe el micro: en la placa real se vería basura. Null si coinciden o
    /// el micro aún no escribió.
    /// </summary>
    public static string? BaudWarning(uint micro, int monitor) =>
        micro == 0 || micro == monitor || Math.Abs(micro - (double)monitor) / micro < 0.03 ? null
            : string.Create(Unicomp.Core.Mechanics.SpanishNumbers.Culture, $"El micro escribe a {micro:N0} baudios y el monitor está a {monitor:N0}: en la placa real saldrían caracteres sin sentido.");

    /// <summary>La velocidad de la lista más cercana a la del micro (para «Cambiar a …»).</summary>
    public static int Nearest(uint baud) => Bauds.MinBy(b => Math.Abs(b - (double)baud));

    /// <summary>Texto en hexadecimal (para enseñar lo enviado): «01 A0 FF».</summary>
    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes) is var h && h.Length > 0
        ? string.Join(' ', Enumerable.Range(0, h.Length / 2).Select(i => h.Substring(i * 2, 2))) : "";
}
