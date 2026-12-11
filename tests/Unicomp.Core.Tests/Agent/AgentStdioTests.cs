// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Agent;

namespace Unicomp.Core.Tests.Agent;

public class AgentStdioTests
{
    [Fact]
    public async Task An_oversized_json_line_is_bounded_and_the_next_line_is_intact()
    {
        string json = "{\"text\":\"" + new string('a', 2 * 1024 * 1024 - 11) + "\"}";
        using var parsed = JsonDocument.Parse(json);
        using var input = new StringReader(json + "\n{\"v\":1,\"op\":\"status\"}\n");
        string? line = await AgentStdio.ReadLineAsync(input);
        Assert.NotNull(line);
        Assert.Equal(AgentDispatcher.MaxLineBytes + 1, line.Length);
        Assert.Equal("{\"v\":1,\"op\":\"status\"}", await AgentStdio.ReadLineAsync(input));
        Assert.Null(await AgentStdio.ReadLineAsync(input));
    }

    [Theory]
    [InlineData("--cli project.info --conectar")]
    [InlineData("--cli --conectar project.info")]
    [InlineData("--conectar --cli project.info --args {}")]
    public void The_order_is_found_on_either_side_of_conectar(string line) =>
        Assert.Equal("project.info", AgentStdio.OrderOf(line.Split(' ')));

    [Theory]
    [InlineData("--cli --conectar")]
    [InlineData("--cli --conectar --simular")]
    [InlineData("--cli")]
    public void Without_an_order_the_command_line_is_refused(string line) =>
        Assert.Equal("bad_args", Assert.Throws<AgentException>(() => AgentStdio.OrderOf(line.Split(' '))).Code);

    [Fact]
    public void A_rehearsal_from_the_command_line_travels_in_the_request() =>
        Assert.Contains("\"dryRun\":true", AgentStdio.Request("component.add", null, confirm: false, dryRun: true), StringComparison.Ordinal);

    private static JsonElement Mcp(AgentFixture f, string line) =>
        JsonDocument.Parse(AgentStdio.McpAsync(f.Dispatcher, line, "1.2.3").GetAwaiter().GetResult()!).RootElement.Clone();

    [Fact]
    public void Initialize_answers_with_a_known_protocol_version_and_only_tools()
    {
        using var f = new AgentFixture();
        var result = Mcp(f, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{}}}""").GetProperty("result");
        Assert.Equal("2025-03-26", result.GetProperty("protocolVersion").GetString());
        Assert.Equal("unicomp", result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal(["tools"], result.GetProperty("capabilities").EnumerateObject().Select(p => p.Name));
        var other = Mcp(f, """{"jsonrpc":"2.0","id":"a","method":"initialize","params":{"protocolVersion":"1999-01-01"}}""");
        Assert.Equal("2025-06-18", other.GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal("a", other.GetProperty("id").GetString());
    }

    [Fact]
    public void There_is_one_tool_per_order_with_a_closed_schema()
    {
        using var f = new AgentFixture();
        var tools = Mcp(f, """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""").GetProperty("result").GetProperty("tools");
        Assert.Equal(AgentOrders.All.Select(AgentStdio.ToolName), tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()));
        Assert.All(tools.EnumerateArray(), t =>
        {
            Assert.Matches("^unicomp_[a-zA-Z_]+$", t.GetProperty("name").GetString()!);
            var schema = t.GetProperty("inputSchema");
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal("boolean", schema.GetProperty("properties").GetProperty("dryRun").GetProperty("type").GetString());
            Assert.Equal("boolean", schema.GetProperty("properties").GetProperty("confirm").GetProperty("type").GetString());
        });
    }

    [Fact]
    public void A_tool_call_runs_the_order_and_reports_its_failure_as_a_tool_error()
    {
        using var f = new AgentFixture();
        var done = Mcp(f, """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"unicomp_component_add","arguments":{"definition":"LED_5mm_Rojo","hole":"e10"}}}""").GetProperty("result");
        Assert.False(done.GetProperty("isError").GetBoolean());
        Assert.Single(f.Session.Views.Circuit.Components);
        string reference = JsonDocument.Parse(done.GetProperty("content")[0].GetProperty("text").GetString()!).RootElement.GetProperty("result").GetProperty("reference").GetString()!;

        string remove = """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"unicomp_component_remove","arguments":{"references":["REF"]EXTRA}}}""".Replace("REF", reference, StringComparison.Ordinal);
        var refused = Mcp(f, remove.Replace("EXTRA", "", StringComparison.Ordinal)).GetProperty("result");
        Assert.True(refused.GetProperty("isError").GetBoolean());
        Assert.Contains("confirmation_required", refused.GetProperty("content")[0].GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.False(Mcp(f, remove.Replace("EXTRA", ",\"dryRun\":true,\"confirm\":true", StringComparison.Ordinal)).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Single(f.Session.Views.Circuit.Components);
        Assert.False(Mcp(f, remove.Replace("EXTRA", ",\"confirm\":true", StringComparison.Ordinal)).GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Empty(f.Session.Views.Circuit.Components);
        Assert.Equal(["mcp", "mcp", "mcp", "mcp", "mcp", "mcp"], f.LogLines().Select(l => JsonDocument.Parse(l).RootElement.GetProperty("origin").GetString()));
    }

    [Theory]
    [InlineData("no es json", -32700)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"unicomp_shell_run"}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"file.save"}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"unicomp_status","arguments":[1]}}""", -32602)]
    public void Protocol_errors_use_the_json_rpc_codes(string line, int code)
    {
        using var f = new AgentFixture();
        Assert.Equal(code, Mcp(f, line).GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task The_server_answers_line_by_line_and_stays_quiet_on_notifications()
    {
        using var f = new AgentFixture();
        string input = string.Join('\n',
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            "",
            """{"jsonrpc":"2.0","id":2,"method":"ping"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"unicomp_status"}}""") + "\n";
        var output = new StringWriter { NewLine = "\n" };
        await AgentStdio.RunMcpAsync(f.Dispatcher, new StringReader(input), output, "1.2.3");
        string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Equal([1, 2, 3], lines.Select(l => JsonDocument.Parse(l).RootElement.GetProperty("id").GetInt32()));
    }

    [Fact]
    public async Task A_batch_of_lines_runs_in_order_on_one_session_and_reports_failure_in_the_exit_code()
    {
        using var f = new AgentFixture();
        string good = AgentStdio.Request("component.add", """{"definition":"LED_5mm_Rojo","hole":"e10"}""", confirm: false) + "\r\n\r\n" + AgentStdio.Request("status", null, confirm: false) + "\n";
        var output = new StringWriter { NewLine = "\n" };
        Assert.Equal(0, await AgentStdio.RunLinesAsync(f.Dispatcher, new StringReader(good), output));
        string[] lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal(1, JsonDocument.Parse(lines[1]).RootElement.GetProperty("result").GetProperty("components").GetInt32());

        string bad = AgentStdio.Request("shell.run", null, confirm: false) + "\n" + new string('x', AgentDispatcher.MaxLineBytes + 10) + "\n" + AgentStdio.Request("status", null, confirm: false);
        output = new StringWriter { NewLine = "\n" };
        Assert.Equal(2, await AgentStdio.RunLinesAsync(f.Dispatcher, new StringReader(bad), output));
        string[] codes = [.. output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => AgentFixture.Code(JsonDocument.Parse(l).RootElement))];
        Assert.Equal(["unknown_order", "bad_request", "ok"], codes);
        Assert.Equal("bad_args", Assert.Throws<AgentException>(() => AgentStdio.Request("status", "{mal", confirm: false)).Code);
    }
}
