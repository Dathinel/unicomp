// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Rodaje.Core.Timing;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Animation;

/// <summary>
/// Ronda A1, la lógica del panel sin interfaz: la pose en el cabezal, «I», el autoclave, borrar claves, deshacer, guardar y abrir, y el cambio de
/// cámara por marcador. Todo por <see cref="AnimationSession"/> y <see cref="EditorSession"/>, como lo llama la App.
/// </summary>
public class AnimationSessionTests
{
    private const long S = Time.TicksPerSecond;
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    private static Ray Over(Hole hole)
    {
        var p = Board.Position(hole);
        return new Ray(new Vec3(p.X, 0.2f, p.Z), -Vec3.UnitY);
    }

    /// <summary>Una resistencia suelta en la mesa en (30, 0, 40) mm.</summary>
    private static (EditorSession Session, string Reference, string Uid) Scene()
    {
        var s = new EditorSession(TestCatalog.Create());
        string r = s.Views.AddComponent("resistencia_330", free3D: new Core.Geometry.Vector3(0.03f, 0, 0.04f));
        s.Animation.Open = true;
        return (s, r, s.Views.Circuit.Component(r).Uid);
    }

    private static SceneInstance Shown(EditorSession s, string reference) => s.Instances().Single(i => i.Reference == reference);

    [Fact]
    public void The_scene_shows_the_pose_at_the_playhead_only_while_the_panel_is_open()
    {
        var (s, r, uid) = Scene();
        s.Views.EditAnimation("claves", m =>
        {
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, 0, 10, KeyInterpolation.Linear);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, S, 30, KeyInterpolation.Linear);
        });
        s.Animation.Seek(S / 2);
        // Un solo eje con canal: x sale de las claves (20 mm) y y, z se quedan en el montaje.
        var at = Shown(s, r);
        Assert.Equal(0.020f, at.Position.X, 1e-5f);
        Assert.Equal(0.04f, at.Position.Z, 1e-6f);
        Assert.Equal(0.03f, s.Views.Layout.PlacementOf(r)!.Position.X, 1e-6f);

        s.Animation.Seek(S);
        Assert.Equal(0.030f, Shown(s, r).Position.X, 1e-5f);
        s.Animation.Open = false;
        Assert.Equal(0.03f, Shown(s, r).Position.X, 1e-6f);
        s.Animation.Open = true;
        s.Animation.Seek(0);
        Assert.Equal(0.010f, Shown(s, r).Position.X, 1e-5f);
    }

    [Fact]
    public void Rotation_keys_turn_the_piece_with_a_quaternion_and_visibility_keys_hide_it()
    {
        var (s, r, uid) = Scene();
        var turned = Quaternion.CreateFromAxisAngle(Vec3.UnitY, MathF.PI / 2);
        s.Views.EditAnimation("giro", m =>
        {
            foreach (var (index, value) in new[] { (0, 1.0), (1, 0.0), (2, 0.0), (3, 0.0) }) AnimationEdit.InsertKey(m, uid, AnimProperties.Rotation, index, 0, value);
            foreach (var (index, value) in new[] { (0, (double)turned.W), (1, turned.X), (2, turned.Y), (3, turned.Z) }) AnimationEdit.InsertKey(m, uid, AnimProperties.Rotation, index, S, value);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Visible, 0, 0, 1);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Visible, 0, 3 * S, 0);
        });
        foreach (var k in AnimationEdit.Keys(s.Views.Assembly.Animation!).Where(k => k.Property == AnimProperties.Rotation).ToList())
            s.Views.EditAnimation("lineal", m => AnimationEdit.SetInterpolation(m, [k], KeyInterpolation.Linear));
        s.Animation.Seek(S);
        var q = Shown(s, r).Orientation!.Value;
        Assert.True(Math.Abs(Quaternion.Dot(q, turned)) > 0.9999f);
        // La visibilidad es constante hasta la siguiente clave: oculta justo a los 3 s.
        s.Animation.Seek(3 * S - S / 30);
        Assert.Contains(s.Instances(), i => i.Reference == r);
        s.Animation.Seek(3 * S);
        Assert.DoesNotContain(s.Instances(), i => i.Reference == r);
    }

    [Fact]
    public void I_keys_what_is_selected_at_the_current_frame_as_one_undo_step_and_the_pose_follows_undo_and_redo()
    {
        var (s, r, uid) = Scene();
        s.SelectReference(r);
        s.Animation.StepFrames(15);
        Assert.Equal(1, s.Animation.InsertKey(KeyKind.LocationRotation));
        var model = s.Views.Assembly.Animation!;
        Assert.Equal(7, model.Actions.Single().Channels.Count);
        Assert.Equal(S / 2, model.Actions.Single().Channels[0].Keys.Single().Time);
        Assert.Equal(30, AnimationEdit.Channel(model, uid, AnimProperties.Location, 0)!.Keys.Single().Value, 1e-3);
        Assert.Equal(40, AnimationEdit.Channel(model, uid, AnimProperties.Location, 2)!.Keys.Single().Value, 1e-3);
        Assert.Equal("clave en R1", s.Views.History.UndoLabel);

        s.Views.Undo();
        Assert.Null(s.Views.Assembly.Animation);
        Assert.False(s.Animation.Evaluating);
        s.Views.Redo();
        Assert.True(s.Animation.Evaluating);
        Assert.Equal(0.03f, Shown(s, r).Position.X, 1e-5f);
    }

    [Fact]
    public void I_without_a_selection_says_what_to_pick_and_changes_nothing()
    {
        var (s, _, _) = Scene();
        Assert.Equal(0, s.Animation.InsertKey(KeyKind.Location));
        Assert.Contains("Elige", s.Animation.Notice);
        Assert.Null(s.Views.Assembly.Animation);
        Assert.False(s.Views.History.UndoLabel?.StartsWith("clave", StringComparison.Ordinal));
    }

    [Fact]
    public void Alt_I_and_Supr_delete_the_keys_at_the_cursor_or_the_selected_ones_and_undo_brings_them_back()
    {
        var (s, r, uid) = Scene();
        s.SelectReference(r);
        s.Animation.InsertKey(KeyKind.Location);
        s.Animation.StepFrames(30);
        s.Animation.InsertKey(KeyKind.Location);
        Assert.Equal(2, AnimationEdit.Channel(s.Views.Assembly.Animation!, uid, AnimProperties.Location, 0)!.Keys.Count);

        Assert.Equal(3, s.Animation.DeleteKeys(atCursor: true));
        Assert.All(s.Views.Assembly.Animation!.Actions.Single().Channels, c => Assert.Single(c.Keys));
        s.Views.Undo();
        Assert.All(s.Views.Assembly.Animation!.Actions.Single().Channels, c => Assert.Equal(2, c.Keys.Count));

        s.Animation.SelectKeys(AnimationEdit.Keys(s.Views.Assembly.Animation!).Where(k => k.Time == 0).ToList());
        Assert.Equal(3, s.Animation.DeleteKeys());
        Assert.Empty(s.Animation.Selection);
        Assert.Equal(S, s.Views.Assembly.Animation!.Actions.Single().Channels[0].Keys.Single().Time);
    }

    [Fact]
    public void With_autokey_dropping_a_piece_keys_it_instead_of_moving_the_assembly_and_keeps_where_it_started()
    {
        var (s, r, uid) = Scene();
        var start = s.Views.Layout.PlacementOf(r)!.Position;
        s.Animation.AutoKey = true;
        s.Animation.Seek(2 * S);
        Assert.True(s.BeginMove(r));
        s.MoveCursor(Over(new Hole("a", 20)));
        s.Click(Over(new Hole("a", 20)));
        // El montaje no se movió: sigue donde estaba.
        Assert.Equal(start, s.Views.Layout.PlacementOf(r)!.Position);
        Assert.Equal(EditorMode.Select, s.Mode);
        var x = AnimationEdit.Channel(s.Views.Assembly.Animation!, uid, AnimProperties.Location, 0)!.Keys;
        // Una clave de partida en el cuadro 0 con la posición del montaje y otra a los 2 s en el hueco a20.
        Assert.Equal([0, 2 * S], x.Select(k => k.Time));
        Assert.Equal(start.X * 1000, x[0].Value, 1e-3);
        Assert.Equal(Board.Position(new Hole("a", 20)).X * 1000, x[1].Value, 1e-1);
        Assert.Equal("mover R1 (clave)", s.Views.History.UndoLabel);

        s.Animation.Seek(0);
        Assert.Equal(start.X, Shown(s, r).Position.X, 1e-5f);
        s.Animation.Seek(2 * S);
        Assert.Equal(Board.Position(new Hole("a", 20)).X, Shown(s, r).Position.X, 1e-4f);
        s.Views.Undo();
        Assert.Null(s.Views.Assembly.Animation);
    }

    [Fact]
    public void Without_autokey_an_animated_piece_is_not_moved_blindly_and_says_why_but_an_unanimated_one_moves_as_always()
    {
        var (s, r, uid) = Scene();
        s.Views.EditAnimation("clave", m => AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, 0, 10));
        var start = s.Views.Layout.PlacementOf(r)!.Position;
        Assert.True(s.BeginMove(r));
        s.MoveCursor(Over(new Hole("a", 20)));
        s.Click(Over(new Hole("a", 20)));
        Assert.Equal(start, s.Views.Layout.PlacementOf(r)!.Position);
        Assert.Contains("autoclave", s.Notice);

        s.Animation.Open = false;
        Assert.True(s.BeginMove(r));
        s.MoveCursor(Over(new Hole("a", 20)));
        s.Click(Over(new Hole("a", 20)));
        Assert.NotEqual(start, s.Views.Layout.PlacementOf(r)!.Position);
    }

    [Fact]
    public void Autokey_on_R_keys_only_the_rotation()
    {
        var (s, r, uid) = Scene();
        s.Animation.AutoKey = true;
        s.SelectReference(r);
        s.Rotate();
        var model = s.Views.Assembly.Animation!;
        Assert.Equal(0, model.Actions.Single().Channels.Count(c => c.Property == AnimProperties.Location));
        Assert.Equal(4, model.Actions.Single().Channels.Count(c => c.Property == AnimProperties.Rotation));
        Assert.Equal(0, s.Views.Layout.PlacementOf(r)!.RotationDegrees);
        var q = Shown(s, r).Orientation!.Value;
        Assert.True(Math.Abs(Quaternion.Dot(q, Quaternion.CreateFromAxisAngle(Vec3.UnitY, MathF.PI / 2))) > 0.9999f);
    }

    [Fact]
    public void The_3D_paints_the_keyed_rotation_and_not_only_the_assembly_yaw()
    {
        // Revisión ucrev4: el 3D, las cámaras y la caja del zoom toman la matriz de SceneInstance.World, que lleva el giro de las claves.
        var (s, r, _) = Scene();
        s.Animation.AutoKey = true;
        s.SelectReference(r);
        s.Rotate();
        var shown = Shown(s, r);
        Assert.Equal(0, shown.RotationDegrees);
        var x = Vec3.TransformNormal(Vec3.UnitX, shown.World);
        Assert.Equal(0, x.X, 1e-5f);
        Assert.Equal(-1, x.Z, 1e-5f);
        Assert.Equal(shown.Position, shown.World.Translation);
    }

    [Fact]
    public void With_autokey_placing_a_piece_that_had_no_place_places_it_and_keys_nothing()
    {
        // Revisión ucrev4: una pieza puesta desde el esquema, sin sitio en el montaje, se coloca como siempre aunque el autoclave esté activo.
        var s = new EditorSession(TestCatalog.Create());
        s.Animation.Open = true;
        string r = s.Views.AddComponent("resistencia_330");
        s.Views.Layout.Remove(r);
        Assert.Null(s.Views.Layout.PlacementOf(r));
        s.Animation.AutoKey = true;
        s.Animation.Seek(S);
        Assert.True(s.BeginMove(r));
        s.MoveCursor(Over(new Hole("a", 20)));
        s.Click(Over(new Hole("a", 20)));
        Assert.NotNull(s.Views.Layout.PlacementOf(r));
        Assert.Null(s.Views.Assembly.Animation);
        Assert.Contains(s.Instances(), i => i.Reference == r && !i.Ghost);
    }

    [Fact]
    public void The_animation_survives_save_and_open_with_markers_cameras_and_the_pose()
    {
        var (s, r, uid) = Scene();
        s.SelectReference(r);
        s.Animation.ViewCamera = new OrbitCamera { Target = new Vec3(0.03f, 0, 0.04f), Distance = 0.2f, Yaw = 0.7f, Pitch = 0.4f };
        s.Animation.InsertKey(KeyKind.LocationRotation);
        s.Animation.Seek(S);
        s.Animation.AddCameraFromView();
        s.Animation.ToggleMarker();
        s.Animation.BindCameraToMarker();
        s.Animation.SetDuration(4);
        Assert.Equal(4 * S, s.Views.Assembly.Animation!.Range.End);
        using var file = new MemoryStream();
        s.Save(file, null);

        file.Position = 0;
        var reopened = new EditorSession(TestCatalog.Create());
        reopened.Load(file);
        var model = reopened.Views.Assembly.Animation!;
        Assert.Equal(4 * S, model.Range.End);
        Assert.Equal(2, model.Actions.Count);
        Assert.Equal("camara1", Assert.Single(model.Markers).CameraId);
        Assert.Equal(S, model.Markers[0].Time);
        Assert.Equal(7, model.Actions.Single(a => a.Target == uid).Channels.Count);
        Assert.Equal(model.Cameras[0].Id, reopened.Views.Assembly.Animation!.Cameras.Single().Id);
        reopened.Animation.Open = true;
        Assert.Equal(4 * S, reopened.Animation.Transport.Range.End);
        Assert.Equal(0.03f, Shown(reopened, "R1").Position.X, 1e-5f);
    }

    [Fact]
    public void A_camera_added_from_the_view_looks_from_where_the_view_was_and_markers_switch_cameras_at_the_playhead()
    {
        var (s, _, _) = Scene();
        var view = new OrbitCamera { Target = new Vec3(0.03f, 0, 0.04f), Distance = 0.25f, Yaw = 0.7f, Pitch = 0.4f };
        s.Animation.ViewCamera = view;
        var first = s.Animation.AddCameraFromView()!;
        var wanted = ViewPoint.From(view);
        s.Animation.Seek(S);
        view.Yaw = -1.2f;
        view.Pitch = 0.9f;
        view.Distance = 0.15f;
        var second = s.Animation.AddCameraFromView()!;
        var wanted2 = ViewPoint.From(view);
        Assert.Equal(["camara1", "camara2"], [first.Id, second.Id]);

        s.Animation.Seek(0);
        s.Animation.ActiveCameraId = null;
        Assert.False(s.Animation.BindCameraToMarker());
        s.Animation.ActiveCameraId = first.Id;
        Assert.True(s.Animation.BindCameraToMarker());
        s.Animation.Seek(S);
        s.Animation.ActiveCameraId = second.Id;
        Assert.True(s.Animation.BindCameraToMarker());
        Assert.Equal(["Cámara 1", "Cámara 2"], s.Views.Assembly.Animation!.Markers.Select(m => m.Name));

        s.Animation.Seek(0);
        Assert.Equal(first.Id, s.Animation.CameraAtCursor!.Id);
        var seen = s.Animation.CameraView(new Vec3(0.03f, 0, 0.04f))!.Value;
        Assert.True(Vec3.Distance(seen.Eye, wanted.Eye) < 1e-3f, $"{seen.Eye} contra {wanted.Eye}");
        Assert.True(Vec3.Distance(seen.Target, wanted.Target) < 2e-3f, $"{seen.Target} contra {wanted.Target}");

        s.Animation.Seek(S + S / 30);
        Assert.Equal(second.Id, s.Animation.CameraAtCursor!.Id);
        var seen2 = s.Animation.CameraView(new Vec3(0.03f, 0, 0.04f))!.Value;
        Assert.True(Vec3.Distance(seen2.Eye, wanted2.Eye) < 1e-3f);
        // Se aplica a la cámara orbital como la vio el que la creó.
        var applied = new OrbitCamera();
        seen2.ApplyTo(applied);
        Assert.True(Vec3.Distance(applied.Position, wanted2.Eye) < 1e-3f);
        Assert.Equal(view.Yaw, applied.Yaw, 1e-2f);
        Assert.Equal(view.Pitch, applied.Pitch, 1e-2f);
    }

    [Fact]
    public void The_rows_list_each_animated_object_with_its_channels_and_flag_the_ones_that_no_longer_exist()
    {
        var (s, r, uid) = Scene();
        s.Views.EditAnimation("claves", m =>
        {
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, 0, 1);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, S, 2);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 2, S, 2);
            AnimationEdit.InsertKey(m, "borrada", AnimProperties.Visible, 0, 0, 1);
        });
        var rows = s.Animation.Rows();
        Assert.Equal(["R1", "Ubicación X", "Ubicación Z", "falta borrada", "Visible"], rows.Select(x => x.Label));
        Assert.Equal(2, rows[0].KeyCount);
        Assert.False(rows[0].Missing);
        Assert.True(rows[3].Missing);
        Assert.True(rows[4].Missing);
        Assert.Equal(r, s.Views.Circuit.ByUid(uid)!.Reference);
    }

    [Fact]
    public void Cycle_extrapolation_on_the_selected_channels_repeats_the_span_and_undoes()
    {
        var (s, r, uid) = Scene();
        s.Views.EditAnimation("claves", m =>
        {
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, 0, 0, KeyInterpolation.Linear);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, S, 10, KeyInterpolation.Linear);
        });
        s.Animation.SelectKeys([new KeyRef(uid, AnimProperties.Location, 0, 0)]);
        s.Animation.SetExtrapolationOfSelection(Extrapolation.Cycle);
        s.Animation.Seek(S + S / 2);
        Assert.Equal(5, s.Animation.PoseOf(uid)!.Location.X, 1e-3);
        s.Views.Undo();
        Assert.Equal(10, s.Animation.PoseOf(uid)!.Location.X, 1e-3);
    }

    [Fact]
    public void Channel_labels_name_the_quaternion_components_W_X_Y_Z_and_the_location_axes_X_Y_Z()
    {
        Assert.Equal(["Rotación W", "Rotación X", "Rotación Y", "Rotación Z"], Enumerable.Range(0, 4).Select(i => AnimationSession.ChannelLabel(AnimProperties.Rotation, i)));
        Assert.Equal(["Ubicación X", "Ubicación Y", "Ubicación Z"], Enumerable.Range(0, 3).Select(i => AnimationSession.ChannelLabel(AnimProperties.Location, i)));
        Assert.Equal("Visible", AnimationSession.ChannelLabel(AnimProperties.Visible, 0));
    }

    [Fact]
    public void Moving_and_scaling_the_selected_keys_follow_the_selection_and_undo_in_one_step_each()
    {
        var (s, _, uid) = Scene();
        s.Views.EditAnimation("claves", m =>
        {
            foreach (var t in new[] { 0, S, 2 * S }) AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, t, t / S);
        });
        s.Animation.SelectKeys([new KeyRef(uid, AnimProperties.Location, 0, S), new KeyRef(uid, AnimProperties.Location, 0, 2 * S)]);
        s.Animation.MoveSelected(S / 2);
        Assert.Equal([0, S + S / 2, 2 * S + S / 2], AnimationEdit.Channel(s.Views.Assembly.Animation!, uid, AnimProperties.Location, 0)!.Keys.Select(k => k.Time));
        Assert.Equal(2, s.Animation.Selection.Count);
        Assert.Contains(new KeyRef(uid, AnimProperties.Location, 0, S + S / 2), s.Animation.Selection);
        s.Animation.ScaleSelected(2);
        s.Views.Undo();
        s.Views.Undo();
        Assert.Equal([0, S, 2 * S], AnimationEdit.Channel(s.Views.Assembly.Animation!, uid, AnimProperties.Location, 0)!.Keys.Select(k => k.Time));
        // Lo que ya no existe se suelta de la selección al sincronizar.
        Assert.Empty(s.Animation.Selection);
    }

    [Fact]
    public void Playing_moves_the_playhead_with_wall_time_and_the_pose_between_frames()
    {
        var (s, r, uid) = Scene();
        s.Views.EditAnimation("claves", m =>
        {
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, 0, 0, KeyInterpolation.Linear);
            AnimationEdit.InsertKey(m, uid, AnimProperties.Location, 0, S, 100, KeyInterpolation.Linear);
        });
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        s.Animation.TogglePlay(t0);
        Assert.True(s.Animation.Transport.Playing);
        Assert.True(s.Animation.Tick(t0 + System.Diagnostics.Stopwatch.Frequency / 4));
        // 0,25 s: 25 mm (entre cuadros: 7,5 es el cuadro 7 a 30 fps y se evalúa en el tiempo exacto).
        Assert.Equal(0.025f, Shown(s, r).Position.X, 2e-4f);
        s.Animation.TogglePlay(t0 + System.Diagnostics.Stopwatch.Frequency / 4);
        Assert.False(s.Animation.Transport.Playing);
        Assert.Equal(7, s.Animation.Transport.Frame);
    }
}
