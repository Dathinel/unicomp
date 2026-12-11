// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Unicomp.App.Services.Micros;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;
using Unicomp.Core.Code.MicroPython;
using Unicomp.Core.Progress;

namespace Unicomp.App.Views.Code;

/// <summary>
/// MicroPython en la pestaña Código (ronda F7, diseno-micros-fisica.md §3.4): el firmware por placa en el gestor, «Cargar MicroPython»
/// (Ctrl+R: carga el firmware en el micro emulado y sube los <c>.py</c> por el REPL en crudo), «Ejecutar el archivo abierto» (F5, sin
/// guardarlo en la flash), el panel «Archivos del micro», el REPL en el monitor y el autocompletado de Jedi con los stubs.
/// </summary>
internal sealed partial class CodeView
{
    private readonly ReplConsole _repl = new();
    private readonly ToggleButton _replToggle = new() { Content = "REPL" };
    private readonly Button _ctrlC = new() { Content = "Ctrl+C" };
    private readonly Button _ctrlD = new() { Content = "Ctrl+D" };
    private JediLanguageServer? _jedi;

    // Un solo cliente del REPL en crudo a la vez (subir, F5, Archivos del micro): dos sobre la misma UART se pisan los bytes.
    private bool _replInUse;

    /// <summary>El REPL en crudo de un micro está ocupado (subiendo, F5, Archivos del micro): Compilar y cargar espera a que acabe.</summary>
    public bool ReplBusy => _replInUse;

    /// <summary>El programa del micro que se ve es de MicroPython.</summary>
    private static bool IsPython(MicroState? c) => c?.Folder is { } folder && MicroPythonProject.IsProject(folder);

    public bool IsPythonCurrent => IsPython(_current);

    private void BuildRepl(StackPanel top)
    {
        ToolTipService.SetToolTip(_replToggle, "REPL de MicroPython: Intro manda la línea, Tab pide completar al micro, flecha arriba y abajo recorren el historial");
        ToolTipService.SetToolTip(_ctrlC, "Interrumpir el programa del micro (Ctrl+C)");
        ToolTipService.SetToolTip(_ctrlD, "Reiniciar en blando: vuelve a correr boot.py y main.py (Ctrl+D)");
        AutomationName(_replToggle, "REPL de MicroPython");
        _ctrlC.Click += (_, _) => SendRepl(ReplConsole.Interrupt);
        _ctrlD.Click += (_, _) => SendRepl(ReplConsole.SoftReset);
        _sendBox.PreviewKeyDown += (_, e) =>
        {
            if (_replToggle.IsChecked != true) return;
            switch (e.Key)
            {
                case Windows.System.VirtualKey.Up: _sendBox.Text = _repl.Previous(_sendBox.Text); _sendBox.SelectionStart = _sendBox.Text.Length; e.Handled = true; break;
                case Windows.System.VirtualKey.Down: _sendBox.Text = _repl.Next(_sendBox.Text); _sendBox.SelectionStart = _sendBox.Text.Length; e.Handled = true; break;
                case Windows.System.VirtualKey.Tab:
                    SendRepl(ReplConsole.Tab(_sendBox.Text));
                    _sendBox.Text = "";
                    e.Handled = true;
                    break;
            }
        };
        foreach (var e in new FrameworkElement[] { _replToggle, _ctrlC, _ctrlD }) top.Children.Add(e);
    }

    private bool SendRepl(byte[] bytes)
    {
        if (_services is not { } s || _current is not { } c) return false;
        if (_replInUse)
        {
            s.Shell.Hint($"El REPL de {c.Reference} está ocupado (subiendo o leyendo archivos por el REPL en crudo): espera a que acabe.");
            return false;
        }

        if (s.Session.Live.SendSerial(c.Reference, bytes)) return true;
        s.Shell.Hint($"{c.Reference} no está simulando: «Cargar MicroPython» (Ctrl+R) lo arranca.");
        return false;
    }

    /// <summary>Intro con el REPL activado: la línea con «\r», guardada en el historial.</summary>
    private bool TrySendReplLine()
    {
        if (_replToggle.IsChecked != true) return false;
        if (SendRepl(_repl.Submit(_sendBox.Text))) _sendBox.Text = "";
        return true;
    }

    private void SyncPythonToolbar()
    {
        bool py = IsPython(_current);
        _verifyButton.Content = py ? "Ejecutar archivo (F5)" : "Verificar";
        _uploadButton.Content = py ? "Cargar MicroPython" : "Compilar y cargar";
        ToolTipService.SetToolTip(_verifyButton, py ? "Manda el archivo abierto al micro por el REPL en crudo, sin guardarlo en su flash (F5)"
            : "Compila con arduino-cli y marca los errores en su línea (sin cargar)");
        ToolTipService.SetToolTip(_uploadButton, py ? "Carga MicroPython en el micro emulado, sube los .py por el REPL en crudo y los corre (Ctrl+R)"
            : "Compila, carga el programa en el micro emulado y simula (Ctrl+R)");
    }

    private void AddMicroPythonItems(MenuFlyout menu, MicroState c)
    {
        void Item(string text, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        bool py = IsPython(c);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Programa nuevo de MicroPython dentro del montaje", () => UseMicroPython(c.Reference));
        Item("Ejecutar el archivo abierto (F5)", () => UiRun(RunOpenFileAsync()), py && !_busy && !_replInUse);
        Item("Subir el proyecto al micro y reiniciarlo", () => UiRun(UploadProjectAsync(run: true)), py && !_busy && !_replInUse);
        Item("Archivos del micro…", () => UiRun(ShowMicroFilesAsync()), py && !_replInUse);
        Item("Firmware de MicroPython…", () => UiRun(ShowManagerAsync(libraries: false)));
    }

    /// <summary>El micro pasa a MicroPython: un <c>main.py</c> de plantilla dentro del montaje.</summary>
    private void UseMicroPython(string reference)
    {
        if (_services is not { } s) return;
        // El LED de la placa: GP25 en la Pico, G2 en los ESP32.
        bool pico = s.Session.Views.Circuit.Components.FirstOrDefault(c => c.Reference == reference) is { } micro
            && s.Session.Views.Catalog.Find(micro.DefinitionId) is { } board && Unicomp.Core.Cosim.McuFamily.IsRp2040(board);
        string firmware = CodeProject.CreateEmbeddedPython(s.Session.Code, reference, pico ? 25 : 2);
        s.Session.SetFirmware(reference, firmware);
        s.Shell.Refresh($"{reference} corre MicroPython: su main.py viaja con el .unicomp. «Cargar MicroPython» (Ctrl+R) lo arranca.");
        Refresh();
    }

    // ---- Cargar y ejecutar ----

    /// <summary>
    /// Una sesión del REPL en crudo con el micro, en otro hilo: entra, hace <paramref name="body"/> y vuelve al REPL normal; si falla o
    /// se cancela, lo deja en el REPL normal sin esperar (<see cref="RawRepl.Abort"/>). Si otra sesión lo tiene, falla sin tocar la UART.
    /// </summary>
    private async Task WithRawReplAsync(MicroState c, double timeout, Action<RawRepl> body, CancellationToken cancellation, bool leave = true)
    {
        if (_services is not { } s) return;
        if (_replInUse) throw new ReplException("el REPL en crudo del micro está ocupado con otra operación; espera a que acabe");
        var live = s.Session.Live;
        _replInUse = true;
        try
        {
            await Task.Run(() =>
            {
                using var link = new SimulationReplLink(live, c.Reference, drive: false);
                // El plazo de pared cubre la simulación en pausa (el tiempo simulado no avanza); a ×0,12 son unos 8 s de reloj por segundo simulado.
                var repl = new RawRepl(link) { Timeout = timeout, WallTimeout = TimeSpan.FromSeconds(Math.Max(60, timeout * 4)), Cancellation = cancellation };
                try
                {
                    repl.Enter();
                    body(repl);
                    if (leave) repl.Leave();
                }
                catch (Exception e) when (e is ReplException or OperationCanceledException or IOException or UnauthorizedAccessException)
                {
                    repl.Abort();
                    throw;
                }
            }, CancellationToken.None);
        }
        finally
        {
            _replInUse = false;
        }
    }

    private static readonly IReadOnlyList<ProgressPhase> PythonLoadPlan =
        [CompilePlans.Prepare, CompilePlans.Load, CompilePlans.Start, new("py.subir", "subiendo el programa por el REPL en crudo", 4)];

    /// <summary>Ctrl+R en un micro de MicroPython: firmware, arranque y los <c>.py</c> por el REPL; devuelve true si el programa quedó corriendo.</summary>
    private async Task<bool> LoadPythonAsync()
    {
        if (_services is not { } s || _current is not { } c || LoadAndRun is not { } run || _busy || _replInUse) return false;
        SetBusy(true, null);
        try
        {
            if (!await SaveFilesAsync(c)) return false;
            return await s.Progress.RunAsync($"Cargando MicroPython en {c.Reference}", PythonLoadPlan, async progress =>
            {
                if (!await run(c.Reference, progress)) return false;
                return await UploadCoreAsync(c, runAfter: true, progress);
            });
        }
        catch (OperationCanceledException)
        {
            s.Shell.Refresh("Cargar MicroPython: cancelado.");
            return false;
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private async Task UploadProjectAsync(bool run)
    {
        if (_services is not { } s || _current is not { } c || !IsPython(c) || _busy || _replInUse) return;
        SetBusy(true, null);
        try
        {
            if (!await SaveFilesAsync(c)) return;
            await s.Progress.RunAsync($"Subiendo el programa a {c.Reference}", [new ProgressPhase("py.subir", "subiendo el programa por el REPL en crudo", 4)], progress => UploadCoreAsync(c, run, progress));
        }
        catch (OperationCanceledException)
        {
            s.Shell.Refresh("Subir al micro: cancelado.");
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    /// <summary>Espera el «&gt;&gt;&gt; » del REPL (el primer arranque crea el sistema de archivos y tarda), sube los <c>.py</c> y, si se pide, reinicia en blando.</summary>
    private async Task<bool> UploadCoreAsync(MicroState c, bool runAfter, IOperationReporter progress)
    {
        if (_services is not { } s || c.Folder is null) return false;
        var live = s.Session.Live;
        progress.Phase("py.subir");
        progress.Detail("esperando el REPL del micro");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!live.Serial(c.Reference).Contains(">>> ", StringComparison.Ordinal))
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(120) || !live.Running)
            {
                s.Shell.Hint($"El micro {c.Reference} no llegó al REPL de MicroPython: mira su monitor serie.");
                return false;
            }

            await Task.Delay(100, progress.Cancellation);
        }

        var files = c.Files.Where(f => f.Path.EndsWith(".py", StringComparison.OrdinalIgnoreCase)).Select(f => (Name: Path.GetRelativePath(c.Folder, f.Path).Replace('\\', '/'), f.Document.Text)).ToList();
        try
        {
            await WithRawReplAsync(c, 60, repl =>
            {
                var fs = new ReplFiles(repl);
                for (int i = 0; i < files.Count; i++)
                {
                    int index = i;
                    progress.Detail($"{files[i].Name} ({i + 1} de {files.Count})");
                    fs.Put("/" + files[i].Name, files[i].Text, f => progress.Advance((index + f) / files.Count));
                }

                repl.Leave();
                if (runAfter) repl.SoftReset();
            }, progress.Cancellation, leave: false);
        }
        catch (ReplException e)
        {
            s.Shell.Hint($"No se pudo subir el programa de {c.Reference}: {Services.Notifications.ErrorText.Of(e)}");
            return false;
        }

        s.Shell.Refresh($"{files.Count} archivos subidos a {c.Reference}{(runAfter ? " y el micro reiniciado: corre su main.py" : "")}.");
        return true;
    }

    /// <summary>F5: el archivo abierto va al micro por el REPL en crudo y corre sin guardarse en su flash; su salida sale en el monitor.</summary>
    private async Task<bool> RunOpenFileAsync()
    {
        if (_services is not { } s || _current is not { } c || _editor.File is not { } file) return false;
        if (!IsPython(c))
        {
            s.Shell.Hint("Ejecutar el archivo abierto es de MicroPython: este micro tiene un sketch de Arduino.");
            return false;
        }

        var live = s.Session.Live;
        if (!live.Running || !live.Serial(c.Reference).Contains(">>> ", StringComparison.Ordinal))
        {
            s.Shell.Hint($"{c.Reference} no está en su REPL: «Cargar MicroPython» (Ctrl+R) lo arranca.");
            return false;
        }

        string code = file.Document.Text;
        SetBusy(true, null);
        try
        {
            // Launch deja el Ctrl+B esperando en el micro: al acabar el programa (o con Ctrl+C) el REPL del monitor vuelve a contestar.
            await WithRawReplAsync(c, 30, repl => repl.Launch(code), CancellationToken.None, leave: false);
        }
        catch (ReplException e)
        {
            s.Shell.Hint($"No se pudo ejecutar {file.Name}: {Services.Notifications.ErrorText.Of(e)}");
            return false;
        }
        finally
        {
            SetBusy(false, null);
        }

        ShowBottomPanel(2);
        s.Shell.Refresh($"{file.Name} corre en {c.Reference} sin guardarse en su flash; Ctrl+C en el monitor lo interrumpe.");
        return true;
    }

    // ---- Archivos del micro ----

    private async Task ShowMicroFilesAsync()
    {
        if (_services is not { } s || _current is not { } c) return;
        var live = s.Session.Live;
        string directory = "/";
        var list = new ListView { MinWidth = 520, MaxHeight = 320, SelectionMode = ListViewSelectionMode.Single };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = ThemeResources.Brush("TextMutedBrush") };
        var bar = new ProgressBar { Maximum = 1, Visibility = Visibility.Collapsed };
        var entries = new List<MicroFile>();
        // Cerrar el diálogo corta lo que esté haciendo (el micro queda en su REPL normal).
        using var closing = new CancellationTokenSource();

        // true si fue bien; el texto de estado dice qué pasó (y se queda: un error no lo tapa el «Leyendo /» de después).
        async Task<bool> Work(string what, Action<ReplFiles> action, bool quiet = false)
        {
            if (_replInUse)
            {
                status.Text = $"{what}: el REPL del micro está ocupado con otra operación; espera a que acabe.";
                return false;
            }

            if (!quiet) status.Text = what + "…";
            bar.Value = 0;
            bar.Visibility = Visibility.Visible;
            try
            {
                await WithRawReplAsync(c, 30, repl => action(new ReplFiles(repl)), closing.Token);
                if (!quiet) status.Text = what + ": hecho.";
                return true;
            }
            catch (Exception e) when (e is ReplException or IOException or UnauthorizedAccessException)
            {
                status.Text = $"{what}: {Services.Notifications.ErrorText.Of(e)}";
                return false;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                bar.Visibility = Visibility.Collapsed;
            }
        }

        // Tras subir o borrar, la lista se rehace sin pisar el «hecho» (o el error) de la operación.
        async Task Reload(bool quiet = false)
        {
            if (!live.Running || !live.Serial(c.Reference).Contains(">>> ", StringComparison.Ordinal))
            {
                status.Text = $"{c.Reference} no está en su REPL: «Cargar MicroPython» (Ctrl+R) lo arranca.";
                return;
            }

            IReadOnlyList<MicroFile> found = [];
            if (!await Work($"Leyendo {directory}", fs => found = fs.List(directory), quiet)) return;
            entries.Clear();
            list.Items.Clear();
            if (directory != "/") list.Items.Add("..  (subir de carpeta)");
            foreach (var f in found)
            {
                entries.Add(f);
                list.Items.Add(f.IsDirectory ? $"{f.Name}/" : $"{f.Name}  ·  {f.Size:N0} bytes");
            }
        }

        MicroFile? Selected()
        {
            int i = list.SelectedIndex - (directory != "/" ? 1 : 0);
            return i >= 0 && i < entries.Count ? entries[i] : null;
        }

        string Full(string name) => (directory == "/" ? "/" : directory + "/") + name;
        var refresh = new Button { Content = "Actualizar" };
        var upload = new Button { Content = "Subir…" };
        var uploadOpen = new Button { Content = "Subir el archivo abierto" };
        var download = new Button { Content = "Bajar…" };
        var delete = new Button { Content = "Borrar" };
        refresh.Click += (_, _) => UiRun(Reload());
        list.DoubleTapped += (_, _) =>
        {
            if (directory != "/" && list.SelectedIndex == 0) { directory = directory.LastIndexOf('/') <= 0 ? "/" : directory[..directory.LastIndexOf('/')]; UiRun(Reload()); }
            else if (Selected() is { IsDirectory: true } d) { directory = Full(d.Name); UiRun(Reload()); }
        };
        upload.Click += async (_, _) =>
        {
            if (FileDialogs.Open(WindowHandle, "Archivo para subir al micro", ".py", s.Settings.Current.LastExportFolder) is not { } path) return;
            byte[] data = File.ReadAllBytes(path);
            if (await Work($"Subiendo {Path.GetFileName(path)}", fs => fs.Put(Full(Path.GetFileName(path)), data, f => DispatcherQueue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() => bar.Value = f))))) await Reload(quiet: true);
        };
        uploadOpen.Click += async (_, _) =>
        {
            if (_editor.File is not { } file) return;
            string text = file.Document.Text;
            if (await Work($"Subiendo {file.Name}", fs => fs.Put(Full(file.Name), text, f => DispatcherQueue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() => bar.Value = f))))) await Reload(quiet: true);
        };
        download.Click += async (_, _) =>
        {
            if (Selected() is not { IsDirectory: false } f) return;
            if (FileDialogs.Save(WindowHandle, "Guardar el archivo del micro", f.Name, Path.GetExtension(f.Name), s.Settings.Current.LastExportFolder, ("Todos", "*.*")) is not { } path) return;
            // Se baja entero y comprobado antes de escribir nada en el disco: uno dañado no deja un archivo a medias.
            await Work($"Bajando {f.Name}", fs => File.WriteAllBytes(path, fs.Get(Full(f.Name), p => DispatcherQueue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() => bar.Value = p)))));
        };
        delete.Click += async (_, _) =>
        {
            if (Selected() is not { } f) return;
            if (await Work($"Borrando {f.Name}", fs => { if (f.IsDirectory) fs.DeleteTree(Full(f.Name)); else fs.Delete(Full(f.Name)); })) await Reload(quiet: true);
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var b in new[] { refresh, upload, uploadOpen, download, delete }) buttons.Children.Add(b);
        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(buttons);
        panel.Children.Add(bar);
        panel.Children.Add(status);
        panel.Children.Add(list);
        AutomationName(list, $"Archivos de {c.Reference}");
        var dialog = new ContentDialog { Title = $"Archivos de {c.Reference} (por el REPL en crudo)", Content = panel, CloseButtonText = "Cerrar", XamlRoot = XamlRoot };
        UiRun(Reload());
        await DialogGate.ShowAsync(dialog);
        closing.Cancel();
    }

    // ---- Firmware en el gestor de placas ----

    /// <summary>Las filas del firmware de MicroPython al principio del gestor de placas: instalar con barra, quitar y usarlo en el micro que se ve.</summary>
    private IEnumerable<Grid> FirmwareRows(Action reload, TextBlock status, RunOperation run)
    {
        if (Bench is not { } bench) yield break;
        foreach (var package in FirmwareCatalog.All)
        {
            bool installed = bench.Firmware.IsInstalled(package);
            var install = new Button { Content = installed ? "Reinstalar" : "Instalar" };
            var remove = new Button { Content = "Quitar", IsEnabled = installed && bench.Firmware.Find(package) is { } p && Path.GetDirectoryName(p) == Path.GetFullPath(bench.Firmware.Folder).TrimEnd('\\') };
            var use = new Button { Content = _current is { } cur ? $"Usar en {cur.Reference}" : "Usar", IsEnabled = installed && _current is not null };
            install.Click += async (_, _) =>
            {
                install.IsEnabled = false;
                status.Text = $"Instalando {package.Title} ({package.Size / 1024:N0} KB de micropython.org)…";
                var r = await run($"Instalando {package.Title}", FirmwareStore.InstallPlan, async progress =>
                {
                    try
                    {
                        await bench.Firmware.InstallAsync(package, progress, progress.Cancellation);
                        return new CliOutcome(true, $"{package.Title} instalado y comprobado (SHA-256).", "");
                    }
                    catch (Exception e) when (e is HttpRequestException or InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        return new CliOutcome(false, e.Message, "");
                    }
                });
                status.Text = r.Message;
                reload();
            };
            remove.Click += (_, _) =>
            {
                try
                {
                    bench.Firmware.Remove(package);
                    status.Text = $"{package.Title} quitado.";
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    status.Text = $"No se pudo quitar {package.Title}: {Services.Notifications.ErrorText.Of(e)}";
                }

                reload();
            };
            use.Click += (_, _) =>
            {
                if (_current is { } cur) UseMicroPython(cur.Reference);
            };
            string state = installed ? "  ·  instalado" : "";
            yield return Row($"{package.Title}{state}", $"Firmware oficial de micropython.org, licencia {package.License}. Se graba en el micro emulado (y con esptool en una placa real). SHA-256 {package.Sha256[..16]}…", install, remove, use);
        }
    }

    // ---- Jedi ----

    private void EnsurePythonLanguage(MicroState c)
    {
        _hub.Card = CardOf(c.Reference);
        if (c.Folder is null) return;
        string key = c.Folder + "|jedi";
        if (key == _serverKey)
        {
            if (_jedi is { } live) foreach (var f in c.Files) live.Client.Open(f.Path, f.Document);
            return;
        }

        StopLanguage();
        _serverKey = key;
        if (PythonToolchain.Detect() is not { } toolchain)
        {
            _languageText.Text = "Autocompletado: sin Python o jedi-language-server (pip install --target .entorno\\python-lsp jedi-language-server micropython-esp32-stubs)";
            return;
        }

        _languageText.Text = "Autocompletado: preparando Jedi…";
        UiRun(StartPythonLanguageAsync(toolchain, c, key));
    }

    private async Task StartPythonLanguageAsync(PythonToolchain toolchain, MicroState c, string key)
    {
        JediLanguageServer server;
        try
        {
            server = await JediLanguageServer.StartAsync(toolchain, c.Folder!);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception or Unicomp.Core.Code.Lsp.JsonRpcException)
        {
            if (key == _serverKey) _languageText.Text = "Autocompletado: el servidor de Python no arrancó";
            return;
        }

        if (key != _serverKey)
        {
            await server.DisposeAsync();
            return;
        }

        _jedi = server;
        var queue = DispatcherQueue;
        server.Client.Diagnostics += (file, list) => queue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() =>
        {
            foreach (var m in _micros.Values)
                foreach (var f in m.Files.Where(f => f.SameFile(file))) f.SetDiagnostics("jedi", list);
            RefreshProblems();
        }));
        server.Client.Closed += _ => queue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() =>
        {
            if (!ReferenceEquals(_jedi, server)) return;
            _hub.Lsp = null;
            _jedi = null;
            _serverKey = null;
            _languageText.Text = "Autocompletado: el servidor de Python se cerró";
        }));
        foreach (var f in c.Files) server.Client.Open(f.Path, f.Document);
        _hub.Lsp = server.Client;
        _languageText.Text = $"Autocompletado: Jedi con los stubs de MicroPython ({server.StartupTime.TotalSeconds:0.0} s en arrancar)";
    }
}
