using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Unicomp.App.Services.Agent;
using Unicomp.Core.Agent;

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
        Assert.False(Exists(_name));
        Assert.Equal("gate_closed", (await Assert.ThrowsAsync<AgentException>(() => AgentPipe.ConnectAsync(_name, _token, new StringReader(""), TextWriter.Null, 200))).Code);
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
        // Ninguna orden toca el interruptor, el token ni las carpetas.
        Assert.DoesNotContain(sources, s => s.Name.StartsWith("Agent", StringComparison.Ordinal) && s.Name != "AgentPipe.cs" && s.Text.Contains("AgentGate", StringComparison.Ordinal));
    }
}
