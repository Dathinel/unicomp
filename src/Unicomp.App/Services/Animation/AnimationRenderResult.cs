using System.ComponentModel;
using System.Diagnostics;

namespace Unicomp.App.Services.Animation;

internal static class AnimationRenderResult
{
    public static void Open(AnimationExportRequest request)
    {
        if (request.Format == AnimationExportFormat.Rodaje)
        {
            try
            {
                using var opened = Process.Start(new ProcessStartInfo(request.Output) { UseShellExecute = true });
                return;
            }
            catch (Win32Exception) { }
        }
        string folder = request.Format == AnimationExportFormat.Png ? request.Output : Path.GetDirectoryName(request.Output)!;
        using var explorer = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }
}
