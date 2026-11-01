using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using System.Runtime.InteropServices.WindowsRuntime;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace Unicomp.App.Shell;

/// <summary>Archivo: nuevo, abrir, guardar, exportar, guía y portapapeles. Los errores esperables van al InfoBar (y a <c>fallos\</c> si tienen pila que leer).</summary>
internal sealed partial class MainWindow
{
    private string? _filePath;
    private (int Electrical, int Visual) _savedVersion;

    private string DocumentName => _filePath is null ? "Montaje sin guardar" : Path.GetFileName(_filePath);

    private bool HasChanges => Session is { } s && (s.Views.ElectricalVersion, s.Views.VisualVersion) != _savedVersion;

    private void MarkSaved(string? path)
    {
        _filePath = path;
        _savedVersion = Session is { } s ? (s.Views.ElectricalVersion, s.Views.VisualVersion) : default;
    }

    /// <summary>
    /// Con cambios sin guardar pregunta Guardar / No guardar / Cancelar; <c>true</c> si se puede seguir (guardado de verdad, o
    /// descartado: entonces la copia de autoguardado también se va, porque la persona ya decidió).
    /// </summary>
    private async Task<bool> AskSaveChangesAsync()
    {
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
        switch (await DialogGate.ShowAsync(dialog))
        {
            case ContentDialogResult.Primary:
                await SaveAsync(saveAs: false);
                return !HasChanges;
            case ContentDialogResult.Secondary:
                _autosave.Discard(_filePath);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Sustituye el montaje por uno vacío sobre la protoboard de Preferencias; quien llama ya preguntó por los cambios.</summary>
    private void ReplaceWithEmpty()
    {
        Session!.Clear(Breadboard.KindOf(_settings.Current.DefaultBoard) ?? BreadboardKind.Points830);
        MarkSaved(null);
        _autosavedVersion = default;
    }

    private async Task NewAsync()
    {
        if (Session is null || !await AskSaveChangesAsync())
        {
            return;
        }

        ReplaceWithEmpty();
        Refresh("Montaje nuevo.");
    }

    /// <summary>Archivo › Cerrar: vuelve a la página Inicio con un montaje vacío detrás.</summary>
    private async Task CloseDocumentAsync()
    {
        if (Session is null || !await AskSaveChangesAsync())
        {
            return;
        }

        ReplaceWithEmpty();
        Refresh("Montaje cerrado.");
        OpenStart();
    }

    private async Task OpenAsync()
    {
        if (Session is null || !await AskSaveChangesAsync())
        {
            return;
        }

        if (await PickOpenAsync(UnicompFile.Extension) is { } path)
        {
            OpenFile(path);
        }
    }

    /// <summary>Desde Recientes (menú o Inicio): la misma pregunta por los cambios y la misma apertura.</summary>
    private async Task OpenRecentAsync(string path)
    {
        if (Session is null || !await AskSaveChangesAsync())
        {
            return;
        }

        OpenFile(path);
    }

    /// <summary>Abre el archivo, lo pone el primero de Recientes y, si hay una copia de autoguardado más nueva, la ofrece.</summary>
    private void OpenFile(string path)
    {
        if (Session is not { } session)
        {
            return;
        }

        try
        {
            using (var stream = File.OpenRead(path))
            {
                session.Load(stream);
            }

            MarkSaved(path);
            _autosavedVersion = default;
            _settings.Current.AddRecentFile(path);
            ShowRecentFiles();
            Refresh($"Abierto {Path.GetFileName(path)}.");
            OfferRecovery();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            if (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                _settings.Current.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
                ShowRecentFiles();
            }

            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo abrir el montaje", ex.Message);
        }
    }

    private void ShowRecentFiles() => TitleBar.ShowRecent(_settings.Current.RecentFiles, path => UiTask.Run(OpenRecentAsync(path)));

    private async Task SaveAsync(bool saveAs)
    {
        if (Session is not { } session)
        {
            return;
        }

        string? path = _filePath;
        try
        {
            if (saveAs || path is null)
            {
                path = await PickSaveAsync("Montaje de Unicomp", UnicompFile.Extension, path is null ? "montaje" : Path.GetFileNameWithoutExtension(path));
                if (path is null)
                {
                    return;
                }
            }

            byte[]? thumbnail = null;
            if (Canvas.Assembly.Ready && Canvas.Assembly.Paint(read: true) is { } pixels)
            {
                thumbnail = await PngImage.EncodeAsync(pixels, Canvas.Assembly.SurfaceWidth, Canvas.Assembly.SurfaceHeight, maxSide: 256);
            }

            using (var stream = File.Create(path))
            {
                session.Save(stream, thumbnail);
            }

            // Lo guardado ya no necesita copia (tampoco la de la ruta anterior tras «Guardar como»).
            _autosave.Discard(_filePath);
            MarkSaved(path);
            _autosavedVersion = _savedVersion;
            _settings.Current.AddRecentFile(path);
            ShowRecentFiles();
            Refresh($"Guardado {Path.GetFileName(path)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo guardar el montaje", ex.Message);
        }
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
            path = await PickSaveAsync("Esquema SVG", ".svg", "esquema");
            if (path is null)
            {
                return;
            }

            File.WriteAllText(path, SvgWriter.Write(session.Views.Circuit, session.Views.Schematic, session.Views.Catalog));
            Hint($"Esquema exportado a {path}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Error, "No se pudo exportar el esquema", $"{path}: {ex.Message}");
        }
    }

    private async Task ExportPngAsync()
    {
        if (Session is null || !Canvas.Assembly.Ready)
        {
            return;
        }

        string? path = null;
        try
        {
            path = await PickSaveAsync("Imagen PNG", ".png", "montaje");
            if (path is null)
            {
                return;
            }

            int width = Canvas.Assembly.SurfaceWidth, height = Canvas.Assembly.SurfaceHeight;
            File.WriteAllBytes(path, await PngImage.EncodeAsync(Canvas.Assembly.RenderScene(width, height), width, height, BitmapAlphaMode.Premultiplied));
            Hint($"Vista 3D exportada a {path} ({width}×{height}, fondo transparente).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify(NotificationSeverity.Error, "No se pudo exportar la vista 3D", $"{path}: {ex.Message}");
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
            if (await PickSaveAsync("Lista de materiales (CSV)", ".csv", "lista-de-materiales") is not { } path)
            {
                return;
            }

            var bom = Core.Bom.BillOfMaterials.Build(session.Views.Circuit, session.Views.Layout, session.Views.Catalog);
            File.WriteAllText(path, Core.Bom.BillOfMaterials.Csv(bom), System.Text.Encoding.UTF8);
            Refresh($"Lista de materiales guardada en {Path.GetFileName(path)}: {bom.Components.Sum(l => l.Quantity)} piezas y {bom.Wires.Sum(w => w.Count)} cables.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo guardar la lista de materiales", ex.Message);
        }
    }

    private async Task OpenGuideAsync()
    {
        if (Session is not null && await PickOpenAsync(".json") is { } path)
        {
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
            Refresh($"Guía «{guide.Title}» abierta: sigue los pasos del panel de la derecha.");
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or FormatException or KeyNotFoundException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo abrir la guía", ex.Message);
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
            Clipboard.SetContent(package);
            Clipboard.Flush();
            Hint($"Vista 3D copiada ({width}×{height}).");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Notify(NotificationSeverity.Error, "No se pudo copiar la vista 3D", ex.Message);
        }
    }

    private async Task<string?> PickOpenAsync(string extension)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(extension);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    private async Task<string?> PickSaveAsync(string description, string extension, string suggestedName)
    {
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName };
        picker.FileTypeChoices.Add(description, new List<string> { extension });
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        return (await picker.PickSaveFileAsync())?.Path;
    }
}
