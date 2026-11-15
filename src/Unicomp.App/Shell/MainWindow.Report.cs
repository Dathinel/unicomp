using System.Globalization;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Views.Canvas;
using Unicomp.App.Views.Report;
using Unicomp.Core.Bom;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Report;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;
using Unicomp.Core.Warnings;
using Windows.Graphics.Imaging;

namespace Unicomp.App.Shell;

/// <summary>El informe (D1): junta las capturas del montaje, el esquema en SVG, materiales, medidas, avisos y guía en el modelo que enseña la página modal y que <see cref="ReportWriter"/> vuelca a HTML autocontenido.</summary>
internal sealed partial class MainWindow
{
    private void OpenReport()
    {
        if (Session is not { } session || _pageRestriction is not null)
        {
            return;
        }

        UiTask.Run(OpenReportAsync(session));
    }

    private async Task OpenReportAsync(EditorSession session)
    {
        var views = session.Views;
        var assembly = views.Assembly;
        var top = new OrbitCamera();
        top.Frame(session.SceneBounds());
        top.TopView();
        var current = Canvas.Assembly.Camera;
        var perspective = new OrbitCamera { Target = current.Target, Yaw = current.Yaw, Pitch = current.Pitch, Distance = current.Distance, FieldOfView = current.FieldOfView };
        const int width = 1280, height = 720;
        var model = new ReportModel
        {
            Title = views.Circuit.Name,
            Student = assembly.Student.Length > 0 ? assembly.Student : _settings.Current.StudentName ?? "",
            Subject = assembly.Subject.Length > 0 ? assembly.Subject : _settings.Current.Subject ?? "",
            Date = assembly.ReportDate.Length > 0 ? assembly.ReportDate : ReportWriter.DateLabel(DateTime.Now),
            Notes = assembly.Notes,
            BoardName = (session.Board.Boards.Count == 1 ? "Protoboard " : "Protoboards ") + string.Join(" + ", session.Board.Boards.Select(b => b.Kind == BreadboardKind.Points400 ? "400" : "830")),
            TopViewPng = await CapturePngAsync(top, width, height),
            PerspectivePng = await CapturePngAsync(perspective, width, height),
            SchematicSvg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog, "none"),
            Materials = MaterialsTable(BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog)),
            Connections = ConnectionTable.ForReport(ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog)),
            Measurements = MeasurementsTable(assembly.Measurements),
            ScopeCaptures = await ScopeCapturesAsync(),
            Warnings = session.Warnings.Select(w => WarningTexts.Explain(w) is { } e ? $"{e.Title} — {e.What}" : w.Message).ToList(),
            GuideLine = session.Guide is { } guide ? $"{guide.Title}: {session.GuideProgress?.Done.Count(d => d) ?? 0} de {guide.Steps.Count} pasos cumplidos" : null,
        };
        var view = new ReportView();
        view.Show(model);
        view.SaveRequested += () => UiTask.Run(SaveReportAsync(session, view));
        OpenPage("Informe", view);
    }

    private async Task<byte[]> CapturePngAsync(OrbitCamera camera, int width, int height) =>
        await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(width, height, camera), width, height, BitmapAlphaMode.Premultiplied);

    /// <summary>Las capturas del osciloscopio (D2) desde su lienzo; vacío si no hay traza.</summary>
    private Task<IReadOnlyList<byte[]>> ScopeCapturesAsync() => Bench.ScopeCapturesAsync();

    private static ReportTable MaterialsTable(BomList bom)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var line in bom.Lines)
        {
            rows.Add([line.Name, line.Quantity.ToString(CultureInfo.InvariantCulture), line.Value, string.Join(" ", line.References)]);
        }

        foreach (var wire in bom.Wires)
        {
            rows.Add([$"Cable {wire.Color}", wire.Count.ToString(CultureInfo.InvariantCulture), $"{wire.LengthMeters * 100:0.0} cm", ""]);
        }

        return new ReportTable(["Componente", "Cantidad", "Valor", "Referencias"], rows);
    }

    private static ReportTable MeasurementsTable(IReadOnlyList<NotedMeasurement> measurements)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var m in measurements)
        {
            rows.Add([m.Note.Length > 0 ? m.Note : $"{m.A} — {m.B}", m.A.ToString(), m.B.ToString(), m.Reading.Text]);
        }

        return new ReportTable(["Etiqueta", "Punta +", "Punta −", "Lectura"], rows);
    }

    private async Task SaveReportAsync(EditorSession session, ReportView view)
    {
        var model = view.Model;
        string suggested = model.Title.Length > 0 ? string.Concat(model.Title.Split(Path.GetInvalidFileNameChars())) : "informe";
        if (await PickSaveAsync("Informe HTML", ".html", suggested, _settings.Current.LastReportFolder) is not { } path)
        {
            return;
        }

        await File.WriteAllTextAsync(path, ReportWriter.ToHtml(model), System.Text.Encoding.UTF8);
        _settings.Current.LastReportFolder = Path.GetDirectoryName(path);
        _settings.Current.StudentName = model.Student;
        _settings.Current.Subject = model.Subject;
        session.Views.SetInfo(model.Student, model.Subject, model.Notes, model.Date);
        if (session.Views.Circuit.Name != model.Title)
        {
            session.Views.SetName(model.Title);
        }

        session.ViewsChanged();
        Notify(NotificationSeverity.Informational, "Informe guardado", Path.GetFileName(path), new NotificationAction("Abrir", () =>
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }));
    }
}
