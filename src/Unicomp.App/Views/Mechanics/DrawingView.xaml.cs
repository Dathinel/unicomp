using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Shell;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Cad;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// Subvista Planos (diseno-mecanica.md §7, ronda M3): un plano por pieza en <c>Mechanics.Sheets</c>. El plano se compone en otro hilo
/// sobre una copia del modelo (las piezas modeladas, con una copia de su sólido), se escribe en PDF y se enseña pintado por Windows.
/// Todo lo que el alumno toca entra por <c>EditMechanics</c> (un paso de deshacer cada vez).
/// </summary>
internal sealed partial class DrawingView : UserControl, IEditorView
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;
    private static readonly (string Text, double? Value)[] ScaleChoices =
        [("Automática", null), ("10:1", 10), ("5:1", 5), ("2:1", 2), ("1:1", 1), ("1:2", 0.5), ("1:5", 0.2), ("1:10", 0.1), ("1:20", 0.05), ("1:50", 0.02)];
    private static readonly (string Text, string Axis)[] FrontChoices =
        [("+z (de frente)", "z"), ("−z (de atrás)", "-z"), ("+x", "x"), ("−x", "-x"), ("+y (desde arriba)", "y"), ("−y (desde abajo)", "-y")];
    private static readonly double?[] RoughnessChoices = [null, 0.8, 1.6, 3.2, 6.3, 12.5, 25];

    private EditorServices? _services;
    private MaterialLibrary? _materials;
    private CommercialLibrary? _commercials;
    private string? _libraryError;
    private int _version;
    private bool _filling;
    private string? _selected;
    private Windows.Foundation.Point? _dragFrom;

    public DrawingView() => InitializeComponent();

    /// <summary>El plano abierto (id en Mechanics.Sheets).</summary>
    public string? SheetId { get; private set; }

    internal DrawingPage? Page { get; private set; }

    /// <summary>El PDF de la vista previa (con lo huérfano en rojo).</summary>
    public byte[]? PreviewPdf { get; private set; }

    /// <summary>La última vuelta de <see cref="Refresh"/>: las autopruebas la esperan.</summary>
    public Task Ready { get; private set; } = Task.CompletedTask;

    /// <summary>Pide una ruta para guardar el PDF (la pone la ventana); null si se canceló.</summary>
    public Func<string, Task<string?>>? PickSave { get; set; }

    public void Attach(EditorServices services)
    {
        _services = services;
        (_materials, _commercials, _libraryError) = MechanicsPanel.Load(EditorServices.LibraryDirectory);
        _filling = true;
        PaperBox.Items.Add("Automático");
        foreach (var p in Enum.GetValues<PaperSize>())
        {
            var (w, h) = SheetFormat.Size(p);
            PaperBox.Items.Add($"{p} ({w:0} × {h:0})");
        }
        foreach (var (t, _) in ScaleChoices) ScaleBox.Items.Add(t);
        foreach (var (t, _) in FrontChoices) FrontBox.Items.Add(t);
        foreach (var r in RoughnessChoices) RoughnessBox.Items.Add(r is { } v ? string.Create(Es, $"Ra {v:0.#} µm") : "Sin exigencia");
        _filling = false;
    }

    private MechanicsModel Model => _services!.Session.Views.Assembly.Mechanics;

    private DrawingSheet? Sheet => SheetId is null ? null : Model.Sheets.FirstOrDefault(s => s.Id == SheetId);

    /// <summary>
    /// Abre el plano de la pieza (lo crea si no tiene); «» es el de conjunto; sin pieza, el último plano o la primera pieza con geometría.
    /// </summary>
    public void Open(string? partId)
    {
        if (_services is null) return;
        var model = Model;
        if (partId is null && Sheet is { } open) partId = open.PartId ?? "";
        partId ??= model.Sheets.FirstOrDefault() is { } first ? first.PartId ?? "" : model.Parts.FirstOrDefault(Drawable)?.Id;
        if (partId is null || (partId.Length == 0 && model.Parts.Count == 0))
        {
            SheetId = null;
            Refresh();
            return;
        }
        string? key = partId.Length == 0 ? null : partId;
        var sheet = model.Sheets.FirstOrDefault(s => s.PartId == key);
        if (sheet is null)
        {
            string id = model.NewSheetId();
            _services.Session.Views.EditMechanics("plano nuevo", m => m.Sheets.Add(new DrawingSheet(id, key)));
            sheet = Model.Sheets.First(s => s.Id == id);
        }
        SheetId = sheet.Id;
        _selected = null;
        Refresh();
    }

    private static bool Drawable(MechPart p) => p.Kind is PartKind.Sheet or PartKind.Stock or PartKind.Imported or PartKind.Modeled
        || (p.Kind == PartKind.Commercial && p.DefinitionId is not null);

    /// <summary>Compone el plano en otro hilo y pinta su PDF.</summary>
    public void Refresh()
    {
        Ready = RefreshAsync();
        UiTask.Run(Ready);
    }

    private async Task RefreshAsync()
    {
        if (_services is null) return;
        int version = ++_version;
        FillPanel();
        if (_materials is not { } materials || _commercials is not { } commercials)
        {
            Summary.Text = _libraryError ?? "Sin la biblioteca de materiales no hay planos.";
            return;
        }
        if (Sheet is not { } sheet)
        {
            Summary.Text = "Este montaje no tiene piezas que dibujar.";
            Preview.Source = null;
            return;
        }
        var ctx = Context(materials, commercials);
        Summary.Text = "Componiendo el plano…";
        DrawingPage page;
        try
        {
            page = await Task.Run(() => DrawingBuilder.Build(ctx, sheet));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Core.Cad.Kernel.KernelException)
        {
            if (version == _version) Summary.Text = "No se pudo componer el plano: " + ex.Message;
            return;
        }
        if (version != _version) return;
        Page = page;
        PreviewPdf = DrawingPdf.Write([page], showErrors: true);
        var (w, h) = page.Size;
        uint px = (uint)Math.Clamp(w * 6, 1200, 4000);
        byte[] png = await PdfRaster.RenderPngAsync(PreviewPdf, px);
        if (version != _version) return;
        var bitmap = new BitmapImage();
        using (var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream())
        {
            await stream.WriteAsync(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(png));
            stream.Seek(0);
            await bitmap.SetSourceAsync(stream);
        }
        Preview.Source = bitmap;
        double fit = Math.Max(200, Scroller.ActualWidth - 40);
        Preview.Width = fit;
        Preview.Height = fit * h / w;
        Summary.Text = string.Create(Es, $"{page.Paper} ({w:0} × {h:0} mm) a {DrawingPage.ScaleText(page.Scale)}; {page.Views.Count} vistas; {page.Dimensions.Count} cotas{(page.Orphans.Count > 0 ? $", {page.Orphans.Count} huérfanas en rojo" : "")}.");
        FillBlockers(page);
        FillSelected();
    }

    /// <summary>Lo que hace falta para dibujar, con copias de los sólidos de las piezas modeladas (una forma no se usa en dos hilos).</summary>
    private DrawingContext Context(MaterialLibrary materials, CommercialLibrary commercials)
    {
        var session = _services!.Session;
        var model = Model;
        var kernel = session.Part.Service.Kernel;
        var results = new Dictionary<string, PartResult>(StringComparer.Ordinal);
        var meshes = new Dictionary<string, Core.Cad.Kernel.SolidMesh>(StringComparer.Ordinal);
        foreach (var p in model.Parts.Where(p => p.Kind == PartKind.Modeled && p.Id == Sheet?.PartId))
        {
            if (session.Part.ResultOf(p) is { Body: { } body } r && kernel is not null)
                results[p.Id] = new PartResult { Features = r.Features, Body = body with { Shape = kernel.Copy(body.Shape) }, FinalHash = r.FinalHash };
            if (model.FindDefinition(p.DefinitionId) is { } def && session.Part.StoredMesh(def, p) is { } mesh) meshes[p.Id] = mesh;
        }
        return new DrawingContext
        {
            Model = MechanicsPanel.Snapshot(model), Materials = materials, Commercials = commercials, Kernel = kernel,
            Modeled = p => results.GetValueOrDefault(p.Id), ModeledMesh = p => meshes.GetValueOrDefault(p.Id),
        };
    }

    private void FillPanel()
    {
        _filling = true;
        var model = Model;
        PartBox.Items.Clear();
        var parts = model.Parts.Where(Drawable).ToList();
        PartBox.Items.Add("Conjunto (lista de piezas; explosionado al unir C4)");
        foreach (var p in parts) PartBox.Items.Add($"{p.Id} · {p.Name}");
        var sheet = Sheet;
        PartBox.SelectedIndex = sheet is null ? -1 : sheet.PartId is null ? 0 : parts.FindIndex(p => p.Id == sheet.PartId) + 1;
        PartBox.Tag = parts.Select(p => p.Id).Prepend("").ToList();
        if (sheet is not null)
        {
            PaperBox.SelectedIndex = sheet.Paper is { } paper ? (int)paper + 1 : 0;
            ScaleBox.SelectedIndex = Math.Max(0, Array.FindIndex(ScaleChoices, c => c.Value == sheet.Scale));
            FrontBox.SelectedIndex = Math.Max(0, Array.FindIndex(FrontChoices, c => c.Axis == sheet.Front));
            TopCheck.IsChecked = sheet.TopView;
            SideCheck.IsChecked = sheet.SideView;
            IsoCheck.IsChecked = sheet.Isometric;
            var f = sheet.Fields;
            (TitleBox.Text, NumberBox.Text, AuthorBox.Text, CheckedBox.Text, ApprovedBox.Text) = (f.Title, f.Number, f.Author, f.Checked, f.Approved);
            (OwnerBox.Text, RevisionBox.Text, DateBox.Text, StatusBox.Text) = (f.Owner, f.Revision, f.Date, f.Status);
            RoughnessBox.SelectedIndex = Math.Max(0, Array.IndexOf(RoughnessChoices, sheet.Roughness));
            NotesBox.Text = sheet.Notes;
            TitleBox.PlaceholderText = model.Parts.FirstOrDefault(p => p.Id == sheet.PartId)?.Name ?? "";
        }
        _filling = false;
    }

    private void FillBlockers(DrawingPage page)
    {
        Blockers.Children.Clear();
        if (Sheet is not { } sheet || _materials is null) return;
        var questions = DrawingQuestions.Missing(Model, sheet, _materials);
        foreach (var q in questions)
            Blockers.Children.Add(new TextBlock { Text = $"• Se preguntará: {q.Label}", TextWrapping = TextWrapping.Wrap, Style = Theme.ThemeResources.Style("CaptionTextStyle") });
        foreach (string o in page.Orphans)
            Blockers.Children.Add(new TextBlock { Text = "• " + o, TextWrapping = TextWrapping.Wrap, Foreground = Theme.ThemeResources.Brush("WarningErrorBrush") });
    }

    private void FillSelected()
    {
        var dim = Page?.Dimensions.FirstOrDefault(d => d.Id == _selected);
        ApplyTolerance.IsEnabled = DeleteDimension.IsEnabled = ToleranceBox.IsEnabled = dim is not null;
        SelectedText.Text = dim is null
            ? "Haga clic en el texto de una cota; arrástrela para moverla."
            : $"{dim.Text()} ({ViewAxes.Label(dim.View)}, {(dim.Manual ? "tocada" : "automática")}{(dim.Orphan ? ", huérfana" : "")})";
        if (dim is not null) ToleranceBox.Text = dim.Tolerance ?? "";
        Overlay.Children.Clear();
        if (dim is not null && Page?.DimensionBoxes.TryGetValue(dim.Id, out var box) == true)
        {
            var (a, b) = ToScreen(box.Min, box.Max);
            var r = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = Math.Abs(b.X - a.X) + 4, Height = Math.Abs(b.Y - a.Y) + 4, Stroke = Theme.ThemeResources.Brush("AccentBrush"), StrokeThickness = 1.5 };
            Microsoft.UI.Xaml.Controls.Canvas.SetLeft(r, Math.Min(a.X, b.X) - 2);
            Microsoft.UI.Xaml.Controls.Canvas.SetTop(r, Math.Min(a.Y, b.Y) - 2);
            Overlay.Children.Add(r);
        }
    }

    private (Windows.Foundation.Point, Windows.Foundation.Point) ToScreen(Pt min, Pt max)
    {
        var (w, h) = Page!.Size;
        double k = Preview.ActualWidth / w;
        return (new(min.X * k, (h - min.Y) * k), new(max.X * k, (h - max.Y) * k));
    }

    private Pt ToPaper(Windows.Foundation.Point p)
    {
        var (w, h) = Page!.Size;
        double k = w / Math.Max(1, Preview.ActualWidth);
        return new Pt(p.X * k, h - p.Y * k);
    }

    private void Edit(string label, Func<DrawingSheet, DrawingSheet> change)
    {
        if (_services is null || SheetId is not { } id || Sheet is null) return;
        _services.Session.Views.EditMechanics(label, m =>
        {
            int i = m.Sheets.FindIndex(s => s.Id == id);
            if (i >= 0) m.Sheets[i] = change(m.Sheets[i]);
        });
        Refresh();
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) _services?.Shell.Invoke(id);
    }

    private void OnPartChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || PartBox.Tag is not List<string> ids || PartBox.SelectedIndex < 0) return;
        Open(ids[PartBox.SelectedIndex]);
    }

    private void OnLayoutChanged(object sender, RoutedEventArgs e)
    {
        if (_filling || Sheet is null) return;
        var paper = PaperBox.SelectedIndex > 0 ? (PaperSize?)(PaperBox.SelectedIndex - 1) : null;
        double? scale = ScaleBox.SelectedIndex > 0 ? ScaleChoices[ScaleBox.SelectedIndex].Value : null;
        string front = FrontChoices[Math.Max(0, FrontBox.SelectedIndex)].Axis;
        double? ra = RoughnessChoices[Math.Max(0, RoughnessBox.SelectedIndex)];
        Edit("formato del plano", s => s with
        {
            Paper = paper, Scale = scale, Front = front, TopView = TopCheck.IsChecked == true, SideView = SideCheck.IsChecked == true,
            Isometric = IsoCheck.IsChecked == true, Roughness = ra,
        });
    }

    private void OnFieldChanged(object sender, RoutedEventArgs e)
    {
        if (_filling || Sheet is not { } sheet) return;
        var f = new TitleBlockFields
        {
            Title = TitleBox.Text.Trim(), Number = NumberBox.Text.Trim(), Author = AuthorBox.Text.Trim(), Checked = CheckedBox.Text.Trim(),
            Approved = ApprovedBox.Text.Trim(), Owner = OwnerBox.Text.Trim(), Revision = RevisionBox.Text.Trim(), Date = DateBox.Text.Trim(), Status = StatusBox.Text.Trim(),
        };
        string notes = NotesBox.Text.Replace("\r", "\n", StringComparison.Ordinal).Trim();
        if (f == sheet.Fields && notes == sheet.Notes) return;
        Edit("cajetín del plano", s => s with { Fields = f, Notes = notes });
    }

    private void OnApplyTolerance(object sender, RoutedEventArgs e)
    {
        if (Page?.Dimensions.FirstOrDefault(d => d.Id == _selected) is not { } dim) return;
        string? tol = ToleranceBox.Text.Trim() is { Length: > 0 } t ? t : null;
        if (!ToleranceText.IsValid(tol, dim.Value))
        {
            SelectedText.Text = "Tolerancia no válida: escriba ±0,1, +0,2/0 o un ajuste ISO 286 (H7, k6…).";
            return;
        }
        Edit("tolerancia de una cota", s => AutoDimensions.SetTolerance(s, dim, tol));
    }

    private void OnDeleteDimension(object sender, RoutedEventArgs e)
    {
        if (Page?.Dimensions.FirstOrDefault(d => d.Id == _selected) is not { } dim) return;
        _selected = null;
        Edit("borrar una cota", s => AutoDimensions.Delete(s, dim));
    }

    private void OnRestore(object sender, RoutedEventArgs e) => Edit("restaurar las cotas automáticas", AutoDimensions.RestoreAutomatic);

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (Page is null) return;
        var at = e.GetCurrentPoint(Preview).Position;
        var p = ToPaper(at);
        _selected = Page.DimensionBoxes.Where(b => p.X >= b.Value.Min.X - 1 && p.X <= b.Value.Max.X + 1 && p.Y >= b.Value.Min.Y - 1 && p.Y <= b.Value.Max.Y + 1)
            .Select(b => b.Key).FirstOrDefault();
        _dragFrom = _selected is null ? null : at;
        if (_selected is not null) Preview.CapturePointer(e.Pointer);
        FillSelected();
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_dragFrom is null || Overlay.Children.Count == 0) return;
        var at = e.GetCurrentPoint(Preview).Position;
        var r = Overlay.Children[0];
        r.Translation = new System.Numerics.Vector3((float)(at.X - _dragFrom.Value.X), (float)(at.Y - _dragFrom.Value.Y), 0);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        Preview.ReleasePointerCaptures();
        if (_dragFrom is not { } from || Page is null || Page.Dimensions.FirstOrDefault(d => d.Id == _selected) is not { } dim) return;
        _dragFrom = null;
        var at = e.GetCurrentPoint(Preview).Position;
        if (Math.Abs(at.X - from.X) + Math.Abs(at.Y - from.Y) < 4) return;
        if (Offset(dim, ToPaper(at)) is { } offset) Edit("mover una cota", s => AutoDimensions.Move(s, dim, offset));
    }

    /// <summary>La distancia nueva de la línea de cota al contorno (negativa: al otro lado), donde se soltó.</summary>
    private double? Offset(ResolvedDimension dim, Pt p)
    {
        var view = Page!.Views.FirstOrDefault(v => v.Name == dim.View);
        if (view is null || dim.Kind is DimensionKind.Diameter or DimensionKind.Radius) return null;
        double d = dim.Kind == DimensionKind.Horizontal
            ? (dim.Side == "above" ? p.Y - view.Max.Y : view.Min.Y - p.Y)
            : (dim.Side == "left" ? view.Min.X - p.X : p.X - view.Max.X);
        // La línea va bajo el texto: se suelta el texto, la línea queda 2,75 mm más cerca.
        d -= 2.75;
        if (Math.Abs(d) < 3) d = 3 * Math.Sign(d == 0 ? 1 : d);
        return Math.Round(d, 1);
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExportInteractiveAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Exported.Text = "No se pudo escribir: " + ex.Message;
        }
    }

    private async Task ExportInteractiveAsync()
    {
        if (Sheet is not { } sheet || _materials is null) return;
        var questions = DrawingQuestions.Missing(Model, sheet, _materials);
        if (questions.Count > 0)
        {
            var answers = await AskAsync(questions);
            if (answers is null) return;
            var errors = Answer(answers);
            if (errors.Count > 0)
            {
                Exported.Text = string.Join(" ", errors);
                return;
            }
            await Ready;
        }
        if (Blocked() is { Count: > 0 } blocked)
        {
            Exported.Text = "No se exporta: " + string.Join(" ", blocked);
            return;
        }
        string name = (Sheet!.Fields.Number.Length > 0 ? Sheet.Fields.Number : "plano").Replace(' ', '-');
        if (PickSave is null || await PickSave(name) is not { } path) return;
        var files = Write(path);
        Exported.Text = $"Exportado: {string.Join(", ", files.Select(Path.GetFileName))}.";
    }

    /// <summary>Aplica las respuestas del diálogo (un paso de deshacer) y recompone; devuelve lo que no se entendió.</summary>
    public List<string> Answer(IReadOnlyDictionary<string, string> answers)
    {
        var errors = new List<string>();
        if (_services is null || SheetId is not { } id || _materials is null) return ["Sin plano abierto."];
        _services.Session.Views.EditMechanics("datos del plano", m => errors.AddRange(DrawingQuestions.Apply(m, id, answers, _materials)));
        Refresh();
        return errors;
    }

    /// <summary>Lo que impide exportar ahora (campos y cotas huérfanas).</summary>
    public List<string> Blocked() => Sheet is { } s && _materials is not null ? DrawingQuestions.Blockers(Model, s, _materials, Page) : ["Sin plano abierto."];

    /// <summary>Escribe el PDF en <paramref name="pdfPath"/> y el DXF a su lado; no llama si algo bloquea.</summary>
    public List<string> Write(string pdfPath)
    {
        if (Page is null || Blocked().Count > 0) throw new InvalidOperationException("El plano tiene algo que lo bloquea.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pdfPath))!);
        File.WriteAllBytes(pdfPath, DrawingPdf.Write([Page]));
        string dxf = Path.ChangeExtension(pdfPath, ".dxf");
        File.WriteAllText(dxf, DrawingPdf.Dxf(Page), System.Text.Encoding.ASCII);
        return [pdfPath, dxf];
    }

    private async Task<Dictionary<string, string>?> AskAsync(List<DrawingQuestion> questions)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 360 };
        panel.Children.Add(new TextBlock { Text = "Para que el plano se pueda mandar a un taller faltan estos datos (diseno-mecanica.md §7.5):", TextWrapping = TextWrapping.Wrap });
        var inputs = new List<(string Field, Func<string> Value)>();
        foreach (var q in questions)
        {
            if (q.Choices is { Count: > 0 } choices)
            {
                var box = new ComboBox { Header = q.Label, HorizontalAlignment = HorizontalAlignment.Stretch, IsEditable = q.Field != DrawingQuestions.Material };
                foreach (string c in choices) box.Items.Add(c);
                box.SelectedItem = choices.Contains(q.Proposed) ? q.Proposed : null;
                if (box.IsEditable) box.Text = q.Proposed;
                panel.Children.Add(box);
                inputs.Add((q.Field, () => box.SelectedItem as string ?? box.Text ?? ""));
            }
            else
            {
                var box = new TextBox { Header = q.Label, Text = q.Proposed };
                panel.Children.Add(box);
                inputs.Add((q.Field, () => box.Text));
            }
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "Antes de exportar el plano", Content = new ScrollViewer { Content = panel, MaxHeight = 480 },
            PrimaryButtonText = "Exportar", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Primary,
        };
        if (await DialogGate.ShowAsync(dialog) != ContentDialogResult.Primary) return null;
        return inputs.ToDictionary(i => i.Field, i => i.Value(), StringComparer.Ordinal);
    }
}
