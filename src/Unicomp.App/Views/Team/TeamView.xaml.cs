using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rodaje.App.Services;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.Core.Collab;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Views.Team;

/// <summary>
/// Panel Equipo (rondas E1 y E2): los hilos de comentarios del proyecto, filtrados por la vista o todos, con responder, resolver
/// e «Ir»; y el historial: guardar versión, comparar una con lo de ahora y restaurarla entera o un objeto. Lo pesado está en
/// <c>Unicomp.Core.Collab</c>; aquí solo se pinta y se llama.
/// </summary>
internal sealed partial class TeamView : UserControl, IEditorView
{
    private EditorServices? _services;
    private object? _shown;
    private int? _compared;
    private (string Folder, int Number, ProjectSnapshot Snapshot)? _old;
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);

    public TeamView() => InitializeComponent();

    /// <summary>La carpeta del proyecto abierto, o null si no es un proyecto en carpeta.</summary>
    public Func<string?>? ProjectFolder { get; set; }

    /// <summary>La vista del lienzo («montaje», «esquema», «mecanica», «codigo») para el filtro «en esta vista».</summary>
    public Func<string>? CurrentView { get; set; }

    /// <summary>La pieza elegida en Mecánica, o null.</summary>
    public Func<string?>? SelectedMechPart { get; set; }

    /// <summary>«Ir»: elige y centra lo anclado en su vista.</summary>
    public Action<CommentAnchor>? GoTo { get; set; }

    /// <summary>Pasa al montaje lo escrito en la pestaña Código (antes de guardar una versión).</summary>
    public Action? FlushCode { get; set; }

    /// <summary>El código del montaje se cambió al restaurar: la pestaña Código lo vuelve a sacar.</summary>
    public Action? CodeReplaced { get; set; }

    public void Attach(EditorServices services) => _services = services;

    private string? Folder => ProjectFolder?.Invoke();

    private TeamIdentity? Me => _services?.Settings.Current.Team;

    /// <summary>Repinta si está a la vista y cambió algo de lo que enseña (montaje, elección, vista, archivos del equipo).</summary>
    public void Refresh(bool force = false)
    {
        if (_services is not { } services || Visibility != Visibility.Visible) return;
        var session = services.Session;
        string? folder = Folder;
        DateTime Stamp(string? path) => path is not null && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : default;
        var key = (folder, session.Views, session.Views.ElectricalVersion, session.Views.VisualVersion, session.Code.Version, session.Selected, session.SelectedWire,
            session.SelectedConnection, SelectedMechPart?.Invoke(), session.Part.Selected, CurrentView?.Invoke(), Filter.SelectedIndex, HistoryTab.IsChecked,
            Stamp(folder is null ? null : Path.Combine(folder, "equipo", "comentarios.json")), Stamp(folder is null ? null : Path.Combine(folder, ProjectHistory.Folder, "versiones.json")), _compared);
        if (!force && Equals(key, _shown)) return;
        _shown = key;

        var me = Me;
        NoFolder.Visibility = folder is null ? Visibility.Visible : Visibility.Collapsed;
        CommentsPane.Visibility = folder is not null && CommentsTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HistoryPane.Visibility = folder is not null && HistoryTab.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (folder is null)
        {
            Who.Text = me is null ? "Sin alias: ponlo en Preferencias › Equipo." : $"Eres {me.Alias}.";
            return;
        }
        try
        {
            if (CommentsTab.IsChecked == true) ShowComments(folder, me);
            else ShowHistory(folder);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException or System.Text.Json.JsonException
            or ArgumentException or InvalidOperationException or InvalidCastException or FormatException)
        {
            // Una versión ilegible no se vuelve a comparar en cada edición.
            _compared = null;
            _old = null;
            services.Shell.Notify(NotificationSeverity.Error, "No se pudo leer el equipo del proyecto", e.Message);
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
        var session = _services!.Session;
        var file = ProjectComments.Load(folder);
        var lost = CommentAnchors.Refresh(file, session.Views.Assembly, session.Code.Entries, out bool changed).ToHashSet();
        // Lo último que se supo de cada ancla se guarda (es lo que dirá el hilo si la pieza se borra), releyendo por si otro escribió.
        if (changed) ProjectComments.Change(folder, f => CommentAnchors.Refresh(f, session.Views.Assembly, session.Code.Entries, out _));
        int mentions = me is null ? 0 : file.Mentioning(me.Alias).Count;
        Who.Text = me is null ? "Sin alias: el primer comentario te lo pedirá (Preferencias › Equipo)."
            : $"Eres {me.Alias}" + (mentions > 0 ? $" · {mentions} {(mentions == 1 ? "mención abierta" : "menciones abiertas")}" : "") + $" · {file.Threads.Count(t => !t.Resolved)} hilos abiertos";
        AnchorText.Text = "Comentar en: " + Anchor().Label;

        string view = CurrentView?.Invoke() ?? "montaje";
        var shown = file.Threads.Where(t => Filter.SelectedIndex switch
        {
            0 => !t.Resolved && (t.Anchor.ShownIn(view) || lost.Contains(t)),
            1 => !t.Resolved,
            _ => t.Resolved,
        }).OrderByDescending(t => t.Messages[^1].Time).ToList();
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
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = m.Author, Foreground = Brush(m.Color), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"  {m.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}\n", Foreground = ThemeResources.Brush("TextMutedBrush") });
            line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = m.Text });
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
            if (!Act(folder, f => f.Reply(thread.Id, text, Me!, DateTimeOffset.Now))) _drafts[thread.Id] = text;
        }));
        if (!lost && thread.Anchor.Kind != AnchorKind.Project) buttons.Children.Add(Button("Ir", () => GoTo?.Invoke(thread.Anchor)));
        buttons.Children.Add(Button(thread.Resolved ? "Reabrir" : "Resolver", () => Act(folder, f => f.SetResolved(thread.Id, !thread.Resolved, Me!, DateTimeOffset.Now))));
        body.Children.Add(buttons);
        return new Border
        {
            Child = body, Padding = new Thickness(8), BorderThickness = new Thickness(3, 1, 1, 1), CornerRadius = new CornerRadius(4),
            BorderBrush = Brush(thread.Messages[0].Color), Background = ThemeResources.Brush("ControlBrush"),
        };
    }

    private void OnComment(object sender, RoutedEventArgs e)
    {
        if (Folder is not { } folder) return;
        var (anchor, label) = Anchor();
        string view = CurrentView?.Invoke() ?? "montaje";
        if (Act(folder, f => f.Add(anchor, label, NewComment.Text, Me!, DateTimeOffset.Now, view))) NewComment.Text = "";
    }

    /// <summary>Lee, cambia y escribe comentarios.json; sin alias, lo pide (§8.1: la primera vez que se comenta, nunca antes).</summary>
    private bool Act(string folder, Action<CommentFile> change)
    {
        if (!HasIdentity()) return false;
        try
        {
            ProjectComments.Change(folder, f => { change(f); return 0; });
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException)
        {
            _services!.Shell.Notify(NotificationSeverity.Warning, "No se guardó el comentario", ex.Message);
            return false;
        }
        Refresh(force: true);
        return true;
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
            title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $"v{v.Number} · {v.Name}  ", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = v.Author, Foreground = Brush(v.Color) });
            title.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = $" · {v.Time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}" + (v.Kind == ProjectHistory.Manual ? "" : $" · {v.Kind}"), Foreground = ThemeResources.Brush("TextMutedBrush") });
            card.Children.Add(title);
            if (v.Note.Length > 0) card.Children.Add(new TextBlock { Text = v.Note, TextWrapping = TextWrapping.Wrap, Style = ThemeResources.Style("CaptionTextStyle") });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            int number = v.Number;
            buttons.Children.Add(Button("Comparar con ahora", () => { _compared = number; Refresh(force: true); }));
            buttons.Children.Add(Button("Restaurar", () => RestoreVersion(folder, number)));
            card.Children.Add(buttons);
            Versions.Children.Add(card);
        }
        ShowDiff(folder);
    }

    private void ShowDiff(string folder)
    {
        Changes.Children.Clear();
        CodeDiff.Visibility = Visibility.Collapsed;
        DiffTitle.Visibility = _compared is null ? Visibility.Collapsed : Visibility.Visible;
        if (_compared is not { } number) return;
        var session = _services!.Session;
        // La versión no cambia: se lee una vez y se compara con lo de ahora en cada edición.
        if (_old is not { } cached || cached.Number != number || cached.Folder != folder) _old = cached = (folder, number, ProjectSnapshot.FromZip(ProjectHistory.Read(folder, number)));
        var old = cached.Snapshot;
        var now = new ProjectSnapshot(session.Views.Assembly, session.Code.Entries);
        var changes = ProjectDiff.Compare(old, now);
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
            if (c.Anchor is { Kind: AnchorKind.Component or AnchorKind.MechPart or AnchorKind.Feature, Target: { } target } anchor && c.Kind != ChangeKind.Added)
                actions.Children.Add(Button("Restaurar", () => RestoreObject(old.Assembly, anchor.Kind, target)));
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            AutomationProperties.SetName(row, $"{c.Kind}: {c.Section}: {c.Text}");
            Changes.Children.Add(row);
        }
    }

    private void ShowCode(string file, ProjectSnapshot old, ProjectSnapshot now)
    {
        static string Text(ProjectSnapshot s, string f) => s.Code.TryGetValue(f, out var d) ? System.Text.Encoding.UTF8.GetString(d) : "";
        // shortcut: diferencia unificada en texto; la vista lado a lado del diseño queda pendiente.
        CodeDiff.Text = string.Join("\n", ProjectDiff.Lines(Text(old, file), Text(now, file)).Select(l => $"{l.Kind} {l.Text}"));
        CodeDiff.Visibility = Visibility.Visible;
    }

    private void OnSaveVersion(object sender, RoutedEventArgs e)
    {
        if (Folder is not { } folder || !HasIdentity()) return;
        if (VersionName.Text.Trim().Length == 0)
        {
            _services!.Shell.Hint("Pon un nombre a la versión («Antes de cambiar a ESP32-S3»).");
            return;
        }
        if (CreateVersion(folder, VersionName.Text, VersionNote.Text, ProjectHistory.Manual) is { } v)
        {
            VersionName.Text = "";
            VersionNote.Text = "";
            _services!.Shell.Refresh($"Versión {v.Number} guardada en el historial del proyecto.");
        }
        Refresh(force: true);
    }

    /// <summary>Lo que hay delante (con lo no guardado y el código) como versión nueva; null si no se pudo.</summary>
    public ProjectVersion? CreateVersion(string folder, string name, string note, string kind)
    {
        if (_services is not { } services || Me is not { } me) return null;
        try
        {
            FlushCode?.Invoke();
            using var memory = new MemoryStream();
            services.Session.Save(memory, null);
            return ProjectHistory.Create(folder, memory.ToArray(), name, note, me, DateTimeOffset.Now, kind);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            services.Shell.Notify(NotificationSeverity.Warning, "No se guardó la versión", ex.Message);
            return null;
        }
    }

    private void RestoreVersion(string folder, int number)
    {
        if (!HasIdentity()) return;
        var session = _services!.Session;
        try
        {
            var old = ProjectSnapshot.FromZip(ProjectHistory.Read(folder, number));
            // Lo de ahora queda en el historial (el código no pasa por deshacer); restaurar nunca borra.
            if (CreateVersion(folder, $"Antes de restaurar la v{number}", "", ProjectHistory.Auto) is null) return;
            session.Views.RestoreAll($"restaurar la versión {number}", old.Assembly);
            session.Code.Import(old.Code);
            CodeReplaced?.Invoke();
            CreateVersion(folder, $"Restaurada la v{number}", "", ProjectHistory.Restore);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or KeyNotFoundException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            _services.Shell.Notify(NotificationSeverity.Error, $"No se pudo restaurar la versión {number}", ex.Message);
            return;
        }
        _compared = null;
        _services.Shell.Refresh($"Restaurada la versión {number}: Ctrl+Z deshace el montaje; el código de antes está en la versión «Antes de restaurar la v{number}».");
    }

    private void RestoreObject(Assembly old, AnchorKind kind, string target)
    {
        var views = _services!.Session.Views;
        try
        {
            if (kind == AnchorKind.Component) views.RestoreComponent(old, target);
            else views.RestoreMechanics(old, target);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or InvalidDataException)
        {
            _services.Shell.Notify(NotificationSeverity.Warning, "No se pudo restaurar", ex.Message);
            return;
        }
        _services.Shell.Refresh($"Hecho: {views.History.UndoLabel} (Ctrl+Z lo deshace).");
    }

    // ---- Comunes ----

    private void OnSection(object sender, RoutedEventArgs e) => Refresh(force: true);

    private void OnFilter(object sender, SelectionChangedEventArgs e) => Refresh(force: true);

    private static Button Button(string text, Action click)
    {
        var button = new Button { Content = text, Padding = new Thickness(8, 2, 8, 2) };
        button.Click += (_, _) => click();
        return button;
    }

    private static SolidColorBrush Brush(string hex) => ThemeResources.TeamBrush(hex);
}
