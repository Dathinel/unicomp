// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
        private bool _allowClose = allowClose;
        private bool _confirmingClose;
        private bool _closed;
        private TimeSpan CloseWait { get; set; } = TimeSpan.FromSeconds(5);
        public void SetCloseWait(TimeSpan maximum) => CloseWait = maximum;
        public bool Closed => _closed;
        private void Close() => _closed = true;
        private bool HasChanges => _document?.HasChanges == true;
        private TeamDouble Team { get; } = new();
        public Task QueueTeamWork(Func<Task> work) => Team.Queue.Enqueue(work);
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
        private sealed class TeamDouble
        {
            public SerialWork Queue { get; } = new();
            public bool Busy => Queue.Busy;
            public Task<bool> DrainAsync(TimeSpan max) => Queue.DrainAsync(max);
        }
    }
}

namespace Unicomp.App
{
    internal static class App
    {
        internal static string? WriteError(string text)
        {
            File.AppendAllText(Path.Combine(Services.AppDataPaths.Root, "cierre.log"), text + Environment.NewLine);
            return null;
        }
    }
}
