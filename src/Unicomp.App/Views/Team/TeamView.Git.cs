using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Shell;
using Unicomp.Core.Collab;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Views.Team;

internal sealed partial class TeamView
{
    private void ShowGit(string folder)
    {
        TeamTasks.Children.Add(TeamText("Git y unión"));
        var remote = TeamInput("Repositorio de GitHub existente (URL)");
        var note = TeamInput("Nota del envío", "Cambios del proyecto");
        var branch = TeamInput("Rama por persona o parte");
        TeamTasks.Children.Add(remote); TeamTasks.Children.Add(note); TeamTasks.Children.Add(branch);
        TeamTasks.Children.Add(Button("Compartir en GitHub", () => UiTask.Run(ShareAsync(folder, remote.Text, note.Text))));
        TeamTasks.Children.Add(Button("Enviar mis cambios", () =>
        {
            string message = note.Text;
            UiTask.Run(GitActionAsync(folder, (git, _) => { git.Send(message); return null; }));
        }));
        TeamTasks.Children.Add(Button("Traer cambios", () => UiTask.Run(GitActionAsync(folder, static (_, merge) => merge.Pull()))));
        TeamTasks.Children.Add(Button("Crear rama", () =>
        {
            string name = branch.Text;
            UiTask.Run(GitActionAsync(folder, (git, _) => { git.CreateBranch(name); return null; }));
        }));
        TeamTasks.Children.Add(Button("Revisar unión pendiente", () => UiTask.Run(GitActionAsync(folder, static (_, merge) => merge.Resume(), checkSaved: false))));
        var versions = ProjectHistory.List(folder);
        var original = new ComboBox { Header = "Versión base común (unión local)", SelectedIndex = 0 };
        var other = new ComboBox { Header = "Versión de la otra rama", SelectedIndex = versions.Count - 1 };
        foreach (var version in versions) { original.Items.Add($"v{version.Number}: {version.Name}"); other.Items.Add($"v{version.Number}: {version.Name}"); }
        TeamTasks.Children.Add(original); TeamTasks.Children.Add(other);
        TeamTasks.Children.Add(Button("Unir con lo de ahora", () =>
        {
            if (original.SelectedIndex < 0 || other.SelectedIndex < 0) return;
            int b = versions[original.SelectedIndex].Number, t = versions[other.SelectedIndex].Number;
            UiTask.Run(LocalMergeAsync(folder, b, t));
        }));
    }

    private static CommercialLibrary? MergeLibrary()
    {
        string path = Path.Combine(EditorServices.LibraryDirectory, "comerciales.json");
        return File.Exists(path) ? MechanicsLibraryJson.ReadCommercials(File.ReadAllText(path)) : null;
    }

    private async Task ShareAsync(string folder, string remote, string note)
    {
        if (!HasIdentity() || !Writable()) return;
        int generation = DocumentGeneration?.Invoke() ?? 0;
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Compartir en GitHub", Content = TeamText(ProjectGit.PrivacyNotice + "\nCrea primero un repositorio vacío en GitHub y pega aquí su URL. La autenticación la gestiona Git."), PrimaryButtonText = "Compartir", CloseButtonText = "Cancelar" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || !SameDocument(generation, "No se compartió")) return;
        string alias = Me!.Alias;
        string executable = Environment.ProcessPath!;
        await GitActionAsync(folder, (git, _) =>
        {
            git.PrepareShare(remote, alias, [executable]);
            git.Send(note);
            return null;
        });
    }

    public void CheckGitConflicts()
    {
        if (Folder is not { } folder || !Directory.Exists(Path.Combine(folder, ".git")) && !File.Exists(Path.Combine(folder, ".git"))) return;
        UiTask.Run(GitActionAsync(folder, static (git, merge) => git.NeedsProjectReview() ? merge.Resume() : null, checkSaved: false));
    }

    private Task<bool> GitActionAsync(string folder, Func<ProjectGit, GitMerge, ProjectMerge?> action, bool checkSaved = true)
    {
        int generation = DocumentGeneration?.Invoke() ?? 0;
        return _queue.Enqueue(async () =>
        {
            if (_closed || !SameDocument(generation, "No se ejecutó Git") || Folder != folder || !Writable()) return false;
            try
            {
                if (FlushCodeAsync is not null) await FlushCodeAsync();
                if (_closed || !SameDocument(generation, "No se ejecutó Git") || Folder != folder) return false;
                if (!checkSaved && DocumentHasChanges?.Invoke() == true) throw new IOException("Guarda los cambios del documento antes de revisar la unión.");
                if (MergeWriteAsync is null) throw new InvalidOperationException("No está disponible la cola del documento.");
                var write = _services!.Session.PrepareSave(null);
                var views = _services.Session.Views;
                var version = (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                bool Current() => !_closed && Folder == folder && (DocumentGeneration?.Invoke() ?? 0) == generation
                    && ReferenceEquals(views, _services.Session.Views) && version == (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                var catalog = views.Catalog;
                var git = new ProjectGit(folder);
                GitMerge? merge = null;
                ProjectMerge? proposal = null;
                ProjectSnapshot? before = null;
                if (!await MergeWriteAsync(generation, Current, () =>
                {
                    using var memory = new MemoryStream(); write(memory);
                    before = ProjectSnapshot.FromZip(memory.ToArray());
                    if (checkSaved)
                    {
                        using var disk = UnicompFolder.OpenAsZip(git.Folder);
                        if (ProjectDiff.Compare(ProjectSnapshot.FromZip(disk.ToArray()), before).Count > 0)
                            throw new IOException("Guarda el proyecto antes de ejecutar Git.");
                    }
                    merge = new GitMerge(git, catalog, MergeLibrary());
                    proposal = action(git, merge);
                }, () =>
                {
                    // Pull ya modificó el disco: el documento debe incorporar lo recibido antes del siguiente guardado.
                    if (proposal?.Snapshot is not null) ApplyProposal(proposal);
                    version = (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                }))
                    throw new IOException("El documento cambió durante la preparación. Guarda los cambios y vuelve a revisar el proyecto actualizado.");
                if (proposal is not null && await MergeDialogAsync(proposal, before))
                {
                    if (!Writable()) return false;
                    if (!await MergeWriteAsync(generation, Current, () => merge!.Accept(proposal), () => ApplyProposal(proposal)))
                        throw new IOException("El documento cambió antes de aceptar. Guarda los cambios y vuelve a revisar la unión para elegir sobre el proyecto actualizado.");
                }
                _services!.Shell.Refresh("Git terminó; los conflictos pendientes se conservan para revisarlos.");
                Refresh(force: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException)
            {
                _services!.Shell.Notify(NotificationSeverity.Error, "No se completó Git", e.Message);
                return false;
            }
        }, "git|" + folder);
    }

    private Task<bool> LocalMergeAsync(string folder, int original, int other)
    {
        int generation = DocumentGeneration?.Invoke() ?? 0;
        return _queue.Enqueue(async () =>
        {
            if (_closed || !SameDocument(generation, "No se unió") || !Writable() || !HasIdentity()) return false;
            try
            {
                if (FlushCodeAsync is not null) await FlushCodeAsync();
                if (_closed || !SameDocument(generation, "No se unió") || Folder != folder) return false;
                var write = _services!.Session.PrepareSave(null);
                var views = _services.Session.Views;
                var version = (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                bool Current() => !_closed && Folder == folder && (DocumentGeneration?.Invoke() ?? 0) == generation
                    && ReferenceEquals(views, _services.Session.Views) && version == (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                var catalog = views.Catalog;
                var mine = await Task.Run(() =>
                {
                    using var memory = new MemoryStream();
                    write(memory);
                    return ProjectSnapshot.FromZip(memory.ToArray());
                });
                var proposal = await Task.Run(() => new ProjectMerge(ProjectSnapshot.FromZip(ProjectHistory.Read(folder, original)), mine,
                    ProjectSnapshot.FromZip(ProjectHistory.Read(folder, other)), catalog, MergeLibrary()));
                if (!Current()) throw new IOException("El documento cambió. Vuelve a iniciar la unión para revisar los cambios actuales.");
                if (!await MergeDialogAsync(proposal) || !Writable()) return false;
                if (MergeWriteAsync is null) throw new InvalidOperationException("No está disponible la cola del documento.");
                var who = Me!;
                if (!await MergeWriteAsync(generation, Current, () =>
                {
                    using var backup = new MemoryStream();
                    UnicompFile.Save(backup, mine.Assembly, null, mine.Code);
                    ProjectHistory.Create(folder, backup.ToArray(), "Antes de unir", "", who, DateTimeOffset.Now, ProjectHistory.BeforeRestore);
                    UnicompFolder.Save(folder, proposal.Snapshot!.Assembly, null, proposal.Snapshot.Code);
                }, () => ApplyProposal(proposal)))
                    throw new IOException("El documento cambió antes de aceptar. Vuelve a iniciar la unión para revisar los cambios actuales.");
                _services.Shell.Refresh("Unión guardada; la versión anterior está en Historial.");
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
            {
                _services!.Shell.Notify(NotificationSeverity.Error, "No se pudo unir", e.Message);
                return false;
            }
        }, "unir|" + folder);
    }

    private void ApplyProposal(ProjectMerge proposal)
    {
        _services!.Session.Views.RestoreAll("unir versiones", proposal.Snapshot!.Assembly);
        _services.Session.Code.Import(proposal.Snapshot.Code);
        CodeReplaced?.Invoke();
    }

    private async Task<bool> MergeDialogAsync(ProjectMerge proposal, ProjectSnapshot? before = null)
    {
        int generation = DocumentGeneration?.Invoke() ?? 0;
        var write = _services!.Session.PrepareSave(null);
        var now = before ?? await Task.Run(() =>
        {
            using var memory = new MemoryStream(); write(memory);
            return ProjectSnapshot.FromZip(memory.ToArray());
        });
        if (_closed || !SameDocument(generation, "No se abrió la unión")) return false;
        var rows = new StackPanel { Spacing = 8 };
        var content = new ScrollViewer { Content = rows, MaxHeight = 580 };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Unir", Content = content, PrimaryButtonText = "Aceptar", CloseButtonText = "Revisar después" };
        bool resolving = false;
        dialog.Closing += (_, args) => { if (resolving) args.Cancel = true; };
        async Task ResolveAsync(Action<MergeChoice> resolve, MergeChoice choice)
        {
            if (resolving) return;
            resolving = true;
            content.IsEnabled = false;
            dialog.IsPrimaryButtonEnabled = false;
            try
            {
                await Task.Run(() => resolve(choice));
                if (_closed || !SameDocument(generation, "No se aplicó la elección")) return;
                await RebuildAsync();
            }
            catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException)
            {
                rows.Children.Add(TeamText("No se pudo validar la elección: " + e.Message));
            }
            finally { resolving = false; content.IsEnabled = true; }
        }
        void Choice(string title, string both, Action<MergeChoice> resolve, bool enabled = true)
        {
            rows.Children.Add(TeamText(title));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            foreach (var (label, choice) in new[] { ("Quedarme con lo mío", MergeChoice.Mine), ("Con lo suyo", MergeChoice.Theirs) })
            {
                var button = Button(label, () => UiTask.Run(ResolveAsync(resolve, choice))); button.IsEnabled = enabled; buttons.Children.Add(button);
            }
            var detail = TeamText(both); detail.Visibility = Visibility.Collapsed;
            buttons.Children.Add(Button("Ver los dos", () => detail.Visibility = detail.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible));
            rows.Children.Add(buttons); rows.Children.Add(detail);
        }
        async Task RebuildAsync()
        {
            var changes = proposal.Snapshot is { } snapshot
                ? await Task.Run(() => ProjectDiff.Compare(now, snapshot)) : [];
            if (_closed || !SameDocument(generation, "No se actualizó la unión")) return;
            rows.Children.Clear();
            dialog.IsPrimaryButtonEnabled = proposal.CanAccept;
            foreach (var c in proposal.Document.Conflicts.ToArray())
                Choice(c.Id + ": " + c.Message, "Mío:\n" + c.Mine + "\nSuyo:\n" + c.Theirs, choice => proposal.Resolve(c.Id, choice));
            foreach (var (path, document) in proposal.ExtraDocuments)
                foreach (var c in document.Conflicts.ToArray())
                    Choice(path + ": " + c.Message, "Mío:\n" + c.Mine + "\nSuyo:\n" + c.Theirs, choice => document.Resolve(c.Id, choice));
            foreach (string file in proposal.CodeConflicts.ToArray())
                Choice("Código: " + file, proposal.Snapshot?.Code.TryGetValue(file, out var code) == true ? System.Text.Encoding.UTF8.GetString(code) : "Borrado frente a edición", choice => proposal.ResolveCode(file, choice));
            foreach (string file in proposal.AssetConflicts.ToArray())
                Choice("Adjunto: " + file, "El archivo binario cambió en ambos lados.", choice => proposal.ResolveAsset(file, choice));
            foreach (var problem in proposal.Problems)
                Choice(problem.Message, "Esta elección recupera la sección completa del lado elegido; en circuito incluye montaje y código para mantenerlos coherentes.", choice => proposal.ResolveDomain(problem.Domain, choice), problem.Domain != "entorno");
            foreach (string notice in proposal.Document.Notices) rows.Children.Add(TeamText(notice));
            if (proposal.Snapshot is not null)
            {
                foreach (var change in changes) rows.Children.Add(TeamText(change.Section + ": " + change.Text));
                Publish(new DiffOverlay(now.Assembly, ProjectDiff.Marks(changes), 1));
            }
        }
        await RebuildAsync();
        if (_closed || !SameDocument(generation, "No se abrió la unión")) return false;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary && proposal.CanAccept && SameDocument(generation, "No se aceptó la unión"); }
        finally { Publish(null); }
    }
}
