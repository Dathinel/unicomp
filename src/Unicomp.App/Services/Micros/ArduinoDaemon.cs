// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.Core.Code;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// <c>arduino-cli daemon</c> vivo (diseno-micros-fisica.md §8.3, «compilar la estación incremental en &lt; 10 s»): cada compilación
/// de la línea de órdenes paga arrancar arduino-cli y cargar sus índices, plataformas y bibliotecas; con el daemon la instancia queda
/// cargada y una compilación es una llamada. gRPC propio, sin Grpc.Net ni Google.Protobuf (no hay paquetes y la reflexión no vale
/// en Native AOT): HTTP/2 sin TLS de <see cref="HttpClient"/>, el marco de 5 bytes de gRPC y <see cref="ProtoWriter"/>. Los números
/// de campo son los de <c>cc.arduino.cli.commands.v1</c> de arduino-cli 1.x. Si algo falla, quien lo usa vuelve a la línea de órdenes.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class ArduinoDaemon : IDisposable
{
    private const string Service = "/cc.arduino.cli.commands.v1.ArduinoCoreService/";
    private static readonly Dictionary<(string, string?), ArduinoDaemon> s_running = [];
    private static readonly HashSet<(string, string?)> s_failed = [];
    private readonly Process _process;
    private ProcessTemp? _temp;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _one = new(1, 1);
    private int _instance;

    private ArduinoDaemon(Process process, int port)
    {
        _process = process;
        _http = new HttpClient(new SocketsHttpHandler { EnableMultipleHttp2Connections = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}"),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>El Job Object donde van los daemons (muere con Unicomp); lo pone la ventana.</summary>
    public static McuJobObject? Job { get; set; }

    /// <summary>
    /// El daemon de ese arduino-cli y esa configuración, arrancado la primera vez (con su instancia ya creada e iniciada); null si no
    /// arranca (se recuerda: no se vuelve a intentar en la sesión).
    /// </summary>
    public static async Task<ArduinoDaemon?> GetAsync(string cli, string? configFile, CancellationToken cancel = default)
    {
        var key = (cli, configFile);
        lock (s_running)
        {
            if (s_running.TryGetValue(key, out var running) && !running._process.HasExited) return running;
            if (s_failed.Contains(key)) return null;
        }
        ArduinoDaemon? daemon = null;
        try
        {
            daemon = await StartAsync(cli, configFile, cancel).ConfigureAwait(false);
            lock (s_running) s_running[key] = daemon;
            return daemon;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or InvalidOperationException or TimeoutException or FormatException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            Trace.WriteLine($"Unicomp: arduino-cli daemon no arrancó: {e.Message}");
            daemon?.Dispose();
            if (!cancel.IsCancellationRequested) lock (s_running) s_failed.Add(key);
            return null;
        }
    }

    private static async Task<ArduinoDaemon> StartAsync(string cli, string? configFile, CancellationToken cancel)
    {
        int port = FreePort();
        // Sin --daemonize, arduino-cli daemon sale en cuanto su entrada estándar se cierra («si el proceso padre muere»): sin una entrada
        // abierta (la App no tiene consola, las pruebas tampoco) salía al instante y todo compilaba por la línea de órdenes.
        var start = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (configFile is not null) { start.ArgumentList.Add("--config-file"); start.ArgumentList.Add(configFile); }
        foreach (string a in (string[])["daemon", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture)]) start.ArgumentList.Add(a);
        var temp = ProcessTemp.Give(start, "daemon");
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("no se pudo lanzar arduino-cli daemon");
        }
        catch
        {
            temp.Dispose();
            throw;
        }

        temp.Process = process;
        Job?.TryAssign(process);
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, _) => { };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var daemon = new ArduinoDaemon(process, port) { _temp = temp };
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited) throw new InvalidOperationException($"arduino-cli daemon salió con {process.ExitCode}");
            try
            {
                using var probe = new TcpClient();
                await probe.ConnectAsync(IPAddress.Loopback, port, cancel).ConfigureAwait(false);
                break;
            }
            catch (SocketException) when (clock.Elapsed < TimeSpan.FromSeconds(20))
            {
                await Task.Delay(100, cancel).ConfigureAwait(false);
            }
        }
        await daemon.InitAsync(cancel).ConfigureAwait(false);
        return daemon;
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>Create (la instancia) y Init (carga índices, plataformas y bibliotecas): lo que la línea de órdenes paga cada vez.</summary>
    private async Task InitAsync(CancellationToken cancel)
    {
        await foreach (var m in CallAsync("Create", [], cancel).ConfigureAwait(false))
            foreach (var f in ProtoReader.Fields(m))
                if (f.Number == 1) foreach (var i in ProtoReader.Fields(f.Data)) if (i.Number == 1) _instance = (int)i.Value;
        if (_instance == 0) throw new FormatException("Create no devolvió instancia");
        await foreach (var _ in CallAsync("Init", Instance().ToArray(), cancel).ConfigureAwait(false)) { }
    }

    private ProtoWriter Instance() => new ProtoWriter().Message(1, new ProtoWriter().Number(1, _instance));

    /// <summary>
    /// Compila como <c>arduino-cli compile --format json -v</c> (el mismo informe, con las órdenes en la salida: de ahí sale la receta
    /// de la compilación rápida). <paramref name="buildPath"/> null, la carpeta de siempre (la del Arduino IDE para ese sketch).
    /// </summary>
    public async Task<CompileReport> CompileAsync(string folder, string fqbn, string warnings, bool optimizeForDebug, string? buildPath, CancellationToken cancel = default)
    {
        var request = Instance().Text(2, fqbn).Text(3, folder).Text(7, buildPath).Text(9, warnings).Flag(10, true).Flag(16, optimizeForDebug);
        var output = new StringBuilder();
        var errors = new StringBuilder();
        ReadOnlyMemory<byte> result = default;
        string? error = null;
        await _one.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            await foreach (var m in CallAsync("Compile", request.ToArray(), cancel).ConfigureAwait(false))
                foreach (var f in ProtoReader.Fields(m))
                    switch (f.Number)
                    {
                        case 1: output.Append(Encoding.UTF8.GetString(f.Data.Span)); break;
                        case 2: errors.Append(Encoding.UTF8.GetString(f.Data.Span)); break;
                        case 4: result = f.Data.ToArray(); break;
                    }
        }
        catch (GrpcException e)
        {
            error = e.Message;
        }
        finally
        {
            _one.Release();
        }
        return CompileReport.FromDaemon(result, output.ToString(), errors.ToString(), error);
    }

    /// <summary>Un error de gRPC (grpc-status distinto de 0): el mensaje de arduino-cli («Error during build: exit status 1»).</summary>
    public sealed class GrpcException(string message) : Exception(message);

    /// <summary>Una llamada gRPC (unaria o con respuestas en flujo): cada mensaje que llega, sin el marco de 5 bytes.</summary>
    private async IAsyncEnumerable<ReadOnlyMemory<byte>> CallAsync(string method, byte[] request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        var body = new byte[5 + request.Length];
        BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(1), (uint)request.Length);
        request.CopyTo(body, 5);
        // DefaultRequestVersion solo vale para GetAsync y compañía: un mensaje propio va en HTTP/1.1 si no lo dice (el daemon cortaba la conexión).
        using var message = new HttpRequestMessage(HttpMethod.Post, Service + method) { Content = new ByteArrayContent(body), Version = HttpVersion.Version20, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
        message.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/grpc");
        message.Headers.TryAddWithoutValidation("te", "trailers");
        using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new GrpcException($"HTTP {(int)response.StatusCode}");
        if (Status(response.Headers) is { } early) throw early;
        await using var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false);
        var header = new byte[5];
        while (true)
        {
            int got = await ReadFullyAsync(stream, header, cancel).ConfigureAwait(false);
            if (got == 0) break;
            if (got < 5) throw new FormatException("gRPC: marco cortado");
            if (header[0] != 0) throw new FormatException("gRPC: mensaje comprimido");
            uint length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
            if (length > 256 * 1024 * 1024) throw new FormatException("gRPC: mensaje demasiado grande");
            var data = new byte[length];
            if (await ReadFullyAsync(stream, data, cancel).ConfigureAwait(false) < data.Length) throw new FormatException("gRPC: mensaje cortado");
            yield return data;
        }
        if (Status(response.TrailingHeaders) is { } failure) throw failure;
    }

    private static GrpcException? Status(System.Net.Http.Headers.HttpHeaders headers)
    {
        if (!headers.TryGetValues("grpc-status", out var status)) return null;
        string code = status.FirstOrDefault() ?? "0";
        if (code == "0") return null;
        string text = headers.TryGetValues("grpc-message", out var m) ? Uri.UnescapeDataString(m.FirstOrDefault() ?? "") : $"gRPC {code}";
        return new GrpcException(text);
    }

    private static async Task<int> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        int done = 0;
        while (done < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(done), cancel).ConfigureAwait(false);
            if (n == 0) break;
            done += n;
        }
        return done;
    }

    public void Dispose()
    {
        // _one no se libera: una compilación en curso aún lo suelta (la llamada falla y vuelve a la línea de órdenes).
        _http.Dispose();
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); _process.WaitForExit(2000); } catch (InvalidOperationException) { }
        _process.Dispose();
        _temp?.Dispose();
    }

    /// <summary>Cierra los daemons de la sesión (al cerrar la ventana; el Job Object los mataría igual).</summary>
    public static void CloseAll()
    {
        lock (s_running)
        {
            foreach (var d in s_running.Values) d.Dispose();
            s_running.Clear();
        }
    }
}
