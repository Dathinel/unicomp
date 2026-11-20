using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Unicomp.Core.Camera;

/// <summary>El último cuadro JPEG de una cámara y quién espera el siguiente (los clientes del MJPEG).</summary>
public sealed class CameraFeed
{
    private readonly Lock _gate = new();
    private readonly List<TaskCompletionSource> _waiters = [];
    private byte[]? _jpeg;
    private long _sequence;

    /// <summary>Cuántos cuadros se han publicado.</summary>
    public long Sequence
    {
        get { lock (_gate) return _sequence; }
    }

    public byte[]? Latest
    {
        get { lock (_gate) return _jpeg; }
    }

    private int _watchers;

    /// <summary>Cuántos clientes están pidiendo cuadros ahora: la cámara solo pinta si alguien mira (un flujo abierto o un <c>.jpg</c> pendiente).</summary>
    public int Watchers => Volatile.Read(ref _watchers);

    /// <summary>Un cliente empieza a mirar; al soltar el valor devuelto deja de contar.</summary>
    public IDisposable Watch()
    {
        Interlocked.Increment(ref _watchers);
        return new Watcher(this);
    }

    private sealed class Watcher(CameraFeed feed) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) Interlocked.Decrement(ref feed._watchers);
        }
    }

    public void Publish(byte[] jpeg)
    {
        ArgumentNullException.ThrowIfNull(jpeg);
        TaskCompletionSource[] wake;
        lock (_gate)
        {
            _jpeg = jpeg;
            _sequence++;
            wake = [.. _waiters];
            _waiters.Clear();
        }

        foreach (var w in wake) w.TrySetResult();
    }

    /// <summary>El primer cuadro con número mayor que <paramref name="after"/>; null si se cancela antes.</summary>
    public async Task<(byte[] Jpeg, long Sequence)?> NextAsync(long after, CancellationToken cancel)
    {
        while (true)
        {
            TaskCompletionSource waiter;
            lock (_gate)
            {
                if (_jpeg is not null && _sequence > after) return (_jpeg, _sequence);
                waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add(waiter);
            }

            try
            {
                await waiter.Task.WaitAsync(cancel).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                lock (_gate) _waiters.Remove(waiter);
                return null;
            }
        }
    }
}

/// <summary>
/// MJPEG local por HTTP (§6.2, F6): <c>http://127.0.0.1:&lt;puerto&gt;/&lt;ref&gt;.mjpg</c> sirve los cuadros de la cámara virtual como
/// <c>multipart/x-mixed-replace</c>, que <c>cv2.VideoCapture(url)</c> abre sin instalar nada; <c>&lt;ref&gt;.jpg</c> da un cuadro suelto y
/// <c>&lt;ref&gt;.json</c> la matriz de la cámara y su distorsión (lo que daría una calibración). Escucha solo en el bucle local y rechaza
/// cabeceras <c>Host</c> de otro nombre (un navegador no puede llegar a él por DNS rebinding). Sin dependencias: sockets y nada más.
/// </summary>
public sealed class MjpegServer : IDisposable
{
    public const int DefaultPort = 8090;
    private const string Boundary = "unicompframe";
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (CameraFeed Feed, string Info)> _cameras = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task _accept;

    /// <summary>Abre el puerto pedido; si está ocupado (otra copia de Unicomp) y <paramref name="anyPortIfBusy"/>, uno libre. 0 = uno libre.</summary>
    public MjpegServer(int port = DefaultPort, bool anyPortIfBusy = true)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            _listener.Start();
        }
        catch (SocketException) when (anyPortIfBusy && port != 0)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
        }

        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        // Hilo propio: con el grupo de hilos ocupado (las pruebas en paralelo, un montaje grande) las peticiones no deben esperar.
        _accept = Task.Factory.StartNew(AcceptLoop, TaskCreationOptions.LongRunning).Unwrap();
    }

    public int Port { get; }

    /// <summary>La dirección del flujo de una cámara.</summary>
    public string Url(string name) => $"http://127.0.0.1:{Port}/{name}.mjpg";

    public IReadOnlyList<string> Names
    {
        get { lock (_gate) return [.. _cameras.Keys]; }
    }

    /// <summary>Publica una cámara bajo <paramref name="name"/> (la referencia de la pieza); la anterior con ese nombre se sustituye.</summary>
    public void Set(string name, CameraFeed feed, string infoJson)
    {
        if (name.Length == 0 || name.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.'))) throw new ArgumentException("El nombre solo puede llevar letras, cifras, «_», «-» y «.».", nameof(name));
        lock (_gate) _cameras[name] = (feed, infoJson);
    }

    public void Remove(string name)
    {
        lock (_gate) _cameras.Remove(name);
    }

    private async Task AcceptLoop()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            _ = Task.Factory.StartNew(() => Serve(client), TaskCreationOptions.LongRunning).Unwrap();
        }
    }

    private async Task Serve(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var (path, host) = await ReadRequest(stream, timeout.Token).ConfigureAwait(false);
                if (path is null) return;
                if (host is not null && !IsLocalHost(host))
                {
                    await Reply(stream, "403 Forbidden", "text/plain; charset=utf-8", "Solo se acepta 127.0.0.1.\n"u8.ToArray()).ConfigureAwait(false);
                    return;
                }

                int dot = path.LastIndexOf('.');
                string name = dot > 1 ? path[1..dot] : path.TrimStart('/');
                string extension = dot > 0 ? path[dot..].ToLowerInvariant() : "";
                CameraFeed? feed = null;
                string info = "";
                lock (_gate)
                {
                    if (_cameras.TryGetValue(name, out var found)) (feed, info) = found;
                }

                if (feed is null)
                {
                    string list = string.Join(", ", Names.Select(n => n + ".mjpg"));
                    await Reply(stream, "404 Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes($"No hay esa cámara. Cámaras: {(list.Length == 0 ? "ninguna" : list)}\n")).ConfigureAwait(false);
                    return;
                }

                switch (extension)
                {
                    case ".json":
                        await Reply(stream, "200 OK", "application/json", Encoding.UTF8.GetBytes(info)).ConfigureAwait(false);
                        break;
                    case ".jpg":
                    {
                        using var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                        wait.CancelAfter(TimeSpan.FromSeconds(5));
                        using var watch = feed.Watch();
                        var frame = await feed.NextAsync(-1, wait.Token).ConfigureAwait(false);
                        if (frame is null) await Reply(stream, "503 Service Unavailable", "text/plain; charset=utf-8", "La cámara aún no dio ningún cuadro.\n"u8.ToArray()).ConfigureAwait(false);
                        else await Reply(stream, "200 OK", "image/jpeg", frame.Value.Jpeg).ConfigureAwait(false);
                        break;
                    }
                    case ".mjpg":
                        using (feed.Watch()) await Stream(stream, feed).ConfigureAwait(false);
                        break;
                    default:
                        await Reply(stream, "404 Not Found", "text/plain; charset=utf-8", "Usa <cámara>.mjpg, .jpg o .json\n"u8.ToArray()).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
            {
                // El cliente se fue (cv2.VideoCapture.release) o el servidor se cierra: no es un fallo.
            }
        }
    }

    private async Task Stream(NetworkStream stream, CameraFeed feed)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: multipart/x-mixed-replace; boundary={Boundary}\r\nCache-Control: no-cache, private\r\nPragma: no-cache\r\nConnection: close\r\n\r\n"), _stop.Token).ConfigureAwait(false);
        long last = -1;
        while (!_stop.IsCancellationRequested)
        {
            var frame = await feed.NextAsync(last, _stop.Token).ConfigureAwait(false);
            if (frame is null) return;
            last = frame.Value.Sequence;
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"--{Boundary}\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.Value.Jpeg.Length}\r\n\r\n"), _stop.Token).ConfigureAwait(false);
            await stream.WriteAsync(frame.Value.Jpeg, _stop.Token).ConfigureAwait(false);
            await stream.WriteAsync("\r\n"u8.ToArray(), _stop.Token).ConfigureAwait(false);
        }
    }

    private static async Task Reply(NetworkStream stream, string status, string type, byte[] body)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n")).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
    }

    private static bool IsLocalHost(string host)
    {
        int colon = host.LastIndexOf(':');
        string name = colon > 0 && !host.EndsWith(']') ? host[..colon] : host;
        return name is "127.0.0.1" or "localhost" or "[::1]";
    }

    /// <summary>La ruta y el Host de una petición GET (cabeceras hasta la línea en blanco, con tope de 8 KB); la ruta es null si no es un GET legible.</summary>
    private static async Task<(string? Path, string? Host)> ReadRequest(NetworkStream stream, CancellationToken cancel)
    {
        var buffer = new byte[8192];
        int length = 0;
        while (length < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(length), cancel).ConfigureAwait(false);
            if (read == 0) return (null, null);
            length += read;
            if (Encoding.ASCII.GetString(buffer, 0, length).Contains("\r\n\r\n", StringComparison.Ordinal)) break;
        }

        var lines = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2 || first[0] != "GET") return (null, null);
        string path = first[1];
        int query = path.IndexOf('?', StringComparison.Ordinal);
        if (query >= 0) path = path[..query];
        string? host = lines.Skip(1).FirstOrDefault(l => l.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))?[5..].Trim();
        return (path, host);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
        try
        {
            _accept.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // La espera de aceptar termina cancelada.
        }

        _stop.Dispose();
    }
}
