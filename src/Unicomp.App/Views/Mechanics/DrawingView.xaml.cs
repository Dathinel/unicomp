// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
/// sobre una copia del modelo (las piezas modeladas, con una copia de su sólido que se libera al terminar), se escribe en PDF y se enseña
/// pintado por Windows. Mirar el plano de una pieza no lo crea: se compone con uno de paso, que entra en el montaje con la primera edición
/// (en ese mismo paso de deshacer). Todo lo que el alumno toca entra por <c>EditMechanics</c>; cualquier otro cambio del montaje (Ctrl+Z,
/// editar la pieza, abrir otro archivo) llega por <see cref="RefreshIfChanged"/>, y exportar recompone si el plano no es el del montaje.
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
    // La pieza del plano abierto («» el de conjunto, «@Carro» el del subconjunto Carro; null ninguno): el plano se busca por ella, así
    // sobrevive a deshacer y a cargar. Los ids de pieza no llevan «@».
    private string? _partKey;
    private readonly ViewCache _cache = new();
    private CancellationTokenSource? _cancel;
    // Con qué montaje se lanzó la última composición y con cuál se hizo Page.
    private (object? Model, string? Key, string Hash) _composedFor, _pageFor;

    public DrawingView() => InitializeComponent();

    /// <summary>El plano abierto (id en Mechanics.Sheets, o el del plano de paso si aún no se ha editado).</summary>
    public string? SheetId => Sheet?.Id;

    internal DrawingPage? Page { get; private set; }

    /// <summary>El plano abierto: el del montaje o el de paso.</summary>
    internal DrawingSheet? CurrentSheet => Sheet;

    /// <summary>Si <see cref="Page"/> está hecho con el montaje de ahora.</summary>
    public bool Current => Page is not null && _pageFor == Stamp();

    /// <summary>El PDF de la vista previa (con lo huérfano en rojo).</summary>
    public byte[]? PreviewPdf { get; private set; }

    /// <summary>La última vuelta de <see cref="Refresh"/>: las autopruebas la esperan.</summary>
    public Task Ready { get; private set; } = Task.CompletedTask;

    /// <summary>Pide una ruta para guardar el PDF (la pone la ventana); null si se canceló.</summary>
    public Func<string, Task<string?>>? PickSave { get; set; }

    public void Attach(EditorServices services)
    {
        _services = services;
        (_materials, _commercials, _libraryError) = MechanicsPanel.Load(EditorServices.LibraryDirectory, EditorServices.LibraryLocations);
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

    private string? SheetPart => _partKey is { Length: > 0 } k && k[0] != '@' ? k : null;

    private string? SheetGroup => _partKey is ['@', .. var g] ? g : null;

    private static string Key(DrawingSheet s) => s.PartId ?? (s.Group is { } g ? "@" + g : "");

    private bool IsOpen(DrawingSheet s) => s.PartId == SheetPart && s.Group == SheetGroup;

    /// <summary>El plano de la pieza abierta: el guardado o, si aún no tiene, uno de paso (que no está en el montaje).</summary>
    private DrawingSheet? Sheet => _partKey is null ? null : Model.Sheets.FirstOrDefault(IsOpen) ?? new DrawingSheet(Model.NewSheetId(), SheetPart) { Group = SheetGroup };

    /// <summary>Lo que determina el plano: el montaje (otro objeto tras cada edición, deshacer o carga), la pieza y la huella de su sólido.</summary>
    private (object? Model, string? Key, string Hash) Stamp()
    {
        if (_services is null) return default;
        var model = Model;
        string hash = model.Parts.FirstOrDefault(p => p.Id == SheetPart) is { Kind: PartKind.Modeled } p ? _services.Session.Part.ResultOf(p)?.FinalHash ?? "" : "";
        return (model, _partKey, hash);
    }

    /// <summary>La pieza por defecto: la del último plano o la primera con geometría; «» (conjunto) si no hay ninguna con geometría pero hay piezas.</summary>
    private string? DefaultKey()
    {
        var model = Model;
        if (model.Sheets.FirstOrDefault(s => Exists(model, Key(s))) is { } first) return Key(first);
        return model.Parts.FirstOrDefault(Drawable)?.Id ?? (model.Parts.Count > 0 ? "" : null);
    }

    /// <summary>Si la clave sigue valiendo en el montaje: la pieza está, o el subconjunto tiene piezas; «» siempre.</summary>
    private static bool Exists(MechanicsModel model, string key) => key switch
    {
        "" => true,
        ['@', .. var g] => AssemblyDrawing.Subassemblies(model).Contains(g),
        _ => model.Parts.Any(p => p.Id == key),
    };

    /// <summary>
    /// Abre el plano de la pieza (sin crearlo: se compone con uno de paso hasta la primera edición); «» es el de conjunto y «@grupo» el
    /// de un subconjunto (<see cref="OpenAssembly"/>); null, el que estaba abierto o el de <see cref="DefaultKey"/>.
    /// </summary>
    public void Open(string? partId)
    {
        if (_services is null) return;
        _partKey = partId ?? _partKey ?? DefaultKey();
        _selected = null;
        Refresh();
    }

    /// <summary>Abre el plano de conjunto de todo el montaje (null) o de un subconjunto («Carro»).</summary>
    public void OpenAssembly(string? group) => Open(group is null ? "" : "@" + group);

    /// <summary>Recompone si el montaje cambió por otra vía que esta subvista (Ctrl+Z, la pieza, abrir otro archivo).</summary>
    public void RefreshIfChanged()
    {
        if (_composedFor != Stamp()) Refresh();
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
        // Tras abrir otro archivo la pieza puede no estar: se va a la de por defecto.
        if (_partKey is { Length: > 0 } k && !Exists(Model, k)) _partKey = DefaultKey();
        if (_partKey is "" && Model.Parts.Count == 0) _partKey = null;
        var stamp = _composedFor = Stamp();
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
            Page = null;
            return;
        }
        // La vuelta anterior, si sigue, ya no sirve: se cancela entre vista y vista.
        var cancel = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _cancel, cancel);
        previous?.Cancel();
        var (ctx, copies) = Context(materials, commercials);
        Summary.Text = "Componiendo el plano…";
        DrawingPage page;
        try
        {
            page = await Task.Run(() => DrawingBuilder.Build(ctx, sheet, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Core.Cad.Kernel.KernelException)
        {
            if (version == _version) Summary.Text = "No se pudo componer el plano: " + ex.Message;
            return;
        }
        finally
        {
            foreach (var copy in copies) copy.Dispose();
            Interlocked.CompareExchange(ref _cancel, null, cancel);
            cancel.Dispose();
        }
        if (version != _version) return;
        Page = page;
        _pageFor = stamp;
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
        Summary.Text = page.Explosion.Length > 0
            ? string.Create(Es, $"{page.Paper} ({w:0} × {h:0} mm) a {DrawingPage.ScaleText(page.Scale)}; {page.Explosion}.") + string.Concat(page.Warnings.Select(x => "\n" + x))
            : string.Create(Es, $"{page.Paper} ({w:0} × {h:0} mm) a {DrawingPage.ScaleText(page.Scale)}; {page.Views.Count} vistas; {page.Dimensions.Count} cotas{(page.Orphans.Count > 0 ? $", {page.Orphans.Count} huérfanas en rojo" : "")}.");
        FillBlockers(page);
        FillSelected();
    }

    /// <summary>
    /// Lo que hace falta para dibujar, con copias de los sólidos de las piezas modeladas (una forma no se usa en dos hilos); las copias
    /// se devuelven para liberarlas en cuanto termina la composición, sin esperar al finalizador.
    /// </summary>
    private (DrawingContext, List<Core.Cad.Kernel.Solid>) Context(MaterialLibrary materials, CommercialLibrary commercials)
    {
        var session = _services!.Session;
        var model = Model;
        var kernel = session.Part.Service.Kernel;
        var results = new Dictionary<string, PartResult>(StringComparer.Ordinal);
        var meshes = new Dictionary<string, Core.Cad.Kernel.SolidMesh>(StringComparer.Ordinal);
        var copies = new List<Core.Cad.Kernel.Solid>();
        // El de una pieza modelada usa su sólido (HLR exacto); el de conjunto, la malla de todas las modeladas.
        foreach (var p in model.Parts.Where(p => p.Kind == PartKind.Modeled && (p.Id == SheetPart || SheetPart is null)))
        {
            if (p.Id == SheetPart && session.Part.ResultOf(p) is { Body: { } body } r && kernel is not null)
            {
                var copy = kernel.Copy(body.Shape);
                copies.Add(copy);
                results[p.Id] = new PartResult { Features = r.Features, Body = body with { Shape = copy }, FinalHash = r.FinalHash };
            }
            if (model.FindDefinition(p.DefinitionId) is { } def && session.Part.StoredMesh(def, p) is { } mesh) meshes[p.Id] = mesh;
        }
        return (new DrawingContext
        {
            Model = MechanicsPanel.Snapshot(model), Materials = materials, Commercials = commercials, Kernel = kernel, Cache = _cache,
            Circuit = SheetPart is null ? session.Views.Assembly.Circuit.Copy() : null,
            Modeled = p => results.GetValueOrDefault(p.Id), ModeledMesh = p => meshes.GetValueOrDefault(p.Id),
        }, copies);
    }

    private void FillPanel()
    {
        _filling = true;
        var model = Model;
        PartBox.Items.Clear();
        var parts = model.Parts.Where(Drawable).ToList();
        var groups = AssemblyDrawing.Subassemblies(model);
        PartBox.Items.Add("Conjunto (explosionado)");
        foreach (var g in groups) PartBox.Items.Add($"Subconjunto {g} (explosionado)");
        foreach (var p in parts) PartBox.Items.Add($"{p.Id} · {p.Name}");
        var keys = groups.Select(g => "@" + g).Concat(parts.Select(p => p.Id)).Prepend("").ToList();
        var sheet = Sheet;
        PartBox.SelectedIndex = sheet is null ? -1 : keys.IndexOf(Key(sheet));
        PartBox.Tag = keys;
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
            TitleBox.PlaceholderText = model.Parts.FirstOrDefault(p => p.Id == sheet.PartId)?.Name ?? sheet.Group ?? "Conjunto";
        }
        _filling = false;
    }

    private void FillBlockers(DrawingPage page)
    {
        Blockers.Children.Clear();
        if (Sheet is not { } sheet || _materials is null) return;
        var questions = DrawingQuestions.Missing(Model, sheet, _materials, _commercials!);
        foreach (var q in questions)
            Blockers.Children.Add(new TextBlock { Text = $"• Se preguntará: {q.Label}", TextWrapping = TextWrapping.Wrap, Style = Theme.ThemeResources.Style("CaptionTextStyle") });
        // Después de lo que se preguntará, en el mismo orden que Blockers: huérfanas y tolerancias que ya no valen.
        foreach (string o in DrawingQuestions.Blockers(Model, sheet, _materials, _commercials!, page).Skip(questions.Count))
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

    /// <summary>El índice del plano de la pieza abierta en <paramref name="m"/>; si no tenía, lo añade (dentro del mismo paso de deshacer).</summary>
    private int EnsureSheet(MechanicsModel m)
    {
        int i = m.Sheets.FindIndex(IsOpen);
        if (i >= 0) return i;
        m.Sheets.Add(new DrawingSheet(m.NewSheetId(), SheetPart) { Group = SheetGroup });
        return m.Sheets.Count - 1;
    }

    /// <summary>Un cambio del plano como un paso de deshacer; lo que deja un plano que no vale (§ DrawingSheet.Problem) no se aplica.</summary>
    private void Edit(string label, Func<DrawingSheet, DrawingSheet> change)
    {
        if (_services is null || Sheet is not { } current) return;
        var next = change(current);
        if (next.Problem() is { } problem)
        {
            SelectedText.Text = "No se aplicó: " + problem;
            return;
        }
        _services.Session.Views.EditMechanics(label, m =>
        {
            int i = EnsureSheet(m);
            m.Sheets[i] = change(m.Sheets[i]);
        });
        Refresh();
        _services.Shell.Refresh();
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
        if (Offset(dim, ToPaper(at)) is { } o) Edit("mover una cota", s => AutoDimensions.Move(s, dim, o.Offset, o.Side));
    }

    /// <summary>
    /// El lado de la vista en el que se soltó la cota y la distancia de su línea al contorno. El lado se decide por dónde cae el punto
    /// respecto al centro de la vista, no respecto al lado que tenía: arrastrarla otra vez no la devuelve al de partida.
    /// </summary>
    private (string Side, double Offset)? Offset(ResolvedDimension dim, Pt p)
    {
        var view = Page!.Views.FirstOrDefault(v => v.Name == dim.View);
        if (view is null || dim.Kind is DimensionKind.Diameter or DimensionKind.Radius) return null;
        string side;
        double d;
        // El texto va encima de la línea (a su izquierda en las verticales), a 2,75 mm: la línea queda más lejos de la pieza
        // que el texto abajo y a la derecha, y más cerca arriba y a la izquierda.
        if (dim.Kind == DimensionKind.Horizontal)
        {
            bool above = p.Y > (view.Min.Y + view.Max.Y) / 2;
            (side, d) = above ? ("above", p.Y - view.Max.Y - 2.75) : ("below", view.Min.Y - p.Y + 2.75);
        }
        else
        {
            bool left = p.X < (view.Min.X + view.Max.X) / 2;
            (side, d) = left ? ("left", view.Min.X - p.X - 2.75) : ("right", p.X - view.Max.X + 2.75);
        }
        return (side, Math.Round(Math.Clamp(d, 3, 500), 1));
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
        var questions = DrawingQuestions.Missing(Model, sheet, _materials, _commercials!);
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
        await EnsureCurrentAsync();
        if (Blocked() is { Count: > 0 } blocked)
        {
            Exported.Text = "No se exporta: " + string.Join(" ", blocked);
            return;
        }
        string name = (Sheet!.Fields.Number.Length > 0 ? Sheet.Fields.Number : "plano").Replace(' ', '-');
        if (PickSave is null || await PickSave(name) is not { } path) return;
        var files = _services is { } services
            ? await services.Progress.RunAsync("Exportando el plano", Unicomp.App.Shell.MechanicsPlans.Drawing, p => WriteAsync(path, p), canCancel: false)
            : await WriteAsync(path);
        Exported.Text = $"Exportado: {string.Join(", ", files.Select(Path.GetFileName))}.";
    }

    /// <summary>Aplica las respuestas del diálogo (un paso de deshacer, con el plano si era de paso) y recompone; devuelve lo que no se entendió.</summary>
    public List<string> Answer(IReadOnlyDictionary<string, string> answers)
    {
        var errors = new List<string>();
        if (_services is null || Sheet is null || _materials is not { } materials) return ["Sin plano abierto."];
        _services.Session.Views.EditMechanics("datos del plano", m => errors.AddRange(DrawingQuestions.Apply(m, m.Sheets[EnsureSheet(m)].Id, answers, materials)));
        Refresh();
        _services.Shell.Refresh();
        return errors;
    }

    /// <summary>Lo que impide exportar ahora: campos sin llenar o sin confirmar, cotas huérfanas, tolerancias que no valen, o que el plano aún no es el del montaje.</summary>
    public List<string> Blocked()
    {
        if (Sheet is not { } s || _materials is null) return ["Sin plano abierto."];
        var list = DrawingQuestions.Blockers(Model, s, _materials, _commercials!, Current ? Page : null);
        if (!Current) list.Add("El plano se está recomponiendo con el montaje de ahora.");
        return list;
    }

    /// <summary>Espera a que <see cref="Page"/> sea la del montaje de ahora (recompone si hace falta).</summary>
    public async Task EnsureCurrentAsync()
    {
        for (int i = 0; i < 4 && !Current; i++)
        {
            if (_composedFor != Stamp() || Page is null) Refresh();
            await Ready;
        }
    }

    /// <summary>
    /// Escribe el PDF en <paramref name="pdfPath"/> y el DXF a su lado, siempre con el plano del montaje de ahora (recompone antes si
    /// cambió); no escribe si algo bloquea. La primera vez fija la fecha de emisión en el cajetín (ISO 7200: no cambia en cada exportación).
    /// </summary>
    public async Task<List<string>> WriteAsync(string pdfPath, Unicomp.Core.Progress.IOperationReporter? progress = null)
    {
        progress ??= Unicomp.Core.Progress.SilentReporter.Instance;
        progress.Phase("plano.componer");
        await EnsureCurrentAsync();
        if (!Current || Blocked().Count > 0) throw new InvalidOperationException("El plano tiene algo que lo bloquea.");
        if (Sheet is { Fields.Date.Length: 0 })
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Edit("fecha de emisión del plano", s => s with { Fields = s.Fields with { Date = today } });
            await EnsureCurrentAsync();
            if (!Current) throw new InvalidOperationException("El plano no se pudo recomponer.");
        }
        var page = Page!;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(pdfPath))!);
        string dxf = Path.ChangeExtension(pdfPath, ".dxf");
        // En otro hilo: con el de la interfaz ocupado la barra no se repinta y parecería colgado.
        progress.Phase("plano.pdf");
        await Task.Run(() => File.WriteAllBytes(pdfPath, DrawingPdf.Write([page])));
        progress.Phase("plano.dxf");
        await Task.Run(() => File.WriteAllText(dxf, DrawingPdf.Dxf(page), System.Text.Encoding.ASCII));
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
