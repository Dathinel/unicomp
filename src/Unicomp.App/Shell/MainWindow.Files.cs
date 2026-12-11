// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using System.Runtime.InteropServices.WindowsRuntime;
using Unicomp.App.Services.Documents;
using Unicomp.App.Theme;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Unicomp.App.Shell;

/// <summary>
/// Archivo: nuevo, abrir, guardar, exportar, guía y portapapeles. El estado del documento (ruta, versiones, copia de
/// autoguardado) vive en <see cref="DocumentSession"/>, sin WinUI; aquí quedan los diálogos. Los errores esperables van
/// al InfoBar (y a <c>fallos\</c> si tienen pila que leer).
/// </summary>
internal sealed partial class MainWindow
{
    private DocumentSession? _document;

    private string DocumentName => _document?.Name ?? "Montaje sin guardar";

    private bool HasChanges => _document?.HasChanges == true;

    private async Task SaveCodeAsync()
    {
        var views = Session?.Views;
        var outcome = await DocumentSavePipeline.RunAsync(async () =>
        {
            await Canvas.Code.SaveAllAsync();
            return SaveOutcome.Saved;
        }, null, NotifyStillSaving, NotifySaveFailed);
        if (outcome is not SaveOutcome.Saved || !ReferenceEquals(views, Session?.Views)) return;
        if (HasChanges) await SaveAsync(saveAs: false);
        else Refresh(Canvas.Code.HasUnsaved ? "Quedan cambios de código sin guardar." : "Archivos del sketch guardados.");
    }

    /// <summary>
    /// Con cambios sin guardar pregunta Guardar / No guardar / Cancelar; <c>true</c> si se puede seguir (guardado de verdad, o
    /// descartado: entonces la copia de autoguardado también se va, porque la persona ya decidió).
    /// </summary>
    /// <remarks>Con <paramref name="closing"/>, la espera del guardado o del descarte tiene el tope del cierre (<see cref="CloseWait"/>).</remarks>
    private async Task<bool> AskSaveChangesAsync(CloseBudget? closing = null)
    {
        if (!HasChanges && Canvas.Code.HasUnsaved)
        {
            // Solo cambió código de un sketch enlazado (su carpeta, fuera del montaje): se guarda como hace el Arduino IDE.
            var outcome = await DocumentSavePipeline.RunAsync(async () =>
            {
                await Canvas.Code.SaveAllAsync();
                return SaveOutcome.Saved;
            }, closing, NotifyStillSaving, NotifySaveFailed);
            if (outcome is not SaveOutcome.Saved || Canvas.Code.HasUnsaved) return false;
        }

        if (!HasChanges)
        {
            return true;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "¿Guardar los cambios?",
            Content = $"«{DocumentName}» tiene cambios sin guardar. Si no los guardas, se pierden.",
            PrimaryButtonText = "Guardar",
            SecondaryButtonText = "No guardar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
        closing?.Pause();
        switch (await DialogGate.ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                return await SaveAsync(saveAs: false, closing) && !HasChanges && !Canvas.Code.HasUnsaved;
            case ContentDialogResult.Secondary:
                // Detrás de lo que haya en la cola: una copia de autoguardado en marcha no reaparece después de descartarla.
                if (_document is { } discarded)
                {
                    closing?.Start();
                    var discarding = discarded.DiscardChanges();
                    if (closing is not null && await Task.WhenAny(discarding, Task.Delay(closing.Remaining)) != discarding)
                    {
                        NotifyStillSaving();
                        return false;
                    }

                    await discarding;
                }

                return true;
            default:
                return false;
        }
    }

    /// <summary>Sustituye el montaje por uno vacío sobre la protoboard de Preferencias; quien llama ya preguntó por los cambios.</summary>
    private void ReplaceWithEmpty() => _document?.Replace(Breadboard.KindOf(_settings.Current.DefaultBoard) ?? BreadboardKind.Points830);

    private async Task NewAsync()
    {
        if (_document is null || !await AskSaveChangesAsync())
        {
            return;
        }

        ReplaceWithEmpty();
        Refresh("Montaje nuevo.");
    }

    /// <summary>Archivo › Cerrar: vuelve a la página Inicio con un montaje vacío detrás.</summary>
    private async Task CloseDocumentAsync()
    {
        if (_document is null || !await AskSaveChangesAsync())
        {
            return;
        }

        ReplaceWithEmpty();
        Refresh("Montaje cerrado.");
        OpenStart();
    }

    private async Task OpenAsync()
    {
        if (_document is null || !await AskSaveChangesAsync())
        {
            return;
        }

        // Un proyecto en carpeta (.unicompdir) se abre eligiendo su unicomp.json.
        if (await PickOpenAsync(UnicompFile.Extension + ";" + UnicompFolder.IndexFile, _settings.Current.LastOpenFolder) is { } path)
        {
            if (UnicompFolder.IsProject(path)) path = UnicompFolder.FolderOf(path);
            _settings.Current.LastOpenFolder = Path.GetDirectoryName(path);
            await OpenFileAsync(path);
        }
    }

    /// <summary>Desde Recientes (menú o Inicio): la misma pregunta por los cambios y la misma apertura.</summary>
    private async Task OpenRecentAsync(string path)
    {
        if (_document is null || !await AskSaveChangesAsync())
        {
            return;
        }

        await OpenFileAsync(path);
    }

    /// <summary>Abre el archivo desde un botón o menú que no espera (Mecánica › Abrir el montaje).</summary>
    private void OpenFile(string path) => UiTask.Run(OpenFileAsync(path));

    /// <summary>
    /// Abre el archivo, lo pone el primero de Recientes y, si hay una copia de autoguardado más nueva, la ofrece. Leer va en otro
    /// hilo: una carpeta que otra instancia está guardando se lee cuando acaba, sin trabar la ventana.
    /// </summary>
    private async Task OpenFileAsync(string path)
    {
        if (_document is not { } document)
        {
            return;
        }

        try
        {
            // Entre tanto hubo Nuevo, Cerrar o Recuperar: lo de ahora se queda (no se pisa lo editado).
            if (!await document.OpenWithConfirmationAsync(path, (mismatch, current) =>
                ProjectMismatchDialog.ShowAsync(Content.XamlRoot, mismatch, current)))
            {
                return;
            }

            _settings.Current.AddRecentFile(path);
            ShowRecentFiles();
            Refresh($"Abierto {Path.GetFileName(path)}.");
            // Abrir quita la marca de desfasado; si queda una unión de Git pendiente, la comprobación la vuelve a poner (también al
            // reabrir la misma carpeta, donde el candado no cambia y SyncLock no comprueba).
            if (TeamFolder is not null) Team.CheckGitConflicts();
            if (document.Editor.Notice is { } notice)
            {
                Notify(NotificationSeverity.Warning, "El montaje abrió con cambios", notice,
                    notice.StartsWith("Faltan paquetes", StringComparison.Ordinal) ? new Rodaje.App.Services.NotificationAction("Instalar", OpenLibrary) : null);
            }
            OfferRecovery();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or FormatException or KeyNotFoundException or UnauthorizedAccessException)
        {
            if (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                _settings.Current.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                ShowRecentFiles();
            }

            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo abrir el montaje", Services.Notifications.ErrorText.Of(ex));
        }
    }

    private void ShowRecentFiles() => TitleBar.ShowRecent(_settings.Current.RecentFiles, path => UiTask.Run(OpenRecentAsync(path)));

    /// <summary>Guía › Guías instaladas: las de la carpeta de guías (dist\guias publicadas; en desarrollo, las del repo).</summary>
    private void ShowInstalledGuides() => TitleBar.ShowGuides(Views.Catalog.Logic.GuideIndex.Installed(EditorServices.GuidesDirectory), OpenGuideFile);

    /// <summary>Guarda el montaje que hay delante al pedirlo: si mientras se elige la ruta o se pinta la miniatura termina Nuevo u otra apertura, no se escribe.</summary>
    private async Task<bool> SaveAsync(bool saveAs, CloseBudget? closing = null)
    {
        if (_document is not { } document)
        {
            return false;
        }

        var views = document.Editor.Views;
        string? path = document.Path;
        try
        {
            if (saveAs || path is null)
            {
                closing?.Pause();
                path = FileDialogs.Save(_hwnd, "Montaje de Unicomp", path is null ? "montaje" : Path.GetFileNameWithoutExtension(path), UnicompFile.Extension, _settings.Current.LastSaveFolder,
                    ("Montaje de Unicomp (.unicomp)", "*" + UnicompFile.Extension), ("Proyecto en carpeta, para Git u OneDrive (.unicompdir)", "*" + UnicompFolder.Extension));
                if (path is null)
                {
                    return false;
                }

                _settings.Current.LastSaveFolder = Path.GetDirectoryName(path);
            }

            // El candado se mira en el turno de la cola, fuera de la interfaz y justo antes de escribir.
            var outcome = await DocumentSavePipeline.RunAsync(
                () => document.SaveAsync(path, views, CaptureThumbnailAsync,
                    allowedAsync: () => CanSaveAsync(path), prepare: Canvas.Code.PrepareSave()),
                closing, NotifyStillSaving, NotifySaveFailed);
            if (outcome is null) return false;

            switch (outcome)
            {
                case SaveOutcome.Superseded:
                    Notify(NotificationSeverity.Warning, "No se guardó", "El montaje cambió mientras se guardaba: vuelve a guardar.");
                    return false;
                case SaveOutcome.Blocked:
                    if (document.DiskStale) Notify(NotificationSeverity.Warning, "No se guardó", DocumentSession.DiskStaleMessage);
                    return false;
            }

            _settings.Current.AddRecentFile(path);
            ShowRecentFiles();
            UiTask.Run(Team.SyncLabelsAsync());
            Refresh($"Guardado {Path.GetFileName(path)}.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or ArgumentException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo guardar el montaje", Services.Notifications.ErrorText.Of(ex));
            return false;
        }
    }

    private void NotifySaveFailed(Exception error)
    {
        App.WriteError(error.ToString());
        Notify(NotificationSeverity.Error, "No se pudo guardar el montaje", error.Message);
    }

    private async Task<byte[]?> CaptureThumbnailAsync()
    {
        if (!Canvas.Assembly.Ready || Canvas.Assembly.Paint(read: true) is not { } pixels)
        {
            return null;
        }

        return await PngImage.EncodeAsync(pixels, Canvas.Assembly.SurfaceWidth, Canvas.Assembly.SurfaceHeight, maxSide: 256);
    }

    private async Task ExportSvgAsync()
    {
        if (Session is not { } session)
        {
            return;
        }

        string? path = null;
        try
        {
            path = await PickSaveAsync("Esquema SVG", ".svg", "esquema", _settings.Current.LastExportFolder);
            if (path is null)
            {
                return;
            }

            File.WriteAllText(path, SvgWriter.Write(session.Views.Circuit, session.Views.Schematic, session.Views.Catalog, "none"));
            _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
            Hint($"Esquema exportado a {path} (fondo transparente).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Error, "No se pudo exportar el esquema", $"{path}: {Services.Notifications.ErrorText.Of(ex)}");
        }
    }

    /// <summary>PNG del esquema entero (al doble del tamaño en pantalla, con referencias, valores y lo que esté a la vista de la simulación). Sale del lienzo del esquema, así que tiene que estar a la vista.</summary>
    private async Task ExportSchematicPngAsync()
    {
        if (Session is null)
        {
            return;
        }

        if (Canvas.View == Services.Settings.CanvasView.Assembly)
        {
            Hint("El PNG sale del lienzo del esquema: pasa a Esquema (Ctrl+2) o a Dividido y exporta de nuevo.");
            return;
        }

        string? path = null;
        try
        {
            path = await PickSaveAsync("Imagen PNG", ".png", "esquema", _settings.Current.LastExportFolder);
            if (path is null || await Canvas.Schematic.CapturePngAsync(2) is not { } png)
            {
                return;
            }

            File.WriteAllBytes(path, png);
            _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
            Hint($"Esquema exportado a {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(NotificationSeverity.Error, "No se pudo exportar el esquema", $"{path}: {Services.Notifications.ErrorText.Of(ex)}");
        }
    }

    /// <summary>PNG de la vista 3D (D4): pregunta si quiere fondo transparente y el tamaño antes de elegir la ruta.</summary>
    private async Task ExportPngAsync()
    {
        if (Session is null || !Canvas.Assembly.Ready)
        {
            return;
        }

        var transparent = new CheckBox { Content = "Fondo transparente", IsChecked = true };
        var size = new ComboBox { SelectedIndex = 0, MinWidth = 150 };
        size.Items.Add("Tamaño de pantalla");
        size.Items.Add("Doble (2×)");
        var options = new StackPanel { Spacing = 10, Children = { transparent, new TextBlock { Text = "Tamaño de la imagen" }, size } };
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = "Exportar PNG del montaje",
            Content = options,
            PrimaryButtonText = "Continuar",
            CloseButtonText = "Cancelar",
            DefaultButton = ContentDialogButton.Primary,
        };
        DialogGate.ApplyTheme(dialog);
        if (await DialogGate.ShowAsync(dialog) is not ContentDialogResult.Primary)
        {
            return;
        }

        string? path = null;
        try
        {
            path = await PickSaveAsync("Imagen PNG", ".png", "montaje", _settings.Current.LastExportFolder);
            if (path is null)
            {
                return;
            }

            _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
            int width = Canvas.Assembly.SurfaceWidth, height = Canvas.Assembly.SurfaceHeight;
            if (size.SelectedIndex == 1)
            {
                width *= 2;
                height *= 2;
            }

            byte[] pixels = Canvas.Assembly.RenderScene(width, height);
            if (transparent.IsChecked is not true)
            {
                FlattenAlpha(pixels, CanvasColor());
            }

            File.WriteAllBytes(path, await PngImage.EncodeAsync(pixels, width, height, BitmapAlphaMode.Premultiplied));
            Hint($"Vista 3D exportada a {path} ({width}×{height}{(transparent.IsChecked is true ? ", fondo transparente" : "")}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(NotificationSeverity.Error, "No se pudo exportar la vista 3D", $"{path}: {Services.Notifications.ErrorText.Of(ex)}");
        }
    }

    /// <summary>Compone los píxeles BGRA premultiplicados sobre un color liso (salida 100 % opaca).</summary>
    private static void FlattenAlpha(byte[] bgra, (byte B, byte G, byte R) background)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            int back = 255 - bgra[i + 3];
            bgra[i] = (byte)(bgra[i] + background.B * back / 255);
            bgra[i + 1] = (byte)(bgra[i + 1] + background.G * back / 255);
            bgra[i + 2] = (byte)(bgra[i + 2] + background.R * back / 255);
            bgra[i + 3] = 255;
        }
    }

    private static (byte B, byte G, byte R) CanvasColor()
    {
        Windows.UI.Color color = ThemeResources.Color("CanvasColor");
        return (color.B, color.G, color.R);
    }

    /// <summary>«Copiar como tabla» del banco: la lista de materiales en TSV de tres columnas, que Word y Excel pegan como tabla.</summary>
    private void CopyBom()
    {
        if (Session is not { } session)
        {
            return;
        }

        var bom = Core.Bom.BillOfMaterials.Build(session.Views.Circuit, session.Views.Layout, session.Views.Catalog);
        try
        {
            var package = new DataPackage();
            package.SetText(Core.Bom.BillOfMaterials.Tsv(bom));
            SystemAccess.SetClipboard(package);
            Hint($"Lista de materiales copiada como tabla ({bom.Components.Count + bom.Wires.Count} filas): pégala en Word o Excel.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Notify(NotificationSeverity.Error, "No se pudo copiar la lista de materiales", Services.Notifications.ErrorText.Of(ex));
        }
    }

    private async Task ExportBomAsync()
    {
        if (Session is not { } session)
        {
            return;
        }

        try
        {
            if (await PickSaveAsync("Lista de materiales (CSV)", ".csv", "lista-de-materiales", _settings.Current.LastExportFolder) is not { } path)
            {
                return;
            }

            _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
            var bom = Core.Bom.BillOfMaterials.Build(session.Views.Circuit, session.Views.Layout, session.Views.Catalog);
            File.WriteAllText(path, Core.Bom.BillOfMaterials.Csv(bom), System.Text.Encoding.UTF8);
            Refresh($"Lista de materiales guardada en {Path.GetFileName(path)}: {bom.Components.Sum(l => l.Quantity)} piezas y {bom.Wires.Sum(w => w.Count)} cables.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo guardar la lista de materiales", Services.Notifications.ErrorText.Of(ex));
        }
    }

    /// <summary>Volcado CSV del osciloscopio: t y una columna por cada canal con sonda, de todo el buffer de LiveSimulation.Scope.</summary>
    private async Task ExportScopeCsvAsync()
    {
        if (Session is not { } session)
        {
            return;
        }

        if (session.Live.Scope.Count == 0)
        {
            Hint("El osciloscopio no tiene traza todavía: «Sonda» en un canal, clic en un pin y simula (F5).");
            return;
        }

        try
        {
            if (await PickSaveAsync("Osciloscopio (CSV)", ".csv", "osciloscopio", _settings.Current.LastExportFolder) is not { } path)
            {
                return;
            }

            _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
            File.WriteAllText(path, session.Live.ScopeCsv(), System.Text.Encoding.UTF8);
            Refresh($"Traza del osciloscopio guardada en {Path.GetFileName(path)} ({session.Live.Scope.Count} muestras).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo guardar la traza", Services.Notifications.ErrorText.Of(ex));
        }
    }

    /// <summary>Archivo › Exportar › Medidas CSV… (D4): las medidas anotadas con el multímetro (etiqueta, puntas, lectura y hora).</summary>
    private async Task ExportMeasurementsAsync()
    {
        if (Session is not { } session)
        {
            return;
        }

        if (session.Views.Assembly.Measurements.Count == 0)
        {
            Hint("No hay medidas anotadas: con el multímetro (M) toca dos puntas y pulsa «Anotar».");
            return;
        }

        try
        {
            if (await PickSaveAsync("Medidas anotadas (CSV)", ".csv", "medidas", _settings.Current.LastExportFolder) is not { } path)
            {
                return;
            }

            _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
            File.WriteAllText(path, MeasurementsCsv.Write(session.Views.Assembly.Measurements), System.Text.Encoding.UTF8);
            Refresh($"{session.Views.Assembly.Measurements.Count} medidas guardadas en {Path.GetFileName(path)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo guardar las medidas", Services.Notifications.ErrorText.Of(ex));
        }
    }

    private async Task OpenGuideAsync()
    {
        if (Session is not null && await PickOpenAsync(".json", _settings.Current.LastGuideFolder) is { } path)
        {
            _settings.Current.LastGuideFolder = Path.GetDirectoryName(path);
            OpenGuideFile(path);
        }
    }

    /// <summary>Abre la guía sobre el montaje actual (Guía › Abrir guía…) o sobre uno nuevo (desde Inicio).</summary>
    private void OpenGuideFile(string path)
    {
        if (Session is not { } session)
        {
            return;
        }

        try
        {
            var guide = GuideJson.ReadFile(path);
            foreach (var step in guide.Steps.Where(s => s.DefinitionId is not null))
            {
                session.Views.Catalog.Get(step.DefinitionId!);
            }

            session.OpenGuide(guide, path);
            ShowGuideTab();
            Refresh($"Guía «{guide.Title}» abierta: sigue los pasos del panel de la derecha.");
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or FormatException or KeyNotFoundException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo abrir la guía", Services.Notifications.ErrorText.Of(ex));
        }
    }

    /// <summary>Ctrl+C con el 3D a la vista: la escena con fondo transparente al portapapeles como imagen (Paint, Word…).</summary>
    private async Task CopyAsync()
    {
        if (!Canvas.Assembly.Ready || Canvas.ShowingSchematic)
        {
            return;
        }

        try
        {
            int width = Canvas.Assembly.SurfaceWidth, height = Canvas.Assembly.SurfaceHeight;
            byte[] png = await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(width, height), width, height, BitmapAlphaMode.Premultiplied);
            // El flujo no se cierra: el portapapeles lo lee cuando otra app pega.
            var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            SystemAccess.SetClipboard(package);
            Hint($"Vista 3D copiada ({width}×{height}).");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Notify(NotificationSeverity.Error, "No se pudo copiar la vista 3D", Services.Notifications.ErrorText.Of(ex));
        }
    }

    /// <summary>Diálogo de abrir (IFileOpenDialog por COM): arranca en <paramref name="lastFolder"/> si existe.</summary>
    /// <summary>Banco › Generador › «Cargar archivo…»: un .txt de dos columnas (tiempo, tensión), como los de Proteus, a la fuente del generador.</summary>
    private void LoadSignalFile()
    {
        if (Session is null)
        {
            return;
        }

        OpenInstrument("generador", null);
        if (FileDialogs.Open(_hwnd, "Archivo de señal (tiempo y tensión)", ".txt", _settings.Current.LastExportFolder) is not { } path)
        {
            return;
        }

        _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
        if (Bench.Generator.LoadFile(path) is { } error)
        {
            Notify(NotificationSeverity.Warning, "No se pudo cargar la señal", error);
        }
    }

    /// <summary>Abre el banco (si estaba cerrado) en la pestaña de ese instrumento.</summary>
    private void OpenInstrument(string tab, string? hint)
    {
        if (_settings.Current.BenchCollapsed)
        {
            ToggleBench();
        }

        Bench.ShowTab(tab);
        Refresh(hint);
    }

    private Task<string?> PickOpenAsync(string extension, string? lastFolder = null) =>
        Task.FromResult(FileDialogs.Open(_hwnd, "Abrir", extension, lastFolder));

    /// <summary>Diálogo de guardar (IFileSaveDialog por COM): arranca en <paramref name="lastFolder"/> si existe; el llamador guarda la carpeta elegida en ajustes.</summary>
    private Task<string?> PickSaveAsync(string description, string extension, string suggestedName, string? lastFolder = null) =>
        Task.FromResult(FileDialogs.Save(_hwnd, description, suggestedName, extension, lastFolder, (description, "*" + extension)));

    /// <summary>Guía › Validar guía… (diseno.md §3.5): revisa un JSON de guía escrito a mano y enseña cada fallo con su línea; sin fallos, ofrece abrirla.</summary>
    private async Task ValidateGuideAsync()
    {
        if (Session is not { } session || await PickOpenAsync(".json", _settings.Current.LastGuideFolder) is not { } path)
        {
            return;
        }

        _settings.Current.LastGuideFolder = Path.GetDirectoryName(path);
        List<GuideError> errors;
        try
        {
            errors = GuideValidator.Validate(await File.ReadAllTextAsync(path), session.Views.Catalog, session.Board);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo leer la guía", Services.Notifications.ErrorText.Of(ex));
            return;
        }

        if (errors.Count == 0)
        {
            Notify(NotificationSeverity.Success, "Guía correcta", $"«{Path.GetFileName(path)}» no tiene fallos.", new NotificationAction("Abrir", () => OpenGuideFile(path)));
            return;
        }

        var list = new StackPanel { Spacing = 6 };
        foreach (var error in errors)
        {
            list.Children.Add(new TextBlock { Text = error.ToString(), Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = $"Validar guía: {errors.Count} {(errors.Count == 1 ? "fallo" : "fallos")}",
            Content = new ScrollViewer { Content = list, MaxHeight = 400 },
            CloseButtonText = "Cerrar",
        };
        await DialogGate.ShowAsync(dialog);
    }
}
