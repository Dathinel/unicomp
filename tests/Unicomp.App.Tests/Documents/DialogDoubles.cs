// Solo el límite nativo: los fuentes de DialogGate y ProjectMismatchDialog son los de producción.
// WinUI rechaza un segundo ContentDialog simultáneo. Este doble reproduce ese contrato sin interfaz.
namespace Microsoft.UI.Xaml
{
    internal sealed class XamlRoot;
}

namespace Microsoft.UI.Xaml.Controls
{
    internal enum ContentDialogResult { None, Primary, Secondary }
    internal enum ContentDialogButton { Close, Primary }

    internal sealed class ContentDialog
    {
        private readonly TaskCompletionSource<ContentDialogResult> _answer = new();
        public static ContentDialog? Active { get; private set; }
        public XamlRoot? XamlRoot { get; set; }
        public string? Title { get; set; }
        public string? Content { get; set; }
        public string? PrimaryButtonText { get; set; }
        public string? CloseButtonText { get; set; }
        public ContentDialogButton DefaultButton { get; set; }
        public int RequestedTheme { get; set; }

        public async Task<ContentDialogResult> ShowAsync()
        {
            if (Active is not null) throw new InvalidOperationException("Ya hay otro ContentDialog abierto.");
            Active = this;
            try { return await _answer.Task; }
            finally { Active = null; }
        }

        public void Finish(ContentDialogResult result) => _answer.SetResult(result);
    }
}

namespace Unicomp.App.Theme
{
    internal static class ThemeResources
    {
        public static int RequestedTheme => 0;
    }
}
