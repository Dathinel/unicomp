namespace Unicomp.Core.Tests.Agent;

public class AgentFilesTests
{
    [Theory]
    [InlineData("export.schematic", "svg", "<svg")]
    [InlineData("export.spice", "cir", ".end")]
    [InlineData("export.measurements", "csv", ";")]
    public void Exports_return_text_and_write_only_inside_the_allowed_folder(string order, string extension, string marker)
    {
        using var f = new AgentFixture();
        var response = f.Send(order);
        Assert.Equal("ok", AgentFixture.Code(response));
        string text = response.GetProperty("result").GetProperty("text").GetString()!;
        Assert.Contains(marker, text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(64, response.GetProperty("result").GetProperty("sha256").GetString()!.Length);
        string args = $$"""{"path":"{{f.PathOf("salida." + extension)}}"}""";
        Assert.Equal("ok", AgentFixture.Code(f.Send(order, args)));
        Assert.Equal(text, File.ReadAllText(Path.Combine(f.Folder, "salida." + extension)));
        string outside = Path.Combine(f.Outside, "fuera." + extension).Replace("\\", "\\\\", StringComparison.Ordinal);
        Assert.Equal("path_not_allowed", AgentFixture.Code(f.Send(order, $$"""{"path":"{{outside}}"}""")));
        Assert.False(File.Exists(Path.Combine(f.Outside, "fuera." + extension)));
    }

    [Theory]
    [InlineData("project.new")]
    [InlineData("project.open")]
    public void New_and_open_require_host_permission_to_discard_changes(string order)
    {
        using var f = new AgentFixture { HasChanges = true };
        string args = order == "project.new" ? "{\"board\":\"400\"}" : $$"""{"path":"{{f.PathOf("montaje.unicomp")}}"}""";
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send(order, args)));
        Assert.Empty(f.Opened);
        Assert.Empty(f.Created);
        Assert.Empty(f.Asked);
        Assert.Equal("confirmation_denied", AgentFixture.Code(f.Send(order, args, ",\"confirm\":true")));
        Assert.Empty(f.Opened);
        Assert.Empty(f.Created);
        f.Authorize = true;
        Assert.Equal("ok", AgentFixture.Code(f.Send(order, args, ",\"confirm\":true")));
        Assert.Equal(order == "project.new" ? 1 : 0, f.Created.Count);
        Assert.Equal(order == "project.open" ? 1 : 0, f.Opened.Count);
        if (order == "project.new") Assert.Equal("400", Assert.Single(f.Created));
        else Assert.Equal(Path.Combine(f.Folder, "montaje.unicomp"), Assert.Single(f.Opened));
    }

    [Theory]
    [InlineData("export.schematic", "svg")]
    [InlineData("export.spice", "cir")]
    [InlineData("export.measurements", "csv")]
    public void Exports_dryRun_and_overwrite_leave_existing_files_intact_without_permission(string order, string extension)
    {
        using var f = new AgentFixture();
        string path = Path.Combine(f.Folder, "salida." + extension);
        string args = $$"""{"path":"{{f.PathOf("salida." + extension)}}"}""";
        var dry = f.Send(order, args, ",\"dryRun\":true").GetProperty("result");
        Assert.True(dry.GetProperty("wouldWrite").GetBoolean());
        Assert.False(dry.GetProperty("exists").GetBoolean());
        Assert.False(File.Exists(path));
        File.WriteAllText(path, "original");
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send(order, args)));
        Assert.Equal("confirmation_denied", AgentFixture.Code(f.Send(order, args, ",\"confirm\":true")));
        Assert.Equal("ok", AgentFixture.Code(f.Send(order, args, ",\"confirm\":true,\"dryRun\":true")));
        Assert.Equal("original", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("project.new", "{\"board\":\"830\"}")]
    [InlineData("project.open", null)]
    [InlineData("project.save", null)]
    public void Document_dryRun_validates_without_calling_the_host(string order, string? args)
    {
        using var f = new AgentFixture();
        args ??= $$"""{"path":"{{f.PathOf("montaje.unicompdir")}}"}""";
        Assert.Equal("ok", AgentFixture.Code(f.Send(order, args, ",\"dryRun\":true")));
        Assert.Empty(f.Created);
        Assert.Empty(f.Opened);
        Assert.Empty(f.Saved);
        if (order != "project.new") Assert.Equal("path_not_allowed", AgentFixture.Code(f.Send(order, """{"path":"C:\\fuera.unicomp"}""", ",\"dryRun\":true")));
        else Assert.Equal("bad_args", AgentFixture.Code(f.Send(order, """{"board":"999"}""", ",\"dryRun\":true")));
    }

    [Fact]
    public void Project_save_authorizes_overwrite_except_for_the_current_document()
    {
        using var f = new AgentFixture();
        string path = Path.Combine(f.Folder, "montaje.unicomp");
        File.WriteAllText(path, "original");
        string args = $$"""{"path":"{{f.PathOf("montaje.unicomp")}}"}""";
        Assert.Equal("confirmation_required", AgentFixture.Code(f.Send("project.save", args)));
        Assert.Empty(f.Saved);
        Assert.Equal("confirmation_denied", AgentFixture.Code(f.Send("project.save", args, ",\"confirm\":true")));
        Assert.Empty(f.Saved);
        f.Authorize = true;
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.save", args, ",\"confirm\":true")));
        Assert.Equal(path, Assert.Single(f.Saved));
        f.Authorize = false;
        f.DocumentPath = path;
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.save", args)));
        Assert.Equal("ok", AgentFixture.Code(f.Send("project.save")));
        Assert.Null(f.Saved[^1]);
        Assert.Equal("original", File.ReadAllText(path));
    }
}
