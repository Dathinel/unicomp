// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Unicomp.App.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;
using Windows.System;

namespace Unicomp.App.Views.Code;

/// <summary>
/// Lo que el editor enseña encima del texto con los controles del tema: la lista de autocompletado, la ayuda al pasar el ratón
/// (el diagnóstico y lo que diga la inteligencia), la firma de la llamada en curso y el cuadro de renombrar. Todo lo pide a
/// <see cref="Intelligence"/>, así que con el LSP de F2.3 sale lo de clangd sin tocar esto.
/// </summary>
internal sealed partial class CodeEditor
{
    private readonly Popup _completionPopup = new() { IsLightDismissEnabled = false };
    private readonly ListView _completionList = new() { MaxHeight = 260, MinWidth = 260, SelectionMode = ListViewSelectionMode.Single, IsTabStop = false };
    private readonly Popup _hoverPopup = new() { IsLightDismissEnabled = false, IsHitTestVisible = false };
    private readonly TextBlock _hoverText = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 520, IsTextSelectionEnabled = false };
    private readonly Popup _signaturePopup = new() { IsLightDismissEnabled = false, IsHitTestVisible = false };
    private readonly TextBlock _signatureText = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };
    private readonly Popup _renamePopup = new() { IsLightDismissEnabled = true };
    private readonly TextBox _renameBox = new() { MinWidth = 200 };
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _hoverTimer;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _completeTimer;
    private Windows.Foundation.Point _hoverPoint;
    private List<CompletionItem> _completionItems = [];
    private List<CompletionItem> _completionShown = [];
    private int _completionStart = -1;
    private CancellationTokenSource? _requests;
    private TextPosition _renameAt;

    /// <summary>Da formato a un archivo (clang-format, lo pone la pestaña Código): recibe el texto y el nombre y devuelve el formateado o null.</summary>
    public Func<string, string, Task<string?>>? Formatter { get; set; }

    /// <summary>Cambios que tocan otros archivos (renombrar con el LSP): los aplica quien tiene esos archivos.</summary>
    public event Action<IReadOnlyList<CodeEdit>>? EditsRequested;

    /// <summary>Si la lista de autocompletado está abierta y cuántas propuestas enseña (para la autoprueba).</summary>
    public int CompletionCount => _completionPopup.IsOpen ? _completionShown.Count : 0;

    /// <summary>La propuesta elegida de la lista abierta (null si está cerrada).</summary>
    public string? CompletionSelected => _completionPopup.IsOpen && _completionList.SelectedIndex >= 0 ? _completionShown[_completionList.SelectedIndex].Label : null;

    private void InitializePopups()
    {
        Border Box(UIElement child) => new()
        {
            Child = child,
            Background = ThemeResources.Brush("PanelBrush"),
            BorderBrush = ThemeResources.Brush("StrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 6, 8, 6),
        };
        _completionPopup.Child = Box(_completionList);
        _hoverPopup.Child = Box(_hoverText);
        _signaturePopup.Child = Box(_signatureText);
        _renamePopup.Child = Box(_renameBox);
        _root.Children.Add(_completionPopup);
        _root.Children.Add(_hoverPopup);
        _root.Children.Add(_signaturePopup);
        _root.Children.Add(_renamePopup);
        _completionList.ItemClick += (_, e) => { _completionList.SelectedItem = e.ClickedItem; AcceptCompletion(); };
        _completionList.IsItemClickEnabled = true;
        _renameBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; _ = FinishRenameAsync(_renameBox.Text); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; _renamePopup.IsOpen = false; Focus(FocusState.Programmatic); }
        };
        _hoverTimer = Shell.UiTimers.Create(DispatcherQueue);
        _hoverTimer.Interval = TimeSpan.FromMilliseconds(500);
        _hoverTimer.IsRepeating = false;
        _hoverTimer.Tick += Shell.UiTimers.Guarded(() => _ = HoverAsync(_hoverPoint));
        // Al escribir, la lista se pide cuando se para un momento (80 ms), no en cada tecla.
        _completeTimer = Shell.UiTimers.Create(DispatcherQueue);
        _completeTimer.Interval = TimeSpan.FromMilliseconds(80);
        _completeTimer.IsRepeating = false;
        _completeTimer.Tick += Shell.UiTimers.Guarded(() => { if (_file is { } f) _ = CompleteAsync(f, explicitly: false); });
    }

    private CancellationToken NewRequest()
    {
        _requests?.Cancel();
        _requests?.Dispose();
        _requests = new CancellationTokenSource();
        return _requests.Token;
    }

    // ---- Autocompletado ----

    private void MaybeComplete(CodeFile f, string? typed)
    {
        int caret = f.Editing.Primary.Active;
        int start = WordStart(f, caret);
        if (_completionPopup.IsOpen)
        {
            if (caret < _completionStart || f.Editing.Selections.Count > 1) CloseCompletion();
            else
            {
                Filter(f);
                // Una lista recortada (las 100 mejores de clangd) se vuelve a pedir con lo escrito.
                if (_completionPopup.IsOpen && Intelligence.CompletionIncomplete)
                {
                    _completeTimer?.Stop();
                    _completeTimer?.Start();
                }
            }

            return;
        }

        if (typed is null || f.Editing.Selections.Count > 1 || !IsCode(f, Math.Max(0, caret - 1))) return;
        bool trigger = typed.Length == 1 && Intelligence.CompletionTriggers.Contains(typed[0]);
        if (trigger || caret - start >= 2)
        {
            _completeTimer?.Stop();
            _completeTimer?.Start();
        }
    }

    private static int WordStart(CodeFile f, int caret)
    {
        int s = caret;
        while (s > 0 && (char.IsLetterOrDigit(f.Document[s - 1]) || f.Document[s - 1] == '_')) s--;
        return s;
    }

    private async Task CompleteAsync(CodeFile f, bool explicitly)
    {
        var token = NewRequest();
        int version = f.Document.Version;
        var position = f.Document.PositionOf(f.Editing.Primary.Active);
        IReadOnlyList<CompletionItem> items;
        try
        {
            items = await Intelligence.CompleteAsync(f.Document, f.Path, position, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || !ReferenceEquals(_file, f) || (f.Document.Version != version && !explicitly)) return;
        _completionItems = [.. items];
        _completionStart = WordStart(f, f.Editing.Primary.Active);
        Filter(f);
    }

    private void Filter(CodeFile f)
    {
        int caret = f.Editing.Primary.Active;
        string prefix = f.Document.GetText(_completionStart, Math.Max(0, caret - _completionStart));
        _completionShown = [.. _completionItems
            .Where(i => (i.InsertText ?? i.Label).StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || i.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.Label.StartsWith(prefix, StringComparison.Ordinal) ? 0 : i.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ThenBy(i => i.SortText ?? i.Label, StringComparer.OrdinalIgnoreCase)
            .Take(100)];
        if (_completionShown.Count == 0 || (_completionShown.Count == 1 && _completionShown[0].Label == prefix))
        {
            CloseCompletion();
            return;
        }

        _completionList.Items.Clear();
        foreach (var item in _completionShown)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = KindGlyph(item.Kind), Foreground = ThemeResources.Brush("AccentBrush"), Width = 14 });
            row.Children.Add(new TextBlock { Text = item.Label, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily(_renderer?.FontFamily ?? "Consolas") });
            if (item.Detail is { Length: > 0 } detail) row.Children.Add(new TextBlock { Text = detail, Foreground = ThemeResources.Brush("TextMutedBrush") });
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, item.Detail is null ? item.Label : $"{item.Label}, {item.Detail}");
            _completionList.Items.Add(row);
        }

        _completionList.SelectedIndex = 0;
        var r = CharRect(_completionStart);
        _completionPopup.HorizontalOffset = Math.Max(0, r.X);
        _completionPopup.VerticalOffset = r.Bottom + 260 > ViewHeight && r.Y > 270 ? r.Y - 268 : r.Bottom + 2;
        _completionPopup.XamlRoot = XamlRoot;
        _completionPopup.IsOpen = true;
    }

    private static string KindGlyph(CompletionKind kind) => kind switch
    {
        CompletionKind.Function or CompletionKind.Method => "ƒ",
        CompletionKind.Variable or CompletionKind.Field => "x",
        CompletionKind.Constant => "π",
        CompletionKind.Type => "T",
        CompletionKind.Keyword => "k",
        CompletionKind.Snippet => "⋯",
        _ => "·",
    };

    private bool HandleCompletionKey(VirtualKey key)
    {
        if (!_completionPopup.IsOpen) return false;
        int count = _completionShown.Count;
        switch (key)
        {
            case VirtualKey.Down: _completionList.SelectedIndex = (_completionList.SelectedIndex + 1) % count; break;
            case VirtualKey.Up: _completionList.SelectedIndex = (_completionList.SelectedIndex - 1 + count) % count; break;
            case VirtualKey.PageDown: _completionList.SelectedIndex = Math.Min(count - 1, _completionList.SelectedIndex + 8); break;
            case VirtualKey.PageUp: _completionList.SelectedIndex = Math.Max(0, _completionList.SelectedIndex - 8); break;
            case VirtualKey.Enter or VirtualKey.Tab: AcceptCompletion(); return true;
            case VirtualKey.Escape: CloseCompletion(); return true;
            default: return false;
        }

        _completionList.ScrollIntoView(_completionList.SelectedItem);
        return true;
    }

    /// <summary>Pone la propuesta elegida en lugar de la palabra empezada (o desde su columna, si la trae).</summary>
    public void AcceptCompletion()
    {
        if (_file is not { } f || _completionList.SelectedIndex < 0 || _completionList.SelectedIndex >= _completionShown.Count) return;
        var item = _completionShown[_completionList.SelectedIndex];
        int caret = f.Editing.Primary.Active;
        int start = item.ReplaceStart is { } col ? f.Document.LineStart(f.Document.LineOf(caret)) + col : _completionStart;
        CloseCompletion();
        f.Editing.ReplaceRange(start, caret - start, item.InsertText ?? item.Label);
        AfterEdit(true);
        if (item.Kind is CompletionKind.Function or CompletionKind.Method && (item.InsertText ?? item.Label).EndsWith('(')) _ = SignatureAsync();
    }

    private bool CloseCompletion()
    {
        bool open = _completionPopup.IsOpen;
        _completionPopup.IsOpen = false;
        _completionStart = -1;
        return open;
    }

    // ---- Al pasar el ratón ----

    private void PlanHover(Windows.Foundation.Point p)
    {
        if (Math.Abs(p.X - _hoverPoint.X) < 3 && Math.Abs(p.Y - _hoverPoint.Y) < 3) return;
        _hoverPoint = p;
        HideHover();
        if (p.X < TextLeft || p.X > ViewWidth - MinimapWidth) return;
        _hoverTimer?.Stop();
        _hoverTimer?.Start();
    }

    private async Task HoverAsync(Windows.Foundation.Point p)
    {
        if (_file is not { } f) return;
        int offset = OffsetAt(p, out var position);
        var rect = CharRect(offset);
        // Solo si el ratón está sobre texto de verdad (no a la derecha del final de la línea).
        if (p.X > rect.Right + CharWidth) return;
        string text = f.DiagnosticAt(position) is { } d ? $"{Label(d.Severity)}: {d.Message}{(d.Context is { } c ? $"\n{c}" : "")}" : "";
        var token = NewRequest();
        try
        {
            if (await Intelligence.HoverAsync(f.Document, f.Path, position, token) is { Text.Length: > 0 } info)
                text = text.Length == 0 ? info.Text : text + "\n\n" + info.Text;
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || text.Length == 0 || !ReferenceEquals(_file, f)) return;
        ShowHoverText(text, rect);
    }

    private static string Label(DiagnosticSeverity s) => s switch
    {
        DiagnosticSeverity.Error => "Error",
        DiagnosticSeverity.Warning => "Aviso",
        DiagnosticSeverity.Information => "Nota",
        _ => "Pista",
    };

    private void ShowHoverText(string text, Windows.Foundation.Rect near)
    {
        _hoverText.Text = text;
        _hoverPopup.HorizontalOffset = Math.Max(0, near.X);
        _hoverPopup.VerticalOffset = near.Y > 120 ? Math.Max(0, near.Y - 8 - 22 * Math.Min(6, text.Split('\n').Length)) : near.Bottom + 4;
        _hoverPopup.XamlRoot = XamlRoot;
        _hoverPopup.IsOpen = true;
    }

    private bool HideHover()
    {
        _hoverTimer?.Stop();
        bool open = _hoverPopup.IsOpen;
        _hoverPopup.IsOpen = false;
        return open;
    }

    private void HideHoverSoon()
    {
        _hoverTimer?.Stop();
        HideHover();
        _hoverPoint = default;
    }

    // ---- Firma de la llamada ----

    private async Task SignatureAsync()
    {
        if (_file is not { } f) return;
        var token = NewRequest();
        var position = f.Document.PositionOf(f.Editing.Primary.Active);
        SignatureInfo? info;
        try
        {
            info = await Intelligence.SignatureAsync(f.Document, f.Path, position, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested || info is null || !ReferenceEquals(_file, f))
        {
            HideSignature();
            return;
        }

        _signatureText.Inlines.Clear();
        int at = 0;
        for (int i = 0; i < info.Parameters.Count; i++)
        {
            var (s, len) = info.Parameters[i];
            if (s > at) _signatureText.Inlines.Add(new Run { Text = info.Label[at..s] });
            _signatureText.Inlines.Add(new Run { Text = info.Label.Substring(s, len), FontWeight = i == info.ActiveParameter ? FontWeights.Bold : FontWeights.Normal });
            at = s + len;
        }

        if (at < info.Label.Length) _signatureText.Inlines.Add(new Run { Text = info.Label[at..] });
        if (info.Documentation is { Length: > 0 } doc) _signatureText.Inlines.Add(new Run { Text = "\n" + doc });
        var r = CharRect(f.Editing.Primary.Active);
        _signaturePopup.HorizontalOffset = Math.Max(0, r.X - 20);
        _signaturePopup.VerticalOffset = r.Y > 60 ? r.Y - 40 : r.Bottom + 4;
        _signaturePopup.XamlRoot = XamlRoot;
        _signaturePopup.IsOpen = true;
    }

    private bool HideSignature()
    {
        bool open = _signaturePopup.IsOpen;
        _signaturePopup.IsOpen = false;
        return open;
    }

    // ---- Ir a la definición, renombrar, formatear ----

    private async Task GoToDefinitionAsync()
    {
        if (_file is not { } f) return;
        var token = NewRequest();
        CodeLocation? location;
        try
        {
            location = await Intelligence.DefinitionAsync(f.Document, f.Path, f.Document.PositionOf(f.Editing.Primary.Active), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (location is null || token.IsCancellationRequested) return;
        if (ReferenceEquals(_file, f) && f.SameFile(location.File)) Reveal(location.Start, location.End);
        else NavigateRequested?.Invoke(location);
    }

    private void StartRename()
    {
        if (_file is not { } f) return;
        var (s, e) = f.Editing.WordAt(f.Editing.Primary.Active);
        string word = f.Document.GetText(s, e - s);
        if (!WordIntelligence.IsIdentifier(word)) return;
        _renameAt = f.Document.PositionOf(s);
        _renameBox.Text = word;
        var r = CharRect(s);
        _renamePopup.HorizontalOffset = r.X;
        _renamePopup.VerticalOffset = r.Bottom + 2;
        _renamePopup.XamlRoot = XamlRoot;
        _renamePopup.IsOpen = true;
        _renameBox.SelectAll();
        _renameBox.Focus(FocusState.Programmatic);
    }

    private async Task FinishRenameAsync(string newName)
    {
        _renamePopup.IsOpen = false;
        Focus(FocusState.Programmatic);
        if (_file is not { } f || !WordIntelligence.IsIdentifier(newName)) return;
        var edits = await Intelligence.RenameAsync(f.Document, f.Path, _renameAt, newName, NewRequest());
        ApplyEdits(f, edits.Where(e => f.SameFile(e.File)).ToList());
        var others = edits.Where(e => !f.SameFile(e.File)).ToList();
        if (others.Count > 0) EditsRequested?.Invoke(others);
    }

    /// <summary>Cambios en este archivo, del último al primero, en un solo paso de deshacer.</summary>
    public static void ApplyEdits(CodeFile f, IReadOnlyList<CodeEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(f);
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count == 0) return;
        var before = f.Editing.Selections.ToArray();
        f.Document.BeginGroup(before);
        try
        {
            foreach (var e in edits.OrderByDescending(e => e.Start))
            {
                int a = f.Document.OffsetOf(e.Start), b = f.Document.OffsetOf(e.End);
                f.Editing.ReplaceRange(a, b - a, e.NewText);
            }
        }
        finally
        {
            f.Document.EndGroup(f.Editing.Selections.ToArray());
        }
    }

    /// <summary>Mayús+Alt+F: clang-format con el estilo del Arduino IDE; solo se cambia el tramo que difiere (el cursor no salta).</summary>
    private async Task FormatAsync()
    {
        if (_file is not { } f || Formatter is not { } format) return;
        string text = f.Document.Text;
        int version = f.Document.Version;
        string? formatted = await format(text, f.Name);
        if (formatted is null || formatted == text || f.Document.Version != version || !ReferenceEquals(_file, f)) return;
        formatted = formatted.Replace("\r\n", "\n", StringComparison.Ordinal);
        int prefix = 0;
        while (prefix < text.Length && prefix < formatted.Length && text[prefix] == formatted[prefix]) prefix++;
        int suffix = 0;
        while (suffix < text.Length - prefix && suffix < formatted.Length - prefix && text[^(suffix + 1)] == formatted[^(suffix + 1)]) suffix++;
        f.Editing.ReplaceRange(prefix, text.Length - prefix - suffix, formatted.Substring(prefix, formatted.Length - prefix - suffix));
        AfterEdit(true);
    }
}
