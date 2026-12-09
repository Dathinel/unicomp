using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Agent;

public static partial class AgentOrders
{
    private static async Task DiscardAsync(AgentCall call)
    {
        if (call.Host.HasChanges()) await call.AuthorizeAsync("descartar los cambios sin guardar", [call.Host.DocumentPath() ?? call.Session.Views.Circuit.Name]).ConfigureAwait(true);
    }

    private static async Task ProjectNew(AgentCall call, AgentDispatcher dispatcher)
    {
        string? board = call.TextOrNull("board");
        if (board is not null) _ = BoardKind(board);
        await DiscardAsync(call).ConfigureAwait(true);
        if (!call.DryRun) await call.Host.NewDocumentAsync(board).ConfigureAwait(true);
    }

    private static async Task ProjectOpen(AgentCall call, AgentDispatcher dispatcher)
    {
        string path = call.Host.Policy.Resolve(call.Text("path"), ".unicomp", ".unicompdir");
        await DiscardAsync(call).ConfigureAwait(true);
        if (!call.DryRun) await call.Host.OpenAsync(path).ConfigureAwait(true);
    }

    private static async Task ProjectSave(AgentCall call, AgentDispatcher dispatcher)
    {
        string? path = call.TextOrNull("path") is { } given ? call.Host.Policy.Resolve(given, ".unicomp", ".unicompdir") : null;
        if (path is not null && (File.Exists(path) || Directory.Exists(path)) && !string.Equals(path, call.Host.DocumentPath(), StringComparison.OrdinalIgnoreCase))
            await call.AuthorizeAsync("sobrescribir", [path]).ConfigureAwait(true);
        if (!call.DryRun) await call.Host.SaveAsync(path).ConfigureAwait(true);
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
