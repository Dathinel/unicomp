// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Unicomp.App.Services.Documents;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;

namespace Microsoft.UI.Xaml.Controls
{
    internal enum Orientation { Horizontal }
    internal sealed class TextBlock { public string Text { get; set; } = ""; public Visibility Visibility { get; set; } }
    internal sealed class TextBox { public string Text { get; set; } = ""; public string Header { get; set; } = ""; }
    internal sealed class StackPanel
    {
        public List<object> Children { get; } = [];
        public int Spacing { get; set; }
        public Orientation Orientation { get; set; }
    }
    internal sealed class ScrollViewer { public object? Content { get; set; } public int MaxHeight { get; set; } public bool IsEnabled { get; set; } }
    internal sealed class ComboBox
    {
        public string Header { get; set; } = "";
        public int SelectedIndex { get; set; }
        public List<string> Items { get; } = [];
    }
    internal sealed class Button(string label, Action click)
    {
        public string Label { get; } = label;
        public bool IsEnabled { get; set; } = true;
        public void Click() => click();
    }
}

namespace Unicomp.App.Shell
{
    internal static class EditorServices
    {
        public static Action? Preparing { get; set; }
        public static string LibraryDirectory { get { Preparing?.Invoke(); return AppContext.BaseDirectory; } }
        public static Unicomp.Core.Catalog.LibrarySet LoadLibrary() => throw new InvalidOperationException("La conexión a la puerta no debe cargar la biblioteca.");
    }
}

namespace Unicomp.App.Views.Team
{
    // Se compila TeamView.Git.cs entero: los botones y las colas son los de producción, sin abrir WinUI.
    internal sealed partial class TeamView
    {
        private readonly SerialWork _queue = new();
        private readonly ServicesDouble _services;
        private const bool _closed = false;
        private readonly StackPanel TeamTasks = new();
        private readonly XamlRoot XamlRoot = new();
        private readonly TeamIdentity Me = TeamIdentity.From("Ana", null, null)!;
        private string Folder { get; }
        public Func<Task>? FlushCodeAsync { get; set; }
        public Func<int, Func<bool>, Action, Action, Task<bool>>? MergeWriteAsync { get; set; }
        public Func<int, Func<bool>, Action, Action, Task<bool>>? MergePrepareAsync { get; set; }
        public Func<bool>? DocumentHasChanges { get; set; }
        public Func<bool>? DocumentDiskStale { get; set; }
        public Func<string, Task<bool>>? ReloadDocumentAsync { get; set; }
        public Func<Action?, Func<int>?, Task<bool>>? RestoreBeforeMergeAsync { get; set; }
        public Action? MarkDiskStale { get; set; }
        public Func<int>? DocumentGeneration { get; set; }
        public Action? CodeReplaced { get; set; }
        public Action? WorkStarting { get; set; }
        public List<string> Errors => _services.Shell.Errors;
        public IReadOnlyList<object> Controls => TeamTasks.Children;

        public TeamView(DocumentSession document, string folder)
        {
            Folder = folder;
            _services = new(document.Editor);
            FlushCodeAsync = () => document.SaveCodeAsync(() => Task.CompletedTask);
            MergeWriteAsync = (generation, current, write, apply) => document.MergeWriteAsync(generation, current,
                () => { WorkStarting?.Invoke(); write(); }, apply);
            MergePrepareAsync = (generation, current, write, apply) => document.MergePrepareAsync(generation, current,
                () => { WorkStarting?.Invoke(); write(); }, apply);
            DocumentHasChanges = () => document.HasChanges;
            DocumentDiskStale = () => document.DiskStale;
            ReloadDocumentAsync = path => document.OpenAsync(path, acceptDisk: true);
            RestoreBeforeMergeAsync = document.RestoreBeforeMergeAsync;
            MarkDiskStale = document.MarkDiskStale;
            DocumentGeneration = () => document.Generation;
            ShowGit(folder);
        }

        public Task<bool> DrainAsync() => _queue.DrainAsync(TimeSpan.FromSeconds(30));
        private static bool HasIdentity() => true;
        public bool CanWrite { get; set; } = true;
        private bool Writable() => CanWrite;
        private bool SameDocument(int generation, string message)
        {
            // Como en la vista real: lo que no se hace por ser de otro documento se avisa.
            if (DocumentGeneration!() == generation) return true;
            _services.Shell.Notify(NotificationSeverity.Warning, message, "otro documento");
            return false;
        }
        private static TextBlock TeamText(string text) => new() { Text = text };
        private static TextBox TeamInput(string label, string text = "") => new() { Header = label, Text = text };
        private static Button Button(string label, Action action) => new(label, action);
        private static void Publish(DiffOverlay? overlay) { }
        private static void Refresh(bool force) { }
        private sealed class ServicesDouble(EditorSession session)
        {
            public EditorSession Session { get; } = session;
            public ShellDouble Shell { get; } = new();
        }
        private sealed class ShellDouble
        {
            public List<string> Errors { get; } = [];
            public string? LastRefresh { get; private set; }
            public void Notify(NotificationSeverity severity, string title, string message) => Errors.Add(title + ": " + message);
            public void Refresh(string message) => LastRefresh = message;
        }
    }
}
