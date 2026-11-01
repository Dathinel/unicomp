using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Views;

/// <summary>El umbral de 4 px del lienzo 3D (diseno.md §3.10): un clic con pulso no orbita; el derecho desplaza desde el primer píxel.</summary>
public sealed class PointerGesturesTests
{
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
    public void Threshold_is_the_one_the_session_uses_for_moving_pieces()
    {
        var g = new PointerGestures(new DragGesture());
        g.Press(new Point2(0, 0));
        float justUnder = EditorSession.DragThreshold;
        Assert.Equal(CameraGesture.None, g.Move(new Point2(justUnder, 0), left: true, right: false, middle: false).Gesture);
        Assert.Equal(CameraGesture.Orbit, g.Move(new Point2(justUnder + 0.5f, 0), left: true, right: false, middle: false).Gesture);
    }
}
