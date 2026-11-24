using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Documents;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Views.Team;

/// <summary>
/// Panel Equipo (rondas E1–E4): los hilos de comentarios del proyecto, filtrados por la vista o todos, con responder, resolver
/// e «Ir»; y el historial: guardar versión, comparar una con lo de ahora (lista y colores en el lienzo con el deslizador) y
/// restaurarla entera, una pieza o una operación del CAD; unión, Git, miembros y tareas. Lo pesado está en <c>Unicomp.Core.Collab</c>.
/// </summary>
internal sealed partial class TeamView : UserControl, IEditorView
{
    private const int MaxCodeLines = 2000;
    private EditorServices? _services;
    private object? _shown;
    private string? _folder;
    private int? _compared;
    private (string Folder, int Number, ProjectSnapshot Snapshot)? _old;
    private (object Key, List<ProjectChange> Changes)? _diff;
    private DiffOverlay? _published;
    private string? _focusThread;
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);

    public TeamView() => InitializeComponent();

    /// <summary>La carpeta del proyecto abierto, o null si no es un proyecto en carpeta.</summary>
    public Func<string?>? ProjectFolder { get; set; }

    /// <summary>La vista del lienzo («montaje», «esquema», «mecanica», «codigo») para el filtro «en esta vista».</summary>
    public Func<string>? CurrentView { get; set; }

    /// <summary>Quién tiene abierto el proyecto si esta ventana lo abrió en solo lectura, o null: entonces no se escriben versiones ni se restaura.</summary>
    public Func<string?>? ReadOnlyHolder { get; set; }

    /// <summary>La pieza elegida en Mecánica, o null.</summary>
    public Func<string?>? SelectedMechPart { get; set; }

    /// <summary>«Ir»: elige y centra lo anclado en su vista.</summary>
    public Action<CommentAnchor>? GoTo { get; set; }

    /// <summary>«Ir» de un hilo: su pestaña y su cámara si las guardó, y luego lo anclado.</summary>
    public Action<CommentThread>? GoToThread { get; set; }

    /// <summary>La cámara del 3D si se está mirando el 3D (se guarda con el comentario), o null.</summary>
    public Func<CommentCamera?>? CurrentCamera { get; set; }

    /// <summary>Pasa al montaje lo escrito en la pestaña Código (antes de guardar una versión).</summary>
    public Func<Task>? FlushCodeAsync { get; set; }
    public Func<int, Func<bool>, Action, Action, Task<bool>>? MergeWriteAsync { get; set; }
    public Func<int, Func<bool>, Action, Action, Task<bool>>? MergePrepareAsync { get; set; }
    public Func<bool>? DocumentHasChanges { get; set; }
    public Func<bool>? DocumentDiskStale { get; set; }
    public Func<string, Task<bool>>? ReloadDocumentAsync { get; set; }
    public Func<Action?, Func<int>?, Task<bool>>? RestoreBeforeMergeAsync { get; set; }
    public Action? MarkDiskStale { get; set; }

    /// <summary>La generación del documento (sube con Nuevo, Abrir, Cerrar y «Guardar como»): lo pedido con otra no se escribe.</summary>
    public Func<int>? DocumentGeneration { get; set; }

    // El documento ya no es el de la petición: ni su versión ni su restauración van a la carpeta pedida.
    private bool SameDocument(int generation, string what)
    {
        if (DocumentGeneration?.Invoke() is not { } now || now == generation) return true;
        if (!_closed) _services?.Shell.Notify(NotificationSeverity.Warning, what, "Mientras esperaba su turno se abrió o se creó otro documento (o se guardó con otro nombre); no se hizo nada.");
        return false;
    }

    /// <summary>El código del montaje se cambió al restaurar: la pestaña Código lo vuelve a sacar.</summary>
    public Action? CodeReplaced { get; set; }

    /// <summary>Otras anclas que ofrece «Comentar en» además de lo elegido: la línea del código, el paso de la guía, el punto que mira la vista, la animación.</summary>
    public Func<IReadOnlyList<(CommentAnchor Anchor, string Label)>>? MoreAnchors { get; set; }

    private List<(CommentAnchor Anchor, string Label)> _anchors = [];

    /// <summary>La comparación que el 3D y el esquema tienen que pintar (null: ninguna).</summary>
    public event Action<DiffOverlay?>? DiffShown;

    /// <summary>Los cambios de la última comparación pintada (la autoprueba los mira).</summary>
    public IReadOnlyList<ProjectChange> LastChanges { get; private set; } = [];

    public void Attach(EditorServices services) => _services = services;

    private string? Folder => ProjectFolder?.Invoke();

    private TeamIdentity? Me => _services?.Settings.Current.Team;

    /// <summary>Abre Comentarios con todos los hilos abiertos y ese hilo arriba (clic en una chincheta del lienzo).</summary>
    public void FocusThread(string threadId)
    {
        _focusing = true;
        _focusThread = threadId;
        try
        {
            CommentsTab.IsChecked = true;
            Filter.SelectedIndex = 1;
        }
        finally
        {
            _focusing = false;
        }
        Refresh(force: true);
    }

    private bool _focusing;

    /// <summary>Repinta si está a la vista y cambió algo de lo que enseña (montaje, elección, vista, archivos del equipo).</summary>
    public void Refresh(bool force = false)
    {
        if (_services is not { } services) return;
        if (Visibility != Visibility.Visible)
        {
            // Otra pestaña del panel derecho: la chincheta que se pulsó ya no manda al volver.
            _focusThread = null;
            Publish(null);
            return;
        }
        var session = services.Session;
        string? folder = Folder;
        if (folder != _folder)
        {
            // Otro proyecto: lo comparado, los borradores y la caché eran del anterior.
            _folder = folder;
            (_compared, _old, _diff, _focusThread) = (null, null, null, null);
            _drafts.Clear();
        }
        DateTime Stamp(string? path) => path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        var key = (folder, session.Views, session.Views.ElectricalVersion, session.Views.VisualVersion, session.Code.Version, session.Selected, session.SelectedWire,
            session.SelectedConnection, SelectedMechPart?.Invoke(), session.Part.Selected, CurrentView?.Invoke(), Filter.SelectedIndex, HistoryTab.IsChecked,
            (Stamp(folder is null ? null : Path.Combine(folder, "equipo", "comentarios.json")), Stamp(folder is null ? null : Path.Combine(folder, ProjectHistory.Folder, "versiones.json")), _compared, DiffMix.Value, DiffOnCanvas.IsOn));
        if (!force && Equals(key, _shown)) return;
        _shown = key;

        var me = Me;
        NoFolder.Visibility = folder is null ? Visibility.Visible : Visibility.Collapsed;
        CommentsPane.Visibility = folder is not null && CommentsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HistoryPane.Visibility = folder is not null && HistoryTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TasksPane.Visibility = folder is not null && TasksTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (folder is null)
        {
            Who.Text = me is null ? "Sin alias: ponlo en Preferencias › Equipo." : $"Eres {me.Alias}.";
            Publish(null);
            return;
        }
        try
        {
            if (CommentsTab.IsChecked == true) ShowComments(folder, me);
            else if (TasksTab.IsChecked == true) ShowTasks(folder);
            else ShowHistory(folder);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException or System.Text.Json.JsonException
            or ArgumentException or InvalidOperationException or InvalidCastException or FormatException or NullReferenceException)
        {
            // Una versión ilegible no se vuelve a comparar en cada edición.
            (_compared, _old, _diff) = (null, null, null);
            Publish(null);
            services.Shell.Notify(NotificationSeverity.Error, "No se pudo leer el equipo del proyecto", Services.Notifications.ErrorText.Of(e));
        }
    }

    // ---- Comentarios ----

    private (CommentAnchor Anchor, string Label) Anchor()
    {
        var session = _services!.Session;
        var assembly = session.Views.Assembly;
        bool mechanics = CurrentView?.Invoke() == "mecanica";
        (string, string?)? feature = mechanics && session.Part.ActiveId is { } part ? (part, session.Part.Selected) : null;
        return CommentAnchors.ForSelection(assembly, session.Selected, session.SelectedConnection?.Pin, session.SelectedWire, mechanics ? SelectedMechPart?.Invoke() : null, feature);
    }

    private void ShowComments(string folder, TeamIdentity? me)
    {
        Publish(_compared is null ? null : _published);
        var session = _services!.Session;
        // Solo lectura: lo último que se supo de cada ancla se guarda al comentar y al guardar el proyecto (SyncLabels), nunca al repintar.
        var file = ProjectComments.Load(folder);
        var lost = CommentAnchors.Refresh(file, session.Views.Assembly, session.Code.Entries, out _, session.Views.Catalog).ToHashSet();
        int mentions = me is null ? 0 : file.Mentioning(me.Alias).Count;
        Who.Text = me is null ? "Sin alias: el primer comentario te lo pedirá (Preferencias › Equipo)."
            : $"Eres {me.Alias}" + (mentions > 0 ? $" · {mentions} {(mentions == 1 ? "mención abierta" : "menciones abiertas")}" : "") + $" · {file.Threads.Count(t => !t.Resolved)} hilos abiertos";
        // «Comentar en»: lo elegido primero y, detrás, lo demás que tiene sentido ahora; se conserva la opción si sigue ahí.
        string? kept = AnchorChoice.SelectedIndex > 0 && AnchorChoice.SelectedIndex < _anchors.Count ? _anchors[AnchorChoice.SelectedIndex].Label : null;
        _anchors = [Anchor(), .. MoreAnchors?.Invoke() ?? []];
        AnchorChoice.Items.Clear();
        foreach (var (_, label) in _anchors) AnchorChoice.Items.Add(label);
        AnchorChoice.SelectedIndex = Math.Max(0, _anchors.FindIndex(a => a.Label == kept));

        string view = CurrentView?.Invoke() ?? "montaje";
        var shown = file.Threads.Where(t => Filter.SelectedIndex switch
        {
            0 => !t.Resolved && (t.Anchor.ShownIn(view) || lost.Contains(t)),
            1 => !t.Resolved,
            _ => t.Resolved,
        }).OrderByDescending(t => t.Id == _focusThread).ThenByDescending(t => t.Messages[^1].Time).ToList();
        Threads.Children.Clear();
        if (shown.Count == 0) Threads.Children.Add(new TextBlock { Text = "No hay comentarios aquí.", Style = ThemeResources.Style("PlaceholderTextStyle") });
        foreach (var thread in shown) Threads.Children.Add(ThreadCard(folder, thread, lost.Contains(thread)));
    }

    private Border ThreadCard(string folder, CommentThread thread, bool lost)
    {
        var body = new StackPanel { Spacing = 4 };
        body.Children.Add(new TextBlock
        {
            Text = lost ? $"Sin ancla: era {thread.Label}" : thread.Label, TextWrapping = TextWrapping.Wrap, Style = ThemeResources.Style("LabelTextStyle"),
            Foreground = ThemeResources.Brush(lost ? "WarningBrush" : "TextMutedBrush"),
        });
        foreach (var m in thread.Messages)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = ThemeResources.Style("BodyTextStyle") };
            line.Inlines.Add(new Run { Text = m.Author, Foreground = Brush(m.Color), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            line.Inlines.Add(new Run { Text = $"  {m.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}\n", Foreground = ThemeResources.Brush("TextMutedBrush") });
            line.Inlines.Add(new Run { Text = m.Text });
            body.Children.Add(line);
        }
        if (thread.Resolved) body.Children.Add(new TextBlock { Text = $"Resuelto por {thread.ResolvedBy}", Style = ThemeResources.Style("CaptionTextStyle") });

        // El borrador sobrevive a los repintados (cada cambio de elección o del montaje rehace las tarjetas).
        var reply = new TextBox { PlaceholderText = "Responder", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Text = _drafts.GetValueOrDefault(thread.Id, "") };
        reply.TextChanged += (_, _) => _drafts[thread.Id] = reply.Text;
        AutomationProperties.SetName(reply, "Respuesta a " + thread.Label);
        if (!thread.Resolved) body.Children.Add(reply);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        if (!thread.Resolved) buttons.Children.Add(Button("Responder", () =>
        {
            string text = reply.Text;
            _drafts.Remove(thread.Id);
            UiTask.Run(ReplyAsync());
            async Task ReplyAsync()
            {
                // Si falla, vuelve el borrador, salvo que entre tanto se haya escrito otro (ese manda).
                if (!await ActAsync(folder, (f, me) => f.Reply(thread.Id, text, me, DateTimeOffset.Now), $"responder|{thread.Id}|{text}")) _drafts.TryAdd(thread.Id, text);
            }
        }));
        if (!lost && (thread.Anchor.Kind != AnchorKind.Project || thread.Camera is not null)) buttons.Children.Add(Button("Ir", () => GoToThread?.Invoke(thread)));
        buttons.Children.Add(Button(thread.Resolved ? "Reabrir" : "Resolver", () => UiTask.Run(ActAsync(folder, (f, me) => f.SetResolved(thread.Id, !thread.Resolved, me, DateTimeOffset.Now), $"resolver|{thread.Id}|{!thread.Resolved}"))));
        body.Children.Add(buttons);
        return new Border
        {
            Child = body, Padding = new Thickness(8), BorderThickness = new Thickness(3, 1, 1, 1), CornerRadius = new CornerRadius(4),
            BorderBrush = Brush(thread.Messages[0].Color), Background = ThemeResources.Brush(thread.Id == _focusThread ? "AccentSubtleBrush" : "ControlBrush"),
        };
    }

    private void OnComment(object sender, RoutedEventArgs e)
    {
        if (Folder is not { } folder) return;
        var (anchor, label) = AnchorChoice.SelectedIndex > 0 && AnchorChoice.SelectedIndex < _anchors.Count ? _anchors[AnchorChoice.SelectedIndex] : Anchor();
        string view = CurrentView?.Invoke() ?? "montaje";
        var camera = CurrentCamera?.Invoke();
        string text = NewComment.Text;
        UiTask.Run(CommentAsync());
        async Task CommentAsync()
        {
            if (await ActAsync(folder, (f, me) => f.Add(anchor, label, text, me, DateTimeOffset.Now, view, camera), $"comentar|{anchor}|{text}") && NewComment.Text == text) NewComment.Text = "";
        }
    }

    /// <summary>
    /// La única cola de escritura del equipo: comentar, responder, resolver, guardar versión y las etiquetas tras guardar van por ella
    /// en orden (ninguna se descarta) y una igual que aún no ha terminado no se repite (el doble clic). Cerrar la ventana espera a que
    /// se vacíe.
    /// </summary>
    private readonly SerialWork _queue = new();
    private bool _closed;

    /// <summary>Hay algo del equipo escribiéndose o en la cola.</summary>
    public bool Busy => _queue.Busy;

    /// <summary>Espera a que se escriba lo del equipo (al cerrar); false si pasa <paramref name="max"/>.</summary>
    public Task<bool> DrainAsync(TimeSpan max) => _queue.DrainAsync(max);

    /// <summary>La ventana se cerró: lo que quede en la cola ya no repinta nada.</summary>
    public void Closed() => _closed = true;

    /// <summary>
    /// Lee, cambia y escribe comentarios.json, poniendo al día de paso lo último que se sabe de cada ancla; sin alias, lo pide
    /// (§8.1: la primera vez que se comenta, nunca antes). <paramref name="key"/> identifica la acción para no repetirla.
    /// </summary>
    private Task<bool> ActAsync(string folder, Action<CommentFile, TeamIdentity> change, string key)
    {
        if (Me is not { } me)
        {
            HasIdentity();
            return Task.FromResult(false);
        }
        _focusThread = null;
        return _queue.Enqueue(async () =>
        {
            var session = _services!.Session;
            // En su turno: la instantánea en texto del montaje (la que ya guarda el historial de deshacer); leerla y escribir, en otro hilo.
            string json = session.Views.Snapshot;
            var code = new Dictionary<string, byte[]>(session.Code.Entries, StringComparer.Ordinal);
            var catalog = session.Views.Catalog;
            try
            {
                await Task.Run(() => ProjectComments.Change(folder, f =>
                {
                    change(f, me);
                    return CommentAnchors.Refresh(f, AssemblyJson.Read(json), code, out _, catalog);
                }));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException
                or System.Text.Json.JsonException or FormatException or InvalidOperationException)
            {
                if (!_closed) _services.Shell.Notify(NotificationSeverity.Warning, "No se guardó el comentario", Services.Notifications.ErrorText.Of(ex));
                return false;
            }
            if (_closed) return true;
            _services.Shell.Refresh();
            Refresh(force: true);
            return true;
        }, key);
    }

    /// <summary>
    /// Tras guardar el proyecto: guarda lo último que se sabe de cada ancla viva (lo que dirá el hilo si su objeto se borra). Solo
    /// escribe si algo cambió y releyendo, para no pisar lo que otro escribió. Por la cola: dos guardados seguidos no se pisan, y el
    /// montaje se toma en su turno (el más nuevo).
    /// </summary>
    public Task SyncLabelsAsync()
    {
        if (_services is not { } services || Folder is not { } folder) return Task.CompletedTask;
        return _queue.Enqueue(async () =>
        {
            var session = services.Session;
            string json = session.Views.Snapshot;
            var code = new Dictionary<string, byte[]>(session.Code.Entries, StringComparer.Ordinal);
            var catalog = session.Views.Catalog;
            try
            {
                await Task.Run(() =>
                {
                    var assembly = AssemblyJson.Read(json);
                    CommentAnchors.Refresh(ProjectComments.Load(folder), assembly, code, out bool changed, catalog);
                    if (changed) ProjectComments.Change(folder, f => CommentAnchors.Refresh(f, assembly, code, out _, catalog));
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                App.WriteError(ex.ToString());
            }
        }, key: "etiquetas");
    }

    private bool HasIdentity()
    {
        if (Me is not null) return true;
        _services!.Shell.Notify(NotificationSeverity.Informational, "¿Quién eres?", "Pon un alias en Preferencias › Equipo: es lo único que ven los demás (sin correo ni cuenta).",
            new NotificationAction("Preferencias", () => _services.Shell.Invoke("file.preferences")));
        return false;
    }

    // ---- Historial ----

    private void ShowHistory(string folder)
    {
        var versions = ProjectHistory.List(folder);
        Who.Text = Me is { } me ? $"Eres {me.Alias} · {versions.Count} versiones" : "Sin alias: guardar una versión te lo pedirá.";
        Versions.Children.Clear();
        if (versions.Count == 0) Versions.Children.Add(new TextBlock { Text = "Aún no hay versiones.", Style = ThemeResources.Style("PlaceholderTextStyle") });
        foreach (var v in versions.Reverse())
        {
            var card = new StackPanel { Spacing = 2 };
            var title = new TextBlock { TextWrapping = TextWrapping.Wrap, Style = ThemeResources.Style("BodyTextStyle") };
            title.Inlines.Add(new Run { Text = $"v{v.Number} · {v.Name}  ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            title.Inlines.Add(new Run { Text = v.Author, Foreground = Brush(v.Color) });
            title.Inlines.Add(new Run { Text = $" · {v.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}" + (v.Kind == ProjectHistory.Manual ? "" : $" · {v.Kind}"), Foreground = ThemeResources.Brush("TextMutedBrush") });
            card.Children.Add(title);
            if (v.Note.Length > 0) card.Children.Add(new TextBlock { Text = v.Note, TextWrapping = TextWrapping.Wrap, Style = ThemeResources.Style("CaptionTextStyle") });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            int number = v.Number;
            buttons.Children.Add(Button("Comparar con ahora", () => Compare(number)));
            // Restaurar entero o solo una sección (§8.3): «el código de la versión 7».
            var restore = new MenuFlyout();
            foreach (var (text, section) in new (string, string?)[] { ("Todo el proyecto", null), ("Solo el circuito (con su 3D y esquema)", "circuito"), ("Solo la mecánica", "mecanica"), ("Solo la animación", "animacion"), ("Solo el código", "codigo") })
            {
                var item = new MenuFlyoutItem { Text = text };
                item.Click += (_, _) => UiTask.Run(RestoreVersionAsync(folder, number, section));
                restore.Items.Add(item);
            }
            buttons.Children.Add(new Button { Content = "Restaurar ▾", Padding = new Thickness(8, 2, 8, 2), Flyout = restore });
            card.Children.Add(buttons);
            Versions.Children.Add(card);
        }
        ShowDiff(folder);
    }

    /// <summary>Compara esa versión con lo de ahora (lista y colores en el lienzo).</summary>
    public void Compare(int number)
    {
        _compared = number;
        DiffMix.Value = 1;
        HistoryTab.IsChecked = true;
        Refresh(force: true);
    }

    private void ShowDiff(string folder)
    {
        Changes.Children.Clear();
        (CodeTitle.Visibility, CodeSides.Visibility) = (Visibility.Collapsed, Visibility.Collapsed);
        DiffTitle.Visibility = DiffTools.Visibility = _compared is null ? Visibility.Collapsed : Visibility.Visible;
        if (_compared is not { } number)
        {
            LastChanges = [];
            Publish(null);
            return;
        }
        var session = _services!.Session;
        // La versión no cambia: se lee una vez. La lista se rehace solo si cambió el montaje o el código, no al elegir otra cosa.
        if (_old is not { } cached || cached.Number != number || cached.Folder != folder) _old = cached = (folder, number, ProjectSnapshot.FromZip(ProjectHistory.Read(folder, number)));
        var old = cached.Snapshot;
        var now = new ProjectSnapshot(session.Views.Assembly, session.Code.Entries);
        object key = (folder, number, session.Views, session.Views.ElectricalVersion, session.Views.VisualVersion, session.Views.AnimationVersion, session.Code.Version);
        if (_diff is not { } diff || !Equals(diff.Key, key)) _diff = diff = (key, ProjectDiff.Compare(old, now));
        var changes = diff.Changes;
        LastChanges = changes;
        Publish(DiffOnCanvas.IsOn ? new DiffOverlay(old.Assembly, ProjectDiff.Marks(changes), DiffMix.Value) : null);
        DiffTitle.Text = changes.Count == 0 ? $"Ningún cambio desde la v{number}" : $"{changes.Count} cambios desde la v{number}";
        foreach (var c in changes)
        {
            var row = new Grid { ColumnSpacing = 4 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // Verde lo añadido, rojo lo quitado, ámbar lo cambiado (§8.3), con el signo para quien no distinga el color.
            var (sign, brush) = c.Kind switch { ChangeKind.Added => ("+", "BandGreenBrush"), ChangeKind.Removed => ("−", "WarningErrorBrush"), _ => ("~", "WarningBrush") };
            row.Children.Add(new TextBlock { Text = sign, Foreground = ThemeResources.Brush(brush), FontWeight = Microsoft.UI.Text.FontWeights.Bold, Width = 12 });
            var text = new TextBlock { Text = $"{c.Section}: {c.Text}", TextWrapping = TextWrapping.Wrap, Style = ThemeResources.Style("BodyTextStyle") };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            if (c.Anchor is { Kind: AnchorKind.Code, Target: { } file }) actions.Children.Add(Button("Ver", () => ShowCode(file, old, now)));
            else if (c.Anchor is { Kind: not AnchorKind.Project } goTo && c.Kind != ChangeKind.Removed) actions.Children.Add(Button("Ir", () => GoTo?.Invoke(goTo)));
            if (c.Kind != ChangeKind.Added && RestoreAction(old.Assembly, c.Anchor) is var (label, restore)) actions.Children.Add(Button(label, restore));
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            AutomationProperties.SetName(row, $"{c.Kind}: {c.Section}: {c.Text}");
            Changes.Children.Add(row);
        }
    }

    /// <summary>
    /// Qué devuelve «Restaurar» en una línea: la pieza, la pieza mecánica o solo la operación del CAD; un cambio de la pieza del CAD
    /// que no es de una operación (material, variables, orden) devuelve la pieza entera, y el botón lo dice y lo confirma.
    /// </summary>
    private (string Label, Action Run)? RestoreAction(Assembly old, CommentAnchor? anchor) => anchor switch
    {
        { Kind: AnchorKind.Component, Target: { } uid } => ("Restaurar", () => RestoreObject(v => v.RestoreComponent(old, uid))),
        { Kind: AnchorKind.MechPart, Target: { } part } => ("Restaurar", () => RestoreObject(v => v.RestoreMechanics(old, part))),
        { Kind: AnchorKind.Feature, Target: { } definition, Detail: { } feature } => ("Restaurar", () => RestoreObject(v => v.RestoreFeature(old, definition, feature))),
        { Kind: AnchorKind.Feature, Target: { } definition } => ("Restaurar la pieza entera…", () => UiTask.Run(ConfirmWholePartAsync(old, definition))),
        _ => null,
    };

    private async Task ConfirmWholePartAsync(Assembly old, string definition)
    {
        string name = old.Mechanics.FindDefinition(definition)?.Name ?? definition;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"¿Restaurar {name} entera?",
            Content = new TextBlock { Text = $"Vuelven todas las operaciones, el material y las variables de {name} como estaban en la versión; los demás cambios de esta pieza se pierden (Ctrl+Z lo deshace).", TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = "Restaurar la pieza", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Close,
        };
        if (await DialogGate.ShowAsync(dialog) == ContentDialogResult.Primary) RestoreObject(v => v.RestoreMechanics(old, definition));
    }

    private void ShowCode(string file, ProjectSnapshot old, ProjectSnapshot now)
    {
        static string Text(ProjectSnapshot s, string f) => s.Code.TryGetValue(f, out var d) ? System.Text.Encoding.UTF8.GetString(d) : "";
        // Lado a lado (§8.3): a la izquierda la versión, a la derecha ahora; lo quitado en rojo, lo puesto en verde, alineados por fila.
        var lines = ProjectDiff.Lines(Text(old, file), Text(now, file));
        CodeBefore.Inlines.Clear();
        CodeAfter.Inlines.Clear();
        var removed = ThemeResources.Brush("WarningErrorBrush");
        var added = ThemeResources.Brush("BandGreenBrush");
        int rows = 0;
        for (int i = 0; i < lines.Count && rows < MaxCodeLines; rows++)
        {
            // Un bloque de quitadas seguido de puestas se pinta en paralelo, fila con fila.
            if (lines[i].Kind == '-')
            {
                int minus = i, plus = i;
                while (plus < lines.Count && lines[plus].Kind == '-') plus++;
                int end = plus;
                while (end < lines.Count && lines[end].Kind == '+') end++;
                for (int k = 0; k < Math.Max(plus - minus, end - plus) && rows < MaxCodeLines; k++, rows++)
                {
                    Row(CodeBefore, minus + k < plus ? lines[minus + k].Text : null, removed);
                    Row(CodeAfter, plus + k < end ? lines[plus + k].Text : null, added);
                }
                rows--;
                i = end;
                continue;
            }
            Row(CodeBefore, lines[i].Kind == ' ' ? lines[i].Text : null, null);
            Row(CodeAfter, lines[i].Text, lines[i].Kind == '+' ? added : null);
            i++;
        }
        CodeTitle.Text = $"{file} (versión ◀ ▶ ahora)" + (rows >= MaxCodeLines ? $": las primeras {MaxCodeLines} filas" : "");
        (CodeTitle.Visibility, CodeSides.Visibility) = (Visibility.Visible, Visibility.Visible);

        static void Row(TextBlock side, string? text, Brush? brush)
        {
            if (side.Inlines.Count > 0) side.Inlines.Add(new LineBreak());
            var run = new Run { Text = text ?? " " };
            if (brush is not null) run.Foreground = brush;
            side.Inlines.Add(run);
        }
    }

    private void OnSaveVersion(object sender, RoutedEventArgs e)
    {
        if (Folder is not { } folder || !HasIdentity() || !Writable()) return;
        if (VersionName.Text.Trim().Length == 0)
        {
            _services!.Shell.Hint("Pon un nombre a la versión («Antes de cambiar a ESP32-S3»).");
            return;
        }
        UiTask.Run(SaveVersionAsync(folder));
    }

    private async Task SaveVersionAsync(string folder)
    {
        if (await CreateVersionAsync(folder, VersionName.Text, VersionNote.Text, ProjectHistory.Manual) is { } v)
        {
            VersionName.Text = "";
            VersionNote.Text = "";
            _services!.Shell.Refresh($"Versión {v.Number} guardada en el historial del proyecto.");
        }
        Refresh(force: true);
    }

    /// <summary>
    /// Lo que hay delante (con lo no guardado y el código) como versión nueva; null si no se pudo. El montaje se toma aquí y se
    /// comprime y escribe en otro hilo, como el autoguardado: un proyecto con mallas no traba la ventana.
    /// </summary>
    public Task<ProjectVersion?> CreateVersionAsync(string folder, string name, string note, string kind)
    {
        if (_services is not { } services || Me is not { } me || ReadOnlyHolder?.Invoke() is not null) return Task.FromResult<ProjectVersion?>(null);
        int generation = DocumentGeneration?.Invoke() ?? 0;
        // Por la cola del equipo: un doble clic en «Guardar versión» no deja dos iguales.
        return _queue.Enqueue(async () =>
        {
            if (!SameDocument(generation, "No se guardó la versión")) return null;
            try
            {
                if (FlushCodeAsync is not null) await FlushCodeAsync();
                if (!SameDocument(generation, "No se guardó la versión")) return null;
                var write = services.Session.PrepareSave(null);
                var now = DateTimeOffset.Now;
                int keep = services.Settings.Current.HistoryKeep;
                return await Task.Run(() =>
                {
                    using var memory = new MemoryStream();
                    write(memory);
                    var version = ProjectHistory.Create(folder, memory.ToArray(), name, note, me, now, kind);
                    // El límite de Preferencias › Equipo: las automáticas más viejas se van; las que tienen nombre, nunca.
                    if (kind != ProjectHistory.Manual) ProjectHistory.Prune(folder, keep);
                    return (ProjectVersion?)version;
                });
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (!_closed) services.Shell.Notify(NotificationSeverity.Warning, "No se guardó la versión", Services.Notifications.ErrorText.Of(ex));
                return null;
            }
        }, $"version|{folder}|{name.Trim()}|{note.Trim()}|{kind}");
    }

    private static string SectionName(string? section) => section switch
    {
        "circuito" => "el circuito", "mecanica" => "la mecánica", "animacion" => "la animación", "codigo" => "el código", _ => "todo",
    };

    /// <summary>Restaura la versión entera o solo una sección; antes deja lo de ahora como versión y después otra con lo restaurado.</summary>
    private async Task RestoreVersionAsync(string folder, int number, string? section = null)
    {
        if (!HasIdentity() || !Writable()) return;
        var session = _services!.Session;
        int generation = DocumentGeneration?.Invoke() ?? 0;
        ProjectSnapshot old;
        try
        {
            old = ProjectSnapshot.FromZip(ProjectHistory.Read(folder, number));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or KeyNotFoundException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            _services.Shell.Notify(NotificationSeverity.Error, $"No se pudo leer la versión {number}", Services.Notifications.ErrorText.Of(ex));
            return;
        }
        // Lo de ahora queda en el historial (el código no pasa por deshacer); restaurar nunca borra.
        string what = section is null ? $"la v{number}" : $"{SectionName(section)} de la v{number}";
        if (await CreateVersionAsync(folder, $"Antes de restaurar {what}", "", ProjectHistory.BeforeRestore) is null) return;
        // Mientras se escribía la copia se abrió otro documento: no se restaura sobre él.
        if (!SameDocument(generation, $"No se restauró la versión {number}")) return;
        var codeBefore = new Dictionary<string, byte[]>(session.Code.Entries, StringComparer.Ordinal);
        var viewsBefore = session.Views;
        var assemblyBefore = session.Views.Assembly;
        bool assembly = false;
        try
        {
            if (section is null) session.Views.RestoreAll($"restaurar la versión {number}", old.Assembly);
            else if (section != "codigo") session.Views.RestoreSection($"restaurar {what}", old.Assembly, section);
            // RestoreAll solo deja paso (y otro montaje) si había algo que cambiar.
            assembly = !ReferenceEquals(assemblyBefore, session.Views.Assembly);
            if (section is null or "codigo")
            {
                session.Code.Import(old.Code);
                CodeReplaced?.Invoke();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            // A medias no: el montaje y el código vuelven a lo de antes.
            if (assembly && ReferenceEquals(viewsBefore, session.Views)) session.Views.Undo();
            session.Code.Import(codeBefore);
            CodeReplaced?.Invoke();
            _services.Shell.Notify(NotificationSeverity.Error, $"No se pudo restaurar la versión {number}", Services.Notifications.ErrorText.Of(ex));
            _services.Shell.Refresh();
            return;
        }
        await CreateVersionAsync(folder, section is null ? $"Restaurada la v{number}" : $"Restaurado {what}", "", ProjectHistory.Restore);
        (_compared, _diff) = (null, null);
        _services.Shell.Refresh(section == "codigo" ? $"Restaurado {what}; el de antes está en la versión «Antes de restaurar {what}»."
            : $"Restaurado {what}: Ctrl+Z deshace el montaje" + (section is null ? $"; el código de antes está en la versión «Antes de restaurar {what}»." : "."));
    }

    private void RestoreObject(Action<Core.Sync.CircuitViews> restore)
    {
        var views = _services!.Session.Views;
        try
        {
            restore(views);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            _services.Shell.Notify(NotificationSeverity.Warning, "No se pudo restaurar", Services.Notifications.ErrorText.Of(ex));
            return;
        }
        _services.Shell.Refresh(views.Notice ?? $"Hecho: {views.History.UndoLabel} (Ctrl+Z lo deshace).");
    }

    // ---- Comunes ----

    private void Publish(DiffOverlay? overlay)
    {
        if (ReferenceEquals(overlay, _published) || overlay is null && _published is null) return;
        _published = overlay;
        DiffShown?.Invoke(overlay);
    }

    private void OnSection(object sender, RoutedEventArgs e)
    {
        if (!_focusing) _focusThread = null;
        Refresh(force: true);
    }

    private void OnFilter(object sender, SelectionChangedEventArgs e)
    {
        if (!_focusing && Filter.SelectedIndex != 1) _focusThread = null;
        Refresh(force: true);
    }

    /// <summary>En solo lectura no se escribe en la carpeta del otro más que los comentarios: ni versiones ni restaurar.</summary>
    private bool Writable()
    {
        if (ReadOnlyHolder?.Invoke() is not { } holder) return true;
        _services!.Shell.Notify(NotificationSeverity.Warning, "Solo lectura",
            $"{holder} tiene abierto el proyecto: no se guardan versiones ni se restaura en su carpeta. Puedes comentar, o Guardar como en otra carpeta.");
        return false;
    }

    private void OnDiffMix(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => Refresh();

    private void OnDiffCanvas(object sender, RoutedEventArgs e) => Refresh();

    private void OnCloseDiff(object sender, RoutedEventArgs e)
    {
        (_compared, _diff) = (null, null);
        Refresh(force: true);
    }

    private static Button Button(string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2) };
        button.Click += (_, _) => click();
        return button;
    }

    private static SolidColorBrush Brush(string hex) => ThemeResources.TeamBrush(hex);
}
