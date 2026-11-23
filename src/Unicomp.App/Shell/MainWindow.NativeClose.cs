using Microsoft.UI.Windowing;
using Rodaje.App.Services.Crashes;

namespace Unicomp.App.Shell;

internal sealed partial class MainWindow
{
    // args.Cancel se decide dentro del evento; la espera y la pregunta continúan sin bloquear la interfaz.
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        bool busy = _document?.Busy == true || Team.Busy;
        if (_allowClose || !HasChanges && !Canvas.Code.HasUnsaved && !busy) return;

        args.Cancel = true;
        UiTask.Run(ConfirmCloseAsync());
    }
}
