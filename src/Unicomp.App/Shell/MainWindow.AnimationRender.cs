using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services;
using Unicomp.App.Services.Animation;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Animation;
using Unicomp.Core.Serialization;
using Windows.Storage.Streams;

namespace Unicomp.App.Shell;

internal sealed partial class MainWindow
{
    private AnimationRenderQueue? _renderQueue;
    private Task<AnimationRenderQueue>? _renderQueueOpening;
    private bool _renderDialogOpen;

    private bool ExecuteRender(string id)
    {
        switch (id)
        {
            case "anim.render": UiTask.Run(ChooseRenderAsync()); return true;
            case "anim.renderQueue": UiTask.Run(ShowRenderQueueAsync()); return true;
            case "anim.trails":
                if (Session is { } session)
                {
                    session.Animation.ShowTrails = !session.Animation.ShowTrails;
                    Canvas.Assembly.Invalidate();
                    Refresh(session.Animation.ShowTrails ? "Trayectorias del explosionado visibles." : "Trayectorias ocultas.");
                }
                return true;
            default: return false;
        }
    }

    private async Task<AnimationRenderQueue?> GetRenderQueueAsync()
    {
        if (_closed) return null;
        AnimationRenderQueue queue;
        try
        {
            queue = await (_renderQueueOpening ??= AnimationRenderQueue.OpenAsync(Path.Combine(AppDataPaths.Root, "render")));
        }
        catch { _renderQueueOpening = null; throw; }
        if (_closed)
        {
            queue.Dispose();
            await queue.Shutdown;
            return null;
        }
        return _renderQueue = queue;
    }

    private async Task ChooseRenderAsync()
    {
        if (_renderDialogOpen || Session is not { } session) return;
        if (session.Animation.Model is null) { Hint("Genera una animación o inserta claves antes de exportar."); return; }
        _renderDialogOpen = true;
        try
        {
            var formats = new ComboBox { Header = "Formato", SelectedIndex = 0, MinWidth = 360 };
            var choices = new (AnimationExportFormat Format, string Label)[]
            {
                (AnimationExportFormat.Png, "Secuencia PNG"), (AnimationExportFormat.Mp4, "MP4 H.264"),
                (AnimationExportFormat.Hevc, "MP4 HEVC"), (AnimationExportFormat.Gif, "GIF (15 fps, hasta 640 px)"),
                (AnimationExportFormat.Rodaje, "Editar en Rodaje"), (AnimationExportFormat.ProRes, "Más formatos con Rodaje: ProRes 4444 con alfa"),
                (AnimationExportFormat.Av1, "Más formatos con Rodaje: AV1"),
            };
            Refresh("Comprobando los codificadores disponibles…");
            var problems = await Task.Run(() => AnimationEncoderAvailability.Check());
            if (_closed) return;
            var reasons = new List<string>();
            foreach (var (format, label) in choices)
            {
                string? problem = problems.GetValueOrDefault(format);
                var item = new ComboBoxItem { Content = label, Tag = format, IsEnabled = problem is null };
                if (problem is not null) { ToolTipService.SetToolTip(item, problem); reasons.Add(label + ": " + problem); }
                formats.Items.Add(item);
            }
            formats.SelectedIndex = 0;
            var resolution = new ComboBox { Header = "Tamaño", SelectedIndex = 1 };
            resolution.Items.Add(new ComboBoxItem { Content = "1280 × 720", Tag = 720 });
            resolution.Items.Add(new ComboBoxItem { Content = "1920 × 1080", Tag = 1080 });
            resolution.SelectedIndex = 1;
            var transparent = new CheckBox { Content = "Fondo transparente en PNG", IsChecked = true };
            var trails = new CheckBox { Content = "Líneas de trayectoria", IsChecked = session.Animation.ShowTrails };
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(formats); panel.Children.Add(resolution); panel.Children.Add(transparent); panel.Children.Add(trails);
            panel.Children.Add(new TextBlock { Text = "Se exporta el rango completo y la tasa de la animación. La cola conserva una copia del montaje.", TextWrapping = TextWrapping.Wrap });
            if (reasons.Count > 0) panel.Children.Add(new TextBlock { Text = string.Join('\n', reasons), TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });
            var dialog = new ContentDialog { XamlRoot = Content.XamlRoot, Title = "Exportar animación", Content = new ScrollViewer { Content = panel, MaxHeight = 500 },
                PrimaryButtonText = "Añadir y renderizar", SecondaryButtonText = "Solo añadir a la cola", CloseButtonText = "Cancelar" };
            var result = await DialogGate.ShowAsync(dialog);
            if (result == ContentDialogResult.None || !ReferenceEquals(Session, session)) return;
            var formatChosen = (AnimationExportFormat)((ComboBoxItem)formats.SelectedItem).Tag;
            string extension = formatChosen switch { AnimationExportFormat.Png => ".png", AnimationExportFormat.Gif => ".gif", AnimationExportFormat.Rodaje => ".rodaje", AnimationExportFormat.ProRes => ".mov", _ => ".mp4" };
            if (await PickSaveAsync(formatChosen == AnimationExportFormat.Png ? "Nombre de la carpeta de cuadros PNG" : "Animación", extension, Suggested(session), _settings.Current.LastExportFolder) is not { } path) return;
            _settings.Current.LastExportFolder = Path.GetDirectoryName(path);
            if (formatChosen == AnimationExportFormat.Png) path = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
            var snapshot = UnicompFile.Prepare(session.Views.Assembly, null);
            int height = (int)((ComboBoxItem)resolution.SelectedItem).Tag;
            var view = ViewPoint.From(Canvas.Assembly.Camera);
            var request = new AnimationExportRequest { Library = EditorServices.LibraryDirectory, Output = path, Format = formatChosen,
                Height = height, Width = height * 16 / 9, Transparent = transparent.IsChecked == true, Trails = trails.IsChecked == true,
                Mechanics = Canvas.View == CanvasView.Mechanics, Camera = [view.Eye.X, view.Eye.Y, view.Eye.Z, view.Target.X, view.Target.Y, view.Target.Z, view.Fov] };
            var queue = await GetRenderQueueAsync();
            if (queue is null) return;
            await queue.EnqueueAsync(request, snapshot);
            if (_closed) return;
            Refresh("Trabajo guardado en la cola de render.");
            if (result == ContentDialogResult.Primary) UiTask.Run(RunRenderQueueAsync());
        }
        finally { _renderDialogOpen = false; }
    }

    private async Task RunRenderQueueAsync()
    {
        try
        {
            var queue = await GetRenderQueueAsync();
            if (queue is null) return;
            await queue.StartAsync();
            if (!_closed) Refresh("Cola de render detenida. Consulta los resultados en Cola de render.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        { if (!_closed) Hint("No se pudo continuar la cola: " + ex.Message); }
    }

    private async Task ShowRenderQueueAsync()
    {
        if (_renderDialogOpen) return;
        _renderDialogOpen = true;
        try
        {
            var queue = await GetRenderQueueAsync();
            if (queue is null) return;
            var jobs = new StackPanel { Spacing = 8 };
            var progress = new TextBlock { TextWrapping = TextWrapping.Wrap };
            var thumbnail = new Image { Width = 160, MaxHeight = 100 };
            var resume = new Button { Content = "Iniciar / reanudar" };
            resume.Click += (_, _) => UiTask.Run(RunRenderQueueAsync());
            var cancel = new Button { Content = "Pausar cola" };
            cancel.Click += (_, _) => queue.Cancel();
            var remove = new Button { Content = "Retirar terminados y fallidos" };
            remove.Click += (_, _) => UiTask.Run(Task.Run(queue.RemoveFinished));
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(resume); panel.Children.Add(cancel); panel.Children.Add(remove); panel.Children.Add(progress); panel.Children.Add(thumbnail); panel.Children.Add(jobs);
            void Update()
            {
                jobs.Children.Clear();
                foreach (var job in queue.Jobs)
                {
                    string state = job.State switch { AnimationRenderState.Pending => "Pendiente", AnimationRenderState.Rendering => "Renderizando", AnimationRenderState.Paused => "Pausado", AnimationRenderState.Failed => "Falló", AnimationRenderState.Discarding => "Retirada pendiente", _ => "Terminado" };
                    if (job.CleanupPending) state += " · pendiente de limpiar";
                    jobs.Children.Add(new TextBlock { Text = $"{Path.GetFileName(job.Request.Output)} · {state}\n{job.Error}", TextWrapping = TextWrapping.Wrap });
                    var discard = new Button { Content = "Descartar", IsEnabled = job.State != AnimationRenderState.Rendering };
                    ToolTipService.SetToolTip(discard, "Retira el trabajo y sus temporales. Conserva los resultados exportados.");
                    discard.Click += (_, _) => UiTask.Run(Task.Run(() => queue.Discard(job.Id)));
                    jobs.Children.Add(discard);
                    if (job.State == AnimationRenderState.Completed)
                    {
                        var open = new Button { Content = job.Request.Format == AnimationExportFormat.Rodaje ? "Abrir en Rodaje" : "Abrir carpeta" };
                        open.Click += (_, _) => AnimationRenderResult.Open(job.Request);
                        jobs.Children.Add(open);
                    }
                }
            }
            bool visible = true;
            void Changed() => DispatcherQueue.TryEnqueue(() => { if (visible) Update(); });
            void Advanced(AnimationExportProgress p) => DispatcherQueue.TryEnqueue(() =>
            {
                if (!visible) return;
                progress.Text = string.Create(CultureInfo.CurrentCulture, $"{p.Frames}/{p.Total} cuadros · {p.Fps:F1} fps · faltan {p.Remaining:mm\\:ss}");
                UiTask.Run(async () =>
                {
                    var bitmap = new BitmapImage();
                    using var stream = new InMemoryRandomAccessStream();
                    await stream.WriteAsync(p.Thumbnail.AsBuffer()); stream.Seek(0);
                    await bitmap.SetSourceAsync(stream);
                    if (visible) thumbnail.Source = bitmap;
                });
            });
            queue.Changed += Changed; queue.Progress += Advanced;
            try
            {
                Update();
                await DialogGate.ShowAsync(new ContentDialog { XamlRoot = Content.XamlRoot, Title = "Cola de render", Content = new ScrollViewer { Content = panel, MaxHeight = 480, MinWidth = 420 }, CloseButtonText = "Cerrar" });
            }
            finally { visible = false; queue.Changed -= Changed; queue.Progress -= Advanced; }
        }
        finally { _renderDialogOpen = false; }
    }
}
