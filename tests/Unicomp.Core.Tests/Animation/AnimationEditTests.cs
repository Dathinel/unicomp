// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;
using Unicomp.Core.Animation;

namespace Unicomp.Core.Tests.Animation;

/// <summary>Ronda A1: las reglas de edición de claves, marcadores y cámaras, a mano (las de Blender van en <see cref="AnimationEditBlenderTests"/>).</summary>
public class AnimationEditTests
{
    private const long S = Time.TicksPerSecond;

    private static AnimationModel Model() => new();

    private static KeyRef Loc(string target, long time, int index = 0) => new(target, AnimProperties.Location, index, time);

    private static AnimChannel Channel(AnimationModel m, string target, int index = 0) => AnimationEdit.Channel(m, target, AnimProperties.Location, index)!;

    [Fact]
    public void Inserting_keeps_the_keys_sorted_and_a_second_insert_at_the_same_tick_replaces_the_value()
    {
        var m = Model();
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, 2 * S, 5);
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, 0, 1);
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, S, 3);
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, S, 4);
        var keys = Channel(m, "r1").Keys;
        Assert.Equal([0, S, 2 * S], keys.Select(k => k.Time));
        Assert.Equal([1, 4, 5], keys.Select(k => k.Value));
        Assert.Single(m.Actions);
    }

    [Fact]
    public void Channels_are_created_in_a_stable_order_whatever_order_they_are_keyed()
    {
        var m = Model();
        foreach (var (property, index) in new[] { (AnimProperties.Rotation, 2), (AnimProperties.Location, 1), (AnimProperties.Location, 0), (AnimProperties.Rotation, 0) })
            AnimationEdit.InsertKey(m, "r1", property, index, 0, 1);
        Assert.Equal(["location0", "location1", "rotation0", "rotation2"], m.Actions[0].Channels.Select(c => c.Property + c.Index));
        Assert.Null(m.Problem());
    }

    [Fact]
    public void Deleting_the_last_key_of_a_channel_removes_the_channel_and_then_the_action()
    {
        var m = Model();
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, 0, 1);
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 1, 0, 1);
        Assert.True(AnimationEdit.DeleteKey(m, Loc("r1", 0)));
        Assert.Single(m.Actions[0].Channels);
        Assert.False(AnimationEdit.DeleteKey(m, Loc("r1", 0)));
        Assert.True(AnimationEdit.DeleteKey(m, Loc("r1", 0, 1)));
        Assert.Empty(m.Actions);
    }

    [Fact]
    public void Moving_keys_carries_free_handles_and_replaces_a_key_that_lands_on_another()
    {
        var m = Model();
        foreach (var (t, v) in new (long, double)[] { (0, 0), (S, 1), (2 * S, 0) }) AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, t, v);
        var mid = Loc("r1", S);
        AnimationEdit.SetHandleType(m, [mid], HandleType.Free);
        AnimationEdit.SetHandle(m, mid, left: false, S + S / 4, 1.5);
        var moved = AnimationEdit.MoveKeys(m, [mid], S / 2, 0.5);
        Assert.Equal(Loc("r1", S + S / 2), Assert.Single(moved));
        var key = Channel(m, "r1").Keys[1];
        Assert.Equal(1.5, key.Value, 1e-9);
        Assert.Equal(S + S / 2 + S / 4, key.HandleR.Time, 1);
        Assert.Equal(2.0, key.HandleR.Value, 1e-9);

        // Encima de la última: la movida gana.
        AnimationEdit.MoveKeys(m, [moved[0]], S / 2, 9);
        var keys = Channel(m, "r1").Keys;
        Assert.Equal(2, keys.Count);
        Assert.Equal(9 + 1.5, keys[1].Value, 1e-9);
    }

    [Fact]
    public void Dragging_an_automatic_handle_makes_both_aligned_and_mirrors_the_other_with_its_own_length()
    {
        var m = Model();
        foreach (var (t, v) in new (long, double)[] { (0, 0), (S, 1), (2 * S, 0) }) AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, t, v);
        var mid = Loc("r1", S);
        var before = Channel(m, "r1").Keys[1];
        double lengthLeft = Math.Sqrt(Math.Pow(before.HandleL.Time - S, 2) + Math.Pow(before.HandleL.Value - 1, 2));
        AnimationEdit.SetHandle(m, mid, left: false, S + S / 3, 2);
        var key = Channel(m, "r1").Keys[1];
        Assert.Equal(HandleType.Aligned, key.HandleTypeL);
        Assert.Equal(HandleType.Aligned, key.HandleTypeR);
        Assert.Equal(2, key.HandleR.Value, 1e-6);
        // Opuesto: el izquierdo cae abajo y a la izquierda, y mide lo mismo que antes.
        Assert.True(key.HandleL.Value < 1 && key.HandleL.Time < S);
        double newLeft = Math.Sqrt(Math.Pow(key.HandleL.Time - S, 2) + Math.Pow(key.HandleL.Value - 1, 2));
        Assert.Equal(lengthLeft, newLeft, 1e-3 * lengthLeft);
        // El evaluador respeta el manejador arrastrado: justo tras la clave la curva sube hacia él.
        var prepared = FCurveEvaluator.Prepare(Channel(m, "r1"), Rational.Fps30);
        Assert.True(prepared.Evaluate(S + S / 10) > 1);
    }

    [Fact]
    public void A_handle_never_crosses_its_key_in_time()
    {
        var m = Model();
        foreach (var (t, v) in new (long, double)[] { (0, 0), (S, 1) }) AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, t, v);
        AnimationEdit.SetHandle(m, Loc("r1", S), left: true, 2 * S, 0.5);
        Assert.True(Channel(m, "r1").Keys[1].HandleL.Time <= S);
    }

    [Fact]
    public void Scaling_keys_about_a_pivot_scales_their_times_and_refuses_a_non_positive_factor()
    {
        var m = Model();
        foreach (var t in new[] { S, 2 * S, 4 * S }) AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, t, 1);
        var moved = AnimationEdit.ScaleKeys(m, AnimationEdit.Keys(m).ToList(), S, 0.5);
        Assert.Equal([S, S + S / 2, S + 3 * S / 2], moved.Select(k => k.Time).Order());
        Assert.Throws<ArgumentOutOfRangeException>(() => AnimationEdit.ScaleKeys(m, moved, 0, 0));
    }

    [Fact]
    public void Copy_and_paste_keep_the_relative_times_and_retarget_a_single_object()
    {
        var m = Model();
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, S, 1);
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, 2 * S, 3);
        var clip = AnimationEdit.Copy(m, AnimationEdit.Keys(m).ToList());
        var pasted = AnimationEdit.Paste(m, clip, 10 * S, "r2");
        Assert.Equal([10 * S, 11 * S], pasted.Select(k => k.Time).Order());
        Assert.All(pasted, k => Assert.Equal("r2", k.Target));
        Assert.Equal([1.0, 3.0], Channel(m, "r2").Keys.Select(k => k.Value));
        Assert.Equal(2, Channel(m, "r1").Keys.Count);
    }

    [Fact]
    public void Next_and_previous_key_skip_the_cursor_itself_and_can_be_limited_to_some_objects()
    {
        var m = Model();
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, S, 1);
        AnimationEdit.InsertKey(m, "r2", AnimProperties.Location, 0, 2 * S, 1);
        AnimationEdit.InsertKey(m, "r1", AnimProperties.Location, 0, 3 * S, 1);
        Assert.Equal(2 * S, AnimationEdit.NextKeyTime(m, S));
        Assert.Equal(3 * S, AnimationEdit.NextKeyTime(m, S, new HashSet<string> { "r1" }));
        Assert.Equal(S, AnimationEdit.PreviousKeyTime(m, 2 * S));
        Assert.Null(AnimationEdit.NextKeyTime(m, 3 * S));
        Assert.Null(AnimationEdit.PreviousKeyTime(m, S));
    }

    [Fact]
    public void Markers_stay_sorted_one_per_tick_and_can_be_moved_over_another()
    {
        var m = Model();
        AnimationEdit.AddMarker(m, 3 * S);
        AnimationEdit.AddMarker(m, S, "Inicio");
        AnimationEdit.AddMarker(m, S, "Planta");
        Assert.Equal([S, 3 * S], m.Markers.Select(x => x.Time));
        Assert.Equal("Planta", m.Markers[0].Name);
        Assert.Equal("Marcador 1", m.Markers[1].Name);
        AnimationEdit.MoveMarker(m, S, 3 * S);
        Assert.Equal("Planta", Assert.Single(m.Markers).Name);
        Assert.True(AnimationEdit.RemoveMarker(m, 3 * S));
        Assert.Empty(m.Markers);
    }

    [Fact]
    public void The_active_camera_is_the_one_of_the_last_bound_marker_and_before_the_first_it_is_the_first()
    {
        var m = Model();
        var a = AnimationEdit.AddCamera(m);
        var b = AnimationEdit.AddCamera(m);
        Assert.Equal(["camara1", "camara2"], m.Cameras.Select(c => c.Id));
        Assert.Equal(["Cámara 1", "Cámara 2"], m.Cameras.Select(c => c.Name));
        Assert.Null(AnimationEdit.ActiveCamera(m, 0));
        AnimationEdit.BindCamera(m, 2 * S, a.Id);
        AnimationEdit.BindCamera(m, 5 * S, b.Id);
        AnimationEdit.AddMarker(m, 7 * S, "Sin cámara");
        Assert.Equal(a.Id, AnimationEdit.ActiveCamera(m, 0)!.Id);
        Assert.Equal(a.Id, AnimationEdit.ActiveCamera(m, 2 * S)!.Id);
        Assert.Equal(a.Id, AnimationEdit.ActiveCamera(m, 5 * S - 1)!.Id);
        Assert.Equal(b.Id, AnimationEdit.ActiveCamera(m, 5 * S)!.Id);
        Assert.Equal(b.Id, AnimationEdit.ActiveCamera(m, 9 * S)!.Id);
        Assert.Equal("Cámara 1", m.Markers[0].Name);
        Assert.Throws<ArgumentException>(() => AnimationEdit.BindCamera(m, 0, "nadie"));
    }

    [Fact]
    public void Removing_a_camera_removes_its_action_and_unbinds_its_markers()
    {
        var m = Model();
        var a = AnimationEdit.AddCamera(m);
        AnimationEdit.InsertKey(m, a.Id, AnimProperties.Location, 0, 0, 1);
        AnimationEdit.BindCamera(m, S, a.Id);
        Assert.True(AnimationEdit.RemoveCamera(m, a.Id));
        Assert.Empty(m.Actions);
        Assert.Null(m.Markers[0].CameraId);
        Assert.Null(AnimationEdit.ActiveCamera(m, S));
        Assert.False(AnimationEdit.RemoveCamera(m, a.Id));
    }

    [Fact]
    public void An_empty_model_with_the_default_rate_and_range_is_empty_and_any_edit_makes_it_not()
    {
        var m = Model();
        Assert.True(m.IsEmpty);
        AnimationEdit.AddMarker(m, 0);
        Assert.False(m.IsEmpty);
        Assert.False(new AnimationModel { FrameRate = Rational.Fps24 }.IsEmpty);
    }
}

public class AnimationJsonRoundTripTests
{
    [Fact]
    public void Range_rate_markers_and_cameras_survive_the_montaje_json_round_trip()
    {
        var a = new Core.Serialization.Assembly();
        a.Animation = new AnimationModel { FrameRate = Rational.Ntsc30, Range = new TimeRange(Time.TicksPerSecond, 4 * Time.TicksPerSecond) };
        AnimationEdit.AddCamera(a.Animation);
        AnimationEdit.BindCamera(a.Animation, 2 * Time.TicksPerSecond, "camara1");
        string json = Core.Serialization.AssemblyJson.Write(a);
        var back = Core.Serialization.AssemblyJson.Read(json).Animation!;
        Assert.Equal(new TimeRange(Time.TicksPerSecond, 4 * Time.TicksPerSecond), back.Range);
        Assert.Equal(Rational.Ntsc30, back.FrameRate);
        Assert.Equal("camara1", back.Markers.Single().CameraId);
        Assert.Equal("Cámara 1", back.Cameras.Single().Name);
        Assert.Equal(new CameraLens(), back.Cameras.Single().Lens);
    }
}
