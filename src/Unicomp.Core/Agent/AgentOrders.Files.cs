// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Schematic;
using Unicomp.Core.Report;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Agent;

public static partial class AgentOrders
{
    private static async Task DiscardAsync(AgentCall call)
    {
        if (call.Host.HasChanges()) await call.AuthorizeAsync("descartar los cambios sin guardar", [call.Host.DocumentPath() ?? "Montaje sin guardar"]).ConfigureAwait(true);
    }

    // Un proyecto en carpeta con un enlace o una unión dentro leería o escribiría fuera de lo autorizado.
    private static void NoLinksInside(string? folder)
    {
        if (folder is null || !Directory.Exists(folder)) return;
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 };
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder, "*", all))
        {
            if (File.GetAttributes(entry).HasFlag(FileAttributes.ReparsePoint)) throw AgentException.Path("reparse", entry);
        }
    }

    private static async Task ProjectNew(AgentCall call, AgentDispatcher dispatcher)
    {
        string? board = call.TextOrNull("board");
        if (board is not null) _ = BoardKind(board);
        await DiscardAsync(call).ConfigureAwait(true);
        if (call.DryRun)
        {
            call.Result.WriteBoolean("wouldCreate", true);
            call.Result.WriteString("board", board ?? "830");
            call.Result.WriteBoolean("wouldDiscardChanges", call.Host.HasChanges());
            return;
        }
        await call.Host.NewDocumentAsync(board).ConfigureAwait(true);
        dispatcher.OpenedPath = null;
    }

    private static async Task ProjectOpen(AgentCall call, AgentDispatcher dispatcher)
    {
        string path = call.Host.Policy.Resolve(call.Text("path"), ".unicomp", ".unicompdir");
        NoLinksInside(path);
        await DiscardAsync(call).ConfigureAwait(true);
        if (call.DryRun)
        {
            call.Result.WriteBoolean("wouldOpen", true);
            call.Result.WriteString("path", path);
            call.Result.WriteBoolean("wouldDiscardChanges", call.Host.HasChanges());
            return;
        }
        await call.Host.OpenAsync(path).ConfigureAwait(true);
        dispatcher.OpenedPath = path;
    }

    private static async Task ProjectSave(AgentCall call, AgentDispatcher dispatcher)
    {
        string? path = call.TextOrNull("path") is { } given ? call.Host.Policy.Resolve(given, ".unicomp", ".unicompdir") : null;
        string? current = call.Host.DocumentPath();
        string? target = path ?? current;
        bool same = string.Equals(target, current, StringComparison.OrdinalIgnoreCase);
        NoLinksInside(target);
        // Sin permiso solo se guarda en su sitio el documento que abrió la persona: el que abrió el agente es un archivo más de la carpeta.
        if (target is not null && (same ? string.Equals(current, dispatcher.OpenedPath, StringComparison.OrdinalIgnoreCase) : File.Exists(target) || Directory.Exists(target)))
            await call.AuthorizeAsync("sobrescribir", [target]).ConfigureAwait(true);
        if (call.DryRun) return;
        void ValidateWrite(string full)
        {
            call.Host.Policy.Resolve(full, ".unicomp", ".unicompdir");
            NoLinksInside(full);
        }
        await call.Host.SaveAsync(path, path is null ? null : ValidateWrite).ConfigureAwait(true);
        dispatcher.OpenedPath = null;
    }

    private static async Task ExportReport(AgentCall call, AgentDispatcher dispatcher)
    {
        ReportModel model = call.DryRun ? ReportModel.From(call.Session) : await call.Host.ReportAsync(call.Session).ConfigureAwait(true);
        await call.WriteFileAsync(ReportWriter.ToHtml(model), ".html").ConfigureAwait(true);
    }

    private static Task ExportSchematic(AgentCall call, AgentDispatcher dispatcher)
    {
        var views = call.Session.Views;
        return call.WriteFileAsync(SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog), ".svg");
    }

    private static Task ExportSpice(AgentCall call, AgentDispatcher dispatcher) =>
        call.WriteFileAsync(SpiceExporter.Export(call.Session.Views.Circuit, call.Session.Views.Catalog).Text, ".cir");

    private static Task ExportMeasurements(AgentCall call, AgentDispatcher dispatcher) =>
        call.WriteFileAsync(MeasurementsCsv.Write(call.Session.Views.Assembly.Measurements), ".csv");
}
