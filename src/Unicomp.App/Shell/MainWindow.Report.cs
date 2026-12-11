// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Views.Canvas;
using Unicomp.App.Views.Report;
using Unicomp.Core.Editor;
using Unicomp.App.Services.Capture;
using Unicomp.Core.Geometry;
using Unicomp.Core.Report;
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
        var model = await BuildReportModelAsync(session, word, progress);
        progress.Phase("informe.abrir");
        var view = new ReportView();
        if (reportFolder is { } folder)
            view.AuthorshipLoader = new Views.Report.Logic.AuthorshipLoader(() => Unicomp.Core.Collab.ProjectTeam.Authorship(folder));
        view.Show(model, word);
        view.SaveRequested += () => UiTask.Run(SaveReportAsync(session, view));
        view.SaveWordRequested += () => UiTask.Run(SaveWordReportAsync(view));
        OpenPage("Informe", view);
    }

    private async Task<ReportModel> BuildReportModelAsync(EditorSession session, bool word, Unicomp.Core.Progress.IOperationReporter progress)
    {
        progress.Phase("informe.vistas");
        var top = CaptureCamera.Top(session.SceneBoxes(), 1280f / 720);
        var current = Canvas.Assembly.Camera;
        var perspective = new OrbitCamera { Target = current.Target, Yaw = current.Yaw, Pitch = current.Pitch, Distance = current.Distance, FieldOfView = current.FieldOfView };
        const int width = 1280, height = 720;
        byte[] topPng = await CapturePngAsync(top, width, height);
        byte[] perspectivePng = await CapturePngAsync(perspective, width, height);
        progress.Phase("informe.esquema");
        byte[]? schematicPng = word ? await CaptureReportSchematicAsync() : null;
        progress.Phase("informe.tablas");
        var model = ReportModel.From(session);
        progress.Phase("informe.osciloscopio");
        var scopeCaptures = await ScopeCapturesAsync();
        if (model.Student.Length == 0) model.Student = _settings.Current.StudentName ?? "";
        if (model.Subject.Length == 0) model.Subject = _settings.Current.Subject ?? "";
        model.TopViewPng = topPng;
        model.PerspectivePng = perspectivePng;
        model.SchematicPng = schematicPng;
        model.ScopeCaptures = scopeCaptures;
        model.Comments = ResolvedComments();
        return model;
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
