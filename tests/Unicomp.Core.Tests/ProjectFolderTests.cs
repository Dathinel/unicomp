// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json;
using Rodaje.Core.Timing;
using Unicomp.Core.Animation;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Ronda E0 (diseno-equipo-animacion-plataformas.md §8.1): Uid inmutable, montaje.json v5 y el proyecto en carpeta .unicompdir.</summary>
public sealed class ProjectFolderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e0-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Dir(string name) => Path.Combine(_root, name + UnicompFolder.Extension);

    /// <summary>Un montaje con de todo: piezas, cables, 3D, esquema, medida, pieza del CAD, animación, miniatura, código y caché.</summary>
    private static (CircuitViews Views, byte[] Thumbnail, Dictionary<string, byte[]> Extra) Rich()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var v = views.AddComponent("fuente_dc");
        var r1 = views.AddComponent("resistencia_330", new Point2(12, 0));
        var r2 = views.AddComponent("resistencia_330", new Point2(24, 0));
        views.Place3D(r1, new Hole("c", 20));
        views.Place3D(r2, new Hole("c", 30));
        views.Connect(new PinRef(v, "+"), new PinRef(r1, "1"), "rojo");
        views.Connect(new PinRef(r1, "2"), new PinRef(r2, "1"));
        views.Assembly.Notes = "Notas con «acentos» y ñ";
        views.Assembly.Mechanics.AddModeledPart("Caja", null, 3);
        views.Assembly.Mechanics.AddModeledPart("Tapa", null, 3);
        views.Assembly.Animation = new AnimationModel
        {
            Actions =
            {
                new AnimAction
                {
                    Id = "a1", Target = views.Circuit.Component(r1).Uid,
                    Channels = { new AnimChannel { Property = AnimProperties.Location, Keys = { new AnimKey(0, 0), new AnimKey(Time.TicksPerSecond, 25.5) } } },
                },
            },
            Markers = { new AnimMarker(0, "Inicio") },
        };
        var extra = new Dictionary<string, byte[]>
        {
            ["codigo/U1/blink/blink.ino"] = Encoding.UTF8.GetBytes("void setup() {}\nvoid loop() {}\n"),
            ["cad/cache/abc123.brep"] = [1, 2, 3, 4, 5],
        };
        return (views, [0x89, 0x50, 0x4E, 0x47, 9, 9, 9], extra);
    }

    private static byte[] Zip(Assembly assembly, byte[]? thumbnail, IReadOnlyDictionary<string, byte[]>? extra)
    {
        using var memory = new MemoryStream();
        UnicompFile.Save(memory, assembly, thumbnail, extra);
        return memory.ToArray();
    }

    private static Dictionary<string, string> Files(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f).Replace('\\', '/'), f => Convert.ToBase64String(File.ReadAllBytes(f)), StringComparer.Ordinal);

    [Fact]
    public void Zip_to_folder_to_zip_is_byte_identical()
    {
        var (views, thumbnail, extra) = Rich();
        byte[] zip1 = Zip(views.Assembly, thumbnail, extra);
        using (var s = new MemoryStream(zip1)) UnicompFolder.FromZip(s, Dir("a"));
        using var back = new MemoryStream();
        UnicompFolder.ToZip(Dir("a"), back);
        Assert.Equal(zip1, back.ToArray());

        // Y carpeta → zip → carpeta deja los mismos archivos.
        back.Position = 0;
        UnicompFolder.FromZip(back, Dir("b"));
        Assert.Equal(Files(Dir("a")), Files(Dir("b")));
    }

    [Fact]
    public void Saving_twice_gives_the_same_zip()
    {
        var (views, thumbnail, extra) = Rich();
        Assert.Equal(Zip(views.Assembly, thumbnail, extra), Zip(views.Assembly, thumbnail, extra));
    }

    [Fact]
    public void The_shipped_station_goes_through_the_folder_unchanged()
    {
        var station = DrawingTests.Guide("estacion-mecanica.unicomp");
        byte[] zip1 = Zip(station, null, null);
        using (var s = new MemoryStream(zip1)) UnicompFolder.FromZip(s, Dir("estacion"));
        using var back = new MemoryStream();
        UnicompFolder.ToZip(Dir("estacion"), back);
        Assert.Equal(zip1, back.ToArray());
        Assert.Equal(AssemblyJson.Write(station), AssemblyJson.Write(UnicompFolder.Load(Dir("estacion"))));
        Assert.All(station.Mechanics.PartDefinitions, d => Assert.True(File.Exists(Path.Combine(Dir("estacion"), "cad", d.Id + ".json"))));
        Assert.True(File.Exists(Path.Combine(Dir("estacion"), "mecanica.json")));
    }

    [Fact]
    public void The_folder_has_one_canonical_json_per_section_and_the_cache_apart()
    {
        var (views, thumbnail, extra) = Rich();
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        var files = Files(Dir("p")).Keys.ToHashSet();
        foreach (var f in new[] { "unicomp.json", "circuito.json", "montaje3d.json", "esquema.json", "medidas.json", "mecanica.json", "animacion.json", "cad/PD1.json", "cad/PD2.json",
            "codigo/U1/blink/blink.ino", ".unicomp-cache/miniatura.png", ".unicomp-cache/cad/cache/abc123.brep", ".gitignore", ".gitattributes" })
            Assert.Contains(f, files);
        Assert.Equal(14, files.Count);
        foreach (var json in files.Where(f => f.EndsWith(".json", StringComparison.Ordinal)))
        {
            string text = File.ReadAllText(Path.Combine(Dir("p"), json));
            Assert.DoesNotContain('\r', text);
            Assert.True(text.EndsWith("}\n", StringComparison.Ordinal) || text.EndsWith("]\n", StringComparison.Ordinal), json);
            if (text != "[]\n") Assert.Contains("\n  ", text, StringComparison.Ordinal);
        }
        string index = File.ReadAllText(Path.Combine(Dir("p"), "unicomp.json"));
        Assert.Contains("\"version\": 6", index, StringComparison.Ordinal);
        Assert.Contains("\"circuit\": \"circuito.json\"", index, StringComparison.Ordinal);
        Assert.Contains("\"partDefinitions\": [\n    \"PD1\",\n    \"PD2\"\n  ]", File.ReadAllText(Path.Combine(Dir("p"), "mecanica.json")), StringComparison.Ordinal);
        Assert.Equal(".unicomp-cache/\n.unicomp-historial/\nequipo/abierto-por.json\nequipo/*.lock\n.unicomp-guardar.lock\n*.unicomp-tmp\n.unicomp-pendientes.json\n.unicomp-union/\n", File.ReadAllText(Path.Combine(Dir("p"), ".gitignore")));
    }

    private static (int Added, int Removed) LineDiff(string before, string after)
    {
        var a = before.Split('\n');
        var b = after.Split('\n');
        var lcs = new int[a.Length + 1, b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--)
            for (int j = b.Length - 1; j >= 0; j--)
                lcs[i, j] = a[i] == b[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
        return (b.Length - lcs[0, 0], a.Length - lcs[0, 0]);
    }

    private static Dictionary<string, string> Texts(string dir) =>
        Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(dir, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);

    [Fact]
    /// <summary>Mover R2 en el 3D toca su colocación (x y el hueco) y el extremo del puente que lo enchufa: tres líneas, todas en montaje3d.json.</summary>
    public void Moving_R2_changes_at_most_five_lines_and_none_in_the_circuit()
    {
        var (views, thumbnail, extra) = Rich();
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        var before = Texts(Dir("p"));

        views.Place3D("R2", new Hole("c", 40));
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        var after3D = Texts(Dir("p"));
        Assert.Equal(before["circuito.json"], after3D["circuito.json"]);
        var changed = before.Keys.Where(k => before[k] != after3D[k]).ToList();
        // Y en unicomp.json solo cambia la huella de montaje3d.json (E1/E2, séptima pasada: abrir comprueba las huellas).
        Assert.Equal(["montaje3d.json", "unicomp.json"], changed.Order(StringComparer.Ordinal));
        Assert.Equal((1, 1), LineDiff(before["unicomp.json"], after3D["unicomp.json"]));
        var (added, removed) = LineDiff(before["montaje3d.json"], after3D["montaje3d.json"]);
        Assert.InRange(added, 1, 5);
        Assert.InRange(removed, 1, 5);

        views.MoveSymbol("R2", new Point2(36, 6));
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        var afterSchematic = Texts(Dir("p"));
        Assert.Equal(before["circuito.json"], afterSchematic["circuito.json"]);
        // En el esquema se mueve el símbolo y se vuelven a trazar sus cables: cambia esquema.json y nada más.
        Assert.Equal(["esquema.json", "unicomp.json"], after3D.Keys.Where(k => after3D[k] != afterSchematic[k]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Renaming_R1_keeps_its_Uid_through_saving_undo_and_redo()
    {
        var (views, thumbnail, extra) = Rich();
        string uid = views.Circuit.Component("R1").Uid;
        Assert.Matches("^[0-9a-f]{32}$", uid);
        Assert.True(views.SetReference("R1", "R7"));
        Assert.Equal(uid, views.Circuit.Component("R7").Uid);
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        Assert.Equal(uid, UnicompFolder.Load(Dir("p")).Circuit.Component("R7").Uid);
        views.Undo();
        Assert.Equal(uid, views.Circuit.Component("R1").Uid);
        views.Redo();
        Assert.Equal(uid, views.Circuit.Component("R7").Uid);
    }

    [Fact]
    public void New_and_pasted_components_get_their_own_Uid()
    {
        var (views, _, _) = Rich();
        var uids = views.Circuit.Components.Select(c => c.Uid).ToList();
        Assert.Equal(uids.Count, uids.Distinct().Count());
        var clipboard = Editor.SchematicClipboard.From(views, ["R1", "R2"]);
        var pasted = views.Paste(clipboard, new Point2(0, 30));
        var all = views.Circuit.Components.Select(c => c.Uid).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.DoesNotContain(views.Circuit.Component(pasted[0]).Uid, uids);
        // Borrar R2 y volver a colocar una R2 da otra identidad: no es la misma pieza.
        string oldR2 = views.Circuit.Component("R2").Uid;
        views.RemoveComponent("R2");
        Assert.Equal("R2", views.AddComponent("resistencia_330"));
        Assert.NotEqual(oldR2, views.Circuit.Component("R2").Uid);
    }

    [Fact]
    public void A_v4_assembly_gets_deterministic_Uids()
    {
        var (views, _, _) = Rich();
        string current = AssemblyJson.Write(views.Assembly);
        string v4 = System.Text.RegularExpressions.Regex.Replace(current, "\\s*\"uid\": \"[0-9a-f]{32}\",", "").Replace("\"version\": 6", "\"version\": 4", StringComparison.Ordinal);
        Assert.DoesNotContain("\"uid\"", v4, StringComparison.Ordinal);
        var a = AssemblyJson.Read(v4);
        var b = AssemblyJson.Read(v4);
        Assert.Equal(6, a.Version);
        Assert.Equal(a.Circuit.Components.Select(c => c.Uid), b.Circuit.Components.Select(c => c.Uid));
        Assert.Equal(ComponentUid.FromReference("R1"), a.Circuit.Component("R1").Uid);
        Assert.Equal(a.Circuit.Components.Count, a.Circuit.Components.Select(c => c.Uid).Distinct().Count());
        // La estación de las guías es v4: abre siempre con los mismos Uid.
        var station = DrawingTests.Guide("estacion-mecanica.unicomp");
        Assert.All(station.Circuit.Components, c => Assert.Equal(ComponentUid.FromReference(c.Reference), c.Uid));
    }

    [Fact]
    public void A_repeated_Uid_written_by_hand_is_fixed_on_read()
    {
        var (views, _, _) = Rich();
        string json = AssemblyJson.Write(views.Assembly);
        string r1 = views.Circuit.Component("R1").Uid, r2 = views.Circuit.Component("R2").Uid;
        var a = AssemblyJson.Read(json.Replace(r2, r1, StringComparison.Ordinal));
        Assert.Equal(r1, a.Circuit.Component("R1").Uid);
        Assert.Equal(ComponentUid.FromReference("R2"), a.Circuit.Component("R2").Uid);
    }

    [Fact]
    public void Saving_again_rewrites_only_what_changed_drops_stale_files_and_leaves_git_alone()
    {
        var (views, thumbnail, extra) = Rich();
        string dir = Dir("p");
        UnicompFolder.Save(dir, views.Assembly, thumbnail, extra);
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        File.WriteAllText(Path.Combine(dir, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(dir, ".gitignore"), "propio\n");
        File.WriteAllText(Path.Combine(dir, "README.md"), "# Estación del grupo 3\n");
        Directory.CreateDirectory(Path.Combine(dir, "informes"));
        File.WriteAllText(Path.Combine(dir, "informes", "medidas.csv"), "t;v\n");
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "esquema.json"), stamp);

        views.Assembly.Mechanics.PartDefinitions.RemoveAt(1);
        extra.Remove("codigo/U1/blink/blink.ino");
        UnicompFolder.Save(dir, views.Assembly, thumbnail, extra);
        Assert.False(File.Exists(Path.Combine(dir, "cad", "PD2.json")));
        Assert.False(Directory.Exists(Path.Combine(dir, "codigo")));
        Assert.True(File.Exists(Path.Combine(dir, ".git", "HEAD")));
        Assert.Equal("propio\n", File.ReadAllText(Path.Combine(dir, ".gitignore")));
        // Lo que el alumno pone junto al proyecto (la raíz de su repositorio) no es de Unicomp: guardar no lo borra.
        Assert.Equal("# Estación del grupo 3\n", File.ReadAllText(Path.Combine(dir, "README.md")));
        Assert.Equal("t;v\n", File.ReadAllText(Path.Combine(dir, "informes", "medidas.csv")));
        Assert.Equal(views.Assembly.Mechanics.PartDefinitions.Count, UnicompFolder.Load(dir).Mechanics.PartDefinitions.Count);
        using (var zip = new MemoryStream())
        {
            UnicompFolder.ToZip(dir, zip);
            zip.Position = 0;
            Assert.DoesNotContain(UnicompFile.ReadAll(zip), e => e.Key.StartsWith("README", StringComparison.Ordinal) || e.Key.StartsWith("informes/", StringComparison.Ordinal));
        }
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(dir, "esquema.json")));
        Assert.Empty(Directory.EnumerateFiles(dir, "*.unicomp-tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("../fuera.txt")]
    [InlineData("codigo/../../fuera.txt")]
    [InlineData("C:/Windows/x.txt")]
    [InlineData("/raiz.txt")]
    [InlineData(".oculto")]
    [InlineData("codigo\\U1\\a.ino")]
    [InlineData("circuito.json")]
    [InlineData("cad/PD9.json")]
    [InlineData("codigo/CON.ino")]
    public void A_hostile_entry_never_reaches_the_disk(string name)
    {
        var (views, _, _) = Rich();
        var entries = UnicompFile.PrepareEntries(views.Assembly, null)();
        entries.Add(new(name, [1]));
        Assert.Throws<InvalidDataException>(() => UnicompFolder.Write(Dir("p"), entries));
        Assert.False(File.Exists(Path.Combine(_root, "fuera.txt")));
        Assert.False(Directory.Exists(Dir("p")));
    }

    [Fact]
    public void A_folder_without_index_or_with_a_broken_section_says_what_is_wrong()
    {
        Directory.CreateDirectory(Dir("vacia"));
        Assert.Throws<FileNotFoundException>(() => UnicompFolder.Load(Dir("vacia")));
        var (views, thumbnail, extra) = Rich();
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        File.WriteAllText(Path.Combine(Dir("p"), "esquema.json"), "{ roto");
        var e = Assert.Throws<InvalidDataException>(() => UnicompFolder.Load(Dir("p")));
        Assert.StartsWith("esquema.json", e.Message, StringComparison.Ordinal);
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        File.Delete(Path.Combine(Dir("p"), "cad", "PD1.json"));
        Assert.Throws<FileNotFoundException>(() => UnicompFolder.Load(Dir("p")));
    }

    [Fact]
    public void IsProject_accepts_the_folder_or_its_index()
    {
        var (views, thumbnail, extra) = Rich();
        UnicompFolder.Save(Dir("p"), views.Assembly, thumbnail, extra);
        Assert.True(UnicompFolder.IsProject(Dir("p")));
        Assert.True(UnicompFolder.IsProject(Path.Combine(Dir("p"), "unicomp.json")));
        Assert.Equal(Path.GetFullPath(Dir("p")), UnicompFolder.FolderOf(Path.Combine(Dir("p"), "unicomp.json")));
        Assert.False(UnicompFolder.IsProject(_root));
    }

    [Fact]
    public void The_animation_section_round_trips_and_bad_keys_are_rejected()
    {
        var (views, _, _) = Rich();
        string json = AssemblyJson.Write(views.Assembly);
        var back = AssemblyJson.Read(json);
        Assert.Equal(json, AssemblyJson.Write(back));
        Assert.Equal(25.5, back.Animation!.Actions[0].Channels[0].Keys[1].Value);
        Assert.Contains("\"frameRate\": {\n      \"num\": 30,\n      \"den\": 1\n    }", json, StringComparison.Ordinal);
        var unordered = json.Replace("\"time\": 705600000", "\"time\": -5", StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => AssemblyJson.Read(unordered));
        var huge = json.Replace("\"index\": 0", "\"index\": 2000000000", StringComparison.Ordinal);
        Assert.NotEqual(json, huge);
        Assert.Contains("índice 2000000000", Assert.Throws<JsonException>(() => AssemblyJson.Read(huge)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Saving_into_a_folder_with_someone_elses_files_is_refused_and_touches_nothing()
    {
        string dir = Dir("ajena");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "tesis.docx"), "no borrar");
        var (views, thumbnail, extra) = Rich();
        Assert.Throws<IOException>(() => UnicompFolder.Save(dir, views.Assembly, thumbnail, extra));
        Assert.Equal(["tesis.docx"], Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName));
        // Una carpeta vacía, o con solo lo oculto (un .git recién iniciado), sí vale.
        Directory.CreateDirectory(Path.Combine(Dir("nueva"), ".git"));
        UnicompFolder.Save(Dir("nueva"), views.Assembly, thumbnail, extra);
        Assert.True(UnicompFolder.IsProject(Dir("nueva")));
        Assert.NotNull(UnicompFolder.LastWriteTime(Dir("nueva")));
        Assert.Equal(thumbnail, UnicompFolder.ReadThumbnail(Dir("nueva")));
    }
}
