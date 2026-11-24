using System.Globalization;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Views.Canvas;
using Unicomp.App.Views.Report;
using Unicomp.Core.Bom;
using Unicomp.Core.Editor;
using Unicomp.App.Services.Capture;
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
    private void OpenReport(bool word = false)
    {
        if (Session is not { } session || _pageRestriction is not null)
        {
            return;
        }

        UiTask.Run(OpenReportAsync(session, word));
    }

    private async Task OpenReportAsync(EditorSession session, bool word)
    {
        // Una barra con las fases del informe (vistas, esquema, tablas, osciloscopio) y no «Preparando…» a secas.
        if (_services is not { } services)
        {
            await OpenReportCoreAsync(session, word, Unicomp.Core.Progress.SilentReporter.Instance);
            return;
        }

        await services.Progress.RunAsync("Preparando el informe", MechanicsPlans.Report, p => OpenReportCoreAsync(session, word, p), canCancel: false);
    }

    private async Task OpenReportCoreAsync(EditorSession session, bool word, Unicomp.Core.Progress.IOperationReporter progress)
    {
        string? reportFolder = TeamFolder;
        progress.Phase("informe.vistas");
        var views = session.Views;
        var assembly = views.Assembly;
        var top = CaptureCamera.Top(session.SceneBoxes(), 1280f / 720);
        var current = Canvas.Assembly.Camera;
        var perspective = new OrbitCamera { Target = current.Target, Yaw = current.Yaw, Pitch = current.Pitch, Distance = current.Distance, FieldOfView = current.FieldOfView };
        const int width = 1280, height = 720;
        byte[] topPng = await CapturePngAsync(top, width, height);
        byte[] perspectivePng = await CapturePngAsync(perspective, width, height);
        progress.Phase("informe.esquema");
        string schematicSvg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog, "none");
        byte[]? schematicPng = word ? await CaptureReportSchematicAsync() : null;
        progress.Phase("informe.tablas");
        var materialsTable = MaterialsTable(BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog));
        var connections = ConnectionTable.ForReport(ConnectionTable.Build(views.Circuit, views.Layout, views.Catalog));
        var measurements = MeasurementTable.ForReport(assembly.Measurements);
        progress.Phase("informe.osciloscopio");
        var scopeCaptures = await ScopeCapturesAsync();
        progress.Phase("informe.abrir");
        var model = new ReportModel
        {
            Title = views.Circuit.Name,
            Student = assembly.Student.Length > 0 ? assembly.Student : _settings.Current.StudentName ?? "",
            Subject = assembly.Subject.Length > 0 ? assembly.Subject : _settings.Current.Subject ?? "",
            Date = assembly.ReportDate.Length > 0 ? assembly.ReportDate : ReportWriter.DateLabel(DateTime.Now),
            Notes = assembly.Notes,
            BoardName = (session.Board.Boards.Count == 1 ? "Protoboard " : "Protoboards ") + string.Join(" + ", session.Board.Boards.Select(b => b.Kind == BreadboardKind.Points400 ? "400" : "830")),
            TopViewPng = topPng,
            PerspectivePng = perspectivePng,
            SchematicSvg = schematicSvg,
            SchematicPng = schematicPng,
            Materials = materialsTable,
            Connections = connections,
            Measurements = measurements,
            ScopeCaptures = scopeCaptures,
            Warnings = session.Warnings.Select(w => WarningTexts.Explain(w) is { } e ? $"{e.Title} — {e.What}" : w.Message).ToList(),
            Comments = ResolvedComments(),
            GuideLine = session.Guide is { } guide ? $"{guide.Title}: {session.GuideProgress?.Done.Count(d => d) ?? 0} de {guide.Steps.Count} pasos cumplidos" : null,
        };
        var view = new ReportView();
        if (reportFolder is { } folder)
            view.AuthorshipLoader = new Views.Report.Logic.AuthorshipLoader(() => Unicomp.Core.Collab.ProjectTeam.Authorship(folder));
        view.Show(model, word);
        view.SaveRequested += () => UiTask.Run(SaveReportAsync(session, view));
        view.SaveWordRequested += () => UiTask.Run(SaveWordReportAsync(view));
        OpenPage("Informe", view);
    }

    private async Task<byte[]> CapturePngAsync(OrbitCamera camera, int width, int height)
    {
        byte[] pixels = Canvas.Assembly.RenderScene(width, height, camera);
        int left = width, top = height, right = -1, bottom = -1;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            if (pixels[(y * width + x) * 4 + 3] == 0) continue;
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
        if (right >= left)
        {
            left = Math.Max(0, left - 16); top = Math.Max(0, top - 16);
            right = Math.Min(width - 1, right + 16); bottom = Math.Min(height - 1, bottom + 16);
            int croppedWidth = right - left + 1, croppedHeight = bottom - top + 1;
            byte[] cropped = new byte[croppedWidth * croppedHeight * 4];
            for (int y = 0; y < croppedHeight; y++)
                Array.Copy(pixels, ((y + top) * width + left) * 4, cropped, y * croppedWidth * 4, croppedWidth * 4);
            pixels = cropped;
            (width, height) = (croppedWidth, croppedHeight);
        }
        return await PngImage.EncodeAsync(pixels, width, height, BitmapAlphaMode.Premultiplied);
    }

    private async Task<byte[]?> CaptureReportSchematicAsync()
    {
        var previous = Canvas.View;
        try
        {
            if (previous == Services.Settings.CanvasView.Assembly) Canvas.Show(Services.Settings.CanvasView.Schematic);
            return await Canvas.Schematic.CapturePngAsync(2);
        }
        finally
        {
            if (Canvas.View != previous) Canvas.Show(previous);
        }
    }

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

    private async Task SaveWordReportAsync(ReportView view)
    {
        var model = view.Model;
        string suggested = model.Title.Length > 0 ? string.Concat(model.Title.Split(Path.GetInvalidFileNameChars())) : "informe";
        if (await PickSaveAsync("Informe de Word (IEEE)", ".docx", suggested, _settings.Current.LastReportFolder) is not { } path) return;
        try
        {
            if (model.Sections.HasFlag(ReportSections.Schematic) && model.SchematicPng is null)
                model.SchematicPng = await CaptureReportSchematicAsync();
            byte[] docx = DocxReportWriter.ToDocx(model);
            await File.WriteAllBytesAsync(path, docx);
            _settings.Current.LastReportFolder = Path.GetDirectoryName(path);
            AutoVersion("Al entregar el informe");
            Notify(NotificationSeverity.Informational, "Informe de Word guardado", Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo guardar el informe de Word", Services.Notifications.ErrorText.Of(ex));
        }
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
        AutoVersion("Al entregar el informe");
        Notify(NotificationSeverity.Informational, "Informe guardado", Path.GetFileName(path), new NotificationAction("Abrir", () =>
        {
            try
            {
                SystemAccess.Open(path);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Notify(NotificationSeverity.Warning, "No se pudo abrir el informe", $"«{path}»: Windows no tiene un programa para abrirlo.");
            }
        }));
    }
}
