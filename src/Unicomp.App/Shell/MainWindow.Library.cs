// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services.Crashes;
using Rodaje.Packages;
using Rodaje.Packages.Download;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Shell;

internal sealed partial class MainWindow
{
    private void OpenLibrary()
    {
        var body = new StackPanel { Spacing = 12, Padding = new Thickness(24) };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = "Instala archivos .paquete o consulta las actualizaciones firmadas." };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var install = new Button { Content = "Instalar desde archivo…" };
        var refresh = new Button { Content = "Buscar actualizaciones" };
        actions.Children.Add(install); actions.Children.Add(refresh);
        body.Children.Add(actions); body.Children.Add(status);
        var rows = new StackPanel { Spacing = 8 };
        body.Children.Add(rows);
        var client = new LibraryPackages(EditorServices.LibraryLocations);
        void Fill()
        {
            rows.Children.Clear();
            var library = EditorServices.LoadLibrary();
            foreach (var package in library.Scan.Packages)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                row.Children.Add(new TextBlock { Text = $"{package.Manifest.Name} · {package.Manifest.Version} · {package.Manifest.License} · {package.Origin}", VerticalAlignment = VerticalAlignment.Center });
                if (package.CanUninstall)
                {
                    var remove = new Button { Content = "Desinstalar" };
                    remove.Click += (_, _) => Run(async () =>
                    {
                        await Task.Run(() => client.Installer.Uninstall(package.Id));
                        status.Text = "Desinstalado. El montaje abierto conserva sus definiciones de respaldo.";
                        ReloadLibrary(); Fill();
                    });
                    row.Children.Add(remove);
                }
                if (package.Origin == PackageOrigin.Own)
                {
                    var export = new Button { Content = "Exportar como paquete…" };
                    export.Click += (_, _) => Run(async () =>
                    {
                        if (await PickSaveAsync("Paquete de Unicomp", ".paquete", package.Id) is { } path)
                        {
                            await Task.Run(() => OwnParts.Export(package.Directory, path));
                            status.Text = "Paquete exportado.";
                        }
                    });
                    row.Children.Add(export);
                }
                rows.Children.Add(row);
            }
            if (library.Errors.Count > 0) status.Text = string.Join(Environment.NewLine, library.Errors);
        }
        void Run(Func<Task> action) => UiTask.Run(Guard(action));
        async Task Guard(Func<Task> action)
        {
            install.IsEnabled = refresh.IsEnabled = false;
            try { await action(); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or PackageInstallException or PackageDownloadException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { status.Text = ex.Message; }
            finally { install.IsEnabled = refresh.IsEnabled = true; }
        }
        install.Click += (_, _) => Run(async () =>
        {
            if (await PickOpenAsync(".paquete") is not { } path) return;
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Origen desconocido",
                Content = "Este archivo no está firmado por el catálogo de Unicomp. Instálalo solo si conoces a su autor.",
                PrimaryButtonText = "Instalar", CloseButtonText = "Cancelar", DefaultButton = ContentDialogButton.Close };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            var result = await Task.Run(() => client.InstallFile(path));
            ReloadLibrary(); Fill();
            status.Text = $"Instalado {result.Package.Manifest.Name}. El montaje abierto conserva sus definiciones.";
        });
        refresh.Click += (_, _) => Run(async () =>
        {
            using var http = new HttpClient();
            using var downloader = CreateLibraryDownloader(http);
            if (!downloader.IsAvailable)
            {
                status.Text = "El catálogo oficial todavía no tiene una clave configurada. Puedes instalar desde archivo.";
                return;
            }
            var index = await downloader.GetIndexAsync(refresh: true);
            foreach (var group in index.Entries.Where(e => e.Kind == IndexEntryKind.Content && e.Size <= LibraryPackages.MaxBytes).GroupBy(e => e.Id))
            {
                var entry = group.MaxBy(e => e.Version)!;
                var button = new Button { Content = $"Instalar / actualizar {entry.Id} · {entry.Version}" };
                button.Click += (_, _) => Run(async () =>
                {
                    using var downloadHttp = new HttpClient();
                    using var download = CreateLibraryDownloader(downloadHttp);
                    await client.InstallAsync(download, entry.Id, new Progress<double>(v => status.Text = $"Descargando {entry.Id}: {v:P0}"));
                    ReloadLibrary(); Fill();
                    status.Text = "Instalado. Las piezas ya usadas mantienen su definición de respaldo.";
                });
                rows.Children.Add(button);
            }
            status.Text = "Índice firmado comprobado.";
        });
        Fill();
        OpenPage("Complementos", new ScrollViewer { Content = body });
    }

    private static GitHubReleaseDownloader CreateLibraryDownloader(HttpClient http) => new(new GitHubReleaseOptions
    {
        IndexUrl = new Uri("https://github.com/Dathinel/unicomp-catalogo/releases/latest/download/indice.json"),
        PublicKey = Environment.GetEnvironmentVariable("UNICOMP_CATALOGO_CLAVE_PUBLICA"),
        DownloadFolder = Path.Combine(Services.AppDataPaths.Root, "complementos", "descargas"),
        AppVersion = PackageVersion.Parse("0.1.0"),
    }, http);

    private void ReloadLibrary()
    {
        if (Session is not { } session || _services is null) return;
        var library = EditorServices.LoadLibrary();
        session.RefreshLibrary(WithComponentPackages(library.Catalog));
        if (library.Errors.Count > 0) Notify(Rodaje.App.Services.NotificationSeverity.Warning, "Biblioteca", string.Join(Environment.NewLine, library.Errors));
        Catalog.Attach(_services);
        Refresh();
    }

    private async Task SaveOwnPartAsync()
    {
        if (Session is not { } session || session.Part.Definition is not { } part)
        {
            Hint("Abre una pieza modelada para guardarla en tu biblioteca."); return;
        }
        var name = new TextBox { Header = "Identificador", Text = "mi-" + PackageLibrary.ToIdentifier(part.Name) };
        var author = new TextBox { Header = "Autor (opcional)", Text = "" };
        var license = new ComboBox { Header = "Licencia", SelectedIndex = 0 };
        foreach (string value in new[] { "CC-BY-4.0", "CC0-1.0", "CC-BY-SA-4.0" }) license.Items.Add(value);
        license.SelectedIndex = 0;
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.Add(name); fields.Children.Add(author); fields.Children.Add(license);
        var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = "Guardar en mi biblioteca", Content = fields,
            PrimaryButtonText = "Guardar", CloseButtonText = "Cancelar" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        try
        {
            part = part.Clone();
            var context = session.Part.Context(part);
            var result = await session.Part.Service.RegenerateAsync(part, context);
            if (result.Blocks || result.Body is null) { Hint("Corrige los errores de la pieza antes de guardarla."); return; }
            var mesh = session.Part.Service.Mesh(part.Id, result.Body);
            var brep = session.Part.Service.Use(part.Id, k => k.SaveBrep(result.Body.Shape));
            byte[] thumbnail;
            var bounds = session.Part.Service.Use(part.Id, k => k.Bounds(result.Body.Shape));
            Directory.CreateDirectory(EditorServices.LibraryLocations.Own);
            string preview = Path.Combine(EditorServices.LibraryLocations.Own, ".vista-" + Guid.NewGuid().ToString("N") + ".glb");
            try
            {
                byte[] glb = GlbWriter.Write(part.Detail?.Combine(mesh) ?? mesh, part.Surface?.Resolve(session.Views.Assembly.Mechanics.Files));
                File.WriteAllBytes(preview, glb);
                var definition = new ComponentDefinition("vista-" + Guid.NewGuid().ToString("N"), part.Name, "propios", "P", [], new(ElectricalModel.None), new(SymbolKind.Module))
                {
                    File = preview, SizeMm = [(float)bounds.Size.X, (float)bounds.Size.Y, (float)bounds.Size.Z],
                    MinMm = [(float)bounds.Min.X, (float)bounds.Min.Y, (float)bounds.Min.Z],
                };
                thumbnail = Services.Thumbnails.PngWriter.Encode(Canvas.Assembly.RenderComponent(definition, 256, Services.Thumbnails.GlbHash.Of(glb)), 256, 256);
            }
            finally { if (File.Exists(preview)) File.Delete(preview); }
            OwnParts.Save(EditorServices.LibraryLocations.Own, name.Text, part, mesh, brep, thumbnail, author.Text, (string)license.SelectedItem, context: context);
            ReloadLibrary();
            Hint("Pieza guardada en Mis piezas. Puedes exportarla desde Complementos.");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or Core.Cad.Kernel.KernelException or UnauthorizedAccessException)
        { Hint(ex.Message); }
    }
}
