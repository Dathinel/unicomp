using Microsoft.UI.Windowing;
using Unicomp.App.Services.Documents;

namespace Microsoft.UI.Windowing
{
    internal sealed class AppWindow;
    internal sealed class AppWindowClosingEventArgs : EventArgs
    {
        public bool Cancel { get; set; }
    }
}

namespace Unicomp.App.Shell
{
    // Solo el entorno del evento: OnClosing se compila desde el fuente de producción.
    internal sealed partial class MainWindow(DocumentSession document, bool unsaved = false, bool allowClose = false)
    {
        private readonly DocumentSession? _document = document;
        private readonly bool _allowClose = allowClose;
        private bool HasChanges => _document?.HasChanges == true;
        private static TeamDouble Team => new(false);
        private CanvasDouble Canvas { get; } = new(new CodeDouble(unsaved));
        public int Confirmations { get; private set; }

        public bool NativeCloseCancelled()
        {
            var args = new AppWindowClosingEventArgs();
            OnClosing(new AppWindow(), args);
            return args.Cancel;
        }

        private Task ConfirmCloseAsync()
        {
            Confirmations++;
            return Task.CompletedTask;
        }

        private sealed record CodeDouble(bool HasUnsaved);
        private sealed record CanvasDouble(CodeDouble Code);
        private sealed record TeamDouble(bool Busy);
    }
}
