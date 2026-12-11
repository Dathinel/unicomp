// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Views;

/// <summary>El umbral de 4 px del lienzo 3D (diseno.md §3.10): un clic con pulso no orbita; el derecho desplaza desde el primer píxel.</summary>
public sealed class PointerGesturesTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Shift_or_hand_pans_with_left_button(bool shift, bool hand)
    {
        var g = new PointerGestures(new DragGesture()) { HandMode = hand };
        g.Press(new Point2(10, 10));
        Assert.Equal((CameraGesture.Pan, 1f, 2f), g.Move(new Point2(11, 12), true, false, false, shift));
        Assert.Equal(CameraGesture.Pan, g.Move(new Point2(20, 20), true, false, false, shift).Gesture);
        Assert.True(g.Dragged);
        g.Release();
        Assert.Equal(CameraGesture.None, g.Move(new Point2(30, 30), true, false, false, shift).Gesture);
    }

    [Fact]
    public void Shift_without_a_button_does_not_pan_and_releasing_shift_restores_orbit()
    {
        var g = new PointerGestures(new DragGesture());
        g.Press(new Point2(0, 0));
        Assert.Equal(CameraGesture.None, g.Move(new Point2(1, 0), false, false, false, true).Gesture);
        Assert.Equal(CameraGesture.Pan, g.Move(new Point2(6, 0), true, false, false, true).Gesture);
        Assert.Equal(CameraGesture.Orbit, g.Move(new Point2(7, 0), true, false, false).Gesture);
    }

    [Fact]
    public void Left_drag_orbits_only_after_the_threshold()
    {
        var g = new PointerGestures(new DragGesture());
        g.Press(new Point2(100, 100));
        Assert.Equal(CameraGesture.None, g.Move(new Point2(102, 101), left: true, right: false, middle: false).Gesture);
        Assert.Equal(CameraGesture.None, g.Move(new Point2(103, 101), left: true, right: false, middle: false).Gesture);
        var (gesture, dx, dy) = g.Move(new Point2(105, 101), left: true, right: false, middle: false);
        Assert.Equal(CameraGesture.Orbit, gesture);
        Assert.Equal((2f, 0f), (dx, dy));
        // Una vez arrastrando, volver cerca del origen sigue orbitando.
        Assert.Equal(CameraGesture.Orbit, g.Move(new Point2(101, 100), left: true, right: false, middle: false).Gesture);
        g.Release();
        Assert.Equal(CameraGesture.None, g.Move(new Point2(200, 200), left: false, right: false, middle: false).Gesture);
    }

    [Fact]
    public void Right_or_middle_button_pans_from_the_first_pixel()
    {
        var g = new PointerGestures(new DragGesture());
        g.Press(new Point2(10, 10));
        var (gesture, dx, dy) = g.Move(new Point2(11, 13), left: false, right: true, middle: false);
        Assert.Equal((CameraGesture.Pan, 1f, 3f), (gesture, dx, dy));
        Assert.Equal(CameraGesture.Pan, g.Move(new Point2(12, 13), left: false, right: false, middle: true).Gesture);
    }

    [Fact]
    public void Losing_capture_closes_the_gesture_without_a_click()
    {
        var shared = new DragGesture(); // La misma instancia que usa la sesión: «clic o arrastre» es una sola decisión.
        var g = new PointerGestures(shared);
        g.Press(new Point2(100, 100));
        g.Move(new Point2(102, 101), left: true, right: false, middle: false);
        // Alt+Tab o un diálogo quitan la captura sin «botón soltado»: se aborta, no es un clic.
        Assert.True(g.Cancel());
        Assert.False(shared.Pressed);
        Assert.Equal(CameraGesture.None, g.Move(new Point2(150, 101), left: true, right: false, middle: false).Gesture);
        Assert.False(g.Cancel()); // Sin pulsación en curso no hay gesto que abortar.
    }

    [Fact]
    public void Threshold_is_the_one_the_session_uses_for_moving_pieces()
    {
        var g = new PointerGestures(new DragGesture());
        g.Press(new Point2(0, 0));
        float justUnder = EditorSession.DragThreshold;
        Assert.Equal(CameraGesture.None, g.Move(new Point2(justUnder, 0), left: true, right: false, middle: false).Gesture);
        Assert.Equal(CameraGesture.Orbit, g.Move(new Point2(justUnder + 0.5f, 0), left: true, right: false, middle: false).Gesture);
    }
}
