using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Views.Mechanics;

internal sealed partial class MechanicsView : UserControl, IEditorView
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;
    private EditorServices? _services;
    private MaterialLibrary? _materials;
    private CommercialLibrary? _commercials;
    private string? _libraryError;
    private MechanicsPanel? _panel;
    private int _version;
    private string _chainText = "";

    public MechanicsView() => InitializeComponent();

    /// <summary>La última vuelta de <see cref="Refresh"/> (el cálculo en otro hilo y el relleno del panel): las autopruebas la esperan.</summary>
    public Task Ready { get; private set; } = Task.CompletedTask;

    /// <summary>La escena cambió (pieza elegida, material, kerf…): el lienzo 3D la vuelve a pintar.</summary>
    public event Action<MechanicsPanel?, string?>? SceneChanged;

    /// <summary>Pide una ruta para guardar (la pone la ventana: diálogo de Windows); null si se canceló.</summary>
    public Func<string, Task<string?>>? PickSave { get; set; }

    /// <summary>Pide un STL o un 3MF para importar (la pone la ventana: diálogo de Windows); null si se canceló.</summary>
    public Func<Task<string?>>? PickImport { get; set; }

    /// <summary>Abre un montaje (la pone la ventana).</summary>
    public Action<string>? OpenAssembly { get; set; }

    public string? SelectedPart { get; private set; }

    public MechanicsPanel? Panel => _panel;

    // El boceto es un contexto dentro de Mecánica (diseno-cad.md §8.1): la ventana lo abre por la acción, como la tecla y el menú.
    private void OnOpenSketch(object sender, RoutedEventArgs e) => _services?.Shell.Invoke("view.sketch");

    // Nueva pieza y Editar pieza (C2.9): el contexto Pieza también es una acción del router.
    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id }) _services?.Shell.Invoke(id);
    }

    public void Attach(EditorServices services)
    {
        _services = services;
        (_materials, _commercials, _libraryError) = MechanicsPanel.Load(EditorServices.LibraryDirectory);
        foreach (var (_, _, text) in MechanicsPanel.SheetChoices) ToStock.Items.Add(text);
        ToStock.SelectedIndex = 0;
        if (_materials is { } lib)
            foreach (var m in lib.Materials.Where(m => m.Kind == MaterialKind.Printed)) ToPrinted.Items.Add(m.Name);
        if (ToPrinted.Items.Count > 0) ToPrinted.SelectedIndex = 0;
        AttachAssembly();
        AttachFem();
    }

    /// <summary>
    /// Rehace el panel con el montaje actual (tras abrir, deshacer o cambiar algo). Las comprobaciones, la lista, las tandas, la escena y las
    /// alternativas se calculan en otro hilo sobre una copia del modelo; si llega otro Refresh antes, este se descarta (como el análisis
    /// de <c>EditorSession</c>). Mientras tanto se ve lo de antes.
    /// </summary>
    public void Refresh()
    {
        Ready = RefreshAsync();
        UiTask.Run(Ready);
    }

    private async Task RefreshAsync()
    {
        if (_services is null) return;
        int version = ++_version;
        var model = _services.Session.Views.Assembly.Mechanics;
        if (SelectedPart is { } sel && model.Parts.All(p => p.Id != sel)) SelectedPart = null;
        string? selected = SelectedPart;
        MechanicsPanel? panel = null;
        if (_materials is { } m && _commercials is { } c)
        {
            RefreshMateRefs(model);
            // El estado de las piezas modeladas se lee aquí, en la interfaz: PartSession mira el montaje vivo, no la copia.
            var part = _services.Session.Part;
            // Su teselación al día (o la de la caché del archivo) entra en la lista, la masa, las tandas y la impresión (C7).
            model.ModeledMeshes.Clear();
            foreach (var def in model.PartDefinitions)
                foreach (var inst in part.Instances(def, model))
                    if (part.Shown(def, inst).Mesh is { } shown) model.ModeledMeshes[inst.Id] = PartMesh.FromSolidMesh(shown);
            var snapshot = MechanicsPanel.Snapshot(model);
            var modeled = model.Parts.Where(p => p.Kind == PartKind.Modeled).ToDictionary(p => p.Id, part.ResultOf, StringComparer.Ordinal);
            if (_panel is null) Summary.Text = "Calculando…";
            var interference = InterferenceReport;
            panel = await Task.Run(() => new MechanicsPanel(snapshot, m, c) { Origin = model, Modeled = p => modeled.GetValueOrDefault(p.Id), Interference = interference }.Prepare(selected));
            if (version != _version) return;
        }

        _panel = panel;
        Fill(model);
    }

    private void Fill(MechanicsModel model)
    {
        Tree.Children.Clear();
        Checks.Children.Clear();
        Bom.Children.Clear();
        Inspector.Children.Clear();
        Blockers.Children.Clear();
        Alternatives.Children.Clear();
        ChainResult.Text = _chainText;
        Examples.Visibility = model.Parts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_panel is null)
        {
            Summary.Text = _libraryError ?? "";
            SceneChanged?.Invoke(null, null);
            return;
        }

        var bom = _panel.Bom();
        int blocking = _panel.Checks.Count(x => x.Blocks);
        string printed = _panel.PrintTotals() is { } t ? string.Create(Es, $" Impresión: {t.Grams / 1000:0.##} kg en {t.Hours:0} h ({t.Spools} bobina{(t.Spools == 1 ? "" : "s")} de 1 kg).") : "";
        Summary.Text = model.Parts.Count == 0 ? "" : string.Create(Es,
            $"{model.Parts.Sum(p => p.Quantity)} piezas en {model.Parts.Count} referencias; masa {MechanicsBom.TotalMass(bom) ?? 0:0} g sin los objetos de uso.{printed} {(blocking == 0 ? "Todas las comprobaciones pasan." : $"{blocking} comprobaciones en rojo: no se exporta.")}");
        Kerf.Text = model.Kerf.ToString("0.###", Es);
        FillTree();
        FillInspector();
        FillPrinting(model);
        FillChecks();
        FillAssembly(model);
        FillBom(bom);
        FillBlockers();
        FillStocks();
        FillAlternatives();
        FillFem(model);
        SceneChanged?.Invoke(_panel, SelectedPart);
        RegenerateModeled();
    }

    /// <summary>La regeneración de las piezas modeladas en curso (la autoprueba la espera).</summary>
    internal Task<int>? RegeneratingModeled { get; private set; }

    /// <summary>
    /// Las piezas modeladas que no están al día (cambió T, el kerf, una variable del montaje o se abrió un archivo sin su caché)
    /// se regeneran en segundo plano, abiertas o no; mientras tanto se ven en gris con su última forma buena (C2.7).
    /// </summary>
    private async void RegenerateModeled()
    {
        if (_services is null || _services.Session.Part.Stale().Count == 0) return;
        try
        {
            RegeneratingModeled = _services.Session.Part.RegenerateStaleAsync();
            if (await RegeneratingModeled > 0) Refresh();
        }
#pragma warning disable CA1031 // async void: una excepción aquí cerraría la app; se dice y la pieza sigue en gris.
        catch (Exception e)
#pragma warning restore CA1031
        {
            _services?.Shell.Hint("No se pudieron regenerar las piezas modeladas: " + e.Message);
        }
    }

    private void FillTree()
    {
        foreach (var row in _panel!.Tree())
        {
            if (row.PartId is null)
            {
                Tree.Children.Add(new TextBlock { Text = row.Text, Style = ThemeResources.Style("BodyTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) });
                continue;
            }

            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            header.Children.Add(StatusIcon(row.Status));
            header.Children.Add(new TextBlock { Text = row.Text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            var button = new Button { Content = header, Style = ThemeResources.Style("CatalogItemStyle"), Margin = new Thickness(8, 0, 0, 0) };
            if (row.PartId == SelectedPart) button.Background = ThemeResources.Brush("AccentSubtleBrush");
            AutomationProperties.SetName(button, row.Text);
            string id = row.PartId;
            button.Click += (_, _) => Select(id);
            Tree.Children.Add(button);
        }
    }

    /// <summary>Elige una pieza: la resalta en el 3D y la enseña en el inspector.</summary>
    public void Select(string? partId)
    {
        SelectedPart = partId;
        SelectedParts.Clear();
        _chainText = "";
        Refresh();
    }

    /// <summary>Ctrl+clic o caja: suma (o, con Ctrl sobre una ya elegida, quita) piezas a la selección; la primera va al inspector.</summary>
    public void SelectMany(IEnumerable<string> partIds, bool add)
    {
        ArgumentNullException.ThrowIfNull(partIds);
        if (!add)
        {
            SelectedParts.Clear();
            SelectedPart = null;
        }
        foreach (string id in partIds)
        {
            if (add && (SelectedParts.Contains(id) || SelectedPart == id))
            {
                SelectedParts.Remove(id);
                if (SelectedPart == id) SelectedPart = SelectedParts.FirstOrDefault();
                continue;
            }
            if (SelectedPart is null) SelectedPart = id;
            else if (id != SelectedPart) SelectedParts.Add(id);
        }
        _chainText = "";
        Refresh();
    }

    private void FillInspector()
    {
        if (SelectedPart is not { } id)
        {
            Inspector.Children.Add(new TextBlock { Text = "Elija una pieza en la lista.", Style = ThemeResources.Style("PlaceholderTextStyle") });
            return;
        }

        foreach (var (label, value) in _panel!.Inspector(id))
        {
            var block = new TextBlock { Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap };
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = label + ": ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = value });
            Inspector.Children.Add(block);
        }
    }

    private void FillChecks()
    {
        foreach (var check in _panel!.OrderedChecks())
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            header.Children.Add(StatusIcon(check.Status));
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = check.Summary, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            if (check.Status == CheckStatus.Fail) text.Children.Add(new TextBlock { Text = "Qué cambiar: " + check.Fix, Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            header.Children.Add(text);
            var button = new Button { Content = header, Style = ThemeResources.Style("CatalogItemStyle") };
            AutomationProperties.SetName(button, check.Summary);
            ToolTipService.SetToolTip(button, $"{check.Why}\nDe dónde sale: {check.Source}");
            string? part = check.PartId;
            button.Click += (_, _) => Select(part);
            Checks.Children.Add(button);
        }
    }

    private void FillBom(List<MechBomLine> bom)
    {
        foreach (var line in bom)
        {
            string mass = line.MassGrams is { } g ? string.Create(Es, $"; {g:0.#} g") : "";
            Bom.Children.Add(new TextBlock
            {
                Text = $"{line.Group}: {line.Name} ×{line.Quantity.ToString(Es)} — {line.Detail}{mass}",
                Style = ThemeResources.Style("BodyTextStyle"),
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    private void FillBlockers()
    {
        var reasons = _panel!.Blockers();
        Fabricate.IsEnabled = reasons.Count == 0 && _panel.Model.Parts.Count > 0;
        foreach (string r in reasons)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(StatusIcon(CheckStatus.Fail));
            row.Children.Add(new TextBlock { Text = r, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            Blockers.Children.Add(row);
        }
    }

    private void FillStocks()
    {
        FromStock.Items.Clear();
        foreach (var (mat, t) in _panel!.SheetStocks())
            FromStock.Items.Add(string.Create(Es, $"{_panel.Materials.Find(mat)?.Name ?? mat} de {t:0.##} mm"));
        if (FromStock.Items.Count > 0) FromStock.SelectedIndex = 0;
        Chain.IsEnabled = FromStock.Items.Count > 0;
        FromPrinted.Items.Clear();
        foreach (string mat in _panel.PrintedMaterials()) FromPrinted.Items.Add(_panel.Materials.Find(mat)?.Name ?? mat);
        if (FromPrinted.Items.Count > 0) FromPrinted.SelectedIndex = 0;
        ChainPrinted.IsEnabled = FromPrinted.Items.Count > 0;
    }

    /// <summary>Lleva a la vista el inspector con las alternativas de la pieza elegida.</summary>
    public void ShowAlternatives() => Inspector.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });

    private void FillAlternatives()
    {
        if (SelectedPart is not { } id) return;
        var part = _panel!.Model.Parts.First(p => p.Id == id);
        foreach (var a in _panel.Alternatives(id).OrderByDescending(a => a.Ok).Take(12))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(StatusIcon(a.Ok ? CheckStatus.Pass : CheckStatus.Fail));
            var text = new TextBlock { Text = MechanicsPanel.AlternativeText(a), Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 };
            if (!a.Ok) text.TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough;
            row.Children.Add(text);
            var button = new Button { Content = row, Style = ThemeResources.Style("CatalogItemStyle") };
            var scope = part.DefinitionId is not null ? ChangeScope.SameReference : ChangeScope.Part;
            AutomationProperties.SetName(button, "Cambiar por " + a.Text);
            ToolTipService.SetToolTip(button, scope == ChangeScope.SameReference ? "Cambia todas las piezas de esta referencia (Ctrl+Z lo deshace)" : "Cambia esta pieza (Ctrl+Z lo deshace)");
            button.Click += (_, _) => ApplyChange(a.Change, scope, a.Text);
            Alternatives.Children.Add(button);
        }
    }

    /// <summary>Aplica un cambio en cadena (un paso de deshacer) y dice lo que recalculó.</summary>
    public ChainReport? ApplyChange(PartChange change, ChangeScope scope, string label)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_materials is not { } m || _commercials is not { } c) return null;
        ChainReport? report = null;
        _services!.Session.Views.EditMechanics($"cambiar a {label}", model => report = MechanicsAlternatives.Chain(model, change, scope, m, c));
        _chainText = report?.Text ?? "";
        Refresh();
        _services.Shell.Refresh(report?.Text);
        return report;
    }

    private void OnChainPrinted(object sender, RoutedEventArgs e)
    {
        if (_panel is null || FromPrinted.SelectedIndex < 0 || ToPrinted.SelectedIndex < 0) return;
        string from = _panel.PrintedMaterials()[FromPrinted.SelectedIndex];
        var to = _panel.PrintedChoices()[ToPrinted.SelectedIndex];
        var first = _panel.Model.Parts.First(p => p.Process == Process.Fdm && p.MaterialId == from);
        ApplyChange(new PartChange(first.Id, to.Id), ChangeScope.SameMaterial, to.Name);
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (_services is null || PickImport is null || await PickImport() is not { } path) return;
        try
        {
            // Leer y reparar con Manifold puede tardar segundos: fuera del hilo de la interfaz; el modelo se toca después, en un paso de deshacer.
            var objects = await Task.Run(() => MechanicsImport.Read(path));
            _chainText = "";
            string group = Path.GetFileNameWithoutExtension(path);
            _services.Session.Views.EditMechanics($"importar {Path.GetFileName(path)}", m =>
            {
                foreach (var o in objects) MechanicsImport.Add(m, o, group);
            });
            Refresh();
            int open = objects.Count(o => !o.Mesh.IsClosed), repaired = objects.Count(o => o.Repaired);
            _services.Shell.Refresh($"{objects.Count} pieza{(objects.Count == 1 ? "" : "s")} importada{(objects.Count == 1 ? "" : "s")} de {Path.GetFileName(path)} en PLA"
                + (repaired > 0 ? $"; {repaired} reparada{(repaired == 1 ? "" : "s")} con Manifold" : "") + (open > 0 ? $"; {open} sin cerrar (no se exportan)" : "") + ".");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Xml.XmlException or ArgumentException or UnauthorizedAccessException)
        {
            _services.Shell.Refresh($"No se pudo importar {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    private static FontIcon StatusIcon(CheckStatus status)
    {
        string key = status switch { CheckStatus.Fail => "WarningError", CheckStatus.Warning => "Warning", _ => "GuideDone" };
        string brush = status switch { CheckStatus.Fail => "WarningErrorBrush", CheckStatus.Warning => "WarningBrush", _ => "AccentBrush" };
        return new FontIcon { Glyph = ThemeResources.Icon(key + "Glyph"), Foreground = ThemeResources.Brush(brush), FontSize = ThemeResources.Size("IconFontSize"), VerticalAlignment = VerticalAlignment.Top };
    }

    /// <summary>Cambia en cadena el material de todas las láminas elegidas (un solo paso de deshacer).</summary>
    public int ChangeInChain(string fromMaterial, double fromThickness, string toMaterial, double toThickness)
    {
        int n = 0;
        _services!.Session.Views.EditMechanics($"cambiar {fromMaterial} por {toMaterial}", m => n = MechanicsEdits.ReplaceSheetMaterial(m, fromMaterial, fromThickness, toMaterial, toThickness));
        _chainText = "";
        Refresh();
        return n;
    }

    private void OnChain(object sender, RoutedEventArgs e)
    {
        if (_panel is null || FromStock.SelectedIndex < 0 || ToStock.SelectedIndex < 0) return;
        var (fromMat, fromT) = _panel.SheetStocks()[FromStock.SelectedIndex];
        var (toMat, toT, text) = MechanicsPanel.SheetChoices[ToStock.SelectedIndex];
        int n = ChangeInChain(fromMat, fromT, toMat, toT);
        _services!.Shell.Refresh($"{n} láminas pasaron a {text}: ranuras, encajes, esfuerzos, masas y lista recalculados (Ctrl+Z lo deshace).");
    }

    private void OnKerfChanged(object sender, RoutedEventArgs e)
    {
        if (_services is null || !double.TryParse(Kerf.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double k) || k < 0 || k > 1) return;
        if (Math.Abs(k - _services.Session.Views.Assembly.Mechanics.Kerf) < 1e-9) return;
        _services.Session.Views.EditMechanics("kerf del láser", m => m.Kerf = k);
        _chainText = "";
        Refresh();
    }

    /// <summary>
    /// Exporta a <paramref name="folder"/>: los archivos escritos, o nada y las razones si algo bloquea. Si no hay una comprobación de
    /// interferencias de este montaje (no se pulsó I, o se abrió el archivo), la hace antes: un choque bloquea (D-015).
    /// </summary>
    public async Task<(List<ExportedFile> Files, IReadOnlyList<string> Blocked)> ExportToAsync(string folder)
    {
        // Si ya hay algo en rojo no se exporta igual: las interferencias (lo que más tarda) se dejan para cuando se arregle.
        if (_panel is { } before && before.Blockers() is { Count: > 0 } already) return ([], already);
        if (_services is not null && InterferenceReport is null && _services.Session.Views.Assembly.Mechanics.Parts.Count > 1)
        {
            Exported.Text = "Comprobando interferencias antes de exportar…";
            await CheckInterferenceAsync();
            await Ready;
        }
        if (_panel is not { } panel) return ([], ["La pestaña aún no cargó la biblioteca mecánica."]);
        var blocked = panel.Blockers();
        if (blocked.Count > 0) return ([], blocked);
        string title = Title;
        // El panel calcula sobre una copia del modelo: se escribe en otro hilo aunque la persona siga editando.
        var session = _services?.Session.Part;
        return await Task.Run(() =>
        {
            // Las modeladas impresas salen con la teselación fina (0,01 mm y 11°), no la del visor (0,05 mm y 20°): una holgura de 0,1 no se pierde en las facetas.
            if (session is not null)
            {
                // Un diccionario nuevo que se cambia de una vez: la interfaz puede estar leyendo el de ahora.
                var fine = new Dictionary<string, PartMesh>(panel.Model.ModeledMeshes, StringComparer.Ordinal);
                foreach (var p in panel.Model.Parts.Where(p => p.Kind == PartKind.Modeled && p.Process == Process.Fdm && p.DefinitionId is not null))
                    if (panel.Modeled?.Invoke(p) is { Body: { } body })
                        fine[p.Id] = PartMesh.FromSolidMesh(session.Service.Mesh(p.DefinitionId!, body, fine: true));
                panel.Model.ModeledMeshes = fine;
            }
            return Export(panel, title, folder);
        });
    }

    private string Title => _services?.Session.Views.Assembly.Circuit.Name is { Length: > 0 } n ? n : "Mecánica";

    private static (List<ExportedFile> Files, IReadOnlyList<string> Blocked) Export(MechanicsPanel panel, string title, string folder)
    {
        try
        {
            return (panel.Export(title).Write(folder), []);
        }
        catch (FabricationBlockedException ex)
        {
            return ([], ex.Reasons);
        }
    }

    private async void OnFabricate(object sender, RoutedEventArgs e)
    {
        if (_panel is null || PickSave is null || await PickSave("plantillas.pdf") is not { } path) return;
        string folder = Path.GetDirectoryName(path)!;
        // shortcut: el asistente por proceso de §9 (preguntas antes de exportar) llega con M3.7; aquí se exporta todo a la carpeta.
        Fabricate.IsEnabled = false;
        Exported.Text = "Exportando…";
        var (files, blocked) = await ExportToAsync(folder);
        if (_panel is { } now) Fabricate.IsEnabled = now.Blockers().Count == 0 && now.Model.Parts.Count > 0;
        Exported.Text = blocked.Count > 0
            ? "No se exportó: " + string.Join("; ", blocked)
            : $"Listo: {string.Join(", ", files.Select(f => Path.GetFileName(f.Path)))} en {folder}.";
    }

    private void OnOpenExample(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string file) OpenAssembly?.Invoke(Path.Combine(EditorServices.GuidesDirectory, file));
    }
}
