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
        if (DocumentDiskStale?.Invoke() == true) TeamTasks.Children.Add(TeamText(Services.Documents.DocumentSession.DiskStaleMessage));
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
        TeamTasks.Children.Add(Button("Recargar desde disco", () => UiTask.Run(_queue.Enqueue(() => ReloadDiskAsync(folder)))));
        // Solo con el documento desfasado: fuera de una unión, volver a una copia vieja se hace desde Historial (con su copia previa).
        if (DocumentDiskStale?.Invoke() == true)
            TeamTasks.Children.Add(Button("Volver a Antes de unir", () => UiTask.Run(_queue.Enqueue(() => ReloadDiskAsync(folder, restore: true)))));
        IReadOnlyList<ProjectVersion> versions = [];
        var original = new ComboBox { Header = "Versión base común (unión local)", SelectedIndex = 0 };
        var other = new ComboBox { Header = "Versión de la otra rama", SelectedIndex = -1 };
        UiTask.Run(LoadVersionsAsync());
        async Task LoadVersionsAsync()
        {
            try
            {
                versions = await Task.Run(() => ProjectHistory.List(folder));
                if (_closed || Folder != folder) return;
                foreach (var version in versions) { original.Items.Add($"v{version.Number}: {version.Name}"); other.Items.Add($"v{version.Number}: {version.Name}"); }
                original.SelectedIndex = versions.Count > 0 ? 0 : -1;
                other.SelectedIndex = versions.Count - 1;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { _services!.Shell.Notify(NotificationSeverity.Error, "No se leyó el historial", e.Message); }
        }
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
        if (Folder is not { } folder) return;
        // Mirar si hay algo que revisar no toca el árbol: sin unión pendiente (o sin Git) no se marca ni se recarga nada.
        UiTask.Run(GitActionAsync(folder, static (_, merge) => merge.Resume(), checkSaved: false, needed: PendingReview, key: "comprobar-git|" + folder + "|" + (DocumentGeneration?.Invoke() ?? 0)));
    }

    private static bool PendingReview(ProjectGit git) =>
        (Directory.Exists(Path.Combine(git.Folder, ".git")) || File.Exists(Path.Combine(git.Folder, ".git"))) && git.NeedsProjectReview();

    private Task<bool> GitActionAsync(string folder, Func<ProjectGit, GitMerge, ProjectMerge?> action, bool checkSaved = true, Func<ProjectGit, bool>? needed = null, string? key = null)
    {
        int generation = DocumentGeneration?.Invoke() ?? 0;
        return _queue.Enqueue(async () =>
        {
            if (_closed || !SameDocument(generation, "No se ejecutó Git") || Folder != folder) return false;
            try
            {
                if (needed is not null && !await Task.Run(() => needed(new ProjectGit(folder)))) return false;
                if (!Writable())
                {
                    if (needed is not null) MarkDiskStale?.Invoke();
                    return false;
                }
                if (DocumentDiskStale?.Invoke() == true && checkSaved) throw new IOException(Services.Documents.DocumentSession.DiskStaleMessage);
                if (DocumentDiskStale?.Invoke() != true && FlushCodeAsync is not null) await FlushCodeAsync();
                if (_closed || !SameDocument(generation, "No se ejecutó Git") || Folder != folder) return false;
                if (DocumentDiskStale?.Invoke() != true && DocumentHasChanges?.Invoke() == true) throw new IOException("Guarda los cambios del documento antes de ejecutar Git.");
                if (MergePrepareAsync is null || MergeWriteAsync is null) throw new InvalidOperationException("No está disponible la cola del documento.");
                var views = _services!.Session.Views;
                var version = (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                bool Current() => !_closed && Folder == folder && (DocumentGeneration?.Invoke() ?? 0) == generation
                    && ReferenceEquals(views, _services.Session.Views) && version == (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                var catalog = views.Catalog;
                var git = new ProjectGit(folder);
                GitMerge? merge = null;
                ProjectMerge? proposal = null;
                ProjectSnapshot? before = null;
                if (!await MergePrepareAsync(generation, Current, () =>
                {
                    using var disk = UnicompFolder.OpenAsZip(git.Folder, acceptDisk: !checkSaved);
                    before = ProjectSnapshot.FromZip(disk.ToArray());
                    merge = new GitMerge(git, catalog, MergeLibrary());
                    proposal = action(git, merge);
                }, () => { }))
                    throw new IOException(StaleOrChanged());
                if (proposal is null)
                {
                    if (ReloadDocumentAsync is null || !await ReloadDocumentAsync(folder))
                        throw new IOException(Services.Documents.DocumentSession.DiskStaleMessage);
                    CodeReplaced?.Invoke();
                }
                if (proposal is not null && await MergeDialogAsync(proposal, before))
                {
                    if (!Writable()) return false;
                    if (!await MergeWriteAsync(generation, Current, () => merge!.Accept(proposal), () => CodeReplaced?.Invoke()))
                        throw new IOException(StaleOrChanged());
                }
                _services!.Shell.Refresh("Git terminó; los conflictos pendientes se conservan para revisarlos.");
                Refresh(force: true);
                return true;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException)
            {
                _services!.Shell.Notify(NotificationSeverity.Error, "No se completó Git", e.Message
                    + (DocumentDiskStale?.Invoke() == true ? "\n" + Services.Documents.DocumentSession.DiskStaleMessage : ""));
                return false;
            }
        }, key);
    }

    private string StaleOrChanged() => DocumentDiskStale?.Invoke() == true ? Services.Documents.DocumentSession.DiskStaleMessage
        : "El documento cambió mientras se preparaba Git; no se tocó nada. Guarda y vuelve a intentarlo.";

    private async Task ReloadDiskAsync(string folder, bool restore = false)
    {
        try
        {
            if (Folder != folder || restore && !Writable()) return;
            bool stale = DocumentDiskStale?.Invoke() == true;
            // Recargar o volver sustituye lo de la pantalla: se pregunta si hay algo que se perdería.
            if (restore || DocumentHasChanges?.Invoke() == true)
            {
                var ask = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = restore ? "Volver a «Antes de unir»" : "Recargar desde disco",
                    Content = TeamText(restore
                        ? "Se deshace la unión de Git pendiente y el proyecto vuelve a la copia «Antes de unir». Lo que hay ahora en la carpeta queda en Historial como «Antes de volver a Antes de unir»."
                        : "Lo que no has guardado se pierde. Si quieres conservarlo, cancela y usa «Guardar como» en otra carpeta."),
                    PrimaryButtonText = restore ? "Volver" : "Recargar",
                    CloseButtonText = "Cancelar",
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await ask.ShowAsync() != ContentDialogResult.Primary || Folder != folder) return;
            }
            if (restore)
            {
                var who = Me!;
                var catalog = _services!.Session.Views.Catalog;
                if (RestoreBeforeMergeAsync is null || !await RestoreBeforeMergeAsync(() =>
                {
                    using (var now = UnicompFolder.OpenAsZip(folder, acceptDisk: true))
                        ProjectHistory.Create(folder, now.ToArray(), "Antes de volver a Antes de unir", "", who, DateTimeOffset.Now, ProjectHistory.BeforeRestore);
                    var git = new ProjectGit(folder);
                    if (Directory.Exists(Path.Combine(folder, ".git")) || File.Exists(Path.Combine(folder, ".git"))) new GitMerge(git, catalog).Abandon();
                    // Solo la «Antes de unir» de la unión de Git pendiente, nunca una vieja del Historial.
                }, () => GitMerge.PendingBeforeMerge(folder) ?? throw new IOException("No hay una unión de Git pendiente con su copia «Antes de unir». Usa «Recargar desde disco», o restaura una versión desde Historial."))) return;
            }
            else
            {
                // Con una unión de Git pendiente el árbol es provisional (puede traer nombres repetidos): se mira, pero no se guarda encima.
                bool pending = stale && await Task.Run(() => PendingReview(new ProjectGit(folder)));
                if (ReloadDocumentAsync is null || !await ReloadDocumentAsync(folder)) return;
                if (pending)
                {
                    MarkDiskStale?.Invoke();
                    _services!.Shell.Notify(NotificationSeverity.Warning, "Unión pendiente", "Recargado el árbol provisional de Git. Para guardar, revisa y acepta la unión o vuelve a «Antes de unir».");
                }
            }
            CodeReplaced?.Invoke();
            _services!.Shell.Refresh("Proyecto recargado desde disco.");
            Refresh(force: true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.Text.Json.JsonException)
        {
            _services!.Shell.Notify(NotificationSeverity.Error, "No se pudo recargar", e.Message);
        }
    }

    private Task<bool> LocalMergeAsync(string folder, int original, int other)
    {
        int generation = DocumentGeneration?.Invoke() ?? 0;
        return _queue.Enqueue(async () =>
        {
            if (_closed || !SameDocument(generation, "No se unió") || !Writable() || !HasIdentity()) return false;
            try
            {
                if (DocumentDiskStale?.Invoke() == true) throw new IOException(Services.Documents.DocumentSession.DiskStaleMessage);
                if (FlushCodeAsync is not null) await FlushCodeAsync();
                if (_closed || !SameDocument(generation, "No se unió") || Folder != folder) return false;
                var views = _services!.Session.Views;
                // El texto del historial de deshacer ya es inmutable; reconstruir y validar pertenece al trabajador. Sin él y con
                // cambios (recién recuperado), se serializa aquí: el disco no es lo de la pantalla.
                string? json = views.CachedSnapshot ?? (DocumentHasChanges?.Invoke() == true ? views.Snapshot : null);
                var code = new Dictionary<string, byte[]>(_services.Session.Code.Entries, StringComparer.Ordinal);
                var meshes = views.Assembly.Mechanics.Meshes.ToArray();
                var files = views.Assembly.Mechanics.Files.ToArray();
                var version = (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                bool Current() => !_closed && Folder == folder && (DocumentGeneration?.Invoke() ?? 0) == generation
                    && ReferenceEquals(views, _services.Session.Views) && version == (views.ElectricalVersion, views.VisualVersion, _services.Session.Code.Version);
                var catalog = views.Catalog;
                var mine = await Task.Run(() =>
                {
                    using var disk = json is null ? UnicompFolder.OpenAsZip(folder) : null;
                    var assembly = json is null ? UnicompFile.Load(disk!) : AssemblyJson.Read(json);
                    foreach (var (name, mesh) in meshes) assembly.Mechanics.Meshes[name] = mesh;
                    foreach (var (name, bytes) in files) assembly.Mechanics.Files[name] = bytes;
                    return new ProjectSnapshot(assembly, code);
                });
                var proposal = await Task.Run(() => new ProjectMerge(ProjectSnapshot.FromZip(ProjectHistory.Read(folder, original)), mine,
                    ProjectSnapshot.FromZip(ProjectHistory.Read(folder, other)), catalog, MergeLibrary()));
                if (!Current()) throw new IOException("El documento cambió. Vuelve a iniciar la unión para revisar los cambios actuales.");
                if (!await MergeDialogAsync(proposal, mine) || !Writable()) return false;
                if (MergeWriteAsync is null) throw new InvalidOperationException("No está disponible la cola del documento.");
                var who = Me!;
                if (!await MergeWriteAsync(generation, Current, () =>
                {
                    using var backup = new MemoryStream();
                    UnicompFile.Save(backup, mine.Assembly, null, mine.Code);
                    ProjectHistory.Create(folder, backup.ToArray(), "Antes de unir", "", who, DateTimeOffset.Now, ProjectHistory.BeforeRestore);
                    UnicompFolder.Save(folder, proposal.Snapshot!.Assembly, null, proposal.Snapshot.Code);
                }, () => CodeReplaced?.Invoke()))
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

    private async Task<bool> MergeDialogAsync(ProjectMerge proposal, ProjectSnapshot? before = null)
    {
        int generation = DocumentGeneration?.Invoke() ?? 0;
        var now = before ?? throw new InvalidOperationException("Falta la instantánea anterior a la unión.");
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
