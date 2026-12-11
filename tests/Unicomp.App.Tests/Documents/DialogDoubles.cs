// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Solo el límite nativo: los fuentes de DialogGate y ProjectMismatchDialog son los de producción.
// WinUI rechaza un segundo ContentDialog simultáneo. Este doble reproduce ese contrato sin interfaz.
namespace Microsoft.UI.Xaml
{
    internal sealed class XamlRoot;
    internal enum Visibility { Visible, Collapsed }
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
        public object? Content { get; set; }
        public bool IsPrimaryButtonEnabled { get; set; }
        public event EventHandler<ClosingEventArgs>? Closing;
        public static Func<ContentDialog, ContentDialogResult>? Answer { get; set; }
        public string? PrimaryButtonText { get; set; }
        public string? CloseButtonText { get; set; }
        public ContentDialogButton DefaultButton { get; set; }
        public int RequestedTheme { get; set; }

        public async Task<ContentDialogResult> ShowAsync()
        {
            if (Answer is { } answer) return answer(this);
            if (Active is not null) throw new InvalidOperationException("Ya hay otro ContentDialog abierto.");
            Active = this;
            try { return await _answer.Task; }
            finally { Active = null; }
        }

        public void Finish(ContentDialogResult result)
        {
            var args = new ClosingEventArgs();
            Closing?.Invoke(this, args);
            if (!args.Cancel) _answer.SetResult(result);
        }
    }
    internal sealed class ClosingEventArgs : EventArgs { public bool Cancel { get; set; } }
}

namespace Unicomp.App.Theme
{
    internal static class ThemeResources
    {
        public static int RequestedTheme => 0;
    }
}
