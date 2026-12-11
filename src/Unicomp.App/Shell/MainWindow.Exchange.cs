// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services;
using Unicomp.App.Services.Notifications;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.App.Shell;

/// <summary>
/// Archivo › Importar y Exportar de la mecánica (diseno-cad.md §7, ronda C8). Lo hace la pestaña Mecánica; aquí se elige el archivo, se
/// lleva a la pestaña para que se vea lo que entró y se dice el resultado (con un aviso si falló o si hay algo que saber).
/// </summary>
internal sealed partial class MainWindow
{
    private async Task ImportAsync(string kind, string extensions)
    {
        if (Session is null || await PickOpenAsync(extensions, _settings.Current.LastOpenFolder) is not { } path) return;
        _settings.Current.LastOpenFolder = Path.GetDirectoryName(path);
        Invoke("view.mechanics");
        var view = Canvas.Mechanics;
        await view.Ready;
        Refresh($"Importando {Path.GetFileName(path)}…");
        string result = _services is { } services ? await services.Progress.RunAsync($"Importando {Path.GetFileName(path)}", MechanicsPlans.Import, _ => view.ImportAsync(path), canCancel: false) : await view.ImportAsync(path);
        Report($"No se pudo importar {kind}", result);
    }

    private async Task ExportStepAsync(StepSchema schema)
    {
        if (Session is not { } session) return;
        if (session.Views.Assembly.Mechanics.Parts.Count == 0)
        {
            Notify(NotificationSeverity.Warning, "Nada que exportar", "El montaje no tiene piezas mecánicas: importe o modele una en la pestaña Mecánica.");
            return;
        }
        string label = schema == StepSchema.Ap242 ? "STEP AP242" : "STEP AP214";
        if (await PickSaveAsync(label, ".step", Suggested(session), _settings.Current.LastExportFolder) is not { } path) return;
        _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
        var view = Canvas.Mechanics;
        await view.Ready;
        Refresh($"Exportando {Path.GetFileName(path)}…");
        bool only = view.SelectedPart is not null && IsMechanicsSelection();
        if (Report("No se pudo exportar a STEP", _services is { } services
            ? await services.Progress.RunAsync($"Exportando {Path.GetFileName(path)}", MechanicsPlans.ExportStep, p => view.ExportStepAsync(path, schema, only, p), canCancel: false)
            : await view.ExportStepAsync(path, schema, selectionOnly: only))) AutoVersion("Al exportar a STEP");
    }

    private async Task ExportObjAsync()
    {
        if (Session is not { } session) return;
        if (session.Views.Assembly.Mechanics.Parts.Count == 0)
        {
            Notify(NotificationSeverity.Warning, "Nada que exportar", "El montaje no tiene piezas mecánicas: importe o modele una en la pestaña Mecánica.");
            return;
        }
        if (await PickSaveAsync("OBJ", ".obj", Suggested(session), _settings.Current.LastExportFolder) is not { } path) return;
        _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
        var view = Canvas.Mechanics;
        await view.Ready;
        bool only = view.SelectedPart is not null && IsMechanicsSelection();
        if (Report("No se pudo exportar a OBJ", _services is { } services
            ? await services.Progress.RunAsync($"Exportando {Path.GetFileName(path)}", MechanicsPlans.ExportObj, p => view.ExportObjAsync(path, only, p), canCancel: false)
            : await view.ExportObjAsync(path, selectionOnly: only))) AutoVersion("Al exportar a OBJ");
    }

    // Con piezas elegidas en Mecánica se exportan solo ellas (como «Guardar selección» de SolidWorks); en otra pestaña, todo.
    private bool IsMechanicsSelection() => Canvas.View == CanvasView.Mechanics;

    private static string Suggested(Core.Editor.EditorSession session) =>
        session.Views.Assembly.Circuit.Name is { Length: > 0 } n ? string.Join("_", n.Split(Path.GetInvalidFileNameChars())) : "mecanica";

    /// <summary>La barra de estado lleva el resultado; si empieza por «No se pudo», además un aviso con el motivo.</summary>
    /// <summary>Enseña el resultado; true si salió bien.</summary>
    private bool Report(string title, string result)
    {
        Refresh(result);
        if (!result.StartsWith("No ", StringComparison.Ordinal) && !result.StartsWith("OpenSCAD no", StringComparison.Ordinal)) return true;
        Notify(NotificationSeverity.Error, title, result);
        return false;
    }
}
