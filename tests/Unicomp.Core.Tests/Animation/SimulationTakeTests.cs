// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Xunit.Abstractions;
using System.Globalization;
using System.Text;
using Rodaje.Core.Timing;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Physics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Tests.Physics;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests.Animation;

/// <summary>
/// Ronda A2, la toma de la simulación (diseno-equipo-animacion-plataformas.md §4.4): grabar 30 s de la estación en tiempo virtual y
/// reproducirla dos veces da exactamente lo mismo (también tras guardarla en el proyecto y abrirla); con F5, también la física.
/// </summary>
public class SimulationTakeTests(ITestOutputHelper output)
{
    /// <summary>Lo que se ve de un instante, en texto: tensiones, corrientes, LED y piezas calientes (y marcos de la física si hay).</summary>
    private static string Print(SimulationSnapshot? s, IReadOnlyDictionary<string, Rigid>? frames = null)
    {
        if (s is null) return "—";
        var b = new StringBuilder();
        b.Append(s.Time.ToString("R", CultureInfo.InvariantCulture)).Append('|');
        foreach (var v in s.NodeVoltages) b.Append(v.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        foreach (var (k, v) in s.Currents.OrderBy(kv => kv.Key, StringComparer.Ordinal)) b.Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        foreach (var (k, v) in s.PinCurrents.OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal)) b.Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        foreach (var (k, v) in s.Leds.OrderBy(kv => kv.Key, StringComparer.Ordinal)) b.Append(k).Append(':').Append(v.State).Append(v.Brightness.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        b.Append(string.Join(',', s.Overheated.Order(StringComparer.Ordinal)));
        foreach (var (k, f) in (frames ?? new Dictionary<string, Rigid>()).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            b.Append(k).Append('@').Append(string.Join(',', f.ToMatrix12().Select(x => x.ToString("R", CultureInfo.InvariantCulture))));
        return b.ToString();
    }

    /// <summary>Reproduce la toma a 30 cuadros por segundo como la vista previa: lo que se pinta en cada cuadro.</summary>
    private static List<string> Play(SimulationTake take, EditorSession s)
    {
        var shown = new List<string>();
        var rate = Rational.Fps30;
        for (long frame = 0; Time.FromFrames(frame, rate).ToSeconds() <= take.Duration; frame++)
        {
            double t = Time.FromFrames(frame, rate).ToSeconds();
            shown.Add(Print(take.SnapshotAt(t, s.Views.Circuit, s.Views.Catalog), take.FramesAt(t)));
        }
        return shown;
    }

    [Fact]
    public void A_30_second_take_of_the_station_plays_back_identically_twice_and_after_saving()
    {
        var s = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var live = s.Live;
        GuideReplay.Run(s, GuideJson.ReadFile(Path.Combine(StudentTestSupport.Root, "guias", "estacion-meteorologica.json")));
        live.Set(s.Views.Circuit);
        // A los 10 s sube la temperatura del NTC: la toma tiene que guardar el cambio, no solo un estado quieto.
        var sensor = s.Views.Circuit.Components.First(c => s.Views.Catalog.Get(c.DefinitionId).Electrical.Sensor?.Kind == "ntc").Reference;
        var take = new SimulationTake();
        var clock = Stopwatch.StartNew();
        bool warmed = false;
        while (take.Duration < 30)
        {
            var snap = live.Advance(SimulationTake.DefaultInterval);
            Assert.Null(snap.Fault);
            if (!warmed && snap.Time >= 10)
            {
                live.SetStimulus(sensor, 60);
                warmed = true;
            }
            take.Add(snap);
        }
        output.WriteLine($"30 s de la estación en {clock.Elapsed.TotalSeconds:0.0} s de pared, {take.Count} estados, {take.Write().Length / 1024} KB");
        Assert.InRange(take.Count, 1790, 1810);

        var first = Play(take, s);
        var second = Play(take, s);
        Assert.Equal(first, second);
        Assert.Equal(901, first.Count);
        Assert.NotEqual(first[150], first[600]);
        Assert.Equal(take.Write(), take.Write());

        // Guardada en el proyecto y abierta en otra sesión, la pista da los mismos cuadros.
        string id = AnimationGenerator.AddTake(s, take, at: 0)!;
        using var file = new MemoryStream();
        s.Save(file, null);
        file.Position = 0;
        var reopened = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var live2 = reopened.Live;
        reopened.Load(file);
        var entry = reopened.Views.Assembly.Animation!.Generated.Single(g => g.Id == id);
        var loaded = AnimationGenerator.LoadTake(reopened, entry.Params["file"])!;
        Assert.Equal(first, Play(loaded, reopened));

        // La pista manda en su tramo: a los 12 s de la animación, el estado de los 12 s de la toma, igual cada vez.
        var at = AnimationGenerator.TakeAt(reopened, 12 * Time.TicksPerSecond, f => AnimationGenerator.LoadTake(reopened, f))!.Value;
        Assert.Equal(12, at.Seconds, 9);
        var shown = at.Take.SnapshotAt(at.Seconds, reopened.Views.Circuit, reopened.Views.Catalog)!;
        live2.Replay = shown;
        Assert.Same(shown, live2.Snapshot);
        Assert.Null(AnimationGenerator.TakeAt(reopened, 40 * Time.TicksPerSecond, f => AnimationGenerator.LoadTake(reopened, f)));

        // Deshacer quita la pista y el archivo deja de guardarse.
        s.Undo();
        using var without = new MemoryStream();
        s.Save(without, null);
        without.Position = 0;
        Assert.DoesNotContain(UnicompFile.ReadAll(without), e => e.Key.StartsWith(UnicompFile.AnimFolder, StringComparison.Ordinal));
    }

    [JoltFact]
    public void With_physics_the_take_keeps_the_falling_part_and_plays_it_back_the_same()
    {
        var m = new MechanicsModel();
        m.Parts.Add(new MechPart("BASE", "BASE", PartKind.Imported, new Pose(new GVec(0, -5, 0))) { MaterialId = "mdf" });
        m.Mates.Add(new Mate("F", MateKind.Fixed, MateRef.AxisY("BASE")));
        m.Parts.Add(new MechPart("CAJA", "CAJA", PartKind.Imported, new Pose(new GVec(0, 60, 0))) { MaterialId = "mdf" });
        var meshes = new Dictionary<string, Geometry.TriangleMesh> { ["BASE"] = PhysicsSceneTests.Box(200, 10, 200), ["CAJA"] = PhysicsSceneTests.Box(20, 20, 20) };
        using var scene = PhysicsScene.Build(m, new PhysicsSceneOptions { Mesh = p => meshes[p.Id], Materials = MechanicsLibraryTests.Materials(), Threads = 0 });
        var s = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var live = s.Live;
        live.Set(s.Views.Circuit);
        live.Physics = new PhysicsClock(scene);
        var take = new SimulationTake();
        while (take.Duration < 1) take.Add(live.Advance(SimulationTake.DefaultInterval), scene.Frames());

        Assert.Equal(["BASE", "CAJA"], take.Parts);
        // El primer estado ya es de 1/60 s después: la caja ha empezado a caer.
        Assert.InRange(take.FramesAt(0)!["CAJA"].T.Y, 55, 60);
        Assert.InRange(take.FramesAt(1)!["CAJA"].T.Y, 9, 11);
        var first = Play(take, s);
        Assert.Equal(first, Play(take, s));
        Assert.Equal(first, Play(SimulationTake.Read(take.Write()), s));
    }

    [Fact]
    public void A_damaged_or_foreign_take_is_refused_and_a_snapshot_of_another_circuit_does_not_enter()
    {
        Assert.Throws<InvalidDataException>(() => SimulationTake.Read(Encoding.ASCII.GetBytes("no es una toma")));
        var s = new EditorSession(TestCatalog.Create());
        using var live = s.Live;
        var r = s.Views.AddComponent("resistencia_330", free3D: new GVec(0, 0, 0));
        live.Set(s.Views.Circuit);
        var take = new SimulationTake();
        Assert.True(take.Add(live.Advance(0.02)));
        Assert.False(take.Add(live.Advance(0.001)));
        Assert.True(take.Add(live.Advance(0.02)));
        var bytes = take.Write();
        Assert.Throws<InvalidDataException>(() => SimulationTake.Read(bytes[..^3]));
        // Un intervalo que no es un número (antes, ArgumentOutOfRangeException fuera del catch de quien la abre).
        var nan = (byte[])bytes.Clone();
        BitConverter.GetBytes(double.NaN).CopyTo(nan, 8);
        Assert.Throws<InvalidDataException>(() => SimulationTake.Read(nan));
        var big = (byte[])bytes.Clone();
        big[^1] = 0x7f;
        Assert.Throws<InvalidDataException>(() => SimulationTake.Read(big));

        // Otro circuito (otro número de nodos): ni entra en la toma ni la toma se pinta sobre él.
        var r2 = s.Views.AddComponent("resistencia_330", free3D: new GVec(0.05f, 0, 0));
        s.Views.Connect3D(Nets.Terminal.Of(new Circuit.PinRef(r, "2")), Nets.Terminal.Of(new Circuit.PinRef(r2, "1")));
        live.Set(s.Views.Circuit);
        Assert.False(take.Add(live.Advance(0.05)));
        Assert.Null(take.SnapshotAt(0, s.Views.Circuit, s.Views.Catalog));
    }
}
