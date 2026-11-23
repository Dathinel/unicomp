using System.Text.Json;
using Unicomp.Core.Report;

namespace Unicomp.App.Views.Report.Logic;

/// <summary>El historial solo se lee al pedir la sección; su fallo no impide entregar el resto del informe.</summary>
public sealed class AuthorshipLoader(Func<ReportTable> load)
{
    private ReportTable? _table;
    public string? Error { get; private set; }

    public async Task<ReportTable?> LoadAsync(bool enabled)
    {
        if (!enabled) return null;
        Error = null;
        try { return _table ??= await Task.Run(load); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            Error = "No se pudo incluir «Quién hizo qué»: " + e.Message;
            return null;
        }
    }
}
