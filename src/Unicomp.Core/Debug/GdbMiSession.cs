// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;

namespace Unicomp.Core.Debug;

/// <summary>Un <c>^error</c> de gdb a una orden: su mensaje tal cual (en inglés, como lo escribe gdb).</summary>
public sealed class MiException(string command, string message) : Exception(message)
{
    public string Command { get; } = command;
}

/// <summary>
/// Una conversación GDB/MI con un gdb (propia, sin DAP; diseno-micros-fisica.md §3.6): cada orden lleva su ficha y espera su
/// <c>^done</c>/<c>^running</c>/<c>^error</c>; lo asíncrono (<c>*stopped</c>, <c>=…</c>) y los flujos salen por eventos en el hilo
/// lector. El transporte lo pone quien lo abre (la App, con el proceso de gdb): aquí solo hay texto.
/// </summary>
public sealed class GdbMiSession : IDisposable
{
    private readonly TextWriter _input;
    private readonly ConcurrentDictionary<long, TaskCompletionSource<MiRecord>> _waiting = new();
    private readonly object _write = new();
    private readonly Thread _reader;
    private long _token;
    private volatile bool _closed;

    public GdbMiSession(TextReader output, TextWriter input)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(input);
        _input = input;
        _reader = new Thread(() => Read(output)) { IsBackground = true, Name = "gdb/mi" };
        _reader.Start();
    }

    /// <summary>Plazo de cada orden; gdb contesta enseguida salvo al conectar o leer símbolos, que tienen el suyo.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary><c>*stopped</c>: el micro paró (punto de parada, paso, señal). En el hilo lector.</summary>
    public event Action<MiRecord>? Stopped;

    /// <summary><c>*running</c>.</summary>
    public event Action<MiRecord>? Running;

    /// <summary>Avisos <c>=…</c> (hilos, puntos de parada cambiados, bibliotecas).</summary>
    public event Action<MiRecord>? Notified;

    /// <summary>Lo que escriben la consola de gdb (~), el programa (@) y el registro (&amp;).</summary>
    public event Action<MiRecordKind, string>? Stream;

    /// <summary>gdb cerró su salida (salió o lo mataron).</summary>
    public event Action? Closed;

    public bool IsClosed => _closed;

    /// <summary>Manda una orden de MI (sin ficha ni salto de línea) y espera su resultado; un <c>^error</c> lanza <see cref="MiException"/>.</summary>
    public async Task<MiRecord> SendAsync(string command, TimeSpan? timeout = null, CancellationToken cancel = default)
    {
        var record = await TrySendAsync(command, timeout, cancel).ConfigureAwait(false);
        if (record.IsError) throw new MiException(command, record.ErrorMessage ?? "error");
        return record;
    }

    /// <summary>Como <see cref="SendAsync"/>, pero un <c>^error</c> vuelve como registro en lugar de lanzar.</summary>
    public async Task<MiRecord> TrySendAsync(string command, TimeSpan? timeout = null, CancellationToken cancel = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (command.Contains('\n') || command.Contains('\r')) throw new ArgumentException("Una orden de MI va en una sola línea.", nameof(command));
        ObjectDisposedException.ThrowIf(_closed, this);
        long token = Interlocked.Increment(ref _token);
        var done = new TaskCompletionSource<MiRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[token] = done;
        try
        {
            lock (_write)
            {
                _input.Write(token.ToString(System.Globalization.CultureInfo.InvariantCulture));
                _input.Write(command);
                _input.Write('\n');
                _input.Flush();
            }
        }
        catch (IOException e)
        {
            _waiting.TryRemove(token, out _);
            throw new MiException(command, "gdb no acepta órdenes: " + e.Message);
        }
        using var timer = new CancellationTokenSource(timeout ?? Timeout);
        using var link = CancellationTokenSource.CreateLinkedTokenSource(timer.Token, cancel);
        try
        {
            return await done.Task.WaitAsync(link.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (timer.IsCancellationRequested && !cancel.IsCancellationRequested)
        {
            throw new MiException(command, $"gdb no contestó en {(timeout ?? Timeout).TotalSeconds:0} s");
        }
        finally
        {
            _waiting.TryRemove(token, out _);
        }
    }

    private void Read(TextReader output)
    {
        try
        {
            while (output.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                if (MiParser.TryParse(line) is not { } record)
                {
                    Stream?.Invoke(MiRecordKind.Log, line + "\n");
                    continue;
                }
                switch (record.Kind)
                {
                    case MiRecordKind.Result:
                        if (record.Token is { } t && _waiting.TryGetValue(t, out var done)) done.TrySetResult(record);
                        break;
                    case MiRecordKind.ExecAsync when record.Class == "stopped":
                        Stopped?.Invoke(record);
                        break;
                    case MiRecordKind.ExecAsync when record.Class == "running":
                        Running?.Invoke(record);
                        break;
                    case MiRecordKind.NotifyAsync:
                        Notified?.Invoke(record);
                        break;
                    case MiRecordKind.Console or MiRecordKind.Target or MiRecordKind.Log:
                        Stream?.Invoke(record.Kind, record.Stream ?? "");
                        break;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _closed = true;
            foreach (var (_, done) in _waiting) done.TrySetException(new MiException("", "gdb se cerró"));
            Closed?.Invoke();
        }
    }

    public void Dispose()
    {
        _closed = true;
        foreach (var (_, done) in _waiting) done.TrySetException(new MiException("", "sesión cerrada"));
    }
}
