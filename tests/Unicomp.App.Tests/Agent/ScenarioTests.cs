// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.App.Services.Agent;
using Unicomp.Core.Agent;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Tests.Agent;

public sealed class ScenarioTests : IDisposable
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
    private readonly string _root = Directory.CreateTempSubdirectory("unicomp-escenario-").FullName;
    private string Work => Path.Combine(_root, "salida con tilde á");
    private static string Scenarios => Path.Combine(AppContext.BaseDirectory, "escenarios");

    public static IEnumerable<object[]> Cases => Directory.EnumerateDirectories(Scenarios).Order(StringComparer.Ordinal).Select(path => new object[] { Path.GetFileName(path) });

    public void Dispose() => Directory.Delete(_root, true);

    private AgentHeadless Host()
    {
        Directory.CreateDirectory(Work);
        return new(Catalog, new AgentHeadlessOptions([Work]), Path.Combine(_root, "datos"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Agent_scenario_passes(string name)
    {
        using var host = Host();
        ScenarioResult result = await AgentScenario.RunAsync(host.Dispatcher, Path.Combine(Scenarios, name), Work);
        Assert.True(result.Ok, string.Join(Environment.NewLine, result.Differences));
        Assert.True(result.Steps > 0);
        using var json = JsonDocument.Parse(result.ToJson());
        Assert.Equal(name, json.RootElement.GetProperty("scenario").GetString());
        Assert.Equal(result.Steps, json.RootElement.GetProperty("steps").GetInt32());
        if (name == "seguridad")
        {
            Assert.False(File.Exists(Path.Combine(_root, "fuera.csv")));
            Assert.Equal(File.ReadAllText(Path.Combine(Work, "bom.csv")),
                JsonDocument.Parse(await host.Dispatcher.ExecuteAsync(AgentStdio.Request("export.bom", null, false), "prueba")).RootElement.GetProperty("result").GetProperty("text").GetString());
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Agent_scenario_passes_through_the_gate(string name)
    {
        using var host = Host();
        string pipe = AgentPipe.Prefix + Guid.NewGuid().ToString("N");
        string token = AgentPipe.NewToken();
        using var gate = AgentPipe.StartIfEnabled(true, new(pipe, AgentPipe.HashOf(token)),
            line => host.Dispatcher.ExecuteAsync(line, "puerta"), _ => { }, elevated: false);
        Assert.NotNull(gate);
        using var output = new StringWriter();
        Assert.Equal(0, await AgentPipe.ConnectScenarioAsync(pipe, token, Path.Combine(Scenarios, name), Work, output));
        using var result = JsonDocument.Parse(output.ToString());
        Assert.True(result.RootElement.GetProperty("ok").GetBoolean(), output.ToString());
        Assert.Empty(result.RootElement.GetProperty("differences").EnumerateArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Agent_reports_the_step_and_json_path_when_an_expectation_or_golden_number_changes(bool golden)
    {
        string scenario = Directory.CreateDirectory(Path.Combine(_root, "alterado")).FullName;
        string request;
        if (golden)
        {
            // El texto original sale de la orden, y se altera únicamente un número.
            using var original = Host();
            using var response = JsonDocument.Parse(await original.Dispatcher.ExecuteAsync(AgentStdio.Request("export.bom", null, false), "prueba"));
            string text = response.RootElement.GetProperty("result").GetProperty("text").GetString()!;
            Assert.Contains(";1;", text, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(scenario, "bom.csv"), text.Replace(";1;", ";2;", StringComparison.Ordinal));
            request = """{"v":1,"op":"export.bom","expect":{"text":{"golden":"bom.csv"}}}""";
        }
        else request = """{"v":1,"op":"status","expect":{"components":1}}""";
        File.WriteAllText(Path.Combine(scenario, "pasos.jsonl"), request);
        using var host = Host();
        ScenarioResult result = await AgentScenario.RunAsync(host.Dispatcher, scenario, Work);
        Assert.StartsWith(golden ? "paso 1: $.result.text " : "paso 1: $.result.components ", Assert.Single(result.Differences), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agent_rejects_a_golden_with_parent_traversal()
    {
        string scenario = Directory.CreateDirectory(Path.Combine(_root, "escape")).FullName;
        File.WriteAllText(Path.Combine(_root, "fuera.csv"), "secreto");
        File.WriteAllText(Path.Combine(scenario, "pasos.jsonl"), """{"v":1,"op":"export.bom","expect":{"text":{"golden":"../fuera.csv"}}}""");
        using var host = Host();
        ScenarioResult result = await AgentScenario.RunAsync(host.Dispatcher, scenario, Work);
        string difference = Assert.Single(result.Differences);
        Assert.StartsWith("paso 1: $.result.text oro rechazado:", difference, StringComparison.Ordinal);
        Assert.DoesNotContain("secreto", difference, StringComparison.Ordinal);
    }
}
