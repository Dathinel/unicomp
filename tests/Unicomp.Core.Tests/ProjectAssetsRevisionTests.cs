// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Unicomp.Core.Collab;
using Unicomp.Core.Meshes;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public sealed class ProjectAssetsRevisionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-v6-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private static Assembly Textured()
    {
        var assembly = new Assembly { Lighting = new() { Hdri = ProjectAssetsTests.Hdr } };
        assembly.Mechanics.PartDefinitions.Add(new() { Id = "A", Surface = new PbrSurface { ColorTexture = ProjectAssetsTests.Png }.Intern(assembly.Mechanics.Files) });
        assembly.Mechanics.PartDefinitions.Add(new() { Id = "B" });
        return assembly;
    }

    [Fact]
    public void Missing_inventory_texture_requires_confirmation_and_late_arrival_survives_save()
    {
        var assembly = Textured();
        UnicompFolder.Save(_root, assembly, null);
        string file = assembly.Mechanics.PartDefinitions[0].Surface!.ColorTextureFile!;
        File.Delete(Path.Combine(_root, file));
        Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Read(_root));
        using var accepted = UnicompFolder.OpenAsZip(_root, acceptDisk: true);
        var incomplete = UnicompFile.Load(accepted);
        File.WriteAllBytes(Path.Combine(_root, file), ProjectAssetsTests.Png);
        UnicompFolder.Save(_root, incomplete, null);
        Assert.Equal(ProjectAssetsTests.Png, File.ReadAllBytes(Path.Combine(_root, file)));
        Assert.Equal(ProjectAssetsTests.Png, UnicompFolder.Load(_root).Mechanics.Files[file]);
    }

    [Fact]
    public void Saving_with_an_absent_referenced_asset_keeps_the_inventory_discrepancy()
    {
        var assembly = Textured();
        UnicompFolder.Save(_root, assembly, null);
        string file = assembly.Lighting!.HdriFile!;
        File.Delete(Path.Combine(_root, file));
        assembly.Mechanics.Files.Remove(file);
        UnicompFolder.Save(_root, assembly, null);
        Assert.Throws<ProjectMismatchException>(() => UnicompFolder.Read(_root));
        File.WriteAllBytes(Path.Combine(_root, file), ProjectAssetsTests.Hdr);
        Assert.Equal(ProjectAssetsTests.Hdr, UnicompFolder.Load(_root).Mechanics.Files[file]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Merge_keeps_a_texture_reused_by_the_other_branch_including_working(bool withWorking)
    {
        var original = Textured();
        var mine = AssemblyJson.Read(AssemblyJson.Write(original));
        var theirs = AssemblyJson.Read(AssemblyJson.Write(original));
        foreach (var pair in original.Mechanics.Files) theirs.Mechanics.Files.Add(pair.Key, pair.Value);
        mine.Mechanics.PartDefinitions[0].Surface = new PbrSurface { ColorTexture = [.. ProjectAssetsTests.Png, 0] }.Intern(mine.Mechanics.Files);
        theirs.Mechanics.PartDefinitions[1].Surface = theirs.Mechanics.PartDefinitions[0].Surface;
        mine.Lighting = null;
        var working = AssemblyJson.Read(AssemblyJson.Write(mine));
        working.Mechanics.PartDefinitions[1].Surface = theirs.Mechanics.PartDefinitions[1].Surface;
        foreach (var pair in mine.Mechanics.Files) working.Mechanics.Files.Add(pair.Key, pair.Value);
        static ProjectSnapshot Snapshot(Assembly value) => new(value, new Dictionary<string, byte[]>());
        var merge = new ProjectMerge(Snapshot(original), Snapshot(mine), Snapshot(theirs), TestCatalog.Create(), working: withWorking ? Snapshot(working) : null);
        Assert.Empty(merge.Document.Conflicts);
        Assert.Empty(merge.AssetConflicts);
        Assert.DoesNotContain(merge.Problems, p => p.Id.StartsWith("textura:", StringComparison.Ordinal));
        var result = Assert.IsType<ProjectSnapshot>(merge.Snapshot).Assembly;
        Assert.Equal(ProjectAssetsTests.Png, result.Mechanics.PartDefinitions.Single(p => p.Id == "B").Surface!.Resolve(result.Mechanics.Files).ColorTexture);
        Assert.Equal(mine.Mechanics.PartDefinitions[0].Surface!.ColorTextureFile, result.Mechanics.PartDefinitions.Single(p => p.Id == "A").Surface!.ColorTextureFile);
        using var saved = new MemoryStream();
        UnicompFile.Save(saved, result, null);
        saved.Position = 0;
        Assert.Equal(ProjectAssetsTests.Png, UnicompFile.Load(saved).Mechanics.PartDefinitions.Single(p => p.Id == "B").Surface!.Resolve(result.Mechanics.Files).ColorTexture);
    }

    [Fact]
    public void Repeated_asset_names_reuse_the_digest_by_array_identity()
    {
        byte[] bytes = new byte[1 << 20];
        ProjectAssetsTests.Png.CopyTo(bytes, 0);
        string expected = ProjectAssets.Name(bytes, "png");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) Assert.Equal(expected, ProjectAssets.Name(bytes, "png"));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 256_000, $"Nombrar los mismos bytes reservó {allocated} bytes.");
        byte[] changed = (byte[])bytes.Clone();
        changed[^1] = 1;
        Assert.NotEqual(expected, ProjectAssets.Name(changed, "png"));
    }

    [Fact]
    public void Preparing_a_validated_hdri_does_not_allocate_another_decoded_image()
    {
        byte[] hdr = [.. Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 512 +X 1024\n"), .. new byte[1024 * 512 * 4]];
        var assembly = new Assembly { Lighting = new() { HdriFile = ProjectAssets.Add(new Dictionary<string, byte[]>(), hdr, "hdr") } };
        assembly.Mechanics.Files[assembly.Lighting.HdriFile!] = hdr;
        _ = UnicompFile.PrepareEntries(assembly, null)();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 3; i++) _ = UnicompFile.PrepareEntries(assembly, null)();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1_000_000, $"Preparar tres guardados reservó {allocated} bytes.");
    }

    [Theory]
    [InlineData(false, "texturas")]
    [InlineData(true, "texturas")]
    [InlineData(false, "TEXTURAS")]
    [InlineData(true, "TEXTURAS")]
    public void Student_texture_files_and_links_are_neither_owned_nor_mismatches(bool legacy, string directory)
    {
        UnicompFolder.Save(_root, new Assembly(), null);
        if (legacy)
        {
            string indexPath = Path.Combine(_root, UnicompFolder.IndexFile);
            var index = JsonNode.Parse(File.ReadAllBytes(indexPath))!.AsObject();
            index.Remove("huellas");
            File.WriteAllText(indexPath, index.ToJsonString());
        }
        string folder = Path.Combine(_root, directory);
        Directory.CreateDirectory(folder);
        string[] names = ["foto.png", new string('A', 64) + ".png", new string('a', 64) + ".PNG", new string('a', 63) + ".hdr"];
        foreach (string name in names) File.WriteAllBytes(Path.Combine(folder, name), ProjectAssetsTests.Png);
        string outside = Path.Combine(_root, ".alumno");
        Directory.CreateDirectory(outside);
        string link = Path.Combine(folder, "enlace");
        Run("cmd.exe", "/c", "mklink", "/J", link, outside);
        try
        {
            Assert.DoesNotContain(UnicompFolder.Read(_root), e => e.Key.StartsWith(directory + "/", StringComparison.Ordinal));
            UnicompFolder.Save(_root, new Assembly(), null);
            foreach (string name in names) Assert.Equal(ProjectAssetsTests.Png, File.ReadAllBytes(Path.Combine(folder, name)));
            Assert.NotNull(new DirectoryInfo(link).LinkTarget);
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void ProjectFolder_accepts_a_reparse_file_without_a_link_target()
    {
        UnicompFolder.Save(_root, new Assembly { Notes = new string('x', 65536) }, null);
        string index = Path.Combine(_root, UnicompFolder.IndexFile);
        Run("compact.exe", "/C", "/EXE:LZX", "/F", index);
        // Windows 11 26100+ ya no marca los archivos WOF como ReparsePoint; en versiones anteriores este caso los rechazaba.
        Assert.Null(new FileInfo(index).LinkTarget);
        var loaded = UnicompFolder.Load(_root);
        Assert.Equal(new string('x', 65536), loaded.Notes);
        UnicompFolder.Save(_root, loaded, null);
    }

    [Fact]
    public void ProjectFolder_rejects_a_junction_for_an_owned_asset()
    {
        var assembly = Textured();
        UnicompFolder.Save(_root, assembly, null);
        string link = Path.GetFullPath(Path.Combine(_root, assembly.Mechanics.PartDefinitions[0].Surface!.ColorTextureFile!)); // mklink toma «/x» como modificador
        File.Delete(link);
        string target = Path.Combine(_root, ".destino");
        Directory.CreateDirectory(target);
        string marker = Path.Combine(target, "conservar.txt");
        File.WriteAllText(marker, "original");
        Run("cmd.exe", "/c", "mklink", "/J", link, target);
        try
        {
            Assert.NotNull(new DirectoryInfo(link).LinkTarget);
            Assert.Throws<InvalidDataException>(() => UnicompFolder.Load(_root));
            Assert.Throws<InvalidDataException>(() => UnicompFolder.Save(_root, assembly, null));
            Assert.Equal("original", File.ReadAllText(marker));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Student_files_in_an_older_inventory_do_not_become_mismatches()
    {
        UnicompFolder.Save(_root, new Assembly(), null);
        string indexPath = Path.Combine(_root, UnicompFolder.IndexFile);
        var index = JsonNode.Parse(File.ReadAllBytes(indexPath))!.AsObject();
        index["huellas"]!["texturas/foto.png"] = new string('0', 64);
        File.WriteAllText(indexPath, index.ToJsonString());
        Assert.NotEmpty(UnicompFolder.Read(_root));
        Directory.CreateDirectory(Path.Combine(_root, "texturas"));
        string photo = Path.Combine(_root, "texturas/foto.png");
        File.WriteAllBytes(photo, ProjectAssetsTests.Png);
        File.WriteAllText(Path.Combine(_root, ".unicomp-pendientes.json"), "[\"texturas/foto.png\"]");
        UnicompFolder.Save(_root, new Assembly(), null);
        Assert.Equal(ProjectAssetsTests.Png, File.ReadAllBytes(photo));
    }

    [Fact]
    public void Unvalidated_hdri_payloads_are_still_checked_completely()
    {
        byte[] truncated = Encoding.ASCII.GetBytes("#?RADIANCE\nFORMAT=32-bit_rle_rgbe\n\n-Y 2 +X 2\n");
        string file = ProjectAssets.Name(truncated, "hdr");
        Assert.Throws<InvalidDataException>(() => ProjectAssets.Check(file, truncated));
        Assert.Throws<InvalidDataException>(() => ProjectAssets.Add([], truncated, "hdr"));
        var assembly = new Assembly { Lighting = new() { HdriFile = file } };
        assembly.Mechanics.Files[file] = truncated;
        Assert.Throws<InvalidDataException>(() => UnicompFile.PrepareEntries(assembly, null));
    }

    private static void Run(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
