// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Catalog;
using Unicomp.Core.Collab;
using Unicomp.Core.Geometry;
using Unicomp.Core.Meshes;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public sealed class ProjectAssetsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-texturas-" + Guid.NewGuid().ToString("N"));
    internal static byte[] Png => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLttAAAAABJRU5ErkJggg==");
    internal static byte[] Hdr => [.. Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 1 +X 1\n"), 0, 128, 0, 129];
    private static Assembly Textured()
    {
        var a = new Assembly { Lighting = new() { Hdri = Hdr } };
        a.Mechanics.PartDefinitions.Add(new() { Id = "pieza", Surface = new() { ColorTexture = Png, NormalTexture = Png, MetallicRoughnessTexture = Png, EmissionTexture = Png } });
        return a;
    }
    private static byte[] Save(Assembly a)
    {
        using var stream = new MemoryStream(); UnicompFile.Save(stream, a, null); return stream.ToArray();
    }
    private static List<KeyValuePair<string, byte[]>> Entries(byte[] zip) => UnicompFile.ReadAll(new MemoryStream(zip));
    private static Assembly Load(IEnumerable<KeyValuePair<string, byte[]>> entries)
    {
        using var stream = new MemoryStream(); UnicompFile.WriteZip(stream, entries); stream.Position = 0; return UnicompFile.Load(stream);
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    [Fact]
    public void Las_texturas_PNG_se_guardan_sin_comprimir()
    {
        using var stream = new MemoryStream();
        UnicompFile.WriteZip(stream, [new(ProjectAssets.Folder + "relleno.png", new byte[4096]), new("montaje.json", "{}"u8.ToArray())]);
        stream.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
        var entry = zip.GetEntry(ProjectAssets.Folder + "relleno.png")!;
        Assert.Equal(entry.Length, entry.CompressedLength);
    }

    [Fact]
    public void Textures_and_hdri_are_stored_as_content_addressed_files()
    {
        var a = Textured(); var entries = Entries(Save(a));
        string png = "texturas/" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Png)) + ".png";
        string hdr = "texturas/" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Hdr)) + ".hdr";
        Assert.Equal(Png, entries.Single(e => e.Key == png).Value);
        Assert.Equal(Hdr, entries.Single(e => e.Key == hdr).Value);
        string json = Encoding.UTF8.GetString(entries.Single(e => e.Key == "montaje.json").Value);
        Assert.Contains(png, json, StringComparison.Ordinal); Assert.Contains(hdr, json, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Png), json, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Hdr), json, StringComparison.Ordinal);
        Assert.Null(a.Mechanics.PartDefinitions[0].Surface!.ColorTexture); Assert.Null(a.Lighting!.Hdri);
        var read = Load(entries);
        Assert.Equal(Png, read.Mechanics.PartDefinitions[0].Surface!.Resolve(read.Mechanics.Files).EmissionTexture);
        Assert.Equal(Hdr, read.Lighting!.Resolve(read.Mechanics.Files).Hdri);
    }

    private static string Legacy()
    {
        var root = JsonNode.Parse(AssemblyJson.Write(Textured()))!;
        root["version"] = 5;
        var surface = root["mechanics"]!["partDefinitions"]![0]!["surface"]!.AsObject();
        foreach (string key in new[] { "colorTexture", "normalTexture", "metallicRoughnessTexture", "emissionTexture" })
        { surface.Remove(key + "File"); surface[key] = Convert.ToBase64String(Png); }
        root["lighting"]!.AsObject().Remove("hdriFile"); root["lighting"]!["hdri"] = Convert.ToBase64String(Hdr);
        return root.ToJsonString();
    }

    [Fact]
    public void Opening_a_v5_migrates_base64_in_archives_folders_and_history()
    {
        var entries = new List<KeyValuePair<string, byte[]>> { new("montaje.json", Encoding.UTF8.GetBytes(Legacy())) };
        var a = Load(entries);
        Assert.Equal(6, a.Version); Assert.Equal(2, a.Mechanics.Files.Count);
        Assert.Equal(Png, a.Mechanics.PartDefinitions[0].Surface!.Resolve(a.Mechanics.Files).NormalTexture);
        Assert.Equal(Hdr, a.Lighting!.Resolve(a.Mechanics.Files).Hdri);
        UnicompFolder.Write(_root, entries);
        var folder = UnicompFolder.Load(_root);
        Assert.Equal(Save(a), Save(folder));
        using var zip = new MemoryStream(); UnicompFile.WriteZip(zip, entries);
        var snapshot = ProjectSnapshot.FromZip(zip.ToArray());
        Assert.Equal(2, snapshot.Assembly.Mechanics.Files.Count);
        Assert.DoesNotContain(Convert.ToBase64String(Png), AssemblyJson.Write(a), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("colorTexture", "no-base64", 5)]
    [InlineData("colorTexture", "AQID", 5)]
    [InlineData("colorTexture", null, 6)]
    [InlineData("hdri", "AQID", 5)]
    [InlineData("hdri", null, 6)]
    public void Migration_validates_bytes_and_v6_rejects_legacy_keys(string key, string? value, int version)
    {
        var root = JsonNode.Parse(AssemblyJson.Write(Textured()))!; root["version"] = version;
        var owner = key == "hdri" ? root["lighting"]! : root["mechanics"]!["partDefinitions"]![0]!["surface"]!;
        owner[key] = value;
        Assert.Throws<JsonException>(() => AssemblyJson.Read(root.ToJsonString()));
    }

    [Fact]
    public void Assets_over_eight_megabytes_are_rejected_before_loading()
    {
        byte[] huge = new byte[ProjectAssets.MaxBytes + 1]; Png.CopyTo(huge, 0);
        Assert.Throws<InvalidDataException>(() => ProjectAssets.Add([], huge, "png"));
        Assert.Throws<InvalidDataException>(() => ProjectAssets.Add([], huge, "hdr"));
        var root = JsonNode.Parse(Legacy())!;
        root["mechanics"]!["partDefinitions"]![0]!["surface"]!["colorTexture"] = Convert.ToBase64String(huge);
        Assert.Throws<JsonException>(() => AssemblyJson.Read(root.ToJsonString()));
        var entries = Entries(Save(Textured()));
        entries.Add(new(ProjectAssets.Name(huge, "png"), huge));
        Assert.Throws<InvalidDataException>(() => Load(entries));
    }

    [Fact]
    public void Texture_zip_folder_zip_is_identical_and_removes_unused_assets()
    {
        var a = Textured(); byte[] zip = Save(a);
        UnicompFolder.FromZip(new MemoryStream(zip), _root);
        using var back = new MemoryStream(); UnicompFolder.ToZip(_root, back); Assert.Equal(zip, back.ToArray());
        Assert.Contains("*.hdr binary", File.ReadAllText(Path.Combine(_root, ".gitattributes")), StringComparison.Ordinal);
        var index = JsonNode.Parse(File.ReadAllText(Path.Combine(_root, UnicompFolder.IndexFile)))!.AsObject();
        index.Remove("huellas"); File.WriteAllText(Path.Combine(_root, UnicompFolder.IndexFile), index.ToJsonString());
        Assert.Equal(2, UnicompFolder.Load(_root).Mechanics.Files.Count);
        a.Mechanics.PartDefinitions[0].Surface = null; a.Lighting = null;
        UnicompFolder.Save(_root, a, null);
        Assert.False(Directory.Exists(Path.Combine(_root, "texturas")));
    }

    [Theory]
    [InlineData("../x.png")]
    [InlineData("C:/x.png")]
    [InlineData("texturas/ABC.png")]
    [InlineData("texturas/CON.png")]
    [InlineData("texturas/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.png\n")]
    public void Hostile_asset_references_are_rejected(string file)
    {
        var root = JsonNode.Parse(AssemblyJson.Write(Textured()))!;
        root["mechanics"]!["partDefinitions"]![0]!["surface"]!["colorTextureFile"] = file;
        Assert.Throws<JsonException>(() => AssemblyJson.Read(root.ToJsonString()));
        root = JsonNode.Parse(AssemblyJson.Write(Textured()))!; root["lighting"]!["hdriFile"] = file;
        Assert.Throws<JsonException>(() => AssemblyJson.Read(root.ToJsonString()));
    }

    [Fact]
    public void Mismatched_hashes_are_rejected_and_unrecognized_names_are_ignored()
    {
        var entries = Entries(Save(Textured()));
        var texture = entries.Single(e => e.Key.EndsWith(".png", StringComparison.Ordinal));
        texture.Value[^1] ^= 1;
        var error = Assert.Throws<InvalidDataException>(() => Load(entries));
        Assert.Contains(texture.Key, error.Message, StringComparison.Ordinal);
        entries = Entries(Save(Textured())); entries.Add(new("texturas/CON.png", [1, 2, 3]));
        Assert.Equal(2, Load(entries).Mechanics.Files.Count);
    }

    [Fact]
    public void Missing_textures_open_untextured_only_after_confirming_folder_mismatches()
    {
        var entries = Entries(Save(Textured()));
        string file = ProjectAssets.Name(Png, "png"); entries.RemoveAll(e => e.Key == file);
        var a = Load(entries);
        Assert.Null(a.Mechanics.PartDefinitions[0].Surface!.Resolve(a.Mechanics.Files).ColorTexture);
        Assert.Contains(ProjectMerge.Check(new(a, new Dictionary<string, byte[]>()), TestCatalog.Create()), p => p.Message.Contains(file, StringComparison.Ordinal));
        UnicompFolder.FromZip(new MemoryStream(Save(Textured())), _root);
        File.Delete(Path.Combine(_root, file));
        Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Load(_root));
        using var accepted = UnicompFolder.OpenAsZip(_root, acceptDisk: true);
        var folder = UnicompFile.Load(accepted);
        Assert.False(folder.Mechanics.Files.ContainsKey(file));
        Assert.Null(folder.Mechanics.PartDefinitions[0].Surface!.Resolve(folder.Mechanics.Files).ColorTexture);
    }

    [Fact]
    public void Undo_preserves_texture_bytes_and_small_snapshots()
    {
        var views = new CircuitViews(TestCatalog.Create());
        byte[] bytes = new byte[1 << 20]; Png.CopyTo(bytes, 0);
        views.EditCad("pieza", () => views.Assembly.Mechanics.PartDefinitions.Add(new() { Id = "pieza", Surface = new PbrSurface { ColorTexture = bytes }.Intern(views.Assembly.Mechanics.Files) }));
        string file = views.Assembly.Mechanics.PartDefinitions[0].Surface!.ColorTextureFile!;
        views.EditCad("material", () => views.Assembly.Mechanics.PartDefinitions[0].Surface = new PbrSurface { ColorTexture = Png }.Intern(views.Assembly.Mechanics.Files));
        views.Undo();
        var a = views.Assembly;
        Assert.Same(bytes, a.Mechanics.Files[file]);
        Assert.Same(bytes, a.Mechanics.PartDefinitions[0].Surface!.Resolve(a.Mechanics.Files).ColorTexture);
        Assert.True(AssemblyJson.Write(a).Length < 15000);
        views.Redo(); Assert.Equal(Png, views.Assembly.Mechanics.PartDefinitions[0].Surface!.Resolve(a.Mechanics.Files).ColorTexture);
    }

    [Fact]
    public void Different_branch_textures_merge_without_asset_conflicts()
    {
        var original = new Assembly();
        original.Mechanics.PartDefinitions.Add(new() { Id = "primera" }); original.Mechanics.PartDefinitions.Add(new() { Id = "segunda" });
        var mine = AssemblyJson.Read(AssemblyJson.Write(original)); var theirs = AssemblyJson.Read(AssemblyJson.Write(original));
        mine.Mechanics.PartDefinitions[0].Surface = new PbrSurface { ColorTexture = Png }.Intern(mine.Mechanics.Files);
        byte[] other = [.. Png, 0];
        theirs.Mechanics.PartDefinitions[1].Surface = new PbrSurface { ColorTexture = other }.Intern(theirs.Mechanics.Files);
        var merge = new ProjectMerge(new(original, new Dictionary<string, byte[]>()), new(mine, new Dictionary<string, byte[]>()), new(theirs, new Dictionary<string, byte[]>()), TestCatalog.Create());
        Assert.Empty(merge.AssetConflicts); Assert.Empty(merge.Document.Conflicts);
        var a = Assert.IsType<ProjectSnapshot>(merge.Snapshot).Assembly;
        Assert.Equal(2, a.Mechanics.Files.Count);
        Assert.Equal(Png, a.Mechanics.PartDefinitions.Single(p => p.Id == "primera").Surface!.Resolve(a.Mechanics.Files).ColorTexture);
        Assert.Equal(other, a.Mechanics.PartDefinitions.Single(p => p.Id == "segunda").Surface!.Resolve(a.Mechanics.Files).ColorTexture);
    }

    [Fact]
    public void Two_parts_share_one_texture_entry()
    {
        var a = Textured(); a.Mechanics.PartDefinitions.Add(new() { Id = "otra", Surface = new() { ColorTexture = Png } });
        Assert.Single(Entries(Save(a)), e => e.Key.EndsWith(".png", StringComparison.Ordinal));
        Assert.Same(a.Mechanics.PartDefinitions[0].Surface!.Resolve(a.Mechanics.Files).ColorTexture, a.Mechanics.PartDefinitions[1].Surface!.Resolve(a.Mechanics.Files).ColorTexture);
    }

    [Fact]
    public void Blender_writes_an_hdri_file_without_base64_in_lighting_json()
    {
        Directory.CreateDirectory(_root);
        var a = Textured(); _ = Save(a);
        BlenderBridge.PrepareRender("ausente.exe", _root, "escena.glb", "render.png", 64, 64, a.Lighting!.Resolve(a.Mechanics.Files));
        Assert.Equal(Hdr, File.ReadAllBytes(Path.Combine(_root, "ambiente.hdr")));
        string json = File.ReadAllText(Path.Combine(_root, "luces.json"));
        Assert.DoesNotContain(Convert.ToBase64String(Hdr), json, StringComparison.Ordinal);
        Assert.Equal(Path.Combine(_root, "ambiente.hdr"), JsonNode.Parse(json)!["hdriFile"]!.GetValue<string>());
    }

    [Fact]
    public void OwnParts_packages_textures_and_resolves_them_when_reopened()
    {
        var a = Textured(); _ = Save(a);
        var mesh = new SolidMesh([0, 0, 0, 10, 0, 0, 0, 10, 0], [0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 1, 2], [1]);
        string own = OwnParts.Save(_root, "mi-pieza", a.Mechanics.PartDefinitions[0], mesh, [1], Png, files: a.Mechanics.Files);
        var read = OwnParts.Load(own);
        Assert.Equal(Png, read.Mechanics.PartDefinitions[0].Surface!.Resolve(read.Mechanics.Files).ColorTexture);
        Assert.Equal(Png, GlbReader.Read(Path.Combine(own, "modelo.glb")).Materials[0].Surface!.ColorTexture);
        string archive = Path.Combine(_root, "pieza.paquete"); OwnParts.Export(own, archive);
        Assert.Contains(Entries(File.ReadAllBytes(archive)), e => e.Key == ProjectAssets.Name(Png, "png"));
        Assert.DoesNotContain(Convert.ToBase64String(Png), File.ReadAllText(Path.Combine(own, "pieza.json")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("texturas")]
    [InlineData("mecanica")]
    [InlineData("cad")]
    [InlineData("anim")]
    [InlineData("texturas/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.png")]
    [InlineData("unicomp.json")]
    public void ProjectFolder_rejects_owned_links_on_read_and_write(string relative)
    {
        string folder = Path.Combine(_root, "montaje.unicompdir"), outside = Path.Combine(_root, "fuera");
        UnicompFolder.Save(folder, Textured(), null); Directory.CreateDirectory(outside);
        string link = Path.Combine(folder, relative);
        if (Directory.Exists(link)) Directory.Move(link, Path.Combine(outside, "anterior"));
        if (File.Exists(link)) File.Move(link, Path.Combine(outside, "anterior.json"));
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        string marker = Path.Combine(outside, "no-tocar"); File.WriteAllText(marker, "original");
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
            { CreateNoWindow = true, UseShellExecute = false })!;
        process.WaitForExit(); Assert.Equal(0, process.ExitCode);
        try
        {
            Assert.Throws<InvalidDataException>(() => UnicompFolder.Load(folder));
            Assert.Throws<InvalidDataException>(() => UnicompFolder.Save(folder, Textured(), null));
            Assert.Equal("original", File.ReadAllText(marker));
        }
        finally { Directory.Delete(link); }
    }
}
