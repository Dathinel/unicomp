// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// La UART0 de cada micro emulado en un puerto TCP local (diseno-micros-fisica.md §3.5, ronda F2.7): pyserial
/// (<c>serial_for_url("socket://127.0.0.1:4001")</c>), Thonny o PuTTY (modo «Raw») la abren sin puerto COM virtual. Lo que escribe
/// el micro va a todos los clientes conectados; lo que mandan ellos entra por su RX. Solo escucha en 127.0.0.1.
/// </summary>
public sealed partial class SerialSocketBridge : IDisposable
{
    /// <summary>El primer puerto que se prueba; el micro siguiente toma el siguiente libre.</summary>
    public const int FirstPort = 4001;

    private sealed class Endpoint(string reference, TcpListener listener)
    {
        public string Reference { get; } = reference;
        public TcpListener Listener { get; } = listener;
        public int Port => ((IPEndPoint)Listener.LocalEndpoint).Port;
        public readonly ConcurrentDictionary<TcpClient, Channel<byte[]>> Clients = new();
    }

    private readonly Func<string, byte[], bool> _send;
    private readonly ConcurrentDictionary<string, Endpoint> _endpoints = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    /// <param name="send">Manda bytes a la RX del micro (<c>LiveSimulation.SendSerial</c>); false si no corre.</param>
    public SerialSocketBridge(Func<string, byte[], bool> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        _send = send;
    }

    /// <summary>El puerto de un micro, o null si no tiene.</summary>
    public int? PortOf(string reference) => _endpoints.TryGetValue(reference, out var e) ? e.Port : null;

    /// <summary>Cuántos programas tiene conectados ese micro.</summary>
    public int ClientsOf(string reference) => _endpoints.TryGetValue(reference, out var e) ? e.Clients.Count : 0;

    /// <summary>Deja abiertos los puertos de esos micros (en orden) y cierra los de los que ya no están.</summary>
    public void Sync(IReadOnlyList<string> references)
    {
        ArgumentNullException.ThrowIfNull(references);
        foreach (string gone in _endpoints.Keys.Where(k => !references.Contains(k)).ToList())
            if (_endpoints.TryRemove(gone, out var e)) Close(e);
        foreach (string r in references)
        {
            if (_endpoints.ContainsKey(r)) continue;
            var listener = Listen();
            if (listener is null) continue;
            var endpoint = new Endpoint(r, listener);
            _endpoints[r] = endpoint;
            _ = AcceptAsync(endpoint);
        }
    }

    private TcpListener? Listen()
    {
        for (int port = FirstPort; port < FirstPort + 64; port++)
        {
            if (_endpoints.Values.Any(e => e.Port == port)) continue;
            var l = new TcpListener(IPAddress.Loopback, port);
            try
            {
                l.Start();
                return l;
            }
            catch (SocketException)
            {
                l.Dispose();
            }
        }

        return null;
    }

    /// <summary>Lo que escribió un micro (en el hilo de la simulación): se copia y se encola para cada cliente, sin esperar.</summary>
    public void Output(string reference, int uart, ReadOnlySpan<byte> bytes)
    {
        if (uart != 0 || bytes.Length == 0 || !_endpoints.TryGetValue(reference, out var e) || e.Clients.IsEmpty) return;
        byte[] copy = bytes.ToArray();
        foreach (var channel in e.Clients.Values) channel.Writer.TryWrite(copy);
    }

    private async Task AcceptAsync(Endpoint e)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await e.Listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }

            client.NoDelay = true;
            // Un cliente lento no frena la simulación: si se le juntan más de 4096 trozos, se pierden los viejos (como un UART sin control de flujo).
            var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4096) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
            e.Clients[client] = channel;
            _ = PumpAsync(e, client, channel);
        }
    }

    private async Task PumpAsync(Endpoint e, TcpClient client, Channel<byte[]> channel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var stream = client.GetStream();
        var writer = Task.Run(async () =>
        {
            try
            {
                await foreach (byte[] chunk in channel.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
                    await stream.WriteAsync(chunk, stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
            }
        });
        var buffer = new byte[1024];
        try
        {
            while (true)
            {
                int n = await stream.ReadAsync(buffer, stop.Token).ConfigureAwait(false);
                if (n == 0) break;
                _send(e.Reference, buffer[..n]);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or SocketException)
        {
        }

        await stop.CancelAsync().ConfigureAwait(false);
        e.Clients.TryRemove(client, out _);
        channel.Writer.TryComplete();
        try { await writer.ConfigureAwait(false); } catch (OperationCanceledException) { }
        client.Dispose();
    }

    private static void Close(Endpoint e)
    {
        e.Listener.Stop();
        e.Listener.Dispose();
        foreach (var c in e.Clients.Keys) c.Dispose();
        e.Clients.Clear();
    }

    public void Dispose()
    {
        _stop.Cancel();
        foreach (var e in _endpoints.Values) Close(e);
        _endpoints.Clear();
        _stop.Dispose();
    }
}
