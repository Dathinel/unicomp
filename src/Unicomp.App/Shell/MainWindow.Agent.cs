// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services;
using Unicomp.App.Services.Agent;
using Unicomp.App.Services.Documents;
using Unicomp.Core.Agent;
using Unicomp.Core.Nets;

namespace Unicomp.App.Shell;

/// <summary>
/// La puerta para agentes con la ventana abierta (docs\api-agentes.md §2 y §4): las mismas órdenes que <c>--cli</c>, sobre la
/// sesión de la ventana y en su hilo, así que cada una se deshace con Ctrl+Z. Lo irreversible lo permite la persona en un diálogo.
/// </summary>
internal sealed partial class MainWindow
{
    private AgentPipe? _agentGate;
    private string? _agentGateKey;
    private AgentDispatcher? _agentDispatcher;

    /// <summary>Abre, cierra o reabre la puerta según los ajustes: al arrancar y al guardar Preferencias.</summary>
    private void ApplyAgentGate()
    {
        var settings = _settings.Current;
        var folders = settings.AgentFolders ?? [];
        string key = $"{settings.AgentGate}|{settings.AgentTokenHash}|{string.Join('|', folders)}";
        // Una puerta que murió por un fallo se reabre al guardar Preferencias, aunque nada haya cambiado.
        if (key == _agentGateKey && _agentGate?.Completion.IsCompleted != true) return;
        _agentGateKey = key;
        _agentGate?.Dispose();
        _agentGate = null;
        if (!_settings.Current.AgentGate || _document is not { } document || Session is not { } session) return;

        var log = new AgentLog(Path.Combine(AppDataPaths.Root, "agente"));
        var dispatcher = new AgentDispatcher(new AgentHost
        {
            Session = () => document.Editor,
            Policy = new AgentPolicy(folders, [AppDataPaths.Root, AppContext.BaseDirectory]),
            Log = log,
            AuthorizeAsync = AskAgentAsync,
            Changed = label => Refresh($"Agente: {label}"),
            Busy = () => DialogGate.IsOpen,
            HasChanges = () => document.HasChanges,
            DocumentPath = () => document.Path,
            ReportAsync = s => BuildReportModelAsync(s, false, Unicomp.Core.Progress.SilentReporter.Instance),
            MaxAdvanceSeconds = 2,
            NewDocumentAsync = board =>
            {
                document.Replace(board == "400" ? BreadboardKind.Points400 : BreadboardKind.Points830);
                Refresh("Montaje nuevo (agente).");
                return Task.CompletedTask;
            },
            OpenAsync = async path =>
            {
                if (!await document.OpenAsync(path)) throw new AgentException("invalid_state", "No se abrió: el documento cambió entre tanto.");
                Refresh($"Abierto {Path.GetFileName(path)} (agente).");
            },
            SaveAsync = async (path, validateWrite) =>
            {
                string target = path ?? document.Path ?? throw new AgentException("invalid_state", "El montaje no tiene archivo: guarda con «path».");
                void ValidateCurrentPolicy(string full)
                {
                    validateWrite!(full);
                    new AgentPolicy(_settings.Current.AgentFolders ?? [], [AppDataPaths.Root, AppContext.BaseDirectory])
                        .Resolve(full, ".unicomp", ".unicompdir");
                }
                var outcome = await document.SaveAsync(target, document.Editor.Views, CaptureThumbnailAsync,
                    allowedAsync: () => CanSaveAsync(target), prepare: Canvas.Code.PrepareSave(),
                    validateWrite: validateWrite is null ? null : ValidateCurrentPolicy);
                if (outcome != SaveOutcome.Saved) throw new AgentException("invalid_state", "No se guardó: el montaje cambió o la carpeta la tiene otra instancia.");
                Refresh($"Guardado {Path.GetFileName(target)} (agente).");
            },
        }, session.Views.Catalog)
        {
            // Cambiar una carpeta o el token no hace olvidar qué montaje abrió el agente.
            OpenedPath = _agentDispatcher?.OpenedPath,
        };
        _agentDispatcher = dispatcher;

        _agentGate = AgentPipe.StartIfEnabled(_settings.Current.AgentGate,
            new AgentPipeOptions(AgentPipe.NameFor(AppDataPaths.Root), settings.AgentTokenHash ?? ""),
            line => OnWindowAsync(() => dispatcher.ExecuteAsync(line, "puerta")),
            text => DispatcherQueue.TryEnqueue(() => Notify(NotificationSeverity.Warning, "Puerta para agentes", text)),
            code => log.Append("puerta", "hello", System.Text.Json.JsonDocument.Parse("{}").RootElement, false, code, 0));
        // No abrió (nombre ocupado, app elevada): el próximo Guardar de Preferencias lo vuelve a intentar.
        if (_agentGate is null) _agentGateKey = null;
    }

    /// <summary>Corre la orden en el hilo de la ventana, como si la persona la hubiera pedido.</summary>
    private Task<string> OnWindowAsync(Func<Task<string>> order)
    {
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task RunAsync()
        {
            try
            {
                done.SetResult(_closed ? throw new IOException("La ventana se cerró.") : await order());
            }
#pragma warning disable CA1031 // Pase lo que pase, la tarea termina: si no, la puerta se quedaría esperando para siempre.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                done.TrySetException(ex);
            }
        }

        if (!DispatcherQueue.TryEnqueue(() => UiTask.Run(RunAsync()))) done.SetException(new IOException("La ventana se cerró."));
        return done.Task;
    }

    /// <summary>Sobrescribir un archivo o descartar cambios: lo decide la persona, y sin respuesta es que no.</summary>
    private async Task<bool> AskAgentAsync(string what, IReadOnlyList<string> affects)
    {
        if (Program.Background) return false;

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Un agente pide permiso",
            Content = $"Quiere {what}:\n{string.Join('\n', affects)}\n\nEsto no se deshace con Ctrl+Z.",
            PrimaryButtonText = "Permitir",
            CloseButtonText = "Denegar",
            DefaultButton = ContentDialogButton.Close,
        };
        return await DialogGate.ShowAsync(dialog) == ContentDialogResult.Primary;
    }
}
