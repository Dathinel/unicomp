// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Services.Micros;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.Core.Code;
using Unicomp.Core.Progress;

namespace Unicomp.App.Views.Code;

/// <summary>
/// El gestor de placas y de bibliotecas sobre arduino-cli (ronda F2.5), fijar las versiones en <c>sketch.yaml</c>, avisar si lo
/// instalado no es lo fijado, y subir a la placa real por USB (F2.8).
/// </summary>
internal sealed partial class CodeView
{
    /// <summary>Las entradas del menú Proyecto de esta parte.</summary>
    private void AddManagerItems(MenuFlyout menu, MicroState c)
    {
        void Item(string text, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Gestor de bibliotecas…", () => UiRun(ShowManagerAsync(libraries: true)));
        Item("Gestor de placas…", () => UiRun(ShowManagerAsync(libraries: false)));
        Item("Fijar las versiones en sketch.yaml", () => UiRun(PinVersionsAsync()), c.Folder is not null && !_busy);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Subir a la placa real (USB)…", () => UiRun(UploadToBoardAsync()), c.Folder is not null && !_busy);
        Item(Bench?.Toolchain is { } t ? $"Cadena: {t.Describe()}" : "Cadena: no hay arduino-cli", () => { }, false);
    }

    /// <summary>Tras compilar: lo que usó la compilación contra lo fijado en <c>sketch.yaml</c> (un aviso por diferencia).</summary>
    private static List<CodeDiagnostic> VersionWarnings(string folder, string fqbn, CompileReport? report)
    {
        if (report is null || !report.Success) return [];
        var yaml = SketchYaml.Load(folder);
        var profile = yaml.Profiles.FirstOrDefault(p => p.Fqbn == fqbn) ?? yaml.Profile(null);
        string file = Path.Combine(folder, SketchYaml.FileName);
        return [.. SketchYaml.Mismatches(profile, report).Select(m => new CodeDiagnostic(file, default, null, DiagnosticSeverity.Warning, m, SketchYaml.FileName))];
    }

    private async Task PinVersionsAsync()
    {
        if (_services is not { } s || _current is not { Folder: { } folder } c || Micro(c.Reference) is not { } micro || Bench?.CliTool() is not { } cli) return;
        string fqbn = MicroBench.Fqbn(micro, s.Session.Views.Catalog.Get(micro.DefinitionId));
        SetBusy(true, null);
        (SketchProfile? Profile, CompileReport Report) result;
        try
        {
            if (!await SaveFilesAsync(c)) return;
            result = await s.Progress.RunAsync($"Fijando las versiones de {Path.GetFileName(folder)}", CompilePlans.Verify, progress => cli.PinVersionsAsync(folder, fqbn, progress, progress.Cancellation));
        }
        catch (OperationCanceledException)
        {
            s.Shell.Refresh("Fijar las versiones: cancelado.");
            return;
        }
        finally
        {
            SetBusy(false, null);
        }

        c.Report = result.Report;
        c.Extra = [];
        ShowReport(c);
        if (result.Profile is not { } p)
        {
            s.Shell.Refresh($"No se fijaron las versiones: {result.Report.Error ?? "no compiló"}");
            return;
        }

        if (CodeWorkspace.IsEmbedded(c.Firmware)) s.Session.Code.Capture(folder, c.Firmware!);
        string libs = p.Libraries.Count == 0 ? "sin bibliotecas de fuera" : string.Join(", ", p.Libraries.Select(l => l.Pinned));
        s.Shell.Refresh($"sketch.yaml: {string.Join(", ", p.Platforms.Select(x => x.Pinned))}; {libs}.");
    }

    // ---- Gestor ----

    private async Task ShowManagerAsync(bool libraries)
    {
        if (_services is not { } s || XamlRoot is null) return;
        if (Bench?.CliTool() is not { } cli)
        {
            s.Shell.Notify(Rodaje.App.Services.NotificationSeverity.Warning, "Falta arduino-cli", "Instala el Arduino IDE 2 (lo trae dentro) o indica dónde está en Preferencias › Micros y física.");
            return;
        }

        var search = new TextBox { PlaceholderText = libraries ? "Buscar bibliotecas (RF24, DHT, Servo…)" : "Buscar placas (esp32, avr…)", MinWidth = 380 };
        var installedOnly = new CheckBox { Content = "Solo instaladas", IsChecked = true };
        var list = new StackPanel { Spacing = 6 };
        var status = new TextBlock { Foreground = ThemeResources.Brush("TextMutedBrush"), TextWrapping = TextWrapping.Wrap };
        var update = new Button { Content = "Actualizar índices" };
        ToolTipService.SetToolTip(update, "Baja de internet la lista de placas y de bibliotecas (arduino-cli update)");
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(search);
        header.Children.Add(installedOnly);
        header.Children.Add(update);
        var panel = new StackPanel { Spacing = 8, MinWidth = 640 };
        // El avance de instalar, quitar y actualizar (diseno-progreso.md): dentro del diálogo, que tapa el InfoBar de la ventana.
        var bar = new ProgressBar { Maximum = 1, MinWidth = 360, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var progressLine = new TextBlock { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Foreground = ThemeResources.Brush("TextMutedBrush") };
        var cancel = new Button { Content = "Cancelar", Visibility = Visibility.Collapsed };
        var progressRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        progressRow.Children.Add(bar);
        progressRow.Children.Add(cancel);
        panel.Children.Add(header);
        panel.Children.Add(status);
        panel.Children.Add(progressRow);
        panel.Children.Add(progressLine);
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 420 });
        async Task<CliOutcome> Run(string title, IReadOnlyList<ProgressPhase> plan, Func<IOperationReporter, Task<CliOutcome>> work)
        {
            try
            {
                return await s.Progress.RunInDialogAsync(title, plan, bar, progressLine, cancel, work, outcome => outcome.Ok);
            }
            catch (OperationCanceledException)
            {
                return new CliOutcome(false, "cancelado", "");
            }
        }

        var dialog = new ContentDialog
        {
            Title = libraries ? "Gestor de bibliotecas" : "Gestor de placas",
            Content = panel,
            CloseButtonText = "Cerrar",
            XamlRoot = XamlRoot,
        };
        AutomationName(search, dialog.Title as string ?? "");
        int generation = 0;

        async Task Load()
        {
            int mine = ++generation;
            status.Text = "Buscando…";
            list.Children.Clear();
            string q = search.Text.Trim();
            if (libraries)
            {
                var installed = await cli.InstalledLibrariesAsync();
                IReadOnlyList<LibraryInfo> found = installedOnly.IsChecked == true || q.Length == 0
                    ? [.. installed.Where(l => q.Length == 0 || l.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || l.Sentence.Contains(q, StringComparison.OrdinalIgnoreCase))]
                    : await cli.SearchLibrariesAsync(q);
                if (mine != generation) return;
                foreach (var lib in found.Take(80))
                {
                    var mineInstalled = installed.FirstOrDefault(i => i.Name == lib.Name);
                    list.Children.Add(LibraryRow(cli, lib with { Installed = mineInstalled?.Installed ?? lib.Installed, Location = mineInstalled?.Location ?? lib.Location }, () => UiRun(Load()), status, Run));
                }

                status.Text = found.Count == 0 ? (q.Length == 0 ? "No hay bibliotecas instaladas." : "Nada con ese nombre en el índice (¿«Actualizar índices»?).")
                    : $"{found.Count} bibliotecas{(found.Count > 80 ? " (se enseñan 80: afina la búsqueda)" : "")}.";
            }
            else
            {
                var installed = await cli.InstalledPlatformsAsync();
                IReadOnlyList<PlatformInfo> found = installedOnly.IsChecked == true ? [.. installed.Where(p => q.Length == 0 || p.Id.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(q, StringComparison.OrdinalIgnoreCase))]
                    : await cli.SearchPlatformsAsync(q);
                if (mine != generation) return;
                foreach (var row in FirmwareRows(() => UiRun(Load()), status, Run)) list.Children.Add(row);
                foreach (var p in found)
                    list.Children.Add(PlatformRow(cli, p with { Installed = installed.FirstOrDefault(i => i.Id == p.Id)?.Installed ?? p.Installed }, () => UiRun(Load()), status, Run));
                status.Text = found.Count == 0 ? "Nada con ese nombre." : $"{found.Count} plataformas.";
            }
        }

        var debounce = Shell.UiTimers.Create(DispatcherQueue);
        debounce.Interval = TimeSpan.FromMilliseconds(400);
        debounce.IsRepeating = false;
        debounce.Tick += Shell.UiTimers.Guarded(() => UiRun(Load()));
        search.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        installedOnly.Click += (_, _) => UiRun(Load());
        update.Click += async (_, _) =>
        {
            status.Text = "Bajando los índices…";
            var r = await Run("Actualizando los índices", ManagerPlans.Update, progress => cli.UpdateIndexesAsync(progress, progress.Cancellation));
            status.Text = r.Ok ? r.Message : $"No se pudieron bajar: {r.Message}";
            if (r.Ok) await Load();
        };
        UiRun(Load());
        await DialogGate.ShowAsync(dialog);
        debounce.Stop();
        _installedBoards = null; // lo instalado pudo cambiar: la lista de placas se vuelve a pedir
    }

    private delegate Task<CliOutcome> RunOperation(string title, IReadOnlyList<ProgressPhase> plan, Func<IOperationReporter, Task<CliOutcome>> work);

    private static Grid LibraryRow(ArduinoCli cli, LibraryInfo lib, Action reload, TextBlock status, RunOperation run)
    {
        var versions = new ComboBox { MinWidth = 110 };
        var all = lib.Versions.Count > 0 ? lib.Versions : [.. new[] { lib.Latest, lib.Installed }.OfType<string>().Distinct()];
        foreach (string v in all.Reverse()) versions.Items.Add(v);
        versions.SelectedItem = lib.Installed ?? lib.Latest ?? (all.Count > 0 ? all[^1] : null);
        AutomationName(versions, $"Versión de {lib.Name}");
        bool builtIn = lib.Location is "platform" or "ide_builtin" or "ref-platform";
        var install = new Button { Content = lib.Installed is null ? "Instalar" : "Instalar esta versión", IsEnabled = !builtIn };
        var remove = new Button { Content = "Quitar", IsEnabled = lib.Installed is not null && !builtIn };
        install.Click += async (_, _) =>
        {
            install.IsEnabled = false;
            status.Text = $"Instalando {ArduinoCli.Spec(lib.Name, versions.SelectedItem as string)}…";
            var r = await run($"Instalando {lib.Name}", ManagerPlans.Install, progress => cli.InstallLibraryAsync(lib.Name, versions.SelectedItem as string, progress, progress.Cancellation));
            status.Text = r.Ok ? r.Message : $"No se instaló: {r.Message}";
            reload();
        };
        remove.Click += async (_, _) =>
        {
            remove.IsEnabled = false;
            var r = await run($"Quitando {lib.Name}", ManagerPlans.Uninstall, progress => cli.UninstallLibraryAsync(lib.Name, progress, progress.Cancellation));
            status.Text = r.Ok ? r.Message : $"No se quitó: {r.Message}";
            reload();
        };
        string state = lib.Installed is null ? "" : builtIn ? $"  ·  {lib.Installed} (viene con la plataforma)" : $"  ·  instalada {lib.Installed}{(lib.UpdateAvailable ? $", hay {lib.Latest}" : "")}";
        return Row($"{lib.Name}{state}", $"{lib.Author}{(lib.Author.Length > 0 ? " · " : "")}{lib.Sentence}", versions, install, remove);
    }

    private static Grid PlatformRow(ArduinoCli cli, PlatformInfo p, Action reload, TextBlock status, RunOperation run)
    {
        var versions = new ComboBox { MinWidth = 110 };
        foreach (string v in p.Versions.Reverse()) versions.Items.Add(v);
        versions.SelectedItem = p.Installed ?? p.Latest;
        AutomationName(versions, $"Versión de {p.Name}");
        var install = new Button { Content = p.Installed is null ? "Instalar" : "Instalar esta versión" };
        var remove = new Button { Content = "Quitar", IsEnabled = p.Installed is not null };
        install.Click += async (_, _) =>
        {
            install.IsEnabled = false;
            status.Text = $"Instalando {ArduinoCli.Spec(p.Id, versions.SelectedItem as string)} (el ESP32 baja cerca de 2 GB)…";
            var r = await run($"Instalando {p.Name}", ManagerPlans.Install, progress => cli.InstallPlatformAsync(p.Id, versions.SelectedItem as string, progress, progress.Cancellation));
            status.Text = r.Ok ? r.Message : $"No se instaló: {r.Message}";
            reload();
        };
        remove.Click += async (_, _) =>
        {
            remove.IsEnabled = false;
            var r = await run($"Quitando {p.Name}", ManagerPlans.Uninstall, progress => cli.UninstallPlatformAsync(p.Id, progress, progress.Cancellation));
            status.Text = r.Ok ? r.Message : $"No se quitó: {r.Message}";
            reload();
        };
        string boards = p.Boards.Count == 0 ? "" : " · " + string.Join(", ", p.Boards.Take(6)) + (p.Boards.Count > 6 ? $" y {p.Boards.Count - 6} más" : "");
        string state = p.Installed is null ? "" : $"  ·  instalada {p.Installed}{(p.UpdateAvailable ? $", hay {p.Latest}" : "")}";
        return Row($"{p.Name} ({p.Id}){state}", $"{p.Maintainer}{boards}", versions, install, remove);
    }

    private static Grid Row(string title, string detail, params FrameworkElement[] actions)
    {
        var grid = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 4, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, MaxLines = 2, Foreground = ThemeResources.Brush("TextMutedBrush") });
        grid.Children.Add(text);
        for (int i = 0; i < actions.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(actions[i], i + 1);
            grid.Children.Add(actions[i]);
        }

        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(grid, title);
        return grid;
    }

    // ---- Subir a la placa real (F2.8) ----

    private async Task UploadToBoardAsync()
    {
        if (_services is not { } s || _current is not { Folder: { } folder } c || Micro(c.Reference) is not { } micro || XamlRoot is null) return;
        if (Bench?.CliTool() is not { } cli)
        {
            s.Shell.Notify(Rodaje.App.Services.NotificationSeverity.Warning, "Falta arduino-cli", "Instala el Arduino IDE 2 o indica dónde está en Preferencias › Micros y física.");
            return;
        }

        string fqbn = MicroBench.Fqbn(micro, s.Session.Views.Catalog.Get(micro.DefinitionId));
        var ports = new ComboBox { MinWidth = 320, PlaceholderText = "Buscando placas…" };
        var refresh = new Button { Content = "Buscar otra vez" };
        // La barra de subir (diseno-progreso.md): fases de compilar, conectar, escribir y reiniciar con su porcentaje y Cancelar; «line» es la última línea de esptool.
        var bar = new ProgressBar { Maximum = 1, IsIndeterminate = false, Visibility = Visibility.Collapsed };
        var barLine = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Foreground = ThemeResources.Brush("TextMutedBrush") };
        var cancelUpload = new Button { Content = "Cancelar", Visibility = Visibility.Collapsed };
        var line = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"), FontSize = 12 };
        var boot = new TextBlock { Text = "Se queda en «Connecting…»: mantén pulsado BOOT en la placa hasta que empiece a escribir.", Foreground = ThemeResources.Brush("WarningBrush"), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(ports);
        row.Children.Add(refresh);
        var panel = new StackPanel { Spacing = 10, MinWidth = 480 };
        panel.Children.Add(new TextBlock { Text = $"Compila {Path.GetFileName(folder)} para {fqbn} y lo graba en la placa conectada por USB.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(row);
        panel.Children.Add(bar);
        panel.Children.Add(barLine);
        panel.Children.Add(cancelUpload);
        panel.Children.Add(boot);
        panel.Children.Add(line);
        AutomationName(ports, "Puerto de la placa");
        IReadOnlyList<BoardPort> found = [];
        async Task Scan()
        {
            ports.Items.Clear();
            found = await cli.PortsAsync();
            foreach (var p in found) ports.Items.Add(p.Describe());
            ports.PlaceholderText = found.Count == 0 ? "No hay ninguna placa conectada" : "Puerto";
            if (found.Count > 0) ports.SelectedIndex = Math.Max(0, found.ToList().FindIndex(p => p.Bridge is not null));
        }

        refresh.Click += (_, _) => UiRun(Scan());
        var dialog = new ContentDialog { Title = "Subir a la placa real", Content = panel, PrimaryButtonText = "Subir", CloseButtonText = "Cerrar", DefaultButton = ContentDialogButton.Primary, XamlRoot = XamlRoot };
        dialog.PrimaryButtonClick += async (_, e) =>
        {
            e.Cancel = true; // el diálogo se queda abierto para ver el avance
            if (ports.SelectedIndex < 0 || ports.SelectedIndex >= found.Count)
            {
                line.Text = "Elige el puerto de la placa (conéctala y pulsa «Buscar otra vez»).";
                return;
            }

            string port = found[ports.SelectedIndex].Address;
            dialog.IsPrimaryButtonEnabled = false;
            line.Text = "";
            CliOutcome? result = null;
            string? failed = null;
            try
            {
                if (!await SaveFilesAsync(c))
                {
                    dialog.IsPrimaryButtonEnabled = true;
                    return;
                }
                // Una sola barra de compilar a reiniciar la placa; el porcentaje de esptool («Writing at 0x… (37 %)») es el de la fase de escribir.
                var outcome = await s.Progress.RunInDialogAsync<(string? Failure, CliOutcome? Upload)>($"Subiendo {Path.GetFileName(folder)}", UploadPlans.Plan, bar, barLine, cancelUpload, async p =>
                {
                    var build = await cli.VerifyAsync(folder, fqbn, p, p.Cancellation);
                    c.Report = build.Report;
                    c.Log = build.Log;
                    ShowReport(c);
                    if (!build.Ok) return (Failure: $"No compiló: {build.Message}", Upload: (CliOutcome?)null);
                    p.Phase(UploadPlans.Connect.Key);
                    var progress = new Progress<UploadProgress>(u =>
                    {
                        if (u.Fraction is { } f)
                        {
                            p.Phase(UploadPlans.Write.Key);
                            p.Advance(f);
                        }
                        else if (u.Line.Length > 0) p.Activity();

                        line.Text = u.Line;
                        boot.Visibility = u.NeedsBoot ? Visibility.Visible : Visibility.Collapsed;
                    });
                    var uploaded = await cli.UploadAsync(folder, fqbn, port, progress, p.Cancellation);
                    p.Phase(UploadPlans.Restart.Key);
                    return (Failure: (string?)null, Upload: (CliOutcome?)uploaded);
                }, r => r.Failure is null && r.Upload is { Ok: true });
                (failed, result) = outcome;
            }
            catch (OperationCanceledException)
            {
                failed = "Subida cancelada.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failed = $"No se pudo guardar o subir el sketch: {error.Message}";
            }

            if (result is null)
            {
                line.Text = failed ?? "La subida no empezó.";
                dialog.IsPrimaryButtonEnabled = true;
                return;
            }

            c.Log += "\n" + result.Log;
            _output.Text = c.Log;
            bar.IsIndeterminate = false;
            bar.Visibility = Visibility.Visible;
            bar.Value = result.Ok ? 1 : 0;
            boot.Visibility = Visibility.Collapsed;
            line.Text = result.Ok ? $"Subido a {port}. La placa se reinicia con el programa nuevo." : result.Message;
            dialog.IsPrimaryButtonEnabled = true;
            s.Shell.Refresh(result.Ok ? $"{Path.GetFileName(folder)} subido a la placa en {port}." : $"La subida a {port} falló: {result.Message}");
        };
        UiRun(Scan());
        await DialogGate.ShowAsync(dialog);
    }
}
