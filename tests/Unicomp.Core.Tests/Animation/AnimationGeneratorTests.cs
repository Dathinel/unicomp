// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Animation;

/// <summary>
/// Ronda A2 (diseno-equipo-animacion-plataformas.md §4.1–4.3): el montaje paso a paso desde la guía de la estación, el explosionado y el
/// ensamblado del CAD de C4 y el giro alrededor, por <see cref="AnimationGenerator"/> como lo llama la App; cada uno, un paso de deshacer.
/// </summary>
public class AnimationGeneratorTests
{
    private const long S = Time.TicksPerSecond;
    private static string StationGuide => Path.Combine(StudentTestSupport.Root, "guias", "estacion-meteorologica.json");

    private static (EditorSession Session, Guide Guide) Station()
    {
        var session = new EditorSession(StudentTestSupport.ExportedCatalog());
        var guide = GuideJson.ReadFile(StationGuide);
        GuideReplay.Run(session, guide);
        return (session, guide);
    }

    private static SceneInstance? Shown(EditorSession s, string reference) => s.Instances().FirstOrDefault(i => i.Reference == reference);

    [Fact]
    public void The_station_guide_generates_a_minute_of_assembly_without_touching_anything()
    {
        var (s, guide) = Station();
        using var live = s.Live;
        var result = AnimationGenerator.FromGuide(s, guide);
        var model = s.Views.Assembly.Animation!;

        // Los 29 «Colocar» y 49 «Conectar» de la guía, 1,5 s cada uno y uno más de remate: 118,5 s, más del minuto pedido.
        int places = guide.Steps.Count(x => x.Kind == GuideStepKind.Place), connects = guide.Steps.Count(x => x.Kind == GuideStepKind.Connect);
        Assert.Equal(places + connects, result.Targets);
        Assert.True(result.Seconds >= 60, result.Message);
        Assert.Equal(1.5 * (result.Targets + 1), result.Seconds, 6);
        Assert.Equal(result.Targets, model.Markers.Count);
        Assert.StartsWith("Paso 2: Coloca el NodeMCU-32S", model.Markers[0].Name, StringComparison.Ordinal);
        Assert.Equal("Guía", AnimationEdit.ActiveCamera(model, 30 * S)!.Name);
        Assert.Equal("generar el montaje desde la guía", s.Views.History.UndoLabel);
        Assert.False(result.Overwrote);
        Assert.Null(model.Problem());

        // La primera pieza (M1) se ve desde el principio, cae 60 mm y se asienta; la última no se ve hasta su paso.
        s.Animation.Open = true;
        var m1 = s.Views.Layout.PlacementOf("M1")!;
        s.Animation.Seek(0);
        Assert.Equal(m1.Position.Y + 0.060f, Shown(s, "M1")!.Position.Y, 1e-4f);
        s.Animation.Seek(S * 3 / 2);
        Assert.Equal(m1.Position.Y, Shown(s, "M1")!.Position.Y, 1e-5f);
        var lastPlace = guide.Steps.Last(x => x.Kind == GuideStepKind.Place).Reference!;
        long lastTime = model.Markers.Single(m => m.Name.StartsWith($"Paso {guide.Steps.FindLastIndex(x => x.Kind == GuideStepKind.Place) + 1}:", StringComparison.Ordinal)).Time;
        s.Animation.Seek(lastTime - S / 10);
        Assert.Null(Shown(s, lastPlace));
        s.Animation.Seek(lastTime);
        Assert.NotNull(Shown(s, lastPlace));

        // Un cable no está antes de su paso, crece a mitad y está entero al final.
        var wire = s.Views.Layout.Wires.First(w => new[] { w.A.Pin, w.B.Pin }.Contains(new Circuit.PinRef("M1", "5V"))).Id;
        long wireAt = model.Markers.First(m => m.Name.Contains("Cable rojo de 5V", StringComparison.Ordinal)).Time;
        s.Animation.Seek(wireAt - S / 10);
        Assert.DoesNotContain(s.Wires(), w => w.Id == wire);
        s.Animation.Seek(wireAt + S / 2);
        var half = s.Wires().Single(w => w.Id == wire).Route;
        s.Animation.Seek(result.Targets * (long)(1.5 * S));
        var whole = s.Wires().Single(w => w.Id == wire).Route;
        Assert.InRange(half.Length, 0.05f * whole.Length, 0.95f * whole.Length);
        Assert.Equal(whole.Start, half.Start);

        // Nada del montaje se movió (D-001): el panel cerrado enseña el montaje tal cual.
        s.Animation.Open = false;
        Assert.Equal(m1.Position, s.Views.Layout.PlacementOf("M1")!.Position);
        Assert.Equal(s.Views.Layout.Wires.Count, s.Wires().Count());

        // Deshacer quita todo de una vez; rehacer lo devuelve.
        s.Undo();
        Assert.Null(s.Views.Assembly.Animation);
        s.Redo();
        Assert.Equal(result.Targets, s.Views.Assembly.Animation!.Markers.Count);
    }

    [Fact]
    public void Generating_again_redoes_its_keys_and_says_when_it_steps_on_retouches()
    {
        var (s, guide) = Station();
        using var live = s.Live;
        var first = AnimationGenerator.FromGuide(s, guide, 1);
        var again = AnimationGenerator.FromGuide(s, guide, 1);
        Assert.False(again.Overwrote);
        var model = s.Views.Assembly.Animation!;
        Assert.Single(model.Generated);
        Assert.Single(model.Cameras);
        Assert.Equal(first.Targets, model.Markers.Count);

        // El alumno retoca una clave: regenerar la pisa, lo dice, y deshacer la devuelve.
        var uid = s.Views.Circuit.Component("M1").Uid;
        var key = AnimationEdit.Keys(model).First(k => k.Target == uid && k.Property == AnimProperties.Location);
        s.Views.EditAnimation("retoque", m => AnimationEdit.SetValue(m, key, 999));
        var third = AnimationGenerator.FromGuide(s, guide, 1);
        Assert.True(third.Overwrote, third.Message);
        Assert.Contains("retoques", third.Message, StringComparison.Ordinal);
        s.Undo();
        Assert.Equal(999, AnimationEdit.Channel(s.Views.Assembly.Animation!, uid, key.Property, key.Index)!.Keys.Single(k => k.Time == key.Time).Value);
    }

    [Fact]
    public void Generating_keeps_the_students_own_markers_and_channels_and_says_it_replaced_their_keys()
    {
        var (s, guide) = Station();
        using var live = s.Live;
        var uid = s.Views.Circuit.Component("M1").Uid;
        // Del alumno antes de generar: un marcador en el cuadro 0, un giro de M1 y una clave de ubicación de M1 a los 50 s.
        s.Views.EditAnimation("lo del alumno", m =>
        {
            AnimationEdit.AddMarker(m, 0, "Mío");
            foreach (var (i, v) in new[] { (0, 1.0), (1, 0.0), (2, 0.0), (3, 0.0) }) AnimationEdit.InsertKey(m, uid, AnimProperties.Rotation, i, 0, v);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, 50 * S, 123);
        });
        var first = AnimationGenerator.FromGuide(s, guide, 1);
        Assert.True(first.Overwrote, first.Message);
        var model = s.Views.Assembly.Animation!;
        Assert.Equal("Mío", model.Markers.Single(m => m.Time == 0).Name);
        Assert.DoesNotContain(AnimationEdit.Channel(model, uid, AnimProperties.Location, 0)!.Keys, k => k.Time == 50 * S);
        var again = AnimationGenerator.FromGuide(s, guide, 1);
        Assert.False(again.Overwrote, again.Message);
        model = s.Views.Assembly.Animation!;
        Assert.Equal("Mío", model.Markers.Single(m => m.Time == 0).Name);
        Assert.NotNull(AnimationEdit.Channel(model, uid, AnimProperties.Rotation, 3));
        Assert.Equal(first.Targets - 1, model.Markers.Count(m => m.Name.StartsWith("Paso ", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_partial_wire_keeps_its_start_and_ends_where_the_route_is_at_that_fraction()
    {
        var arc = new WireRoute(WireShape.Arc, [new(0, 0, 0), new(0, 0.02f, 0), new(0.1f, 0.02f, 0), new(0.1f, 0, 0)]);
        var halfArc = arc.Partial(0.3f);
        Assert.Equal(WireShape.Arc, halfArc.Shape);
        Assert.Equal(arc.At(0.3f).X, halfArc.End.X, 1e-6f);
        Assert.Equal(arc.At(0.3f).Y, halfArc.End.Y, 1e-6f);
        Assert.Equal(arc.At(0.15f).X, halfArc.At(0.5f).X, 1e-6f);

        var bridge = new WireRoute(WireShape.Bridge, [new(0, 0, 0), new(0, 0.01f, 0), new(0.04f, 0.01f, 0), new(0.04f, 0, 0)]);
        var part = bridge.Partial(0.5f);
        Assert.Equal(bridge.Length / 2, part.Length, 1e-6f);
        Assert.Equal(0.02f, part.End.X, 1e-6f);
        Assert.Equal(0.01f, part.End.Y, 1e-6f);
        Assert.Same(bridge, bridge.Partial(1));
    }

    private static EditorSession MechanicalStation()
    {
        var s = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var file = File.OpenRead(Path.Combine(StudentTestSupport.Root, "guias", "estacion-mecanica.unicomp"));
        s.Load(file);
        return s;
    }

    [Fact]
    public void The_exploded_view_of_a_C4_assembly_generates_its_animation_and_the_assembly_is_the_same_backwards()
    {
        var s = MechanicalStation();
        using var live = s.Live;
        var mechanics = s.Views.Assembly.Mechanics;
        Assert.NotEmpty(mechanics.Explode);
        var step0 = mechanics.Explode[0];
        string part = step0.Parts[0];
        var rest = mechanics.Parts.First(p => p.Id == part).Pose.Position;

        var exploded = AnimationGenerator.Explode(s, mechanics.Explode);
        Assert.Equal(mechanics.Explode.Count * 1.5, exploded.Seconds, 6);
        Assert.Equal(mechanics.Explode.SelectMany(x => x.Parts).Distinct().Count(mechanics.Parts.Select(p => p.Id).Contains), exploded.Targets);
        s.Animation.Open = true;
        // Antes del primer paso la pieza está en su sitio; al acabarlo, separada lo que dice el paso.
        s.Animation.Seek(0);
        Assert.Equal(rest.X, s.Animation.PoseOf(part)!.Location.X, 1e-3f);
        s.Animation.Seek(S * 3 / 2);
        var moved = s.Animation.PoseOf(part)!.Location;
        var d = Unicomp.Core.Cad.Kernel.Vec.Scale(Unicomp.Core.Cad.Kernel.Vec.Normalize(step0.Direction), step0.Distance);
        Assert.Equal(rest.X + d.X, moved.X, 1e-2f);
        Assert.Equal(rest.Y + d.Y, moved.Y, 1e-2f);
        Assert.Equal(rest.Z + d.Z, moved.Z, 1e-2f);
        // Nada del montaje cambia (D-001).
        Assert.Equal(rest, s.Views.Assembly.Mechanics.Parts.First(p => p.Id == part).Pose.Position);

        // El ensamblado: el mismo movimiento al revés, y reemplaza al explosionado (uno por montaje).
        var assembled = AnimationGenerator.Explode(s, mechanics.Explode, assemble: true);
        var model = s.Views.Assembly.Animation!;
        Assert.Single(model.Generated);
        long total = (long)(assembled.Seconds * S);
        foreach (var t in new[] { 0L, S / 3, S, total / 2, total - S / 7 })
        {
            var forward = new AnimationSampler(model).Sample(total - t).Single(v => v.Target == part && v.Property == AnimProperties.Location).Value;
            s.Animation.Seek(t);
            Assert.Equal(forward[0], s.Animation.PoseOf(part)!.Location.X, 1e-2f);
        }
        s.Undo();
        Assert.Equal("explode", s.Views.Assembly.Animation!.Generated.Single().Params["mode"]);
    }

    [Fact]
    public void Without_saved_steps_the_automatic_explosion_of_C4_animates_without_writing_the_steps()
    {
        var s = MechanicalStation();
        using var live = s.Live;
        s.Views.EditMechanics("sin pasos", m => m.Explode.Clear());
        var model = s.Views.Assembly.Mechanics;
        var boxes = ExplodedView.Boxes(model, MechanicsLibraryTests.Commercials());
        var steps = ExplodedView.Auto(model, ExplodedView.Centers(boxes), boxes: boxes);
        Assert.NotEmpty(steps);
        var result = AnimationGenerator.Explode(s, steps);
        Assert.True(result.Targets > 0, result.Message);
        Assert.Empty(s.Views.Assembly.Mechanics.Explode);
        Assert.Equal(0, AnimationGenerator.Explode(new EditorSession(StudentTestSupport.ExportedCatalog()), []).Targets);
    }

    [Fact]
    public void The_turntable_circles_the_scene_once_in_eight_seconds_looking_at_its_center_and_cycles()
    {
        var (s, _) = Station();
        using var live = s.Live;
        var box = s.SceneBounds();
        var center = (box.Min.ToNumerics() + box.Max.ToNumerics()) / 2;
        var result = AnimationGenerator.Turntable(s, box);
        Assert.Equal(8, result.Seconds);
        var model = s.Views.Assembly.Animation!;
        Assert.Equal(new TimeRange(0, 8 * S), model.Range);
        s.Animation.Open = true;
        float? distance = null;
        for (int i = 0; i <= 32; i++)
        {
            s.Animation.Seek(i * 8 * S / 32);
            var view = s.Animation.CameraView(Vec3.Zero)!.Value;
            // A distancia constante (±1 %) del centro y mirándolo (el objetivo está en la recta del ojo al centro).
            float d = Vec3.Distance(view.Eye, center);
            distance ??= d;
            Assert.Equal(distance.Value, d, distance.Value * 0.01f);
            var toCenter = Vec3.Normalize(center - view.Eye);
            Assert.True(Vec3.Dot(toCenter, Vec3.Normalize(view.Target - view.Eye)) > 0.999f, $"a los {i * 0.25} s mira {view.Target}, no {center}");
        }
        // En ciclo: a los 10 s está donde a los 2 s.
        s.Animation.Seek(2 * S);
        var two = s.Animation.CameraView(Vec3.Zero)!.Value.Eye;
        s.Views.EditAnimation("más larga", m => m.Range = new TimeRange(0, 20 * S));
        s.Animation.Seek(10 * S);
        Assert.Equal(two.X, s.Animation.CameraView(Vec3.Zero)!.Value.Eye.X, 1e-4f);
        Assert.Equal(two.Z, s.Animation.CameraView(Vec3.Zero)!.Value.Eye.Z, 1e-4f);
    }
}
