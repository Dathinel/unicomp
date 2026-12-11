// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Unicomp.Core.Agent;

namespace Unicomp.App.Services.Agent;

/// <summary>Nombre y token de la puerta, y sus tiempos (las pruebas los acortan).</summary>
public sealed record AgentPipeOptions(string Name, string TokenHash)
{
    public TimeSpan Hello { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan Idle { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan Lockout { get; init; } = TimeSpan.FromSeconds(30);
    public int MaxFailures { get; init; } = 3;
}

/// <summary>
/// La puerta de la app abierta (docs\api-agentes.md §4): una tubería con nombre solo para el usuario actual, un cliente a la
/// vez y un saludo con token antes de cualquier orden. Es el único sitio de la app que crea una tubería para agentes, y solo
/// lo hace <see cref="StartIfEnabled"/> con el interruptor encendido.
/// </summary>
public sealed partial class AgentPipe : IDisposable
{
    public const string Prefix = "unicomp-agente-";
    public const string TokenVariable = "UNICOMP_AGENTE_TOKEN";
    private const int MaxHello = 256;
    private static readonly UTF8Encoding Utf8 = new(false);

    private readonly AgentPipeOptions _options;
    private readonly Func<string, Task<string>> _execute;
    private readonly Action<string> _notice;
    private readonly Action<string> _rejected;
    private readonly CancellationTokenSource _stop = new();
    private NamedPipeServerStream _server;

    private AgentPipe(AgentPipeOptions options, NamedPipeServerStream server, Func<string, Task<string>> execute, Action<string> notice, Action<string> rejected)
    {
        _options = options;
        _server = server;
        _execute = execute;
        _notice = notice;
        _rejected = rejected;
    }

    /// <summary>Termina cuando la puerta deja de escuchar (apagada, o cerrada por un fallo).</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Una tubería por carpeta de datos: dos worktrees o dos escenarios no chocan.</summary>
    public static string NameFor(string dataRoot) =>
        Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataRoot).ToUpperInvariant())))[..16];

    public static string CloseEventNameFor(string dataRoot) => @"Local\unicomp-cerrar-" + NameFor(dataRoot)[Prefix.Length..];

    public static string NewToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token ?? "")));

    /// <summary>Abre la puerta solo si el interruptor está encendido y hay token; si no, null y ninguna tubería.</summary>
    /// <param name="execute">Ejecuta una petición del esquema y devuelve su respuesta (la ventana lo hace en su hilo).</param>
    /// <param name="notice">Aviso para la persona cuando la puerta no abre o se cierra sola.</param>
    /// <param name="rejected">Un saludo rechazado, para el registro.</param>
    public static AgentPipe? StartIfEnabled(bool enabled, AgentPipeOptions? options, Func<string, Task<string>> execute, Action<string> notice,
        Action<string>? rejected = null, bool? elevated = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(notice);
        if (!enabled || options is null || options.TokenHash.Length != 64) return null;
        if (elevated ?? Environment.IsPrivilegedProcess)
        {
            notice("Unicomp corre como administrador: la puerta para agentes no se abre.");
            return null;
        }

        NamedPipeServerStream first;
        try
        {
            first = Create(options.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notice("Otro proceso ya usa el nombre de la puerta para agentes: no se abre.");
            return null;
        }

        var pipe = new AgentPipe(options, first, execute, notice, rejected ?? (_ => { }));
        pipe.Completion = Task.Run(pipe.ListenAsync);
        return pipe;
    }

    // FirstPipeInstance: si alguien creó antes el nombre, falla en vez de compartirlo.
    private static NamedPipeServerStream Create(string name) => new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);

    // Una sola instancia toda la vida de la puerta: entre clientes y durante el bloqueo se desconecta, no se suelta,
    // así nadie puede ocupar el nombre y recibir el token del agente.
    private async Task ListenAsync()
    {
        int failures = 0;
        try
        {
            while (true)
            {
                bool authorized = false;
                try
                {
                    await _server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    authorized = await ServeAsync(_server).ConfigureAwait(false);
                    await DrainAsync().ConfigureAwait(false);
                    _server.Disconnect();
                }
                catch (IOException) when (!_stop.IsCancellationRequested)
                {
                    // Un cliente entró y se fue antes de que se escuchara: esa instancia ya no sirve ni desconectándola. Si entre tanto
                    // alguien ocupa el nombre, Create falla y la puerta se cierra con aviso.
                    await _server.DisposeAsync().ConfigureAwait(false);
                    _server = Create(_options.Name);
                }

                failures = authorized ? 0 : failures + 1;
                if (failures >= _options.MaxFailures)
                {
                    failures = 0;
                    _notice($"Tres intentos sin el token: la puerta para agentes se cierra {_options.Lockout.TotalSeconds:0} s.");
                    await Task.Delay(_options.Lockout, _stop.Token).ConfigureAwait(false);
                }

                _stop.Token.ThrowIfCancellationRequested();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
#pragma warning disable CA1031 // Nada de lo que mande un cliente puede apagar la puerta en silencio: se avisa y se deja de escuchar.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (!_stop.IsCancellationRequested) _notice("La puerta para agentes se cerró: " + ex.Message);
        }
        finally
        {
            await _server.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Atiende a un cliente; devuelve si saludó con el token.</summary>
    private async Task<bool> ServeAsync(NamedPipeServerStream server)
    {
        bool authorized = false;
        try
        {
            using var reader = new StreamReader(server, Utf8, false, 4096, leaveOpen: true);
            using var writer = new StreamWriter(server, Utf8, 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
            authorized = Authorized(await ReadAsync(reader, _options.Hello).ConfigureAwait(false));
            if (!authorized)
            {
                try
                {
                    _rejected("unauthorized");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Sin registro, el rechazo se responde igual y la puerta sigue.
                }

                await WriteAsync(writer, "{\"v\":1,\"ok\":false,\"error\":{\"code\":\"unauthorized\",\"message\":\"Falta el token de la puerta o no es el vigente.\"}}").ConfigureAwait(false);
                return false;
            }

            await WriteAsync(writer, $"{{\"v\":1,\"ok\":true,\"schema\":\"{AgentDispatcher.SchemaVersion}\"}}").ConfigureAwait(false);
            while (await ReadAsync(reader, _options.Idle).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string response;
                try
                {
                    response = await _execute(line).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // El despachador ya responde a todo; si aun así algo escapa, el cliente recibe un error y la puerta sigue.
                catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
                {
                    response = "{\"v\":1,\"ok\":false,\"error\":{\"code\":\"internal\",\"message\":\"La orden falló dentro de Unicomp.\"}}";
                    _notice("Una orden de un agente falló dentro de Unicomp: " + ex.Message);
                }

                await WriteAsync(writer, response).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException || ex is OperationCanceledException && !_stop.IsCancellationRequested)
        {
            // El cliente se fue, dejó de leer o la puerta se apagó a mitad.
        }

        return authorized;
    }

    // Desconectar tira lo que el cliente aún no leyó: se le da un plazo para leer la respuesta y cerrar su extremo.
    private async Task DrainAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(_options.Hello);
        byte[] scrap = new byte[256];
        try
        {
            while (await _server.ReadAsync(scrap, timeout.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is IOException || ex is OperationCanceledException && !_stop.IsCancellationRequested)
        {
        }
    }

    // Con plazo: un cliente que no lee no retiene la puerta.
    private async Task WriteAsync(StreamWriter writer, string line)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(_options.Hello);
        await writer.WriteLineAsync(line.AsMemory(), timeout.Token).ConfigureAwait(false);
    }

    /// <summary>Una línea, o null si el cliente cerró o calló más de <paramref name="limit"/>.</summary>
    private async Task<string?> ReadAsync(StreamReader reader, TimeSpan limit)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(limit);
        try
        {
            return await AgentStdio.ReadLineAsync(reader, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
        {
            return null;
        }
    }

    private bool Authorized(string? hello)
    {
        if (hello is null || hello.Length > MaxHello) return false;
        try
        {
            using var parsed = JsonDocument.Parse(hello);
            if (parsed.RootElement.ValueKind != JsonValueKind.Object || !parsed.RootElement.TryGetProperty("token", out JsonElement token)
                || token.ValueKind != JsonValueKind.String) return false;
            return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(token.GetString()!)), Convert.FromHexString(_options.TokenHash));
        }
        // InvalidOperationException: un token con UTF-16 mal formado (un sustituto suelto).
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>MCP traduce las herramientas al mismo esquema que recibe la puerta.</summary>
    public static Task<int> ConnectMcpAsync(string name, string? token, TextReader input, TextWriter output,
        string serverVersion, int timeoutMilliseconds = 3000) =>
        RunConnectedAsync(name, token, output, async execute =>
        {
            await AgentStdio.RunMcpAsync(execute, input, output, serverVersion).ConfigureAwait(false);
            return 0;
        }, timeoutMilliseconds);

    public static Task<int> ConnectScenarioAsync(string name, string? token, string scenario, string folder, TextWriter output) =>
        RunConnectedAsync(name, token, output, async execute =>
        {
            ScenarioResult result = await AgentScenario.RunAsync(execute, scenario, folder).ConfigureAwait(false);
            await output.WriteLineAsync(result.ToJson()).ConfigureAwait(false);
            return result.Ok ? 0 : 1;
        });

    /// <summary>Cliente de --cli --conectar: una conexión autenticada para todo el lote.</summary>
    public static Task<int> ConnectAsync(string name, string? token, TextReader lines, TextWriter output, int timeoutMilliseconds = 3000)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return RunConnectedAsync(name, token, output, async execute =>
        {
            int exit = 0;
            while (await AgentStdio.ReadLineAsync(lines).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string response = await execute(line).ConfigureAwait(false);
                if (!AgentStdio.Succeeded(response)) exit = 2;
                await output.WriteLineAsync(response).ConfigureAwait(false);
            }
            return exit;
        }, timeoutMilliseconds);
    }

    private static async Task<int> RunConnectedAsync(string name, string? token, TextWriter output,
        Func<Func<string, Task<string>>, Task<int>> run, int timeoutMilliseconds = 3000)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (string.IsNullOrEmpty(token)) throw new AgentException("unauthorized", $"Falta el token: ponlo en la variable {TokenVariable}.");
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await client.ConnectAsync(timeoutMilliseconds).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            throw new AgentException("gate_closed", "La puerta para agentes no está abierta: enciéndela en Preferencias › Agentes con Unicomp abierto.");
        }

        using var reader = new StreamReader(client, Utf8, false, 4096, leaveOpen: true);
        // Sin using: con la tubería ya rota, cerrar el escritor lanzaría y taparía el gate_closed. AutoFlush no deja nada por vaciar.
#pragma warning disable CA2000
        var writer = new StreamWriter(client, Utf8, 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
#pragma warning restore CA2000
        var hello = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(hello))
        {
            w.WriteStartObject();
            w.WriteString("token", token);
            w.WriteEndObject();
        }

        try
        {
            await writer.WriteLineAsync(Encoding.UTF8.GetString(hello.WrittenSpan)).ConfigureAwait(false);
            string? answer = await reader.ReadLineAsync().ConfigureAwait(false);
            if (answer is null || !AgentStdio.Succeeded(answer))
            {
                await output.WriteLineAsync(answer ?? "{\"v\":1,\"ok\":false,\"error\":{\"code\":\"gate_closed\",\"message\":\"La puerta cerró la conexión.\"}}").ConfigureAwait(false);
                return 2;
            }

            async Task<string> ExecuteAsync(string line)
            {
                await writer.WriteLineAsync(line).ConfigureAwait(false);
                return await reader.ReadLineAsync().ConfigureAwait(false) ?? throw new IOException();
            }
            return await run(ExecuteAsync).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw new AgentException("gate_closed", "La puerta para agentes cerró la conexión.");
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _server.Dispose();
        _stop.Dispose();
    }
}
