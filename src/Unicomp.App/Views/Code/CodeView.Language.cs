// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Services.Micros;
using Unicomp.App.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Code;
using Unicomp.Core.Code.Lsp;

namespace Unicomp.App.Views.Code;

/// <summary>
/// El lenguaje de la pestaña Código (ronda F2.3): un <c>arduino-language-server</c> por proyecto y placa que da autocompletado,
/// ayuda, firmas, definición, renombrar y los errores al escribir (fuente «clangd»), y los avisos de la tarjeta de la placa
/// (<see cref="BoardLint"/>, fuente «placa») que se rehacen al dejar de escribir.
/// </summary>
internal sealed partial class CodeView
{
    private readonly CodeIntelligenceHub _hub = new();
    private readonly TextBlock _languageText = new() { VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center };
    private ArduinoLanguageServer? _server;
    private string? _serverKey;
    private readonly LatestStart _starting = new();
    private DispatcherQueueTimer? _lintTimer;
    private readonly DiagnosticBaseline _baseline = new();
    private readonly Dictionary<string, IReadOnlyList<CodeDiagnostic>> _rawClangd = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>El servidor de lenguaje del proyecto que se ve, si ya está listo (la autoprueba lo espera).</summary>
    public ArduinoLanguageServer? LanguageServer => _server;

    /// <summary>«Preparando…», «listo»… para la barra de estado y la autoprueba.</summary>
    public string LanguageStatus => _languageText.Text;

    private void BuildLanguage()
    {
        _editor.Intelligence = _hub;
        _languageText.Foreground = ThemeResources.Brush("TextMutedBrush");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_languageText, "Estado del autocompletado");
    }

    /// <summary>La tarjeta de la placa del micro (para los pines y los avisos), si la pieza la trae.</summary>
    private McuCard? CardOf(string reference) =>
        _services is { } s && Micro(reference) is { } m && s.Session.Views.Catalog.Find(m.DefinitionId) is { } d ? d.Electrical.Mcu : null;

    /// <summary>Que el proyecto que se ve tenga su servidor de lenguaje (otro proyecto u otra placa: se cierra el viejo y se arranca otro).</summary>
    private void EnsureLanguage(MicroState c, string fqbn)
    {
        _hub.Card = CardOf(c.Reference);
        if (c.Folder is null) return;
        string key = c.Folder + "|" + fqbn;
        if (key == _serverKey)
        {
            if (_server is { } live) foreach (var f in c.Files) live.Client.Open(f.Path, f.Document);
            return;
        }

        StopLanguage();
        _serverKey = key;
        if (Bench?.Toolchain is not { HasLanguageServer: true } toolchain)
        {
            _languageText.Text = "Autocompletado: palabras de Arduino (falta arduino-language-server)";
            return;
        }

        _languageText.Text = "Autocompletado: preparando clangd…";
        UiRun(StartLanguageAsync(toolchain, c, fqbn, key, _starting.Begin()));
    }

    private async Task StartLanguageAsync(ArduinoToolchain toolchain, MicroState c, string fqbn, string key, CancellationToken cancellationToken)
    {
        ArduinoLanguageServer server;
        try
        {
            // Otro micro u otra placa antes de que acabe de arrancar: se cancela y el proceso se cierra (StartAsync lo mata).
            server = await ArduinoLanguageServer.StartAsync(toolchain, c.Folder!, fqbn, cancellationToken);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception or Unicomp.Core.Code.Lsp.JsonRpcException)
        {
            if (key == _serverKey) _languageText.Text = "Autocompletado: palabras de Arduino (el servidor no arrancó)";
            return;
        }

        // Otra puesta en marcha empezó después (aunque sea para la misma placa: ida y vuelta de micro mientras arrancaba): esta sobra.
        // Antes solo se miraba la clave y la segunda pisaba a la primera sin cerrarla (modo caos, semilla 102: 21 servidores).
        if (key != _serverKey || cancellationToken.IsCancellationRequested || _server is not null)
        {
            await server.DisposeAsync();
            return;
        }

        _server = server;
        var queue = DispatcherQueue;
        server.Client.Diagnostics += (file, list) => queue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() => ApplyLanguageDiagnostics(file, list)));
        server.Client.Closed += _ => queue.TryEnqueue(Unicomp.App.Shell.UiTimers.Guard(() =>
        {
            if (!ReferenceEquals(_server, server)) return;
            _hub.Lsp = null;
            _server = null;
            _serverKey = null;
            _languageText.Text = "Autocompletado: el servidor se cerró; vuelve a arrancar al cambiar de micro o de placa";
        }));
        foreach (var f in c.Files) server.Client.Open(f.Path, f.Document);
        _hub.Lsp = server.Client;
        _languageText.Text = $"Autocompletado: clangd ({server.StartupTime.TotalSeconds:0} s en arrancar)";
    }

    private void StopLanguage()
    {
        _starting.Cancel();
        _hub.Lsp = null;
        _serverKey = null;
        _baseline.Clear();
        _rawClangd.Clear();
        if (_jedi is { } jedi)
        {
            _jedi = null;
            foreach (var m in _micros.Values) foreach (var f in m.Files) f.SetDiagnostics("jedi", []);
            _ = jedi.DisposeAsync().AsTask();
        }

        if (_server is not { } old) return;
        _server = null;
        foreach (var m in _micros.Values) foreach (var f in m.Files) f.SetDiagnostics("clangd", []);
        _ = old.DisposeAsync().AsTask();
    }

    /// <summary>Al cerrar la ventana: el servidor y su clangd se cierran (y si no, el Job Object los mata).</summary>
    public void ShutdownLanguage() => StopLanguage();

    private void ApplyLanguageDiagnostics(string file, IReadOnlyList<CodeDiagnostic> list)
    {
        _rawClangd[Path.GetFullPath(file)] = list;
        foreach (var m in _micros.Values)
        {
            foreach (var f in m.Files.Where(f => f.SameFile(file)))
            {
                // Lo que clangd dice de un archivo que GCC compila tal cual es falso (DiagnosticBaseline): queda de base.
                if (!_baseline.Has(f.Path) && !f.Document.CanUndo && KnownGood(m)) _baseline.Accept(f.Path, list, f.Document);
                f.SetDiagnostics("clangd", _baseline.Filter(f.Path, list, f.Document));
            }
        }

        RefreshProblems();
    }

    /// <summary>Si el sketch, tal como está en el disco, compila: compiló aquí, o su imagen está en la caché o en la del Arduino IDE.</summary>
    private bool KnownGood(MicroState m)
    {
        if (m.Report is { Success: true }) return true;
        if (m.Folder is null || _serverKey?.Split('|') is not [_, var fqbn] || Bench?.CliTool() is not { } cli) return false;
        try
        {
            return cli.Cached(m.Folder, fqbn) is not null || ArduinoCli.IdeBuild(m.Folder, fqbn) is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Tras compilar bien: lo último de clangd de cada archivo pasa a ser la base (lo que queda es de verdad).</summary>
    private void AcceptLanguageBaseline(MicroState c)
    {
        foreach (var f in c.Files)
        {
            if (!_rawClangd.TryGetValue(f.Path, out var raw)) continue;
            _baseline.Accept(f.Path, raw, f.Document);
            f.SetDiagnostics("clangd", _baseline.Filter(f.Path, raw, f.Document));
        }
    }

    /// <summary>Un archivo nuevo del proyecto (abierto, creado): al servidor, si lo hay.</summary>
    private void OpenInLanguage(CodeFile file) => (_server?.Client ?? _jedi?.Client)?.Open(file.Path, file.Document);

    /// <summary>Tras guardar en el disco: el servidor rehace su base de datos de compilación.</summary>
    private void SavedInLanguage(CodeFile file)
    {
        if (_server?.Client is { IsReady: true } client && client.IsOpen(file.Path)) client.Saved(file.Path);
    }

    /// <summary>Los avisos de la tarjeta de la placa, medio segundo después de dejar de escribir.</summary>
    private void PlanLint()
    {
        if (_lintTimer is null)
        {
            _lintTimer = Shell.UiTimers.Create(DispatcherQueue);
            _lintTimer.Interval = TimeSpan.FromMilliseconds(500);
            _lintTimer.IsRepeating = false;
            _lintTimer.Tick += Shell.UiTimers.Guarded(() => Lint());
        }

        _lintTimer.Stop();
        _lintTimer.Start();
    }

    /// <summary>Rehace los avisos de la placa del micro que se ve (ADC2 con Wi-Fi, salida en G34–G39, pines de la flash…).</summary>
    public void Lint()
    {
        if (_current is not { } c) return;
        var card = CardOf(c.Reference);
        var files = c.Files.ToDictionary(f => f.Path, f => f.Document.Text);
        // En MicroPython solo lo de la placa que no se emula (el CYW43439 de la Pico W).
        IReadOnlyList<CodeDiagnostic> found = card is null || c.Files.Count == 0 ? [] : IsPython(c) ? BoardLint.CheckPython(files, card) : BoardLint.Check(files, card);
        foreach (var f in c.Files) f.SetDiagnostics(BoardLint.Source, found);
        RefreshProblems();
    }
}
