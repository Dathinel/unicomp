// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rodaje.Packages;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Catalog;

public static class OwnParts
{
    public static string Save(string ownRoot, string id, PartDefinition part, SolidMesh mesh, byte[] brep, byte[] thumbnail,
        string author = "", string license = "CC-BY-4.0", IReadOnlyDictionary<string, byte[]>? files = null, PartContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(brep);
        ArgumentNullException.ThrowIfNull(thumbnail);
        mesh = part.Detail?.Combine(mesh) ?? mesh;
        if (!Identifiers.IsValid(id) || id is "propios" || id.StartsWith("unicomp-", StringComparison.Ordinal))
            throw new InvalidDataException("El identificador debe ser propio, en minúsculas y con guiones.");
        if (string.IsNullOrWhiteSpace(license)) throw new InvalidDataException("Elige una licencia SPDX.");
        string target = LibrarySet.Inside(ownRoot, id);
        if (Directory.Exists(target)) throw new IOException("Ya existe esa pieza en tu biblioteca; usa otro identificador.");
        Directory.CreateDirectory(ownRoot);
        string staging = Path.Combine(ownRoot, ".guardando-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var document = new Assembly();
            document.Mechanics.PartDefinitions.Add(part.Clone());
            if (context is not null)
            {
                document.Mechanics.Variables.AddRange(context.Globals);
                document.Mechanics.Kerf = context.Kerf;
                document.Mechanics.Printer = context.Printer ?? new();
                document.Mechanics.Parts.Add(new("M1", part.Name, Mechanics.PartKind.Modeled)
                {
                    DefinitionId = part.Id, Configuration = context.Configuration,
                    NominalThickness = context.Thickness ?? 0, MaterialId = context.MaterialId, Process = part.Process,
                });
                files ??= context.Files;
            }
            if (files is not null)
                foreach (var (name, bytes) in files) document.Mechanics.Files.Add(name, bytes);
            File.WriteAllText(Path.Combine(staging, "pieza.json"), AssemblyJson.Write(document));
            foreach (string file in part.Features.Where(f => f.Kind == FeatureKinds.Imported).Select(f => f.Param("file")).OfType<string>().Distinct(StringComparer.Ordinal))
            {
                if (!file.EndsWith(".brep", StringComparison.OrdinalIgnoreCase) || files is null || !files.TryGetValue(file, out var data))
                    throw new InvalidDataException($"Falta el cuerpo importado {file} de la pieza.");
                string attachment = LibrarySet.Inside(staging, file);
                Directory.CreateDirectory(Path.GetDirectoryName(attachment)!);
                File.WriteAllBytes(attachment, data);
            }
            var surface = document.Mechanics.PartDefinitions[0].Surface;
            foreach (string file in surface?.TextureFiles().Distinct(StringComparer.Ordinal) ?? [])
            {
                if (!document.Mechanics.Files.TryGetValue(file, out var data)) throw new InvalidDataException($"Falta la textura {file} de la pieza.");
                ProjectAssets.Check(file, data);
                string attachment = LibrarySet.Inside(staging, file);
                Directory.CreateDirectory(Path.GetDirectoryName(attachment)!);
                File.WriteAllBytes(attachment, data);
            }
            File.WriteAllBytes(Path.Combine(staging, "modelo.glb"), GlbWriter.Write(mesh, surface?.Resolve(document.Mechanics.Files)));
            File.WriteAllBytes(Path.Combine(staging, "cache.brep"), brep);
            File.WriteAllBytes(Path.Combine(staging, "miniatura.png"), thumbnail);
            var min = new[] { float.MaxValue, float.MaxValue, float.MaxValue };
            var max = new[] { float.MinValue, float.MinValue, float.MinValue };
            for (int i = 0; i < mesh.Positions.Length; i++) { int j = i % 3; min[j] = Math.Min(min[j], mesh.Positions[i]); max[j] = Math.Max(max[j], mesh.Positions[i]); }
            var definition = new ComponentDefinition(id + ".pieza", part.Name, "propios", "P", [], new ElectricalSpec(ElectricalModel.None), new SymbolDefinition(SymbolKind.Module))
            { File = "modelo.glb", SizeMm = [.. max.Select((v, i) => v - min[i])], MinMm = min };
            File.WriteAllText(Path.Combine(staging, "catalogo.json"), CatalogJson.Write(new ComponentCatalog(3, [definition])));
            var manifest = new JsonObject
            {
                ["formatVersion"] = 1, ["id"] = id, ["version"] = "1.0.0", ["kind"] = "content", ["name"] = part.Name,
                ["author"] = author, ["license"] = license, ["apps"] = new JsonArray("unicomp"),
                ["items"] = new JsonArray(new JsonObject { ["id"] = "pieza", ["kind"] = "part", ["name"] = part.Name,
                    ["file"] = "catalogo.json", ["preview"] = "miniatura.png" }),
            };
            File.WriteAllText(Path.Combine(staging, "paquete.json"), manifest.ToJsonString());
            File.WriteAllText(Path.Combine(staging, "LICENSE"), $"SPDX-License-Identifier: {license}\nAutor: {author}\n");
            var read = ManifestReader.ReadFile(Path.Combine(staging, "paquete.json"), options: LibrarySet.ReadOptions);
            if (!read.IsValid) throw new InvalidDataException(string.Join(" ", read.Errors));
            Directory.Move(staging, target);
            return target;
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    public static Assembly Load(string directory)
    {
        var document = AssemblyJson.Read(File.ReadAllText(LibrarySet.Inside(directory, "pieza.json")));
        var files = document.Mechanics.PartDefinitions.SelectMany(p => p.Features.Where(f => f.Kind == FeatureKinds.Imported)
            .Select(f => f.Param("file")).OfType<string>().Concat(p.Surface?.TextureFiles() ?? []));
        foreach (string name in files.Distinct(StringComparer.Ordinal))
        {
            string path = LibrarySet.Inside(directory, name);
            if (!File.Exists(path)) continue;
            if (ProjectAssets.IsValid(name) && new FileInfo(path).Length > ProjectAssets.MaxBytes) throw new InvalidDataException($"La textura «{name}» supera 8 MB.");
            byte[] bytes = File.ReadAllBytes(path);
            if (ProjectAssets.IsValid(name)) ProjectAssets.Check(name, bytes);
            document.Mechanics.Files[name] = bytes;
        }
        return document;
    }

    public static void Export(string directory, string destination)
    {
        var manifest = ManifestReader.ReadFile(Path.Combine(directory, "paquete.json"), options: LibrarySet.ReadOptions);
        if (!manifest.IsValid) throw new InvalidDataException(string.Join(" ", manifest.Errors));
        string[] files = [.. Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
        if (files.Sum(f => new FileInfo(f).Length) > LibraryPackages.MaxBytes) throw new InvalidDataException("El paquete supera 64 MB.");
        string temporary = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create, Encoding.UTF8))
                foreach (string file in files)
                {
                    string name = Path.GetRelativePath(directory, file).Replace('\\', '/');
                    _ = LibrarySet.Inside(directory, name);
                    var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize);
                    entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using var input = File.OpenRead(file);
                    using var output = entry.Open();
                    input.CopyTo(output);
                }
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
