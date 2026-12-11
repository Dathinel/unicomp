// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Unicomp.Core.Agent;

/// <summary>Los dos modos sin ventana sobre texto: <c>--cli</c> (una orden o un lote, una respuesta por línea) y <c>--mcp</c> (JSON-RPC 2.0 por líneas).</summary>
public static class AgentStdio
{
    private static readonly string[] McpVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];
    public const string ToolPrefix = "unicomp_";

    public static string ToolName(OrderSpec order)
    {
        ArgumentNullException.ThrowIfNull(order);
        return ToolPrefix + order.Name.Replace('.', '_');
    }

    /// <summary>La orden de la línea de órdenes: lo que sigue a <c>--cli</c>, o a <c>--conectar</c> en «--cli --conectar orden».</summary>
    public static string OrderOf(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        foreach (string flag in new[] { "--cli", "--conectar" })
        {
            int at = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
            if (at >= 0 && at + 1 < args.Length && args[at + 1].Length > 0 && !args[at + 1].StartsWith("--", StringComparison.Ordinal)) return args[at + 1];
        }

        throw new AgentException("bad_args", "Uso: Unicomp.exe --cli <orden> [--args '{…}'] | --cli --lote <archivo.jsonl | ->");
    }

    /// <summary>La petición del esquema para una orden suelta de la línea de órdenes.</summary>
    public static string Request(string order, string? argsJson, bool confirm, string id = "1", bool dryRun = false)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("v", AgentDispatcher.Version);
            w.WriteString("id", id);
            w.WriteString("op", order);
            w.WritePropertyName("args");
            try
            {
                using var args = JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
                args.RootElement.WriteTo(w);
            }
            catch (JsonException)
            {
                throw new AgentException("bad_args", "--args no es JSON válido.");
            }

            if (confirm) w.WriteBoolean("confirm", true);
            if (dryRun) w.WriteBoolean("dryRun", true);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Corre cada línea no vacía como una petición sobre la misma sesión. 0 si todas fueron bien, 2 si alguna falló.</summary>
    public static async Task<int> RunLinesAsync(AgentDispatcher dispatcher, TextReader input, TextWriter output, string origin = "cli")
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        int exit = 0;
        while (await ReadLineAsync(input).ConfigureAwait(true) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            string response = await dispatcher.ExecuteAsync(line, origin).ConfigureAwait(true);
            if (!Succeeded(response)) exit = 2;
            await output.WriteLineAsync(response).ConfigureAwait(true);
            await output.FlushAsync().ConfigureAwait(true);
        }

        return exit;
    }

    public static bool Succeeded(string response)
    {
        using var parsed = JsonDocument.Parse(response);
        return parsed.RootElement.GetProperty("ok").GetBoolean();
    }

    // Una línea que pasa del tope se descarta leyendo hasta su fin, sin guardarla: quien la manda no decide cuánta memoria gasta la app.
    public static async Task<string?> ReadLineAsync(TextReader input, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        var line = new StringBuilder();
        var one = new char[1];
        bool any = false, over = false;
        while (await input.ReadAsync(one.AsMemory(), cancellation).ConfigureAwait(true) == 1)
        {
            any = true;
            if (one[0] == '\n') break;
            if (one[0] == '\r') continue;
            if (line.Length >= AgentDispatcher.MaxLineBytes) over = true;
            else line.Append(one[0]);
        }

        if (!any) return null;
        // Una letra de más basta para que el despachador la rechace por tamaño.
        return over ? line.Append('x').ToString() : line.ToString();
    }

    /// <summary>Servidor MCP por líneas: <c>initialize</c>, <c>ping</c>, <c>tools/list</c> y <c>tools/call</c>; una herramienta por orden.</summary>
    public static Task RunMcpAsync(AgentDispatcher dispatcher, TextReader input, TextWriter output, string serverVersion)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return RunMcpAsync(line => dispatcher.ExecuteAsync(line, "mcp"), input, output, serverVersion);
    }

    public static async Task RunMcpAsync(Func<string, Task<string>> execute, TextReader input, TextWriter output, string serverVersion)
    {
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        while (await ReadLineAsync(input).ConfigureAwait(true) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (await McpAsync(execute, line, serverVersion).ConfigureAwait(true) is { } response)
            {
                await output.WriteLineAsync(response).ConfigureAwait(true);
                await output.FlushAsync().ConfigureAwait(true);
            }
        }
    }

    private static string RpcError(JsonElement id, int code, string message) => Rpc(id, w =>
    {
        w.WriteStartObject("error");
        w.WriteNumber("code", code);
        w.WriteString("message", message);
        w.WriteEndObject();
    });

    private static string Rpc(JsonElement id, Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            w.WritePropertyName("id");
            if (id.ValueKind is JsonValueKind.String or JsonValueKind.Number) id.WriteTo(w);
            else w.WriteNullValue();
            body(w);
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>La respuesta a un mensaje JSON-RPC, o null si era una notificación.</summary>
    public static Task<string?> McpAsync(AgentDispatcher dispatcher, string line, string serverVersion)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        return McpAsync(request => dispatcher.ExecuteAsync(request, "mcp"), line, serverVersion);
    }

    private static async Task<string?> McpAsync(Func<string, Task<string>> execute, string line, string serverVersion)
    {
        ArgumentNullException.ThrowIfNull(line);
        JsonDocument document;
        try
        {
            if (line.Length > AgentDispatcher.MaxLineBytes) throw new JsonException();
            document = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            return RpcError(default, -32700, "JSON no válido.");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("method", out JsonElement m) || m.ValueKind != JsonValueKind.String)
                return RpcError(default, -32600, "Petición no válida.");
            bool notification = !root.TryGetProperty("id", out JsonElement id);
            root.TryGetProperty("params", out JsonElement parameters);
            string method = m.GetString()!;
            if (notification) return null;
            switch (method)
            {
                case "initialize":
                    string asked = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("protocolVersion", out JsonElement pv) && pv.ValueKind == JsonValueKind.String ? pv.GetString()! : "";
                    return Rpc(id, w =>
                    {
                        w.WriteStartObject("result");
                        w.WriteString("protocolVersion", McpVersions.Contains(asked) ? asked : McpVersions[0]);
                        w.WriteStartObject("capabilities");
                        w.WriteStartObject("tools");
                        w.WriteEndObject();
                        w.WriteEndObject();
                        w.WriteStartObject("serverInfo");
                        w.WriteString("name", "unicomp");
                        w.WriteString("version", serverVersion);
                        w.WriteEndObject();
                        w.WriteEndObject();
                    });
                case "ping":
                    return Rpc(id, w =>
                    {
                        w.WriteStartObject("result");
                        w.WriteEndObject();
                    });
                case "tools/list":
                    return Rpc(id, w =>
                    {
                        w.WriteStartObject("result");
                        w.WriteStartArray("tools");
                        foreach (OrderSpec order in AgentOrders.All)
                        {
                            w.WriteStartObject();
                            w.WriteString("name", ToolName(order));
                            // Texto fijo de la tabla: nada del documento abierto llega a la descripción de una herramienta.
                            w.WriteString("description", order.Summary);
                            AgentOrders.WriteArgs(w, order, "inputSchema", callOptions: true);
                            w.WriteEndObject();
                        }

                        w.WriteEndArray();
                        w.WriteEndObject();
                    });
                case "tools/call":
                    if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("name", out JsonElement name) || name.ValueKind != JsonValueKind.String)
                        return RpcError(id, -32602, "Falta «name».");
                    OrderSpec? spec = AgentOrders.All.FirstOrDefault(o => ToolName(o) == name.GetString());
                    if (spec is null) return RpcError(id, -32602, $"Herramienta desconocida: {name.GetString()}");
                    parameters.TryGetProperty("arguments", out JsonElement arguments);
                    if (arguments.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)) return RpcError(id, -32602, "«arguments» debe ser un objeto.");
                    string response = await execute(CallRequest(spec, arguments)).ConfigureAwait(true);
                    return Rpc(id, w =>
                    {
                        w.WriteStartObject("result");
                        w.WriteStartArray("content");
                        w.WriteStartObject();
                        w.WriteString("type", "text");
                        w.WriteString("text", response);
                        w.WriteEndObject();
                        w.WriteEndArray();
                        w.WriteBoolean("isError", !Succeeded(response));
                        w.WriteEndObject();
                    });
                default:
                    return RpcError(id, -32601, $"Método desconocido: {method}");
            }
        }
    }

    private static string CallRequest(OrderSpec spec, JsonElement arguments)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("v", AgentDispatcher.Version);
            w.WriteString("op", spec.Name);
            w.WriteStartObject("args");
            if (arguments.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in arguments.EnumerateObject().Where(p => p.Name is not ("dryRun" or "confirm"))) p.WriteTo(w);
            }

            w.WriteEndObject();
            if (arguments.ValueKind == JsonValueKind.Object)
            {
                // El despachador valida que sean booleanos.
                foreach (JsonProperty p in arguments.EnumerateObject().Where(p => p.Name is "dryRun" or "confirm")) p.WriteTo(w);
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
