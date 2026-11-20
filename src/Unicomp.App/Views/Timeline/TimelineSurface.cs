using Microsoft.UI.Xaml.Controls;
using XamlCanvas = Microsoft.UI.Xaml.Controls.Canvas;

namespace Unicomp.App.Views.Timeline;

/// <summary>
/// Un lienzo del panel de animación que puede tener el foco: con él, las teclas de Blender (I, Espacio, flechas, M…) mandan sobre las
/// globales (<c>KeyboardShortcutHost</c> lo trata como el lienzo del montaje y la ventana pone el contexto <c>anim</c>).
/// </summary>
internal sealed partial class TimelineSurface : XamlCanvas
{
    public TimelineSurface()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = false;
    }
}
