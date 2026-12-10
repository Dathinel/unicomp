using Unicomp.App.Services;
using Unicomp.App.Services.Agent;
using Unicomp.Core.Agent;

namespace Unicomp.App.Tests.Agent;

[CollectionDefinition("Agent environment", DisableParallelization = true)]
public sealed class AgentEnvironmentCollection;

[Collection("Agent environment")]
public sealed class AgentMainTests
{
    [Fact]
    public async Task Mcp_connect_with_a_closed_gate_reports_gate_closed_without_loading_the_library()
    {
        string? previousData = Environment.GetEnvironmentVariable(AppDataPaths.OverrideVariable);
        string? previousToken = Environment.GetEnvironmentVariable(AgentPipe.TokenVariable);
        try
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
            Environment.SetEnvironmentVariable(AgentPipe.TokenVariable, AgentPipe.NewToken());
            using var output = new StreamWriter(new MemoryStream());
            var error = await Assert.ThrowsAsync<AgentException>(() => AgentMain.RunAsync(["--mcp", "--conectar"], output));
            Assert.Equal("gate_closed", error.Code);
        }
        finally
        {
            Environment.SetEnvironmentVariable(AppDataPaths.OverrideVariable, previousData);
            Environment.SetEnvironmentVariable(AgentPipe.TokenVariable, previousToken);
        }
    }
}
