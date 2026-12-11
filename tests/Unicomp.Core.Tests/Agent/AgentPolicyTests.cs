// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Agent;

namespace Unicomp.Core.Tests.Agent;

public sealed class AgentPolicyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("unicomp-politica-").FullName;
    private readonly string _folder;
    private readonly string _outside;
    private readonly AgentPolicy _policy;

    public AgentPolicyTests()
    {
        _folder = Directory.CreateDirectory(Path.Combine(_root, "trabajo")).FullName;
        _outside = Directory.CreateDirectory(Path.Combine(_root, "fuera")).FullName;
        Directory.CreateDirectory(Path.Combine(_root, "trabajo-hermana"));
        _policy = new AgentPolicy([_folder], [Path.Combine(_folder, "datos")]);
    }

    public void Dispose()
    {
        // La unión se quita antes que su destino: borrar recursivo a través de ella vaciaría «fuera».
        string junction = Path.Combine(_folder, "union");
        if (Directory.Exists(junction)) Directory.Delete(junction);
        Directory.Delete(_root, true);
    }

    private string Reason(string path, params string[] extensions)
    {
        var ex = Assert.Throws<AgentException>(() => _policy.Resolve(path, extensions));
        Assert.Equal("path_not_allowed", ex.Code);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            ex.Detail!(w);
            w.WriteEndObject();
        }

        return System.Text.Json.JsonDocument.Parse(buffer.WrittenMemory).RootElement.GetProperty("reason").GetString()!;
    }

    [Fact]
    public void A_file_inside_the_folder_with_the_right_extension_is_allowed()
    {
        Assert.Equal(Path.Combine(_folder, "bom.csv"), _policy.Resolve(Path.Combine(_folder, "bom.csv"), ".csv"));
        Assert.Equal(Path.Combine(_folder, "sub", "a.SVG"), _policy.Resolve(_folder.Replace('\\', '/') + "/sub/a.SVG", ".svg"));
        Assert.Equal(Path.Combine(_folder, "x.csv"), _policy.Resolve(Path.Combine(_folder, "sub", "..", "x.csv"), ".csv"));
    }

    [Theory]
    [InlineData("", "outside")]
    [InlineData("bom.csv", "outside")]
    [InlineData(@"..\bom.csv", "outside")]
    [InlineData(@"\bom.csv", "outside")]
    [InlineData(@"C:bom.csv", "outside")]
    [InlineData(@"C:\Windows\System32\drivers\etc\hosts", "outside")]
    [InlineData(@"\\servidor\c$\bom.csv", "unc")]
    [InlineData(@"//servidor/c$/bom.csv", "unc")]
    [InlineData(@"\\?\C:\bom.csv", "device")]
    [InlineData(@"\\.\pipe\unicomp", "device")]
    [InlineData(@"\\.\C:\bom.csv", "device")]
    public void Paths_that_are_not_a_plain_drive_path_inside_the_folder_are_refused(string path, string reason) =>
        Assert.Equal(reason, Reason(path, ".csv"));

    [Theory]
    [InlineData(@"..\fuera\bom.csv", "outside")]
    [InlineData(@"..\..\bom.csv", "outside")]
    [InlineData(@"..\trabajo-hermana\bom.csv", "outside")]
    [InlineData(@"sub\..\..\fuera\bom.csv", "outside")]
    [InlineData(@"bom.csv:oculto", "device")]
    [InlineData(@"bom.csv::$DATA", "device")]
    [InlineData(@"CON.csv", "device")]
    [InlineData(@"nul", "device")]
    [InlineData(@"COM1.csv", "device")]
    [InlineData(@"sub\LPT1\bom.csv", "device")]
    [InlineData(@"bom.csv.", "device")]
    [InlineData(@"bom.csv ", "device")]
    [InlineData(@"sub.\bom.csv", "device")]
    [InlineData(@"bom.exe", "extension")]
    [InlineData(@"bom.csv.ps1", "extension")]
    [InlineData(@"bom", "extension")]
    [InlineData(@"datos\ajustes.csv", "denied")]
    [InlineData(@"DATOS\sub\x.csv", "denied")]
    [InlineData(@".git\config.csv", "denied")]
    [InlineData(@"repo\.GIT\hooks\x.csv", "denied")]
    public void Paths_below_the_folder_that_escape_or_hide_are_refused(string relative, string reason) =>
        Assert.Equal(reason, Reason(Path.Combine(_folder, relative), ".csv"));

    [Fact]
    public void The_folder_itself_and_no_folder_at_all_allow_nothing()
    {
        Assert.Equal("outside", Reason(_folder, ".csv"));
        var none = new AgentPolicy([]);
        Assert.Equal("path_not_allowed", Assert.Throws<AgentException>(() => none.Resolve(Path.Combine(_folder, "bom.csv"), ".csv")).Code);
    }

    private string Junction()
    {
        string junction = Path.Combine(_folder, "union");
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{_outside}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        mklink.WaitForExit();
        Assert.True(Directory.Exists(junction) && File.GetAttributes(junction).HasFlag(FileAttributes.ReparsePoint), "No se pudo crear la unión de prueba.");
        return junction;
    }

    [Fact]
    public void A_junction_inside_the_folder_does_not_lead_outside()
    {
        string junction = Junction();
        Assert.Equal("reparse", Reason(Path.Combine(junction, "bom.csv"), ".csv"));
        Assert.Equal("reparse", Reason(Path.Combine(junction, "sub", "bom.csv"), ".csv"));
        Assert.Throws<AgentException>(() => _policy.Write(Path.Combine(junction, "bom.csv"), "x"u8, overwrite: true));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_outside));
    }

    [Fact]
    public void Writing_creates_new_files_and_replaces_existing_ones_only_when_told()
    {
        string path = Path.Combine(_folder, "sub", "bom.csv");
        _policy.Write(path, "uno"u8, overwrite: false);
        Assert.Equal("uno", File.ReadAllText(path));
        Assert.Equal("confirmation_required", Assert.Throws<AgentException>(() => _policy.Write(path, "dos"u8, overwrite: false)).Code);
        Assert.Equal("uno", File.ReadAllText(path));
        _policy.Write(path, "dos"u8, overwrite: true);
        Assert.Equal("dos", File.ReadAllText(path));
        Assert.Equal(["bom.csv"], Directory.EnumerateFiles(Path.Combine(_folder, "sub")).Select(Path.GetFileName));
    }

    [Fact]
    public void A_failed_overwrite_leaves_the_previous_file_whole()
    {
        string path = Path.Combine(_folder, "bom.csv");
        File.WriteAllText(path, "anterior");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var ex = Assert.ThrowsAny<Exception>(() => _policy.Write(path, "nuevo"u8, overwrite: true));
            Assert.True(ex is IOException or UnauthorizedAccessException);
        }

        Assert.Equal("anterior", File.ReadAllText(path));
        Assert.Equal(["bom.csv"], Directory.EnumerateFiles(_folder).Select(Path.GetFileName));
    }

    [Fact]
    public void A_failure_before_the_move_preserves_the_file_and_removes_the_temporary()
    {
        string path = Path.Combine(_folder, "bom.csv");
        File.WriteAllText(path, "anterior");
        _policy.BeforeMove = () => throw new IOException("Fallo antes de mover.");
        Assert.Throws<IOException>(() => _policy.Write(path, "nuevo"u8, overwrite: true));
        Assert.Equal("anterior", File.ReadAllText(path));
        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_folder_replaced_by_a_junction_before_the_move_is_refused()
    {
        string folder = Directory.CreateDirectory(Path.Combine(_folder, "union")).FullName;
        string moved = Path.Combine(_folder, "original");
        string path = Path.Combine(folder, "bom.csv");
        File.WriteAllText(path, "anterior");
        _policy.BeforeMove = () =>
        {
            Directory.Move(folder, moved);
            Junction();
        };
        var ex = Assert.Throws<AgentException>(() => _policy.Write(path, "nuevo"u8, overwrite: true));
        Assert.Equal("path_not_allowed", ex.Code);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            ex.Detail!(writer);
            writer.WriteEndObject();
        }

        using var detail = System.Text.Json.JsonDocument.Parse(buffer.WrittenMemory);
        Assert.Equal("reparse", detail.RootElement.GetProperty("reason").GetString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_outside));
        Assert.Equal("anterior", File.ReadAllText(Path.Combine(moved, "bom.csv")));
    }

    [Fact]
    public void The_log_keeps_thirty_days_and_never_a_token()
    {
        string directory = Path.Combine(_root, "registro");
        Directory.CreateDirectory(directory);
        var time = new FixedTime(new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero));
        File.WriteAllText(Path.Combine(directory, "registro-20261101.jsonl"), "viejo\n");
        File.WriteAllText(Path.Combine(directory, "registro-20261120.jsonl"), "reciente\n");
        File.WriteAllText(Path.Combine(directory, "otra-cosa.txt"), "ajeno");
        var log = new AgentLog(directory, time);
        log.Append("puerta", "hello", System.Text.Json.JsonDocument.Parse("""{"token":"secreto-123"}""").RootElement, false, "ok", 1);
        Assert.Equal(["otra-cosa.txt", "registro-20261120.jsonl", "registro-20261209.jsonl"], Directory.EnumerateFiles(directory).Select(Path.GetFileName).Order());
        Assert.DoesNotContain("secreto-123", File.ReadAllText(Path.Combine(directory, "registro-20261209.jsonl")), StringComparison.Ordinal);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
