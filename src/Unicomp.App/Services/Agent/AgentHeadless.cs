// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Autosave;
using Unicomp.App.Services.Documents;
using Unicomp.Core.Agent;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Services.Agent;

/// <summary>Lo que pide quien lanza <c>--cli</c> o <c>--mcp</c>.</summary>
public sealed record AgentHeadlessOptions(IReadOnlyList<string> Folders, bool Confirm = false, bool DryRun = false, string? Project = null);

/// <summary>
/// Anfitrión de la API sin ventana (docs\api-agentes.md §2): una sesión de edición y su documento, que abre y guarda
/// <c>.unicomp</c> y <c>.unicompdir</c> por el mismo <see cref="DocumentSession"/> que la ventana. No lee ni escribe los ajustes.
/// </summary>
public sealed partial class AgentHeadless : IDisposable
{
    private readonly EditorSession _session;
    private readonly DocumentSession _document;

    public AgentDispatcher Dispatcher { get; }

    /// <param name="dataRoot">Carpeta de datos de la app: ahí va el registro y nunca se deja escribir a un agente.</param>
    public AgentHeadless(ComponentCatalog catalog, AgentHeadlessOptions options, string dataRoot)
    {
        ArgumentNullException.ThrowIfNull(options);
        _session = new EditorSession(catalog);
        _document = new DocumentSession(_session, new AutosaveStore(Path.Combine(dataRoot, "agente", AutosaveStore.FolderName)));
        var policy = new AgentPolicy(options.Folders, [dataRoot, AppContext.BaseDirectory]);
        Dispatcher = new AgentDispatcher(new AgentHost
        {
            Session = () => _session,
            Policy = policy,
            Log = new AgentLog(Path.Combine(dataRoot, "agente")),
            // Sin ventana no hay a quién preguntar: el permiso para lo irreversible lo dio, o no, quien lanzó el proceso.
            AuthorizeAsync = (_, _) => Task.FromResult(options.Confirm),
            HasChanges = () => _document.HasChanges,
            DocumentPath = () => _document.Path,
            NewDocumentAsync = board =>
            {
                _document.Replace(board == "400" ? BreadboardKind.Points400 : BreadboardKind.Points830);
                return Task.CompletedTask;
            },
            OpenAsync = async path =>
            {
                if (!await _document.OpenAsync(path).ConfigureAwait(true)) throw new AgentException("invalid_state", "No se abrió: el documento cambió entre tanto.");
            },
            SaveAsync = async (path, validateWrite) =>
            {
                string target = path ?? _document.Path ?? throw new AgentException("invalid_state", "El montaje no tiene archivo: guarda con «path».");
                var outcome = await _document.SaveAsync(target, _session.Views, () => Task.FromResult<byte[]?>(null),
                    validateWrite: validateWrite).ConfigureAwait(true);
                if (outcome != SaveOutcome.Saved) throw new AgentException("invalid_state", "No se guardó: la carpeta la tiene abierta otra instancia.");
            },
            AlwaysDryRun = options.DryRun,
        }, catalog);
        if (options.Project is { } project) _document.Open(policy.Resolve(project, ".unicomp", ".unicompdir", ".json"));
    }

    public void Dispose() => _session.Live.Dispose();
}
