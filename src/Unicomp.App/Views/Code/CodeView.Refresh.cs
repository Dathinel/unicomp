// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Micros;
using Unicomp.App.Views.Code.Logic;

namespace Unicomp.App.Views.Code;

internal sealed partial class CodeView
{
    private int _refreshRequest;

    /// <summary>Al cambiar el montaje (abrir, deshacer, poner un micro): los micros, su programa y la placa elegida.</summary>
    public void Refresh() => UiRun(RefreshAsync());

    private async Task RefreshAsync()
    {
        if (_services is not { } s) return;
        var session = s.Session;
        EnsureMontaje();
        var micros = MicroBench.Micros(session.Views.Circuit, session.Views.Catalog);
        // La ventana refresca a menudo (la simulación, la barra de estado): solo se rehace si cambió algo de los micros.
        string signature = string.Join('|', micros.Select(m => $"{m.Reference}={m.Firmware}@{m.Fqbn}"));
        if (signature == _signature) return;
        _signature = signature;
        int request = ++_refreshRequest;
        var views = session.Views;
        bool Current() => request == _refreshRequest && ReferenceEquals(views, session.Views);
        try
        {
            foreach (var m in micros)
            {
                if (!_micros.TryGetValue(m.Reference, out var state) || state.Firmware == m.Firmware) continue;
                // Conserva el documento hasta guardar: volver durante la espera reutiliza su texto, no el disco viejo.
                bool saved = await SaveFilesAsync(state);
                if (!Current()) return;
                if (!saved)
                {
                    _signature = null;
                    return;
                }
            }
        }
        catch
        {
            if (Current()) _signature = null;
            throw;
        }

        // Otro micro pudo tardar en guardar mientras se seguía editando uno que ya había terminado.
        if (micros.Any(m => _micros.TryGetValue(m.Reference, out var state) && state.Firmware != m.Firmware &&
            state.Files.Any(file => file.Document.Modified)))
        {
            _signature = null;
            s.Shell.Hint("El código cambió durante el guardado. Vuelve a intentarlo.");
            return;
        }

        _syncing = true;
        try
        {
            _microBox.Items.Clear();
            foreach (var m in micros) _microBox.Items.Add($"{m.Reference} · {session.Views.Catalog.Get(m.DefinitionId).Name}");
            foreach (string gone in _micros.Keys.Where(k => micros.All(m => m.Reference != k)).ToList()) _micros.Remove(gone);
            foreach (var m in micros)
            {
                if (_micros.TryGetValue(m.Reference, out var state) && state.Firmware != m.Firmware)
                    _micros.Remove(m.Reference);
            }

            string? target = _current?.Reference is { } r && micros.Any(m => m.Reference == r) ? r : (micros.Count > 0 ? micros[0].Reference : null);
            _microBox.SelectedIndex = target is null ? -1 : micros.ToList().FindIndex(m => m.Reference == target);
            if (target is null)
            {
                _current = null;
                ShowEmpty("El montaje no tiene ningún micro. Pon un micro (un ESP32, una placa Uno, Nano o Mega, o una Pico) desde el catálogo para escribir su programa.", []);
                return;
            }
        }
        finally
        {
            _syncing = false;
        }

        Select(_microBox.SelectedItem is string sel ? sel.Split(' ')[0] : micros[0].Reference);
    }

    public Services.Documents.DocumentSession? SaveSession { get; set; }

    /// <summary>Todos los consumidores de código guardan en la cola del documento, sin esperas síncronas.</summary>
    public Task SaveAllAsync() => SaveSession?.SaveCodeAsync(PrepareSave()) ?? Task.CompletedTask;

    /// <summary>Captura los archivos al pedir el guardado; el montaje ejecuta esta preparación dentro de su propio turno.</summary>
    public Func<Task> PrepareSave() => PrepareSave(_micros.Values.SelectMany(state => state.Files).ToArray());

    private Func<Task> PrepareSave(CodeFile[] files) => async () =>
    {
        foreach (var file in files.Where(f => f.Document.Modified))
        {
            await file.SaveAsync();
            SavedInLanguage(file);
        }
        // KeepEmbedded ya conserva el texto actual: releer el disco aquí perdería ediciones hechas durante la escritura.
        RebuildTabs();
    };

    /// <summary>Hay archivos de código sin guardar (en un sketch enlazado: los de dentro van ya con el montaje).</summary>
    public bool HasUnsaved => _micros.Values.Any(m => m.Files.Any(f => f.Document.Modified));

    private async Task<bool> SaveFilesAsync(MicroState state)
    {
        if (SaveSession is not { } session || _services is not { } services) return false;
        var views = services.Session.Views;
        await session.SaveCodeAsync(PrepareSave(state.Files.ToArray()));
        if (!ReferenceEquals(views, services.Session.Views) ||
            !_micros.TryGetValue(state.Reference, out var current) || !ReferenceEquals(current, state)) return false;
        if (!state.Files.Any(file => file.Document.Modified)) return true;
        services.Shell.Hint("El código cambió durante el guardado. Vuelve a intentarlo.");
        return false;
    }

}
