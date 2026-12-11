// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Unicomp.Core.Agent;

public sealed record ScenarioResult(string Scenario, int Steps, IReadOnlyList<string> Differences)
{
    public bool Ok => Differences.Count == 0;

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("scenario", Scenario);
            writer.WriteBoolean("ok", Ok);
            writer.WriteNumber("steps", Steps);
            writer.WriteStartArray("differences");
            foreach (string difference in Differences) writer.WriteStringValue(difference);
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

/// <summary>Ejecuta peticiones y compara sus resultados sin alterar el contrato del despachador.</summary>
public static class AgentScenario
{
    public static Task<ScenarioResult> RunAsync(AgentDispatcher dispatcher, string scenarioDirectory, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return RunAsync(line => dispatcher.ExecuteAsync(line, "scenario"), scenarioDirectory, outputDirectory);
    }

    public static async Task<ScenarioResult> RunAsync(Func<string, Task<string>> execute, string scenarioDirectory, string outputDirectory)
    {
        ArgumentNullException.ThrowIfNull(execute);
        string folder = Path.GetFullPath(scenarioDirectory);
        string output = Path.GetFullPath(outputDirectory);
        var saved = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var differences = new List<string>();
        int step = 0;
        foreach (string line in File.ReadLines(Path.Combine(folder, "pasos.jsonl")))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            step++;
            void Difference(string path, string message) => differences.Add($"paso {step}: {path} {message}");
            try
            {
                using var document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
                JsonElement root = document.RootElement;
                var buffer = new ArrayBufferWriter<byte>();
                using (var writer = new Utf8JsonWriter(buffer))
                {
                    writer.WriteStartObject();
                    foreach (JsonProperty property in root.EnumerateObject())
                    {
                        if (property.Name is "save" or "expect" or "expectError") continue;
                        writer.WritePropertyName(property.Name);
                        WriteRequest(writer, property.Value, output);
                    }
                    writer.WriteEndObject();
                }
                using var response = JsonDocument.Parse(await execute(Encoding.UTF8.GetString(buffer.WrittenSpan)).ConfigureAwait(true));
                JsonElement reply = response.RootElement;
                bool ok = reply.GetProperty("ok").GetBoolean();
                if (root.TryGetProperty("expectError", out JsonElement error))
                {
                    if (ok) Difference("$.error.code", $"esperado {error.GetRawText()}, fue éxito");
                    else Compare(error, reply.GetProperty("error").GetProperty("code"), "$.error.code", folder, saved, Difference);
                }
                else if (!ok) Difference("$.error.code", $"error inesperado: {reply.GetProperty("error").GetRawText()}");
                if (ok)
                {
                    JsonElement result = reply.GetProperty("result");
                    if (root.TryGetProperty("expect", out JsonElement expected)) Compare(expected, result, "$.result", folder, saved, Difference);
                    if (root.TryGetProperty("save", out JsonElement name)) saved[name.GetString()!] = result.Clone();
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                Difference("$", $"escenario no válido: {ex.Message}");
            }
        }
        return new ScenarioResult(Path.GetFileName(folder), step, differences);
    }

    private static void WriteRequest(Utf8JsonWriter writer, JsonElement value, string output)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                writer.WriteStringValue(value.GetString()!.Replace("{salida}", output, StringComparison.Ordinal));
                break;
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    WriteRequest(writer, property.Value, output);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in value.EnumerateArray()) WriteRequest(writer, item, output);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static void Compare(JsonElement expected, JsonElement actual, string path, string folder,
        Dictionary<string, JsonElement> saved, Action<string, string> difference, bool literal = false)
    {
        if (!literal && expected.ValueKind == JsonValueKind.String && expected.GetString() is { } reference && reference.StartsWith('$'))
        {
            if (!saved.TryGetValue(reference[1..], out JsonElement previous)) difference(path, $"valor no guardado: {reference}");
            else Compare(previous, actual, path, folder, saved, difference, literal: true);
            return;
        }
        if (expected.ValueKind == JsonValueKind.Object)
        {
            if (!literal && expected.TryGetProperty("approx", out JsonElement approximate))
            {
                double target = approximate.GetDouble();
                bool relative = expected.TryGetProperty("rel", out JsonElement tolerance);
                if (!relative) tolerance = expected.GetProperty("tol");
                double margin = tolerance.GetDouble();
                if (!double.IsFinite(target) || !double.IsFinite(margin) || margin < 0) throw new ArgumentException("Tolerancia no válida.");
                if (relative) margin *= Math.Abs(target);
                if (actual.ValueKind != JsonValueKind.Number || !actual.TryGetDouble(out double number) || !double.IsFinite(number) || Math.Abs(number - target) > margin)
                    difference(path, string.Create(CultureInfo.InvariantCulture, $"esperado {target}±{margin}, fue {actual.GetRawText()}"));
                return;
            }
            if (!literal && expected.TryGetProperty("golden", out JsonElement golden))
            {
                try
                {
                    string text = Normalize(File.ReadAllText(GoldenPath(folder, golden.GetString()!)));
                    if (actual.ValueKind != JsonValueKind.String || Normalize(actual.GetString()!) != text)
                        difference(path, $"esperado oro {golden.GetString()}, fue {actual.GetRawText()}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    difference(path, $"oro rechazado: {ex.Message}");
                }
                return;
            }
            if (actual.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in expected.EnumerateObject())
                {
                    string child = path + "." + property.Name;
                    if (actual.TryGetProperty(property.Name, out JsonElement value)) Compare(property.Value, value, child, folder, saved, difference, literal);
                    else difference(child, $"esperado {property.Value.GetRawText()}, campo ausente");
                }
                if (literal)
                {
                    foreach (JsonProperty property in actual.EnumerateObject())
                        if (!expected.TryGetProperty(property.Name, out _)) difference(path + "." + property.Name, "campo inesperado");
                }
                return;
            }
        }
        if (expected.ValueKind == JsonValueKind.Array && actual.ValueKind == JsonValueKind.Array)
        {
            if (expected.GetArrayLength() != actual.GetArrayLength()) difference(path, $"esperados {expected.GetArrayLength()} elementos, fueron {actual.GetArrayLength()}");
            for (int i = 0; i < Math.Min(expected.GetArrayLength(), actual.GetArrayLength()); i++)
                Compare(expected[i], actual[i], $"{path}[{i}]", folder, saved, difference, literal);
            return;
        }
        if (!JsonElement.DeepEquals(expected, actual)) difference(path, $"esperado {expected.GetRawText()}, fue {actual.GetRawText()}");
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static string GoldenPath(string folder, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Split('/', '\\').Contains("..", StringComparer.Ordinal) || relative.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException("La ruta del oro debe quedar dentro del escenario y no contener «..».");
        string full = Path.GetFullPath(Path.Combine(folder, relative));
        if (!full.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("La ruta del oro sale del escenario.");
        for (string? current = full; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new ArgumentException("El oro no puede atravesar enlaces.");
        }
        return full;
    }
}
