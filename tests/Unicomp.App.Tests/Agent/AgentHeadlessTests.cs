// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.App.Services.Agent;
using Unicomp.App.Services.Shortcuts;
using Unicomp.Core.Agent;
using Unicomp.Core.Catalog;

namespace Unicomp.App.Tests.Agent;

public sealed class AgentHeadlessTests : IDisposable
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
    private readonly string _root = Directory.CreateTempSubdirectory("unicomp-sinventana-").FullName;
    private string Data => Path.Combine(_root, "datos");
    private string Work => Path.Combine(_root, "trabajo");

    public void Dispose() => Directory.Delete(_root, true);

    private static JsonElement Send(AgentHeadless host, string op, string args = "{}", bool confirm = false) =>
        JsonDocument.Parse(host.Dispatcher.ExecuteAsync(AgentStdio.Request(op, args, confirm), "prueba").GetAwaiter().GetResult()).RootElement.Clone();

    private static string Code(JsonElement r) => r.GetProperty("ok").GetBoolean() ? "ok" : r.GetProperty("error").GetProperty("code").GetString()!;

    private string Json(string name) => Path.Combine(Work, name).Replace("\\", "\\\\", StringComparison.Ordinal);

    public static IEnumerable<object[]> NonOrderShortcuts => ShortcutCatalog.All
        .Where(shortcut => AgentOrders.All.All(order => order.Name != shortcut.Id))
        .Select(shortcut => new object[] { shortcut.Id });

    [Theory]
    [MemberData(nameof(NonOrderShortcuts))]
    public void A_shortcut_outside_the_order_table_cannot_run(string id)
    {
        using var host = new AgentHeadless(Catalog, new AgentHeadlessOptions([]), Data);
        Assert.Equal("unknown_order", Code(Send(host, id)));
    }

    [Fact]
    public void Without_a_folder_no_file_is_read_or_written_and_the_log_goes_to_the_data_folder()
    {
        using var host = new AgentHeadless(Catalog, new AgentHeadlessOptions([]), Data);
        Assert.Equal("ok", Code(Send(host, "component.add", """{"definition":"LED_5mm_Rojo","hole":"e10"}""")));
        Assert.Equal("path_not_allowed", Code(Send(host, "export.bom", $$"""{"path":"{{Json("bom.csv")}}"}""")));
        Assert.False(Directory.Exists(Work));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(Data, "agente"), "registro-*.jsonl"));
    }

    [Fact]
    public void The_data_folder_is_never_writable_even_when_it_is_authorized()
    {
        using var host = new AgentHeadless(Catalog, new AgentHeadlessOptions([_root]), Data);
        string inside = Path.Combine(Data, "ajustes.csv").Replace("\\", "\\\\", StringComparison.Ordinal);
        var refused = Send(host, "export.bom", $$"""{"path":"{{inside}}"}""");
        Assert.Equal("path_not_allowed", Code(refused));
        Assert.Equal("denied", refused.GetProperty("error").GetProperty("detail").GetProperty("reason").GetString());
        Assert.Equal("ok", Code(Send(host, "export.bom", $$"""{"path":"{{Json("bom.csv")}}"}""")));
        Assert.True(File.Exists(Path.Combine(Work, "bom.csv")));
    }

    [Fact]
    public void Overwriting_is_allowed_only_to_whoever_launched_the_process_with_confirm()
    {
        Directory.CreateDirectory(Work);
        File.WriteAllText(Path.Combine(Work, "bom.csv"), "mío");
        string args = $$"""{"path":"{{Json("bom.csv")}}"}""";
        using (var plain = new AgentHeadless(Catalog, new AgentHeadlessOptions([Work]), Data))
        {
            Assert.Equal("confirmation_required", Code(Send(plain, "export.bom", args)));
            Assert.Equal("confirmation_denied", Code(Send(plain, "export.bom", args, confirm: true)));
        }

        Assert.Equal("mío", File.ReadAllText(Path.Combine(Work, "bom.csv")));
        using var confirmed = new AgentHeadless(Catalog, new AgentHeadlessOptions([Work], Confirm: true), Data);
        Assert.Equal("ok", Code(Send(confirmed, "export.bom", args, confirm: true)));
        Assert.NotEqual("mío", File.ReadAllText(Path.Combine(Work, "bom.csv")));
    }

    [Fact]
    public void A_dry_run_process_changes_nothing()
    {
        using var host = new AgentHeadless(Catalog, new AgentHeadlessOptions([Work], DryRun: true), Data);
        Assert.Equal("ok", Code(Send(host, "component.add", """{"definition":"LED_5mm_Rojo","hole":"e10"}""")));
        Assert.Equal("ok", Code(Send(host, "export.bom", $$"""{"path":"{{Json("bom.csv")}}"}""")));
        Assert.Equal(1, Send(host, "status").GetProperty("result").GetProperty("components").GetInt32());
        Assert.False(Directory.Exists(Work));
    }
}
