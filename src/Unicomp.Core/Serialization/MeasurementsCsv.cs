using System.Globalization;
using System.Text;

namespace Unicomp.Core.Serialization;

/// <summary>
/// Volcado CSV de las medidas anotadas con el multímetro (D4): etiqueta, puntas, valores crudos y hora.
/// Separador «;» como el resto de exportaciones y campos con comillas cuando hace falta.
/// </summary>
public static class MeasurementsCsv
{
    public static string Write(IReadOnlyList<NotedMeasurement> measurements)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Etiqueta;Punta +;Punta -;Voltios;Amperios;Ohmios;Hora");
        foreach (NotedMeasurement m in measurements)
        {
            sb.Append(Field(m.Note)).Append(';')
              .Append(Field(m.A.ToString())).Append(';')
              .Append(Field(m.B.ToString())).Append(';')
              .Append(m.Reading.Volts?.ToString("0.######", CultureInfo.InvariantCulture) ?? "").Append(';')
              .Append(m.Reading.Amps?.ToString("0.######", CultureInfo.InvariantCulture) ?? "").Append(';')
              .Append(m.Reading.Ohms?.ToString("0.######", CultureInfo.InvariantCulture) ?? "").Append(';')
              .AppendLine(m.Time?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "");
        }

        return sb.ToString();
    }

    /// <summary>Campo de un CSV con «;» (RFC 4180): entre comillas si trae separador, comillas o salto de línea.</summary>
    internal static string Field(string text) =>
        text.IndexOfAny([';', '"', '\r', '\n']) >= 0 ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : text;
}
