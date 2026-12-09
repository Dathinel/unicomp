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
public sealed class AgentPipe : IDisposable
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
    private volatile NamedPipeServerStream? _server;

    private AgentPipe(AgentPipeOptions options, Func<string, Task<string>> execute, Action<string> notice, Action<string> rejected)
    {
        _options = options;
        _execute = execute;
        _notice = notice;
        _rejected = rejected;
    }

    /// <summary>Termina cuando la puerta deja de escuchar (apagada, o cerrada por un fallo).</summary>
    public Task Completion { get; private set; } = Task.CompletedTask;

    /// <summary>Una tubería por carpeta de datos: dos worktrees o dos escenarios no chocan.</summary>
    public static string NameFor(string dataRoot) =>
        Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataRoot).ToUpperInvariant())))[..16];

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

        var pipe = new AgentPipe(options, execute, notice, rejected ?? (_ => { }));
        pipe.Completion = Task.Run(() => pipe.ListenAsync(first));
        return pipe;
    }

    // FirstPipeInstance: si alguien creó antes el nombre, falla en vez de compartirlo.
    private static NamedPipeServerStream Create(string name) => new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);

    private async Task ListenAsync(NamedPipeServerStream server)
    {
        int failures = 0;
        try
        {
            while (true)
            {
                _server = server;
                await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                bool authorized = await ServeAsync(server).ConfigureAwait(false);
                await server.DisposeAsync().ConfigureAwait(false);
                failures = authorized ? 0 : failures + 1;
                if (failures >= _options.MaxFailures)
                {
                    failures = 0;
                    _notice($"Tres intentos sin el token: la puerta para agentes se cierra {_options.Lockout.TotalSeconds:0} s.");
                    await Task.Delay(_options.Lockout, _stop.Token).ConfigureAwait(false);
                }

                _stop.Token.ThrowIfCancellationRequested();
                server = Create(_options.Name);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!_stop.IsCancellationRequested) _notice("La puerta para agentes se cerró: " + ex.Message);
        }
        finally
        {
            await server.DisposeAsync().ConfigureAwait(false);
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
                _rejected("unauthorized");
                await writer.WriteLineAsync("{\"v\":1,\"ok\":false,\"error\":{\"code\":\"unauthorized\",\"message\":\"Falta el token de la puerta o no es el vigente.\"}}").ConfigureAwait(false);
                return false;
            }

            await writer.WriteLineAsync($"{{\"v\":1,\"ok\":true,\"schema\":\"{AgentDispatcher.SchemaVersion}\"}}").ConfigureAwait(false);
            while (await ReadAsync(reader, _options.Idle).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                await writer.WriteLineAsync(await _execute(line).ConfigureAwait(false)).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // El cliente se fue o la puerta se apagó a mitad.
        }

        return authorized;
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
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return false;
        }
    }

    /// <summary>Cliente de <c>--cli --conectar</c>: saluda y manda cada línea a la app abierta. 0 bien, 2 si algo falló.</summary>
    public static async Task<int> ConnectAsync(string name, string? token, TextReader lines, TextWriter output, int timeoutMilliseconds = 3000)
    {
        ArgumentNullException.ThrowIfNull(lines);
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
        using var writer = new StreamWriter(client, Utf8, 4096, leaveOpen: true) { NewLine = "\n", AutoFlush = true };
        var hello = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(hello))
        {
            w.WriteStartObject();
            w.WriteString("token", token);
            w.WriteEndObject();
        }

        int exit = 0;
        try
        {
            await writer.WriteLineAsync(Encoding.UTF8.GetString(hello.WrittenSpan)).ConfigureAwait(false);
            string? answer = await reader.ReadLineAsync().ConfigureAwait(false);
            if (answer is null || !AgentStdio.Succeeded(answer))
            {
                await output.WriteLineAsync(answer ?? "{\"v\":1,\"ok\":false,\"error\":{\"code\":\"gate_closed\",\"message\":\"La puerta cerró la conexión.\"}}").ConfigureAwait(false);
                return 2;
            }

            while (await AgentStdio.ReadLineAsync(lines).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                await writer.WriteLineAsync(line).ConfigureAwait(false);
                if (await reader.ReadLineAsync().ConfigureAwait(false) is not { } response) throw new IOException();
                if (!AgentStdio.Succeeded(response)) exit = 2;
                await output.WriteLineAsync(response).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            throw new AgentException("gate_closed", "La puerta para agentes cerró la conexión.");
        }

        return exit;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _server?.Dispose();
        _stop.Dispose();
    }
}
