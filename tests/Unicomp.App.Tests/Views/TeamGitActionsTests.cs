// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services.Crashes;
using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Autosave;
using Unicomp.App.Services.Documents;
using Unicomp.App.Shell;
using Unicomp.App.Tests.Documents;
using Unicomp.App.Views.Team;
using Unicomp.Core.Catalog;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Views;

[CollectionDefinition("Git UI", DisableParallelization = true)]
public sealed class GitUiFixture;

[Collection("Git UI")]
public sealed class TeamGitActionsTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Correction6_recovery_buttons_release_the_UI_while_waiting_for_disk(bool restore)
    {
        using var dir = new TempDirectory();
        string folder = dir.File("recuperar.unicompdir");
        var editor = new EditorSession(new ComponentCatalog(1, []));
        var document = new DocumentSession(editor, new AutosaveStore(dir.File("autosave")));
        editor.Views.Assembly.Notes = "Antes";
        UnicompFolder.Save(folder, editor.Views.Assembly, null);
        using (var zip = UnicompFolder.OpenAsZip(folder))
            PendingBeforeMerge(folder, ProjectHistory.Create(folder, zip.ToArray(), "Antes de unir", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now));
        await document.OpenAsync(folder);
        Assert.True(await document.MergePrepareAsync(document.Generation, () => true, () =>
            UnicompFolder.Save(folder, new Assembly { Notes = "Recibido" }, null), () => { }));
        string locked = Path.Combine(folder, restore ? ".unicomp-guardar.lock" : "circuito.json");
        using var hold = new FileStream(locked, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var previous = SynchronizationContext.Current;
        var ui = new DocumentSessionTests.UiQueue();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            ContentDialog.Answer = _ => ContentDialogResult.Primary;
            var view = new TeamView(document, folder);
            view.Controls.OfType<Button>().Single(b => b.Label == (restore ? "Volver a Antes de unir" : "Recargar desde disco")).Click();
            bool responsive = false;
            ui.Post(_ => { responsive = true; hold.Dispose(); }, null);
            // La recarga espera al disco en el trabajador; la interfaz sigue procesando mientras tanto.
            ui.RunWhile(() => document.DiskStale);
            var done = document.DrainAsync(TimeSpan.FromSeconds(10));
            ui.RunUntil(done);
            Assert.True(await done);
            Assert.True(responsive);
            Assert.False(document.DiskStale);
            Assert.Equal(restore ? "Antes" : "Recibido", document.Editor.Views.Assembly.Notes);
            Assert.Empty(view.Errors);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); ContentDialog.Answer = null; }
    }

    [Theory]
    [InlineData("Compartir en GitHub")]
    [InlineData("Enviar mis cambios")]
    [InlineData("Traer cambios")]
    [InlineData("Crear rama")]
    [InlineData("Revisar unión pendiente")]
    [InlineData("Comprobar al abrir")]
    [InlineData("Unir con lo de ahora")]
    [InlineData("Aceptar unión pendiente")]
    [InlineData("Aceptar unión local")]
    public async Task Correction6_each_real_panel_action_prepares_off_UI_and_keeps_pumping(string label)
    {
        using var dir = new TempDirectory();
        string folder = dir.File("proyecto.unicompdir");
        var editor = new EditorSession(new ComponentCatalog(1, []));
        var document = new DocumentSession(editor, new AutosaveStore(dir.File("autosave")));
        UnicompFolder.Save(folder, editor.Views.Assembly, null);
        File.AppendAllText(Path.Combine(folder, ".gitignore"), GitMerge.PendingFolder + "/\n");
        var git = new ProjectGit(folder);
        git.Run("init", "-b", "main").RequireSuccess();
        git.Run("config", "user.name", "Ana").RequireSuccess();
        git.Run("config", "user.email", "prueba@example.invalid").RequireSuccess();
        git.Run("config", "commit.gpgsign", "false").RequireSuccess();
        git.Run("add", "--all").RequireSuccess();
        git.Run("commit", "-m", "Base").RequireSuccess();
        string remote = dir.File("remoto.git");
        git.Run("clone", "--bare", "--", folder, remote).RequireSuccess();
        git.Run("remote", "add", "origin", new Uri(remote + Path.DirectorySeparatorChar).AbsoluteUri).RequireSuccess();
        if (label is "Revisar unión pendiente" or "Comprobar al abrir" or "Aceptar unión pendiente")
            _ = new GitMerge(git, editor.Views.Catalog).Pull();
        using (var zip = UnicompFolder.OpenAsZip(folder, acceptDisk: true))
            for (int i = 0; i < 2; i++) ProjectHistory.Create(folder, zip.ToArray(), "Versión", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now);
        await document.OpenAsync(folder, acceptDisk: true);
        var previous = SynchronizationContext.Current;
        var ui = new DocumentSessionTests.UiQueue();
        var faults = new List<Exception>();
        using var pulse = new ManualResetEventSlim();
        bool prepared = false, worker = true, responsive = false;
        var reporter = UiTask.Reporter;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            UiTask.Reporter = (error, _) => { lock (faults) faults.Add(error); };
            EditorServices.Preparing = () =>
            {
                prepared = true;
                worker &= !ReferenceEquals(ui, SynchronizationContext.Current);
                pulse.Reset();
                ui.Post(_ => { responsive = true; pulse.Set(); }, null);
                if (!pulse.Wait(TimeSpan.FromSeconds(3))) throw new IOException("La preparación bloqueó la interfaz.");
            };
            ContentDialog.Answer = dialog => dialog.Title == "Compartir en GitHub" || label.StartsWith("Aceptar unión", StringComparison.Ordinal)
                ? ContentDialogResult.Primary : ContentDialogResult.None;
            var view = new TeamView(document, folder) { WorkStarting = EditorServices.Preparing };
            ui.RunWhile(() => view.Controls.OfType<ComboBox>().Last().Items.Count < 2);
            foreach (var input in view.Controls.OfType<TextBox>())
                if (input.Header.StartsWith("Repositorio", StringComparison.Ordinal)) input.Text = new Uri(remote + Path.DirectorySeparatorChar).AbsoluteUri;
                else if (input.Header.StartsWith("Rama", StringComparison.Ordinal)) input.Text = "persona";
            if (label == "Comprobar al abrir") view.CheckGitConflicts();
            else view.Controls.OfType<Button>().Single(b => b.Label == (label switch
            {
                "Aceptar unión pendiente" => "Revisar unión pendiente",
                "Aceptar unión local" => "Unir con lo de ahora",
                _ => label,
            })).Click();
            var finished = view.DrainAsync();
            ui.RunUntil(finished);
            Assert.True(await finished);
            Assert.Empty(faults);
            Assert.True(prepared);
            Assert.True(worker, label + " preparó Git en la interfaz");
            Assert.True(responsive);
            Assert.Empty(view.Errors);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            EditorServices.Preparing = null;
            ContentDialog.Answer = null;
            UiTask.Reporter = reporter;
            foreach (string file in Directory.EnumerateFiles(dir.File(""), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    private static (TempDirectory Dir, string Folder, DocumentSession Document) Project(string name, string notes)
    {
        var dir = new TempDirectory();
        string folder = dir.File(name);
        var editor = new EditorSession(new ComponentCatalog(1, []));
        var document = new DocumentSession(editor, new AutosaveStore(dir.File("autosave")));
        editor.Views.Assembly.Notes = notes;
        UnicompFolder.Save(folder, editor.Views.Assembly, null);
        return (dir, folder, document);
    }

    // Corre el cuerpo con la cola de la interfaz de las pruebas, que se bombea mientras el cuerpo espera.
    private static async Task RunOnUi(Func<DocumentSessionTests.UiQueue, Task> body)
    {
        var previous = SynchronizationContext.Current;
        var ui = new DocumentSessionTests.UiQueue();
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            var task = body(ui);
            ui.RunUntil(task);
            await task;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
            ContentDialog.Answer = null;
        }
    }

    private static void Click(TeamView view, string label) => view.Controls.OfType<Button>().Single(b => b.Label == label).Click();

    /// <summary>Revisión de c71c118 (1): comprobar al abrir un proyecto sin Git ni unión no marca ni recarga (Recuperar sigue valiendo).</summary>
    [Fact]
    public async Task Review7_checking_on_open_without_a_pending_review_touches_nothing()
    {
        var (dir, folder, document) = Project("sin-git.unicompdir", "Abierto");
        using var temp = dir;
        await document.OpenAsync(folder);
        var views = document.Editor.Views;
        int generation = document.Generation;
        await RunOnUi(async _ =>
        {
            var view = new TeamView(document, folder);
            view.CheckGitConflicts();
            Assert.True(await view.DrainAsync());
            Assert.True(await document.DrainAsync(TimeSpan.FromSeconds(10)));
            Assert.Empty(view.Errors);
        });
        Assert.False(document.DiskStale);
        Assert.Same(views, document.Editor.Views);
        Assert.Equal(generation, document.Generation);
    }

    /// <summary>Revisión de c71c118 (2): volver a «Antes de unir» solo se ofrece desfasado, pregunta y deja lo de ahora en Historial.</summary>
    [Fact]
    public async Task Review7_going_back_before_the_merge_asks_and_keeps_what_was_there()
    {
        var (dir, folder, document) = Project("volver.unicompdir", "Antes");
        using var temp = dir;
        using (var zip = UnicompFolder.OpenAsZip(folder))
            PendingBeforeMerge(folder, ProjectHistory.Create(folder, zip.ToArray(), "Antes de unir", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now));
        await document.OpenAsync(folder);
        await RunOnUi(_ =>
        {
            Assert.DoesNotContain(new TeamView(document, folder).Controls.OfType<Button>(), b => b.Label == "Volver a Antes de unir");
            return Task.CompletedTask;
        });
        Assert.True(await document.MergePrepareAsync(document.Generation, () => true, () =>
            UnicompFolder.Save(folder, new Assembly { Notes = "Recibido" }, null), () => { }));
        string? asked = null;
        await RunOnUi(ui =>
        {
            ContentDialog.Answer = d => { asked = d.Title; return ContentDialogResult.None; };
            Click(new TeamView(document, folder), "Volver a Antes de unir");
            ui.RunWhile(() => asked is null);
            return document.DrainAsync(TimeSpan.FromSeconds(10));
        });
        Assert.Equal("Volver a «Antes de unir»", asked);
        Assert.True(document.DiskStale);
        Assert.Equal("Recibido", UnicompFolder.Load(folder).Notes);
        await RunOnUi(ui =>
        {
            ContentDialog.Answer = _ => ContentDialogResult.Primary;
            Click(new TeamView(document, folder), "Volver a Antes de unir");
            ui.RunWhile(() => document.DiskStale);
            return document.DrainAsync(TimeSpan.FromSeconds(10));
        });
        Assert.False(document.DiskStale);
        Assert.Equal("Antes", UnicompFolder.Load(folder).Notes);
        var kept = Assert.Single(ProjectHistory.List(folder), v => v.Name == "Antes de volver a Antes de unir");
        Assert.Equal("Recibido", ProjectSnapshot.FromZip(ProjectHistory.Read(folder, kept.Number)).Assembly.Notes);
    }

    /// <summary>Revisión de c71c118 (4): recargar con cambios sin guardar pregunta; cancelar los conserva.</summary>
    [Fact]
    public async Task Review7_reloading_with_unsaved_changes_asks_first()
    {
        var (dir, folder, document) = Project("recargar.unicompdir", "Disco");
        using var temp = dir;
        await document.OpenAsync(folder);
        document.Editor.Views.SetInfo(notes: "Sin guardar");
        var views = document.Editor.Views;
        string? asked = null;
        await RunOnUi(ui =>
        {
            ContentDialog.Answer = d => { asked = d.Title; return ContentDialogResult.None; };
            Click(new TeamView(document, folder), "Recargar desde disco");
            ui.RunWhile(() => asked is null && ReferenceEquals(views, document.Editor.Views));
            return document.DrainAsync(TimeSpan.FromSeconds(10));
        });
        Assert.Equal("Recargar desde disco", asked);
        Assert.Same(views, document.Editor.Views);
        Assert.True(document.HasChanges);
    }

    /// <summary>
    /// Revisión de c71c118 (5): con una unión de Git pendiente, recargar enseña el árbol provisional pero no deja guardarlo encima
    /// (podría traer nombres repetidos y perder la identidad de los enlaces); solo aceptar o volver lo desbloquean.
    /// </summary>
    [Fact]
    public async Task Review7_reloading_a_pending_git_review_keeps_saving_blocked()
    {
        var (dir, folder, document) = Project("pendiente.unicompdir", "Base");
        using var temp = dir;
        File.AppendAllText(Path.Combine(folder, ".gitignore"), GitMerge.PendingFolder + "/\n");
        var git = new ProjectGit(folder);
        git.Run("init", "-b", "main").RequireSuccess();
        git.Run("config", "user.name", "Ana").RequireSuccess();
        git.Run("config", "user.email", "prueba@example.invalid").RequireSuccess();
        git.Run("config", "commit.gpgsign", "false").RequireSuccess();
        git.Run("add", "--all").RequireSuccess();
        git.Run("commit", "-m", "Base").RequireSuccess();
        string remote = dir.File("remoto.git");
        git.Run("clone", "--bare", "--", folder, remote).RequireSuccess();
        git.Run("remote", "add", "origin", new Uri(remote + Path.DirectorySeparatorChar).AbsoluteUri).RequireSuccess();
        await document.OpenAsync(folder, acceptDisk: true);
        try
        {
            Assert.True(await document.MergePrepareAsync(document.Generation, () => true,
                () => _ = new GitMerge(git, document.Editor.Views.Catalog).Pull(), () => { }));
            int generation = document.Generation;
            await RunOnUi(ui =>
            {
                Click(new TeamView(document, folder), "Recargar desde disco");
                ui.RunWhile(() => document.Generation == generation);
                ui.RunWhile(() => !document.DiskStale);
                return document.DrainAsync(TimeSpan.FromSeconds(10));
            });
            Assert.NotEqual(generation, document.Generation);
            Assert.True(document.DiskStale);
            Assert.Equal(SaveOutcome.Blocked, await document.SaveAsync(folder, document.Editor.Views, () => Task.FromResult<byte[]?>(null)));
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(dir.File(""), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    private static ProjectGit PendingRepository(TempDirectory dir, string folder)
    {
        File.AppendAllText(Path.Combine(folder, ".gitignore"), GitMerge.PendingFolder + "/\n");
        var git = new ProjectGit(folder);
        git.Run("init", "-b", "main").RequireSuccess();
        git.Run("config", "user.name", "Ana").RequireSuccess();
        git.Run("config", "user.email", "prueba@example.invalid").RequireSuccess();
        git.Run("config", "commit.gpgsign", "false").RequireSuccess();
        git.Run("add", "--all").RequireSuccess();
        git.Run("commit", "-m", "Base").RequireSuccess();
        string remote = dir.File("remoto.git");
        git.Run("clone", "--bare", "--", folder, remote).RequireSuccess();
        git.Run("remote", "add", "origin", new Uri(remote + Path.DirectorySeparatorChar).AbsoluteUri).RequireSuccess();
        return git;
    }

    private static void Writable(TempDirectory dir)
    {
        foreach (string file in Directory.EnumerateFiles(dir.File(""), "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
    }

    /// <summary>Segunda revisión del cierre (3): en solo lectura no se hace Git, pero una unión pendiente deja el documento desfasado igual.</summary>
    [Fact]
    public async Task Review8_checking_on_open_read_only_still_marks_a_pending_review()
    {
        var (dir, folder, document) = Project("solo-lectura.unicompdir", "Base");
        using var temp = dir;
        var git = PendingRepository(dir, folder);
        try
        {
            _ = new GitMerge(git, document.Editor.Views.Catalog).Pull();
            await document.OpenAsync(folder, acceptDisk: true);
            await RunOnUi(async _ =>
            {
                var view = new TeamView(document, folder) { CanWrite = false };
                view.CheckGitConflicts();
                Assert.True(await view.DrainAsync());
            });
            Assert.True(document.DiskStale);
        }
        finally { Writable(dir); }
    }

    /// <summary>Segunda revisión del cierre (2): «Recargar» pulsado mientras Git trabaja espera a que acabe, y no desbloquea una unión pendiente.</summary>
    [Fact]
    public async Task Review8_reload_pressed_during_git_waits_for_it()
    {
        var (dir, folder, document) = Project("durante.unicompdir", "Base");
        using var temp = dir;
        _ = PendingRepository(dir, folder);
        try
        {
            await document.OpenAsync(folder, acceptDisk: true);
            using var gate = new ManualResetEventSlim();
            await RunOnUi(async ui =>
            {
                ContentDialog.Answer = _ => ContentDialogResult.None;
                var view = new TeamView(document, folder) { WorkStarting = () => gate.Wait(TimeSpan.FromSeconds(20)) };
                Click(view, "Traer cambios");
                ui.RunWhile(() => !document.DiskStale);
                Click(view, "Recargar desde disco");
                var wait = System.Diagnostics.Stopwatch.StartNew();
                ui.RunWhile(() => wait.ElapsedMilliseconds < 400);
                gate.Set();
                Assert.True(await view.DrainAsync());
                Assert.True(await document.DrainAsync(TimeSpan.FromSeconds(20)));
            });
            Assert.True(document.DiskStale);
        }
        finally { Writable(dir); }
    }

    // Lo que deja una unión de Git al empezar: el número de su copia «Antes de unir».
    private static void PendingBeforeMerge(string folder, ProjectVersion version)
    {
        Directory.CreateDirectory(Path.Combine(folder, GitMerge.PendingFolder));
        File.WriteAllText(Path.Combine(folder, GitMerge.PendingFolder, GitMerge.BeforeMergeFile), version.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.WriteAllBytes(Path.Combine(folder, GitMerge.PendingFolder, "suyo.unicomp"), []);
    }

    /// <summary>Tercera revisión del cierre (1): sin unión de Git pendiente, «Volver» no restaura una «Antes de unir» vieja del Historial.</summary>
    [Fact]
    public async Task Review9_going_back_without_a_pending_merge_restores_nothing()
    {
        var (dir, folder, document) = Project("vieja.unicompdir", "Viejo");
        using var temp = dir;
        using (var zip = UnicompFolder.OpenAsZip(folder))
            ProjectHistory.Create(folder, zip.ToArray(), "Antes de unir", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now);
        UnicompFolder.Save(folder, new Assembly { Notes = "Ahora" }, null);
        await document.OpenAsync(folder);
        // Un «Traer cambios» que falló antes de unir (sin red): marcado, sin unión.
        await Assert.ThrowsAsync<IOException>(() => document.MergePrepareAsync(document.Generation, () => true, () => throw new IOException("sin red"), () => { }));
        Assert.True(document.DiskStale);
        TeamView? view = null;
        await RunOnUi(ui =>
        {
            ContentDialog.Answer = _ => ContentDialogResult.Primary;
            view = new TeamView(document, folder);
            Click(view, "Volver a Antes de unir");
            ui.RunWhile(() => view.Errors.Count == 0);
            return document.DrainAsync(TimeSpan.FromSeconds(10));
        });
        Assert.NotEmpty(view!.Errors);
        Assert.Equal("Ahora", UnicompFolder.Load(folder).Notes);
        Assert.True(document.DiskStale);
    }

    /// <summary>
    /// Tercera revisión del cierre (3): una acción de Git pulsada mientras otra trabaja no se traga en silencio. Enviar recarga (otra
    /// generación), así que «Crear rama», pedida sobre el documento de antes, no se hace y se avisa.
    /// </summary>
    [Fact]
    public async Task Review9_a_git_action_pressed_during_another_one_is_not_swallowed()
    {
        var (dir, folder, document) = Project("dos.unicompdir", "Base");
        using var temp = dir;
        var git = PendingRepository(dir, folder);
        try
        {
            await document.OpenAsync(folder, acceptDisk: true);
            using var gate = new ManualResetEventSlim();
            await RunOnUi(async ui =>
            {
                var view = new TeamView(document, folder) { WorkStarting = () => gate.Wait(TimeSpan.FromSeconds(20)) };
                foreach (var input in view.Controls.OfType<TextBox>())
                    if (input.Header.StartsWith("Rama", StringComparison.Ordinal)) input.Text = "persona";
                Click(view, "Enviar mis cambios");
                ui.RunWhile(() => !document.DiskStale);
                Click(view, "Crear rama");
                gate.Set();
                Assert.True(await view.DrainAsync());
                Assert.True(await document.DrainAsync(TimeSpan.FromSeconds(20)));
                Assert.Contains(view.Errors, e => e.StartsWith("No se ejecutó Git", StringComparison.Ordinal));
            });
            Assert.NotEqual(0, git.Run("rev-parse", "--verify", "persona").ExitCode);
        }
        finally { Writable(dir); }
    }

    /// <summary>Cuarta revisión del cierre (1): el número de una unión ya aceptada no vale para «Volver» (queda sin unión pendiente).</summary>
    [Fact]
    public async Task Review10_a_leftover_number_from_an_accepted_merge_restores_nothing()
    {
        var (dir, folder, document) = Project("aceptada.unicompdir", "Viejo");
        using var temp = dir;
        using (var zip = UnicompFolder.OpenAsZip(folder))
        {
            var old = ProjectHistory.Create(folder, zip.ToArray(), "Antes de unir", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now);
            Directory.CreateDirectory(Path.Combine(folder, GitMerge.PendingFolder));
            File.WriteAllText(Path.Combine(folder, GitMerge.PendingFolder, GitMerge.BeforeMergeFile), old.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        UnicompFolder.Save(folder, new Assembly { Notes = "Ahora" }, null);
        await document.OpenAsync(folder);
        await Assert.ThrowsAsync<IOException>(() => document.MergePrepareAsync(document.Generation, () => true, () => throw new IOException("sin red"), () => { }));
        TeamView? view = null;
        await RunOnUi(ui =>
        {
            ContentDialog.Answer = _ => ContentDialogResult.Primary;
            view = new TeamView(document, folder);
            Click(view, "Volver a Antes de unir");
            ui.RunWhile(() => view.Errors.Count == 0);
            return document.DrainAsync(TimeSpan.FromSeconds(10));
        });
        Assert.NotEmpty(view!.Errors);
        Assert.Equal("Ahora", UnicompFolder.Load(folder).Notes);
    }

    /// <summary>Cuarta revisión del cierre (2): reabrir mientras la comprobación anterior espera vuelve a comprobar el documento nuevo.</summary>
    [Fact]
    public async Task Review10_reopening_while_the_previous_check_waits_checks_again()
    {
        var (dir, folder, document) = Project("reabrir.unicompdir", "Base");
        using var temp = dir;
        var git = PendingRepository(dir, folder);
        try
        {
            _ = new GitMerge(git, document.Editor.Views.Catalog).Pull();
            await document.OpenAsync(folder, acceptDisk: true);
            await RunOnUi(async ui =>
            {
                // Sin respuesta: el diálogo de la primera comprobación se queda abierto (la persona aún no eligió).
                ContentDialog.Answer = null;
                var view = new TeamView(document, folder);
                view.CheckGitConflicts();
                ui.RunWhile(() => ContentDialog.Active is null && view.Errors.Count == 0);
                Assert.Empty(view.Errors);
                Assert.NotNull(ContentDialog.Active);
                Assert.True(await document.OpenAsync(folder, acceptDisk: true));
                Assert.False(document.DiskStale);
                view.CheckGitConflicts();
                // La persona cierra el primero con «Revisar después»; el de la segunda comprobación, igual.
                var first = ContentDialog.Active!;
                ContentDialog.Answer = _ => ContentDialogResult.None;
                first.Finish(ContentDialogResult.None);
                Assert.True(await view.DrainAsync());
            });
            Assert.True(document.DiskStale);
        }
        finally { Writable(dir); }
    }
}
