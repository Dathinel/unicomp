// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Devices;

namespace Unicomp.App.Views.Inspector.Logic;

/// <summary>
/// Los textos de la sección Comportamiento (diseno-micros-fisica.md §4.4): la cabecera del modelo, el mapa de registros con
/// el valor en hexadecimal y en binario por campos (la última escritura del firmware resaltada) y el registro de
/// transacciones con su sello, filtro y exportación.
/// </summary>
internal static class BehaviorText
{
    private static readonly CultureInfo Es = Unicomp.Core.Mechanics.SpanishNumbers.Culture;

    /// <summary>Filas que la sección enseña del registro: las últimas, como el monitor serie.</summary>
    public const int ShownTransactions = 200;

    public static string Level(DeviceLevel level) => level switch
    {
        DeviceLevel.CSharp => "propio (nivel 1)",
        DeviceLevel.Descriptor => "descriptor (nivel 2)",
        _ => "WebAssembly (nivel 3)",
    };

    /// <summary>«BMP280 · descriptor (nivel 2) · I²C 0x77», y la fuente de los registros en otra línea.</summary>
    public static string Header(DeviceInspection device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var info = device.Info;
        string bus = info.I2cAddress is int a ? string.Create(CultureInfo.InvariantCulture, $" · I²C 0x{a:X2}") : "";
        string text = $"{info.Name} · {Level(info.Level)}{bus}";
        return info.Source is { Length: > 0 } source ? text + Environment.NewLine + source : text;
    }

    /// <summary>
    /// Una fila por registro: dirección, nombre, valor en hexadecimal y, si cabe en un byte o dos, en binario partido por sus
    /// campos («001|001|11» para osrs_t, osrs_p y mode) seguido de cada campo con su valor. Highlight: la última escritura.
    /// </summary>
    public static IReadOnlyList<(string Text, bool Highlight)> Registers(IReadOnlyList<RegisterView> registers)
    {
        ArgumentNullException.ThrowIfNull(registers);
        int nameWidth = registers.Count == 0 ? 0 : Math.Min(12, registers.Max(r => r.Name.Length));
        var rows = new List<(string, bool)>(registers.Count);
        foreach (var r in registers)
        {
            var line = new StringBuilder();
            line.Append(CultureInfo.InvariantCulture, $"0x{r.Address:X2}  {r.Name.PadRight(nameWidth)}  ");
            line.Append(CultureInfo.InvariantCulture, $"{Hex(r.Value, r.Bytes)}");
            if (r.Bytes <= 2) line.Append("  ").Append(Binary(r.Value, r.Bytes * 8, r.Fields));
            else line.Append(CultureInfo.InvariantCulture, $"  = {r.Value}");
            foreach (var f in r.Fields)
                line.Append(CultureInfo.InvariantCulture, $"  {f.Name}={(r.Value >> f.Low) & ((1ul << (f.High - f.Low + 1)) - 1)}");
            if (r.Access != "r") line.Append("  (").Append(r.Access).Append(')');
            rows.Add((line.ToString().TrimEnd(), r.LastWritten));
        }
        return rows;
    }

    public static string Hex(ulong value, int bytes) => "0x" + value.ToString("X" + (bytes * 2).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>Los bits del más alto al más bajo, con una barra entre campos (sin campos, en grupos de cuatro).</summary>
    public static string Binary(ulong value, int bits, IReadOnlyList<RegisterField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var cuts = new HashSet<int>();
        if (fields.Count == 0)
            for (int b = 4; b < bits; b += 4) cuts.Add(b);
        else
            foreach (var f in fields)
            {
                if (f.Low > 0) cuts.Add(f.Low);
                if (f.High + 1 < bits) cuts.Add(f.High + 1);
            }
        var text = new StringBuilder(bits + cuts.Count);
        for (int b = bits - 1; b >= 0; b--)
        {
            text.Append(((value >> b) & 1) == 1 ? '1' : '0');
            if (b > 0 && cuts.Contains(b)) text.Append(fields.Count == 0 ? ' ' : '|');
        }
        return text.ToString();
    }

    /// <summary>«1,234 567 s  I²C  W 0x77 F4 27»: el instante del mundo al microsegundo, el bus y lo que pasó.</summary>
    public static string Line(DeviceTransaction t) => string.Create(Es, $"{t.Time,12:0.000000} s  {t.Bus}  {t.Text}");

    /// <summary>
    /// Las transacciones que pasan el filtro (palabras sueltas, todas tienen que estar, sin distinguir mayúsculas: «0x77 W»,
    /// «F4»), las <see cref="ShownTransactions"/> últimas, en orden.
    /// </summary>
    public static IReadOnlyList<string> Transactions(IReadOnlyList<DeviceTransaction> all, string? filter)
    {
        ArgumentNullException.ThrowIfNull(all);
        string[] words = (filter ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var lines = all.Select(Line).Where(l => words.All(w => l.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        return lines.Count > ShownTransactions ? lines[^ShownTransactions..] : lines;
    }

    /// <summary>CSV para una hoja de cálculo (separador «;», tiempo con coma decimal como el resto de exportaciones).</summary>
    public static string Csv(string component, DeviceInfo info, IReadOnlyList<DeviceTransaction> all, string? filter)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentNullException.ThrowIfNull(all);
        string[] words = (filter ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var csv = new StringBuilder();
        csv.AppendLine("pieza;dispositivo;tiempo_s;bus;transaccion");
        foreach (var t in all)
        {
            if (!words.All(w => Line(t).Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            csv.Append(component).Append(';').Append(info.Name).Append(';')
                .Append(t.Time.ToString("0.000000000", Es)).Append(';').Append(t.Bus).Append(';').Append(t.Text.Replace(';', ',')).AppendLine();
        }
        return csv.ToString();
    }

    /// <summary>«Temperatura 25 °C» para el deslizador de una magnitud.</summary>
    public static string Quantity(Unicomp.Core.Cosim.DeviceQuantity q, double value)
    {
        ArgumentNullException.ThrowIfNull(q);
        return string.Create(Es, $"{q.Label} {value:0.##} {q.Unit}");
    }
}
