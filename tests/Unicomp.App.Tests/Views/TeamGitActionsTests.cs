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
            ProjectHistory.Create(folder, zip.ToArray(), "Antes de unir", "", TeamIdentity.From("Ana", null, null)!, DateTimeOffset.Now);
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
            var view = new TeamView(document, folder);
            view.Controls.OfType<Button>().Single(b => b.Label == (restore ? "Volver a Antes de unir" : "Recargar desde disco")).Click();
            bool responsive = false;
            ui.Post(_ => { responsive = true; hold.Dispose(); }, null);
            var done = document.DrainAsync(TimeSpan.FromSeconds(10));
            ui.RunUntil(done);
            Assert.True(await done);
            Assert.True(responsive);
            Assert.False(document.DiskStale);
            Assert.Equal(restore ? "Antes" : "Recibido", document.Editor.Views.Assembly.Notes);
            Assert.Empty(view.Errors);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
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
}
