// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Tests.Agent;

public class AgentFilesTests
{
    [Fact]
    public void Report_contains_the_document_data_using_the_menu_writer()
    {
        using var f = new AgentFixture();
        f.Send("project.setInfo", """{"name":"Mi <informe>","student":"Daniel","subject":"Circuitos","notes":"Una & otra","date":"2026-12-10"}""");
        var result = f.Send("export.report").GetProperty("result");
        string text = result.GetProperty("text").GetString()!;
        Assert.Contains("Mi &lt;informe&gt;", text, StringComparison.Ordinal);
        Assert.Contains("Daniel", text, StringComparison.Ordinal);
        Assert.Contains("Una &amp; otra", text, StringComparison.Ordinal);
        Assert.Equal(Unicomp.Core.Report.ReportWriter.ToHtml(Unicomp.Core.Report.ReportModel.From(f.Session)), text);
    }

    [Theory]
    [InlineData("export.report", "html", "<!DOCTYPE html>")]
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
    [InlineData("export.report", "html")]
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

    [Theory]
    [InlineData("project.new")]
    [InlineData("project.open")]
    public void Document_dryRun_describes_the_action_and_preserves_document_and_disk(string order)
    {
        using var f = new AgentFixture { HasChanges = true };
        f.DocumentPath = Path.Combine(f.Folder, "actual.unicomp");
        f.Dispatcher.OpenedPath = f.DocumentPath;
        string before = f.Fingerprint();
        long revision = f.Session.Revision;
        string[] files = Directory.GetFileSystemEntries(f.Folder);
        string args = order == "project.new" ? "{}" : $$"""{"path":"{{f.PathOf("no-existe/montaje.unicompdir")}}"}""";
        var response = f.Send(order, args, ",\"dryRun\":true,\"confirm\":true");
        Assert.Equal("ok", AgentFixture.Code(response));
        var result = response.GetProperty("result");
        Assert.True(result.GetProperty(order == "project.new" ? "wouldCreate" : "wouldOpen").GetBoolean());
        Assert.True(result.GetProperty("wouldDiscardChanges").GetBoolean());
        if (order == "project.new") Assert.Equal("830", result.GetProperty("board").GetString());
        else Assert.Equal(Path.Combine(f.Folder, "no-existe", "montaje.unicompdir"), result.GetProperty("path").GetString());
        Assert.Equal(before, f.Fingerprint());
        Assert.Equal(revision, f.Session.Revision);
        Assert.Equal(files, Directory.GetFileSystemEntries(f.Folder));
        Assert.Equal(f.DocumentPath, f.Dispatcher.OpenedPath);
        Assert.Empty(f.Created);
        Assert.Empty(f.Opened);
        Assert.Empty(f.Asked);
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
