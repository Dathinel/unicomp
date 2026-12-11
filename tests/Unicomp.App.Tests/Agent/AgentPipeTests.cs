// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Unicomp.App.Services.Agent;
using Unicomp.Core.Agent;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Tests.Agent;

/// <summary>La puerta de la app (docs\api-agentes.md §4, amenazas 1 a 6 y 13).</summary>
public sealed class AgentPipeTests
{
    private readonly string _name = AgentPipe.Prefix + "prueba-" + Guid.NewGuid().ToString("N");
    private readonly string _token = AgentPipe.NewToken();
    private readonly ConcurrentQueue<string> _executed = new();
    private readonly ConcurrentQueue<string> _notices = new();
    private readonly ConcurrentQueue<string> _rejected = new();

    private AgentPipeOptions Options => new(_name, AgentPipe.HashOf(_token))
    {
        Hello = TimeSpan.FromMilliseconds(400), Lockout = TimeSpan.FromSeconds(30),
    };

    private AgentPipe? Start(bool enabled = true, AgentPipeOptions? options = null, bool elevated = false) =>
        AgentPipe.StartIfEnabled(enabled, options ?? Options, line =>
        {
            _executed.Enqueue(line);
            return Task.FromResult("""{"v":1,"ok":true,"result":{}}""");
        }, _notices.Enqueue, _rejected.Enqueue, elevated);

    private static bool Exists(string name) => Directory.GetFiles(@"\\.\pipe\").Any(p => Path.GetFileName(p) == name);

    private async Task<(int Exit, string Output)> ConnectAsync(string? token, string lines)
    {
        using var output = new StringWriter();
        int exit = await AgentPipe.ConnectAsync(_name, token, new StringReader(lines), output, 2000);
        return (exit, output.ToString());
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < 5000) await Task.Delay(20);
        Assert.True(condition());
    }

    [Fact]
    public async Task Mcp_connect_with_a_closed_gate_reports_gate_closed()
    {
        using var output = new StringWriter();
        var failure = await Assert.ThrowsAsync<AgentException>(() => AgentPipe.ConnectMcpAsync(
            _name, _token, new StringReader(""), output, "1.0", 50));
        Assert.Equal("gate_closed", failure.Code);
        Assert.Empty(_executed);
    }

    [Fact]
    public async Task Mcp_tools_are_forwarded_to_the_open_app()
    {
        using var gate = Start();
        using var output = new StringWriter();
        const string input = """
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"unicomp_project_new","arguments":{"board":"400","dryRun":true,"confirm":true}}}
            """;
        Assert.Equal(0, await AgentPipe.ConnectMcpAsync(_name, _token, new StringReader(input), output, "1.0"));
        var request = JsonDocument.Parse(Assert.Single(_executed)).RootElement;
        Assert.Equal("project.new", request.GetProperty("op").GetString());
        Assert.True(request.GetProperty("dryRun").GetBoolean());
        Assert.True(request.GetProperty("confirm").GetBoolean());
        var replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, replies.Length);
        Assert.False(JsonDocument.Parse(replies[1]).RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
    }

    [Fact]
    public async Task The_pipe_owner_and_every_access_rule_are_only_the_current_user()
    {
        Assert.True(OperatingSystem.IsWindows());
        if (!OperatingSystem.IsWindows()) return;
        using var gate = Start();
        using var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        using var identity = WindowsIdentity.GetCurrent();
        var security = client.GetAccessControl();
        Assert.Equal(identity.Owner, security.GetOwner(typeof(SecurityIdentifier)));
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToArray();
        Assert.NotEmpty(rules);
        foreach (var rule in rules) Assert.Equal(identity.Owner, rule.IdentityReference);
    }

    [Fact]
    public async Task An_authorized_client_keeps_a_second_client_out()
    {
        using var gate = Start();
        using var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        using var reader = new StreamReader(client, Encoding.UTF8);
        await client.WriteAsync(Encoding.UTF8.GetBytes($"{{\"token\":\"{_token}\"}}\n"));
        Assert.Contains("\"ok\":true", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)), StringComparison.Ordinal);
        var ex = await Assert.ThrowsAsync<AgentException>(() => AgentPipe.ConnectAsync(_name, _token, new StringReader(""), TextWriter.Null, 200));
        Assert.Equal("gate_closed", ex.Code);
    }

    [Fact]
    public async Task An_authorized_idle_client_is_closed_and_the_next_one_gets_in()
    {
        using var gate = Start(options: Options with { Idle = TimeSpan.FromMilliseconds(300) });
        using var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        using var reader = new StreamReader(client, Encoding.UTF8);
        await client.WriteAsync(Encoding.UTF8.GetBytes($"{{\"token\":\"{_token}\"}}\n"));
        Assert.Contains("\"ok\":true", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)), StringComparison.Ordinal);
        var clock = Stopwatch.StartNew();
        Assert.Null(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
        Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"status\"}\n")).Exit);
    }

    [Fact]
    public async Task Good_and_bad_hellos_leave_no_token_in_the_real_log()
    {
        string folder = Directory.CreateTempSubdirectory("unicomp-puerta-registro-").FullName;
        try
        {
            string data = Path.Combine(folder, "datos");
            var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
            using var host = new AgentHeadless(catalog, new AgentHeadlessOptions([]), data);
            var log = new AgentLog(Path.Combine(data, "agente"));
            using var args = JsonDocument.Parse("{}");
            using var gate = AgentPipe.StartIfEnabled(true, Options, line => host.Dispatcher.ExecuteAsync(line, "puerta"),
                _notices.Enqueue, code => log.Append("puerta", "hello", args.RootElement, false, code, 0), false);
            Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"status\"}\n")).Exit);
            string badToken = AgentPipe.NewToken();
            Assert.Equal(2, (await ConnectAsync(badToken, "")).Exit);
            string[] lines = Directory.EnumerateFiles(log.Directory).SelectMany(File.ReadAllLines).ToArray();
            Assert.Equal(2, lines.Length);
            Assert.Equal(["ok", "unauthorized"], lines.Select(line => JsonDocument.Parse(line).RootElement.GetProperty("code").GetString()));
            Assert.All(lines, line =>
            {
                Assert.DoesNotContain(_token, line, StringComparison.Ordinal);
                Assert.DoesNotContain(badToken, line, StringComparison.Ordinal);
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public async Task Without_the_switch_no_pipe_is_opened_and_a_client_cannot_connect()
    {
        Assert.Null(Start(enabled: false));
        Assert.Null(Start(options: new AgentPipeOptions(_name, "")));
        Assert.False(Exists(_name));
        var closed = await Assert.ThrowsAsync<AgentException>(() => AgentPipe.ConnectAsync(_name, _token, new StringReader(""), TextWriter.Null, 200));
        Assert.Equal("gate_closed", closed.Code);
    }

    [Fact]
    public async Task With_the_switch_there_is_exactly_one_pipe_and_the_token_opens_it()
    {
        using var gate = Start();
        Assert.NotNull(gate);
        Assert.Single(Directory.GetFiles(@"\\.\pipe\"), p => Path.GetFileName(p) == _name);
        var (exit, output) = await ConnectAsync(_token, "{\"v\":1,\"op\":\"project.info\"}\n\n{\"v\":1,\"op\":\"catalog.search\"}\n");
        Assert.Equal(0, exit);
        Assert.Equal(2, output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Equal(["{\"v\":1,\"op\":\"project.info\"}", "{\"v\":1,\"op\":\"catalog.search\"}"], _executed);
        Assert.Empty(_rejected);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"token\":\"0000\"}")]
    [InlineData("{\"token\":7}")]
    [InlineData("no es json")]
    public async Task A_hello_without_the_current_token_is_refused_and_nothing_runs(string hello)
    {
        using var gate = Start();
        using var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        using var reader = new StreamReader(client, Encoding.UTF8);
        await client.WriteAsync(Encoding.UTF8.GetBytes(hello + "\n{\"v\":1,\"op\":\"component.add\"}\n"));
        Assert.Contains("\"unauthorized\"", await reader.ReadLineAsync(), StringComparison.Ordinal);
        Assert.Null(await reader.ReadLineAsync());
        Assert.Empty(_executed);
        Assert.Equal(["unauthorized"], _rejected);
    }

    [Fact]
    public async Task The_token_from_before_regenerating_no_longer_opens()
    {
        string old = _token;
        using var gate = Start(options: Options with { TokenHash = AgentPipe.HashOf(AgentPipe.NewToken()) });
        var (exit, output) = await ConnectAsync(old, "{\"v\":1,\"op\":\"project.info\"}\n");
        Assert.Equal(2, exit);
        Assert.Contains("unauthorized", output, StringComparison.Ordinal);
        Assert.Empty(_executed);
    }

    [Fact]
    public async Task After_three_failures_the_gate_stops_listening()
    {
        using var gate = Start();
        for (int i = 0; i < 3; i++) Assert.Equal(2, (await ConnectAsync("malo", "")).Exit);
        await WaitAsync(() => !_notices.IsEmpty);
        Assert.Equal("gate_closed", (await Assert.ThrowsAsync<AgentException>(() => AgentPipe.ConnectAsync(_name, _token, new StringReader(""), TextWriter.Null, 200))).Code);
        // Cerrada, pero el nombre sigue siendo suyo: nadie puede ponerse en su sitio a recibir el token.
        Assert.True(Exists(_name));
        AssertNameTaken();
    }

    private void AssertNameTaken()
    {
        var failure = Assert.ThrowsAny<Exception>(() => new NamedPipeServerStream(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances).Dispose());
        Assert.True(failure is IOException or UnauthorizedAccessException, failure.GetType().Name);
    }

    [Fact]
    public async Task A_client_that_comes_and_goes_before_listening_does_not_kill_the_gate()
    {
        using var gate = Start();
        // Dos y no más: cada uno cuenta como saludo fallido y al tercero la puerta se cierra 30 s.
        for (int i = 0; i < 2; i++)
        {
            using var fleeting = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await fleeting.ConnectAsync(2000);
        }

        await Task.Delay(1500);
        Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"project.info\"}\n")).Exit);
        Assert.DoesNotContain(_notices, n => n.Contains("se cerró", StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_the_app_cuts_the_connection_the_client_says_gate_closed()
    {
        using var server = new NamedPipeServerStream(_name + "-falsa", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var serving = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            using var reader = new StreamReader(server, Encoding.UTF8, false, 4096, leaveOpen: true);
            await reader.ReadLineAsync();
            await server.WriteAsync(Encoding.UTF8.GetBytes("{\"v\":1,\"ok\":true}\n"));
            await reader.ReadLineAsync();
            server.Disconnect();
        });
        var closed = await Assert.ThrowsAsync<AgentException>(() => AgentPipe.ConnectAsync(_name + "-falsa", _token, new StringReader("{\"v\":1,\"op\":\"project.info\"}\n"), TextWriter.Null, 2000));
        Assert.Equal("gate_closed", closed.Code);
        await serving;
    }

    [Fact]
    public async Task A_log_that_cannot_be_written_does_not_leave_the_refusal_unanswered()
    {
        using var gate = AgentPipe.StartIfEnabled(true, Options, _ => Task.FromResult("{\"v\":1,\"ok\":true,\"result\":{}}"), _notices.Enqueue, _ => throw new UnauthorizedAccessException("registro"), false);
        var (exit, output) = await ConnectAsync("malo", "");
        Assert.Equal(2, exit);
        Assert.Contains("unauthorized", output, StringComparison.Ordinal);
        Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"project.info\"}\n")).Exit);
    }

    [Fact]
    public async Task Between_clients_the_name_is_never_free()
    {
        using var gate = Start();
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"project.info\"}\n")).Exit);
            AssertNameTaken();
        }

        Assert.Equal(3, _executed.Count);
    }

    [Fact]
    public async Task A_hello_that_cannot_be_read_counts_as_a_failure_and_the_gate_goes_on()
    {
        using var gate = Start();
        using (var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await client.ConnectAsync(2000);
            using var reader = new StreamReader(client, Encoding.UTF8);
            await client.WriteAsync(Encoding.UTF8.GetBytes("{\"token\":\"\\ud800\"}\n"));
            Assert.Contains("\"unauthorized\"", await reader.ReadLineAsync(), StringComparison.Ordinal);
        }

        Assert.Equal(["unauthorized"], _rejected);
        Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"project.info\"}\n")).Exit);
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task An_order_that_throws_answers_an_error_and_the_gate_goes_on()
    {
        using var gate = AgentPipe.StartIfEnabled(true, Options, line => line.Contains("rompe", StringComparison.Ordinal)
            ? throw new InvalidDataException("roto") : Task.FromResult("""{"v":1,"ok":true,"result":{}}"""), _notices.Enqueue, _rejected.Enqueue, false);
        var (exit, output) = await ConnectAsync(_token, "{\"v\":1,\"op\":\"rompe\"}\n{\"v\":1,\"op\":\"project.info\"}\n");
        Assert.Equal(2, exit);
        string[] lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("\"internal\"", lines[0], StringComparison.Ordinal);
        Assert.Contains("\"ok\":true", lines[1], StringComparison.Ordinal);
        Assert.Single(_notices);
        Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"project.info\"}\n")).Exit);
    }

    [Fact]
    public async Task A_client_that_does_not_read_does_not_hold_the_gate()
    {
        using var gate = AgentPipe.StartIfEnabled(true, Options, _ => Task.FromResult(new string('x', 4 * 1024 * 1024)), _notices.Enqueue, _rejected.Enqueue, false);
        using (var deaf = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await deaf.ConnectAsync(2000);
            await deaf.WriteAsync(Encoding.UTF8.GetBytes($"{{\"token\":\"{_token}\"}}\n{{\"v\":1,\"op\":\"project.info\"}}\n"));
            // No lee nada: la respuesta de 4 MiB no cabe y la escritura vence a los 400 ms; la puerta queda libre para el siguiente.
            using var next = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await next.ConnectAsync(5000);
        }
    }

    [Fact]
    public void A_squatter_on_the_name_keeps_the_gate_closed()
    {
        using var squatter = new NamedPipeServerStream(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances);
        Assert.Null(Start());
        Assert.Single(_notices);
    }

    [Fact]
    public void An_elevated_app_does_not_open_the_gate()
    {
        Assert.Null(Start(elevated: true));
        Assert.False(Exists(_name));
        Assert.Single(_notices);
    }

    [Fact]
    public async Task A_silent_client_is_dropped_and_the_next_one_gets_in()
    {
        using var gate = Start();
        using (var mute = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await mute.ConnectAsync(2000);
            using var reader = new StreamReader(mute, Encoding.UTF8);
            var clock = Stopwatch.StartNew();
            Assert.Contains("unauthorized", await reader.ReadLineAsync(), StringComparison.Ordinal);
            Assert.InRange(clock.ElapsedMilliseconds, 200, 3000);
        }

        Assert.Equal(0, (await ConnectAsync(_token, "{\"v\":1,\"op\":\"project.info\"}\n")).Exit);
    }

    [Fact]
    public async Task Switching_off_cuts_the_client_in_under_a_second()
    {
        var gate = Start()!;
        using var client = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(2000);
        using var reader = new StreamReader(client, Encoding.UTF8);
        await client.WriteAsync(Encoding.UTF8.GetBytes($"{{\"token\":\"{_token}\"}}\n"));
        Assert.Contains("\"ok\":true", await reader.ReadLineAsync(), StringComparison.Ordinal);
        var clock = Stopwatch.StartNew();
        gate.Dispose();
        Assert.Null(await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(1)));
        await gate.Completion.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.InRange(clock.ElapsedMilliseconds, 0, 1000);
        Assert.False(Exists(_name));
    }

    [Fact]
    public void The_close_event_name_is_stable_and_scoped_to_the_data_folder()
    {
        string name = AgentPipe.CloseEventNameFor(@"C:\a");
        Assert.StartsWith(@"Local\unicomp-cerrar-", name, StringComparison.Ordinal);
        Assert.Equal(name, AgentPipe.CloseEventNameFor(@"c:\A"));
        Assert.NotEqual(name, AgentPipe.CloseEventNameFor(@"C:\b"));
        Assert.Equal(AgentPipe.NameFor(@"C:\a")[AgentPipe.Prefix.Length..], name[@"Local\unicomp-cerrar-".Length..]);
    }

    [Fact]
    public void The_token_is_256_bits_and_only_its_hash_is_kept()
    {
        Assert.Equal(64, _token.Length);
        Assert.NotEqual(_token, AgentPipe.NewToken());
        Assert.Equal(64, AgentPipe.HashOf(_token).Length);
        Assert.NotEqual(_token, AgentPipe.HashOf(_token));
        Assert.NotEqual(AgentPipe.NameFor(@"C:\a"), AgentPipe.NameFor(@"C:\b"));
        Assert.Equal(AgentPipe.NameFor(@"C:\a"), AgentPipe.NameFor(@"c:\A"));
    }

    [Fact]
    public void Preferences_keep_only_the_hash_and_never_switch_on_without_a_token()
    {
        var live = new Unicomp.App.Services.Settings.AppSettings();
        Assert.False(live.AgentGate);
        Assert.Empty(live.AgentFolders);
        Unicomp.App.Views.Preferences.Logic.PreferencesDraft.Commit(new() { AgentGate = true }, live);
        Assert.False(live.AgentGate);
        Unicomp.App.Views.Preferences.Logic.PreferencesDraft.Commit(new() { AgentGate = true, AgentTokenHash = AgentPipe.HashOf(_token), AgentFolders = [@"C:\trabajo"] }, live);
        Assert.True(live.AgentGate);
        string saved = System.Text.Json.JsonSerializer.Serialize(live, Unicomp.App.Services.Settings.SettingsJsonContext.Default.AppSettings);
        Assert.DoesNotContain(_token, saved, StringComparison.Ordinal);
        Assert.Contains(AgentPipe.HashOf(_token), saved, StringComparison.Ordinal);
    }

    /// <summary>Solo la puerta crea tuberías para agentes, y solo la ventana la arranca, detrás del ajuste.</summary>
    [Fact]
    public void Only_the_gate_creates_a_pipe_and_only_behind_the_setting()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Unicomp.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var sources = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\", StringComparison.Ordinal) && !f.Contains(@"\bin\", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f))).ToList();
        Assert.Equal(["AgentPipe.cs"], sources.Where(s => s.Text.Contains("NamedPipeServerStream", StringComparison.Ordinal)).Select(s => s.Name));
        Assert.Equal(["MainWindow.Agent.cs"], sources.Where(s => s.Text.Contains("AgentPipe.StartIfEnabled(", StringComparison.Ordinal)).Select(s => s.Name));
        Assert.Contains("AgentPipe.StartIfEnabled(_settings.Current.AgentGate,", sources.Single(s => s.Name == "MainWindow.Agent.cs").Text, StringComparison.Ordinal);
        Assert.True(sources.Single(s => s.Name == "AgentPipe.cs").Text.Split("CurrentUserOnly", StringSplitOptions.None).Length - 1 >= 2);
        // Ninguna orden toca el interruptor, el token ni las carpetas.
        Assert.DoesNotContain(sources, s => s.Name.StartsWith("Agent", StringComparison.Ordinal) && s.Name != "AgentPipe.cs" && s.Text.Contains("AgentGate", StringComparison.Ordinal));
    }
}
