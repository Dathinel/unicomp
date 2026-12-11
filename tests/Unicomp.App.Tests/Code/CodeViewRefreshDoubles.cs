// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Documents;
using Unicomp.App.Views.Code.Logic;

namespace Unicomp.App.Views.Code;

// Refresh y el guardado son los de producción; solo se sustituye su entorno visual.
internal sealed partial class CodeView
{
    private sealed class MicroState
    {
        public required string Reference;
        public string? Firmware;
        public readonly List<CodeFile> Files = [];
    }

    private readonly Dictionary<string, MicroState> _micros = new(StringComparer.Ordinal);
    private readonly ServicesDouble _services = new();
    private readonly BoxDouble _microBox = new();
    private MicroState? _current;
    private string? _signature;
    private bool _syncing;
    private readonly List<Task> _tasks = [];

    public CodeView(DocumentSession session, CodeFile initial)
    {
        SaveSession = session;
        _services.Session.Views.Circuit.Add(new MicroDouble("U1", initial.Path));
        _current = new MicroState { Reference = "U1", Firmware = initial.Path };
        _current.Files.Add(initial);
        _micros.Add("U1", _current);
        Refresh();
    }

    public CodeFile Visible => _current!.Files[0];
    public bool Syncing => _syncing;
    public int TabRefreshes { get; private set; }
    public string? Hint => _services.Shell.Message;
    public void AddMicro(string reference, CodeFile file)
    {
        _services.Session.Views.Circuit.Add(new MicroDouble(reference, file.Path));
        var state = new MicroState { Reference = reference, Firmware = file.Path };
        state.Files.Add(file);
        _micros.Add(reference, state);
    }

    public void Link(string path, string reference = "U1", bool refresh = true)
    {
        _services.Session.Views.Circuit.Single(m => m.Reference == reference).Firmware = path;
        if (refresh) Refresh();
    }

    public Task FinishAsync() => Task.WhenAll(_tasks);
    public void ForgetCompletedTasks() => _tasks.RemoveAll(task => task.IsCompleted);
    private void UiRun(Task task) => _tasks.Add(task);
    private static void EnsureMontaje() { }
    private static void SavedInLanguage(CodeFile file) { }
    private void RebuildTabs() => TabRefreshes++;
    private static void ShowEmpty(string message, object[] actions) { }

    private void Select(string reference)
    {
        if (!_micros.TryGetValue(reference, out var state))
        {
            string path = _services.Session.Views.Circuit.Single(m => m.Reference == reference).Firmware;
            state = new MicroState { Reference = reference, Firmware = path };
            state.Files.Add(CodeFile.Load(path));
            _micros.Add(reference, state);
        }
        _current = state;
    }

    private sealed class ServicesDouble
    {
        public SessionDouble Session { get; } = new();
        public ShellDouble Shell { get; } = new();
    }
    private sealed class SessionDouble
    {
        public ViewsDouble Views { get; } = new();
    }
    private sealed class ViewsDouble
    {
        public List<MicroDouble> Circuit { get; } = [];
        public CatalogDouble Catalog { get; } = new();
    }
    private sealed class MicroDouble(string reference, string firmware)
    {
        public string Reference { get; } = reference;
        public string Firmware { get; set; } = firmware;
        public string Fqbn { get; } = "placa";
        public string DefinitionId { get; } = "micro";
    }
    private sealed class CatalogDouble
    {
        public string Name { get; } = "Micro";
        public CatalogDouble Get(string id) => this;
    }
    private sealed class ShellDouble
    {
        public string? Message { get; private set; }
        public void Hint(string message) => Message = message;
    }
    private sealed class BoxDouble
    {
        public List<string> Items { get; } = [];
        public int SelectedIndex { get; set; }
        public string? SelectedItem => SelectedIndex < 0 ? null : Items[SelectedIndex];
    }
    private static class MicroBench
    {
        public static List<MicroDouble> Micros(List<MicroDouble> circuit, CatalogDouble catalog) =>
            circuit.Select(m => new MicroDouble(m.Reference, m.Firmware)).ToList();
    }
}
