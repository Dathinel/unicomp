// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Unicomp.Core.Code.Lsp;

/// <summary>Un error que devolvió el servidor a una petición (el campo <c>error</c> de JSON-RPC).</summary>
public sealed class JsonRpcException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;

    /// <summary>El servidor canceló la petición (o el documento cambió antes de contestar): no es un fallo.</summary>
    public bool Cancelled => Code is -32800 or -32801;
}

/// <summary>
/// JSON-RPC 2.0 con las cabeceras <c>Content-Length</c> del LSP sobre dos flujos (la salida y la entrada estándar del servidor,
/// diseno-micros-fisica.md §3.3). Un hilo lee y despacha: las respuestas completan su petición, las notificaciones salen por
/// <see cref="Notification"/> y las peticiones del servidor se contestan con <see cref="ServerRequest"/> (o null). Escribir es
/// seguro desde cualquier hilo. Los parámetros van por el generador de fuente (<see cref="JsonTypeInfo{T}"/>), sin reflexión.
/// </summary>
public sealed class JsonRpcConnection : IAsyncDisposable
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly SemaphoreSlim _write = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private long _nextId;
    private Task? _reader;

    public JsonRpcConnection(Stream input, Stream output)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        _input = input;
        _output = output;
    }

    /// <summary>Una notificación del servidor: método y parámetros (copiados, se pueden guardar). En el hilo lector.</summary>
    public event Action<string, JsonElement>? Notification;

    /// <summary>La conexión se cerró (el servidor salió o el flujo falló); la excepción, si la hubo.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>Contesta una petición del servidor (método, parámetros) con el resultado ya en JSON; null contesta <c>null</c>.</summary>
    public Func<string, JsonElement, string?>? ServerRequest { get; set; }

    public bool IsClosed { get; private set; }

    public void Start() => _reader ??= Task.Run(ReadLoopAsync);

    /// <summary>Una petición con sus parámetros; devuelve el <c>result</c>. Cancelarla manda <c>$/cancelRequest</c>.</summary>
    public async Task<JsonElement> RequestAsync<T>(string method, T parameters, JsonTypeInfo<T> type, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        long id = Interlocked.Increment(ref _nextId);
        var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = done;
        if (IsClosed) Fail(id, new IOException("El servidor de lenguaje no está en marcha."));
        await SendAsync(w =>
        {
            w.WriteNumber("id", id);
            w.WriteString("method", method);
            w.WritePropertyName("params");
            JsonSerializer.Serialize(w, parameters, type);
        }).ConfigureAwait(false);
        using var registration = cancellationToken.Register(() =>
        {
            if (!_pending.TryRemove(id, out var tcs)) return;
            tcs.TrySetCanceled(cancellationToken);
            _ = SendAsync(w =>
            {
                w.WriteString("method", "$/cancelRequest");
                w.WriteStartObject("params");
                w.WriteNumber("id", id);
                w.WriteEndObject();
            });
        });
        return await done.Task.ConfigureAwait(false);
    }

    public Task NotifyAsync<T>(string method, T parameters, JsonTypeInfo<T> type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return SendAsync(w =>
        {
            w.WriteString("method", method);
            w.WritePropertyName("params");
            JsonSerializer.Serialize(w, parameters, type);
        });
    }

    /// <summary>Una notificación sin parámetros (<c>initialized</c> lleva <c>{}</c>, <c>exit</c> nada).</summary>
    public Task NotifyAsync(string method, bool emptyObject = true) => SendAsync(w =>
    {
        w.WriteString("method", method);
        if (!emptyObject) return;
        w.WriteStartObject("params");
        w.WriteEndObject();
    });

    private async Task SendAsync(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("jsonrpc", "2.0");
            body(w);
            w.WriteEndObject();
        }

        byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {buffer.WrittenCount}\r\n\r\n");
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsClosed) return;
            await _output.WriteAsync(header).ConfigureAwait(false);
            await _output.WriteAsync(buffer.WrittenMemory).ConfigureAwait(false);
            await _output.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            Close(e);
        }
        finally
        {
            _write.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? error = null;
        try
        {
            while (!_stop.IsCancellationRequested && await ReadMessageAsync(_input, _stop.Token).ConfigureAwait(false) is { } body)
            {
                // Un mensaje mal formado (o que un oyente no sabe leer) se salta: no deja sin servidor al editor.
                try { Dispatch(body); }
                catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or JsonException or InvalidDataException)
        {
            error = e;
        }

        Close(error);
    }

    /// <summary>Un mensaje del flujo (las cabeceras hasta la línea en blanco y el cuerpo de <c>Content-Length</c> bytes); null al final.</summary>
    public static async Task<byte[]?> ReadMessageAsync(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        int length = -1;
        bool header = false;
        var line = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            int n = await input.ReadAsync(one, cancellationToken).ConfigureAwait(false);
            if (n == 0) return null;
            char c = (char)one[0];
            if (c == '\r') continue;
            if (c != '\n')
            {
                if (line.Length > 1024) throw new InvalidDataException("Cabecera de JSON-RPC demasiado larga.");
                line.Append(c);
                continue;
            }

            if (line.Length == 0)
            {
                if (!header) continue; // líneas en blanco sueltas entre mensajes
                break;
            }

            string h = line.ToString();
            line.Clear();
            header = true;
            int colon = h.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && h[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                length = int.TryParse(h[(colon + 1)..].Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int declared) ? declared
                    : throw new InvalidDataException($"Content-Length no válido: {h}");
        }

        if (length is < 0 or > 64 * 1024 * 1024) throw new InvalidDataException($"Content-Length no válido: {length}");
        var body = new byte[length];
        await input.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return body;
    }

    private void Dispatch(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        bool hasId = root.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;
        string? method = root.TryGetProperty("method", out var m) ? m.GetString() : null;
        var parameters = root.TryGetProperty("params", out var p) ? p.Clone() : default;
        if (method is null)
        {
            if (!hasId || id.ValueKind != JsonValueKind.Number || !_pending.TryRemove(id.GetInt64(), out var tcs)) return;
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                tcs.TrySetException(new JsonRpcException(err.TryGetProperty("code", out var c) && c.TryGetInt32(out int code) ? code : 0,
                    err.TryGetProperty("message", out var msg) ? msg.GetString() ?? "" : ""));
            else tcs.TrySetResult(root.TryGetProperty("result", out var r) ? r.Clone() : default);
            return;
        }

        if (!hasId)
        {
            Notification?.Invoke(method, parameters);
            return;
        }

        string raw = id.GetRawText();
        string? result = null;
        try
        {
            result = ServerRequest?.Invoke(method, parameters);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException)
        {
            result = null;
        }

        _ = SendAsync(w =>
        {
            w.WritePropertyName("id");
            w.WriteRawValue(raw);
            w.WritePropertyName("result");
            w.WriteRawValue(result ?? "null");
        });
    }

    private void Fail(long id, Exception e)
    {
        if (_pending.TryRemove(id, out var tcs)) tcs.TrySetException(e);
    }

    private void Close(Exception? error)
    {
        if (IsClosed) return;
        IsClosed = true;
        foreach (long id in _pending.Keys) Fail(id, new IOException("El servidor de lenguaje se cerró.", error));
        Closed?.Invoke(error);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        Close(null);
        if (_reader is not null)
        {
            try { await _reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }

        _stop.Dispose();
        _write.Dispose();
    }
}
