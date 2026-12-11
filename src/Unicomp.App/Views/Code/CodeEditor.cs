// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Unicomp.App.Gpu;
using Unicomp.App.Theme;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;

namespace Unicomp.App.Views.Code;

/// <summary>
/// El editor de código propio (diseno-micros-fisica.md §3.2, ronda F2.2): pinta con DirectWrite sobre un <c>SwapChainPanel</c>
/// dentro del árbol XAML (sin ventana hija: los menús, avisos y el autocompletado del tema van encima), con margen de números,
/// puntos de parada y plegado, guías de sangría, minimapa, subrayado de diagnósticos, varios cursores, IME por Text Services
/// Framework (<c>CoreTextEditContext</c>) y UI Automation con <c>ITextProvider</c> para Narrador. Edita un <see cref="CodeFile"/>;
/// la inteligencia (autocompletado, ayuda al pasar el ratón, firmas, ir a la definición) llega por <see cref="Intelligence"/>
/// (el cliente LSP de F2.3 se enchufa ahí) y los diagnósticos por <see cref="CodeFile.SetDiagnostics"/>.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "El pintor se libera en Unloaded.")]
internal sealed partial class CodeEditor : UserControl
{
    private const float BreakpointColumn = 16;
    private const float FoldColumn = 16;
    private const float MinimapWidth = 96;
    private const float MinimapLine = 2;

    private readonly Grid _root = new();
    private readonly SwapChainPanel _panel = new();
    private readonly ScrollBar _vertical = new() { Orientation = Orientation.Vertical, IndicatorMode = ScrollingIndicatorMode.MouseIndicator, Width = 14 };
    private readonly ScrollBar _horizontal = new() { Orientation = Orientation.Horizontal, IndicatorMode = ScrollingIndicatorMode.MouseIndicator, Height = 14 };
    private readonly DispatcherQueueTimer _blink;
    private readonly DispatcherQueueTimer _idle;
    private CodeRenderer? _renderer;
    private CodeFile? _file;
    private CodeColors _colors = CodeColors.For(ThemeResources.Current);
    private readonly List<CodeToken> _tokens = [];
    private bool _dirty;
    private bool _rendering;
    private bool _caretOn = true;
    private bool _hasFocus;
    private bool _updatingBars;
    private float _maxWidth;
    private Dictionary<int, List<SemanticToken>> _semanticByLine = [];
    private int _semanticVersion = -1;
    private List<SearchMatch> _matches = [];
    private (int Version, SearchQuery? Query) _matchesFor = (-1, null);
    private (int Start, int Length)? _composition;
    private long _keyStamp;

    public CodeEditor()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.Background = ThemeResources.Brush("CanvasBrush");
        _root.Children.Add(_panel);
        Grid.SetColumn(_vertical, 1);
        _root.Children.Add(_vertical);
        Grid.SetRow(_horizontal, 1);
        _root.Children.Add(_horizontal);
        Content = _root;
        _vertical.ValueChanged += (_, e) => { if (!_updatingBars && _file is { } f) { f.ScrollY = e.NewValue; Invalidate(); } };
        _horizontal.ValueChanged += (_, e) => { if (!_updatingBars && _file is { } f) { f.ScrollX = e.NewValue; Invalidate(); } };
        _panel.SizeChanged += (_, _) => { Resize(); Invalidate(); };
        _panel.CompositionScaleChanged += (_, _) => { Resize(); Invalidate(); };
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        ThemeResources.ThemeChanged += OnThemeChanged;
        var queue = DispatcherQueue;
        _blink = Shell.UiTimers.Create(queue);
        _blink.Interval = TimeSpan.FromMilliseconds(530);
        _blink.Tick += Shell.UiTimers.Guarded(() => { _caretOn = !_caretOn; Invalidate(); });
        // Lo que no hace falta en cada tecla (plegado, ancho máximo, búsqueda) se rehace cuando se deja de escribir.
        _idle = Shell.UiTimers.Create(queue);
        _idle.Interval = TimeSpan.FromMilliseconds(250);
        _idle.IsRepeating = false;
        _idle.Tick += Shell.UiTimers.Guarded(() => Idle());
        InitializeInput();
        InitializePopups();
    }

    /// <summary>La inteligencia del lenguaje: <see cref="WordIntelligence"/> sin LSP; F2.3 pone aquí su cliente.</summary>
    public ICodeIntelligence Intelligence { get; set; } = new WordIntelligence();

    /// <summary>El archivo que se edita (null: el editor vacío).</summary>
    public CodeFile? File => _file;

    /// <summary>Tamaño de la fuente en DIP (Ctrl+rueda, Ctrl+más y Ctrl+menos lo cambian; Ctrl+0 vuelve a 14).</summary>
    public float FontSizeDip { get; private set; } = 14;

    /// <summary>Lo que se busca en la barra de buscar: se resaltan todas las coincidencias que se ven.</summary>
    public SearchQuery? Search
    {
        get => _search;
        set
        {
            _search = value;
            _matchesFor = (-1, null);
            Invalidate();
        }
    }

    private SearchQuery? _search;

    /// <summary>Milisegundos de CPU del último cuadro (pintar y presentar): el presupuesto de §8.3 pide menos de 16,7.</summary>
    public double LastFrameMs { get; private set; }

    /// <summary>Cuadros pintados de verdad (la autoprueba comprueba que mide cuadros y no un editor sin pintor).</summary>
    public int FramesRendered { get; private set; }

    /// <summary>De la última tecla al cuadro que la enseña (ms): §8.3 pide menos de 16.</summary>
    public double LastKeyToFrameMs { get; private set; }

    /// <summary>Cambió la posición del cursor o la selección (para la barra de estado de la pestaña).</summary>
    public event Action? CaretMoved;

    /// <summary>Ctrl+F (false) o Ctrl+H (true): abrir la barra de buscar con lo seleccionado.</summary>
    public event Action<bool, string?>? FindRequested;

    /// <summary>F3 y Mayús+F3: siguiente o anterior de la búsqueda.</summary>
    public event Action<bool>? FindNextRequested;

    /// <summary>Ir a un sitio de otro archivo (F12 a una definición que vive en otro).</summary>
    public event Action<CodeLocation>? NavigateRequested;

    /// <summary>Se puso o quitó un punto de parada en el margen.</summary>
    public event Action<int>? BreakpointToggled;

    /// <summary>Las líneas (desde 0) con comentarios abiertos del equipo y el color (ARGB) de quien escribió: un punto en el margen (§8.2).</summary>
    public IReadOnlyDictionary<int, uint> CommentLines { get; set; } = new Dictionary<int, uint>();

    /// <summary>Clic derecho en el margen de los puntos de parada: la línea (0 = la primera) y el punto, para el menú del depurador.</summary>
    public Action<int, Windows.Foundation.Point>? BreakpointMenuRequested { get; set; }

    /// <summary>
    /// La línea (0 = la primera) donde está parado el programa en el archivo que se ve: banda de color y flecha en el margen, como
    /// en VS Code; null, ninguna.
    /// </summary>
    public int? ExecutionLine
    {
        get => _executionLine;
        set
        {
            if (_executionLine == value) return;
            _executionLine = value;
            Invalidate();
        }
    }

    private int? _executionLine;

    /// <summary>Lleva la vista a la línea (0 = la primera) sin mover el cursor si ya se ve.</summary>
    public void RevealLine(int line)
    {
        if (File is not { } f) return;
        int row = f.Folding.RowOfLine(Math.Clamp(line, 0, f.Document.LineCount - 1));
        float y = row * LineHeight;
        if (y < f.ScrollY || y > f.ScrollY + ViewHeight - 2 * LineHeight) f.ScrollY = Math.Max(0, y - ViewHeight / 3);
        UpdateBars();
        Invalidate();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new CodeEditorAutomationPeer(this);

    /// <summary>Enseña un archivo (o ninguno); la vista vuelve a donde estaba en ese archivo.</summary>
    public void Show(CodeFile? file)
    {
        if (ReferenceEquals(file, _file)) return;
        if (_file is { } old)
        {
            old.Document.Changed -= OnDocumentChanged;
            old.Editing.SelectionsChanged -= OnSelectionsChanged;
            old.DiagnosticsChanged -= Invalidate;
        }

        CloseCompletion();
        HideHover();
        _file = file;
        // Las chinchetas eran del archivo de antes: quien lo muestra pone las suyas (CodeView.RefreshCommentPins).
        CommentLines = new Dictionary<int, uint>();
        _matchesFor = (-1, null);
        _semanticVersion = -1;
        if (file is not null)
        {
            file.Document.Changed += OnDocumentChanged;
            file.Editing.SelectionsChanged += OnSelectionsChanged;
            file.DiagnosticsChanged += Invalidate;
            file.Folding.Update(file.Highlighter);
            _maxWidth = MeasureWidest(file);
        }

        ResetIme();
        UpdateBars();
        Invalidate();
        CaretMoved?.Invoke();
        (FrameworkElementAutomationPeer.FromElement(this) as CodeEditorAutomationPeer)?.RaiseTextChanged();
    }

    /// <summary>Pone el cursor (o la selección hasta <paramref name="end"/>) en una posición, la despliega si estaba plegada y la centra si no se ve.</summary>
    public void Reveal(TextPosition start, TextPosition? end = null)
    {
        if (_file is not { } f) return;
        int a = f.Document.OffsetOf(start);
        int b = end is { } e ? f.Document.OffsetOf(e) : a;
        f.Folding.Reveal(start.Line);
        f.Editing.SetSelection(a, b);
        EnsureVisible(center: true);
        Focus(FocusState.Programmatic);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        _colors = CodeColors.For(ThemeResources.Current);
        _renderer?.ClearColors();
        Invalidate();
    }

    private void OnDocumentChanged(TextChange change)
    {
        _caretOn = true;
        _matchesFor = (-1, null);
        NotifyImeOfChange(change);
        (FrameworkElementAutomationPeer.FromElement(this) as CodeEditorAutomationPeer)?.RaiseTextChanged();
        _idle.Stop();
        _idle.Start();
        Invalidate();
    }

    private void OnSelectionsChanged()
    {
        _caretOn = true;
        NotifyImeOfSelection();
        (FrameworkElementAutomationPeer.FromElement(this) as CodeEditorAutomationPeer)?.RaiseSelectionChanged();
        CaretMoved?.Invoke();
        Invalidate();
    }

    private void Idle()
    {
        if (_file is not { } f) return;
        f.Folding.Update(f.Highlighter);
        _maxWidth = MeasureWidest(f);
        UpdateBars();
        Invalidate();
    }

    // El ancho de la línea más larga en caracteres (con los tabuladores abiertos), para la barra horizontal.
    private float MeasureWidest(CodeFile f)
    {
        int widest = 0;
        for (int l = 0; l < f.Document.LineCount; l++)
        {
            int len = f.Document.LineLength(l);
            if (len > widest) widest = f.Editing.VisualColumn(l, len);
        }

        return widest * (_renderer?.CharWidth ?? 8);
    }

    // ---- Geometría (DIP) ----

    private float LineHeight => _renderer?.LineHeight ?? 18;

    private float CharWidth => _renderer?.CharWidth ?? 8;

    private float NumberWidth => Math.Max(3, (_file?.Document.LineCount ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture).Length) * CharWidth + 12;

    /// <summary>Donde empieza el texto: puntos de parada, números y plegado.</summary>
    private float TextLeft => BreakpointColumn + NumberWidth + FoldColumn + 4;

    private float ViewWidth => (float)_panel.ActualWidth;

    private float ViewHeight => (float)_panel.ActualHeight;

    private float TextWidth => Math.Max(0, ViewWidth - TextLeft - MinimapWidth);

    private int VisibleRows => Math.Max(1, (int)(ViewHeight / LineHeight));

    private int RowCount => _file?.Folding.VisibleCount ?? 1;

    private void UpdateBars()
    {
        if (_file is not { } f) return;
        _updatingBars = true;
        try
        {
            double maxY = Math.Max(0, (RowCount - 1) * LineHeight);
            f.ScrollY = Math.Clamp(f.ScrollY, 0, maxY);
            _vertical.Maximum = maxY;
            _vertical.ViewportSize = ViewHeight;
            _vertical.LargeChange = Math.Max(LineHeight, ViewHeight - LineHeight);
            _vertical.SmallChange = LineHeight;
            _vertical.Value = f.ScrollY;
            double maxX = Math.Max(0, _maxWidth + CharWidth * 4 - TextWidth);
            f.ScrollX = Math.Clamp(f.ScrollX, 0, maxX);
            _horizontal.Maximum = maxX;
            _horizontal.ViewportSize = TextWidth;
            _horizontal.LargeChange = Math.Max(CharWidth, TextWidth / 2);
            _horizontal.SmallChange = CharWidth * 4;
            _horizontal.Value = f.ScrollX;
            _horizontal.Visibility = maxX > 0 ? Visibility.Visible : Visibility.Collapsed;
            NotifyImeOfLayout();
        }
        finally
        {
            _updatingBars = false;
        }
    }

    /// <summary>Desplaza para que el cursor principal se vea (con tres líneas de margen, o en el centro).</summary>
    private void EnsureVisible(bool center = false)
    {
        if (_file is not { } f || _renderer is null) return;
        var caret = f.Document.PositionOf(f.Editing.Primary.Active);
        f.Folding.Reveal(caret.Line);
        double y = f.Folding.RowOfLine(caret.Line) * LineHeight;
        double margin = Math.Min(3 * LineHeight, ViewHeight / 3);
        if (center && (y < f.ScrollY || y + LineHeight > f.ScrollY + ViewHeight)) f.ScrollY = y - ViewHeight / 2;
        else if (y < f.ScrollY + margin) f.ScrollY = y - margin;
        else if (y + LineHeight > f.ScrollY + ViewHeight - margin) f.ScrollY = y + LineHeight + margin - ViewHeight;
        float x = CaretX(caret.Line, caret.Column);
        if (x < f.ScrollX) f.ScrollX = Math.Max(0, x - CharWidth * 4);
        else if (x > f.ScrollX + TextWidth - CharWidth * 2) f.ScrollX = x - TextWidth + CharWidth * 8;
        UpdateBars();
        Invalidate();
    }

    // ---- Pintado ----

    private void Start()
    {
        try
        {
            _renderer ??= new CodeRenderer();
            _renderer.SetFont(FontSizeDip, _file?.Editing.TabSize ?? 2);
            Resize();
            SwapChainPanelNative.SetSwapChain(_panel, _renderer.NativeSwapChain);
            _maxWidth = _file is { } f ? MeasureWidest(f) : 0;
            UpdateBars();
            Invalidate();
        }
        catch (InvalidOperationException e)
        {
            // Sin Direct2D (un controlador roto) el editor no puede pintar: se dice en lugar de tumbar la pestaña.
            Content = new TextBlock { Text = "No se pudo iniciar el editor de código (Direct2D): " + e.Message, Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap };
        }
    }

    private void Stop()
    {
        _blink.Stop();
        _idle.Stop();
        if (_rendering) CompositionTarget.Rendering -= OnRendering;
        _rendering = false;
        if (_renderer is not null)
        {
            SwapChainPanelNative.SetSwapChain(_panel, 0);
            _renderer.Dispose();
            _renderer = null;
        }
    }

    private void Resize()
    {
        if (_renderer is null) return;
        _renderer.Resize((int)Math.Round(_panel.ActualWidth * _panel.CompositionScaleX), (int)Math.Round(_panel.ActualHeight * _panel.CompositionScaleY), _panel.CompositionScaleX);
        UpdateBars();
    }

    /// <summary>Pide un cuadro en el próximo vsync (varios avisos seguidos dan uno).</summary>
    public void Invalidate()
    {
        _dirty = true;
        if (_rendering || _renderer is null) return;
        _rendering = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, object e)
    {
        CompositionTarget.Rendering -= OnRendering;
        _rendering = false;
        if (_dirty) Render();
    }

    /// <summary>Pinta un cuadro ya; <paramref name="syncInterval"/> 0 no espera al vsync (para medir).</summary>
    public void Render(uint syncInterval = 1)
    {
        _dirty = false;
        if (_renderer is not { Ready: true } r || ViewWidth < 1 || ViewHeight < 1) return;
        var clock = Stopwatch.StartNew();
        r.Begin(_colors.Background);
        if (_file is { } f) Paint(r, f);
        bool ok = r.End(syncInterval);
        LastFrameMs = clock.Elapsed.TotalMilliseconds;
        FramesRendered++;
        if (_keyStamp != 0)
        {
            LastKeyToFrameMs = Stopwatch.GetElapsedTime(_keyStamp).TotalMilliseconds;
            _keyStamp = 0;
        }

        if (!ok)
        {
            // Dispositivo perdido (cambio de GPU, controlador reiniciado): se rehace el pintor.
            Stop();
            Start();
        }
    }

    private void Paint(CodeRenderer r, CodeFile f)
    {
        var doc = f.Document;
        float lh = LineHeight, left = TextLeft, cw = CharWidth;
        int firstRow = (int)(f.ScrollY / lh);
        int rows = (int)Math.Ceiling(ViewHeight / lh) + 1;
        float offsetY = -(float)(f.ScrollY - firstRow * lh);
        var primary = f.Editing.Primary;
        int caretLine = doc.LineOf(primary.Active);
        PrepareSemantic(f);
        PrepareMatches(f);
        var bracket = MatchingBracket(f);

        // Texto y lo que va debajo y encima de él, recortado a su zona.
        r.Clip(left, 0, TextWidth, ViewHeight);
        for (int i = 0; i < rows; i++)
        {
            int row = firstRow + i;
            if (row >= RowCount) break;
            int line = f.Folding.LineOfRow(row);
            float y = offsetY + i * lh;
            float x0 = left - (float)f.ScrollX;
            nint layout = LineLayout(r, f, line);
            int lineStart = doc.LineStart(line), lineLength = doc.LineLength(line);
            if (line == caretLine && f.Editing.Selections.Count == 1 && primary.IsEmpty) r.FillRect(left, y, TextWidth, lh, _colors.CurrentLine);

            // Guías de sangría: una raya por nivel en la sangría de la línea (o de la siguiente con texto si está vacía).
            int indent = IndentColumns(f, line);
            for (int level = f.Editing.TabSize; level < indent; level += f.Editing.TabSize)
                r.Line(x0 + level * cw + 0.5f, y, x0 + level * cw + 0.5f, y + lh, _colors.Guide);

            foreach (var m in _matches)
            {
                if (m.Offset + m.Length < lineStart || m.Offset > lineStart + lineLength) continue;
                int s = Math.Max(m.Offset, lineStart) - lineStart, e = Math.Min(m.Offset + m.Length, lineStart + lineLength) - lineStart;
                float sx = CodeRenderer.CaretX(layout, s), ex = CodeRenderer.CaretX(layout, e);
                r.FillRect(x0 + sx, y, Math.Max(2, ex - sx), lh, _colors.Match);
            }

            // La línea donde está parado el depurador, debajo de la selección.
            if (line == _executionLine) r.FillRect(x0 - 4, y, ViewWidth, lh, _colors.Match);

            foreach (var s in f.Editing.Selections)
            {
                if (s.IsEmpty || s.End < lineStart || s.Start > lineStart + lineLength + 1) continue;
                int a = Math.Max(s.Start, lineStart) - lineStart, b = Math.Min(s.End, lineStart + lineLength) - lineStart;
                float sx = CodeRenderer.CaretX(layout, a), ex = CodeRenderer.CaretX(layout, b);
                // El salto de línea seleccionado se ve como medio carácter más.
                if (s.End > lineStart + lineLength) ex += cw / 2;
                r.FillRect(x0 + sx, y, ex - sx, lh, _hasFocus ? _colors.Selection : _colors.SelectionInactive);
            }

            if (bracket is { } br)
            {
                foreach (int at in new[] { br.A, br.B })
                {
                    if (at < lineStart || at >= lineStart + lineLength) continue;
                    float sx = CodeRenderer.CaretX(layout, at - lineStart), ex = CodeRenderer.CaretX(layout, at - lineStart + 1);
                    r.DrawRect(x0 + sx, y + 1, ex - sx, lh - 2, _colors.Bracket);
                }
            }

            r.DrawLayout(layout, x0, y, _colors.Text);

            if (_composition is { } comp && comp.Length > 0 && doc.LineOf(comp.Start) == line)
            {
                float sx = CodeRenderer.CaretX(layout, comp.Start - lineStart), ex = CodeRenderer.CaretX(layout, Math.Min(comp.Start + comp.Length, lineStart + lineLength) - lineStart);
                r.Line(x0 + sx, y + lh - 2, x0 + ex, y + lh - 2, _colors.Text, 1.5f);
            }

            foreach (var d in f.Diagnostics)
            {
                if (d.Start.Line != line) continue;
                var (_, s, e) = f.Span(d);
                float sx = CodeRenderer.CaretX(layout, s), ex = Math.Max(CodeRenderer.CaretX(layout, e), sx + cw);
                r.Squiggle(x0 + sx, x0 + ex, y + lh - 1.5f, Severity(d.Severity));
            }

            if (f.Folding.CollapsedAt(line) is not null)
            {
                float ex = CodeRenderer.CaretX(layout, lineLength) + cw;
                r.DrawRect(x0 + ex, y + 2, cw * 3, lh - 4, _colors.FoldMarker);
                r.Text("…", x0 + ex + cw * 0.6f, y - 1, _colors.FoldMarker);
            }

            if (_hasFocus && _caretOn)
            {
                foreach (var s in f.Editing.Selections)
                {
                    if (s.Active < lineStart || s.Active > lineStart + lineLength) continue;
                    float cx = CodeRenderer.CaretX(layout, s.Active - lineStart);
                    r.FillRect(x0 + cx - 0.5f, y + 1, 2, lh - 2, _colors.Caret);
                }
            }
        }

        r.Unclip();

        // Margen: puntos de parada, números (con el color del peor diagnóstico de la línea) y plegado.
        r.FillRect(0, 0, left, ViewHeight, _colors.Background);
        var worst = new Dictionary<int, DiagnosticSeverity>();
        foreach (var d in f.Diagnostics)
            if (!worst.TryGetValue(d.Start.Line, out var w) || d.Severity < w) worst[d.Start.Line] = d.Severity;
        for (int i = 0; i < rows; i++)
        {
            int row = firstRow + i;
            if (row >= RowCount) break;
            int line = f.Folding.LineOfRow(row);
            float y = offsetY + i * lh;
            if (f.Breakpoints.Contains(line)) r.Dot(BreakpointColumn / 2 + 1, y + lh / 2, 5, _colors.Breakpoint);
            // La chincheta del comentario: abajo del punto de parada si lo hay, centrada si no.
            if (CommentLines.TryGetValue(line, out uint comment)) r.Dot(BreakpointColumn / 2 + 1, f.Breakpoints.Contains(line) ? y + lh - 3 : y + lh / 2, 3.5f, comment);
            if (line == _executionLine) r.Chevron(BreakpointColumn / 2 + 1, y + lh / 2, 10, false, _colors.Warning);
            uint numberColor = worst.TryGetValue(line, out var sev) ? Severity(sev) : line == caretLine ? _colors.CurrentLineNumber : _colors.LineNumber;
            r.Text((line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), 0, y, numberColor, right: BreakpointColumn + NumberWidth - 6);
            if (f.Folding.Ranges.Any(fr => fr.StartLine == line))
                r.Chevron(BreakpointColumn + NumberWidth + FoldColumn / 2, y + lh / 2, 8, f.Folding.CollapsedAt(line) is null, _colors.FoldMarker);
        }

        PaintMinimap(r, f, firstRow);
    }

    // Minimapa: cada línea es una tira de 2 DIP con sus tokens como barras de color; se desplaza en proporción, como el de VS Code.
    private void PaintMinimap(CodeRenderer r, CodeFile f, int firstRow)
    {
        float x = ViewWidth - MinimapWidth;
        r.FillRect(x, 0, MinimapWidth, ViewHeight, _colors.Background);
        r.Line(x, 0, x, ViewHeight, _colors.Guide);
        int capacity = (int)(ViewHeight / MinimapLine);
        int top = MinimapTop(f, capacity);
        float scale = Math.Min(1, (MinimapWidth - 8) / (120 * 1f));
        for (int i = 0; i < capacity; i++)
        {
            int row = top + i;
            if (row >= RowCount) break;
            int line = f.Folding.LineOfRow(row);
            f.Highlighter.Tokens(line, _tokens);
            string text = f.Document.GetLine(line);
            float y = i * MinimapLine;
            foreach (var t in _tokens)
            {
                if (t.Start >= 120 || string.IsNullOrWhiteSpace(text.Substring(t.Start, Math.Min(t.Length, text.Length - t.Start)))) continue;
                float sx = x + 4 + f.Editing.VisualColumn(line, t.Start) * scale;
                float w = Math.Min(t.Length, 120 - t.Start) * scale;
                r.FillRect(sx, y, Math.Max(1, w), MinimapLine - 0.5f, (_colors.Token(t.Kind) & 0x00FFFFFF) | 0x99000000);
            }
        }

        float viewTop = (firstRow - top) * MinimapLine;
        r.FillRect(x + 1, viewTop, MinimapWidth - 1, VisibleRows * MinimapLine, _colors.MinimapView);
    }

    private int MinimapTop(CodeFile f, int capacity)
    {
        if (RowCount <= capacity) return 0;
        double maxScroll = Math.Max(1, (RowCount - VisibleRows) * LineHeight);
        double fraction = Math.Clamp(f.ScrollY / maxScroll, 0, 1);
        return (int)(fraction * (RowCount - capacity));
    }

    private uint Severity(DiagnosticSeverity s) => s switch
    {
        DiagnosticSeverity.Error => _colors.Error,
        DiagnosticSeverity.Warning => _colors.Warning,
        _ => _colors.Info,
    };

    private static int IndentColumns(CodeFile f, int line)
    {
        for (int l = line; l < Math.Min(f.Document.LineCount, line + 50); l++)
        {
            string text = f.Document.GetLine(l);
            if (string.IsNullOrWhiteSpace(text)) continue;
            return f.Editing.VisualColumn(l, CodeEditingIndent(text));
        }

        return 0;
    }

    private static int CodeEditingIndent(string text)
    {
        int i = 0;
        while (i < text.Length && text[i] is ' ' or '\t') i++;
        return i;
    }

    /// <summary>La disposición coloreada de una línea (de la caché del pintor si el texto, el estado y los tokens no cambiaron).</summary>
    private nint LineLayout(CodeRenderer r, CodeFile f, int line)
    {
        string text = f.Document.GetLine(line);
        var state = f.Highlighter.StateAt(line);
        f.Highlighter.Tokens(line, _tokens);
        string key = text + "\u0001" + (char)('0' + (int)state);
        if (_semanticByLine.TryGetValue(line, out var semantic))
        {
            // Los del LSP mandan: se parten los del léxico donde caen y se ponen encima.
            foreach (var s in semantic)
            {
                _tokens.Add(new CodeToken(s.Column, Math.Min(s.Length, Math.Max(0, text.Length - s.Column)), s.Kind));
                key += $"\u0002{s.Column},{s.Length},{(int)s.Kind}";
            }
        }

        return r.Layout(key, text, _tokens, _colors);
    }

    private void PrepareSemantic(CodeFile f)
    {
        if (_semanticVersion == f.SemanticVersion) return;
        _semanticVersion = f.SemanticVersion;
        _semanticByLine = f.SemanticTokens.GroupBy(t => t.Line).ToDictionary(g => g.Key, g => g.ToList());
    }

    private void PrepareMatches(CodeFile f)
    {
        if (_matchesFor.Version == f.Document.Version && ReferenceEquals(_matchesFor.Query, _search)) return;
        _matchesFor = (f.Document.Version, _search);
        _matches = _search is { } q && q.Error() is null ? TextSearch.FindAll(f.Document, q, 20_000) : [];
    }

    /// <summary>La x (desde el borde del texto, sin desplazamiento) de una columna de una línea.</summary>
    private float CaretX(int line, int column)
    {
        if (_renderer is null || _file is null) return column * CharWidth;
        return CodeRenderer.CaretX(LineLayout(_renderer, _file, line), column);
    }

    /// <summary>La llave, paréntesis o corchete que empareja con el que hay junto al cursor, fuera de cadenas y comentarios.</summary>
    private (int A, int B)? MatchingBracket(CodeFile f)
    {
        var s = f.Editing.Primary;
        if (!s.IsEmpty || f.Document.Length == 0) return null;
        foreach (int at in new[] { s.Active, s.Active - 1 })
        {
            if (at < 0 || at >= f.Document.Length) continue;
            char c = f.Document[at];
            int dir = c is '(' or '[' or '{' ? 1 : c is ')' or ']' or '}' ? -1 : 0;
            if (dir == 0 || !IsCode(f, at)) continue;
            char open = dir > 0 ? c : c switch { ')' => '(', ']' => '[', _ => '{' };
            char close = dir > 0 ? c switch { '(' => ')', '[' => ']', _ => '}' } : c;
            int depth = 0;
            // Como mucho 20 000 caracteres de búsqueda: en un archivo enorme sin pareja no se cuelga el cuadro.
            for (int i = at, n = 0; i >= 0 && i < f.Document.Length && n < 20_000; i += dir, n++)
            {
                char ch = f.Document[i];
                if (ch != open && ch != close) continue;
                if (!IsCode(f, i)) continue;
                depth += ch == open ? dir : -dir;
                if (depth == 0) return (at, i);
            }
        }

        return null;
    }

    private bool IsCode(CodeFile f, int offset)
    {
        var p = f.Document.PositionOf(offset);
        f.Highlighter.Tokens(p.Line, _tokens);
        foreach (var t in _tokens)
            if (p.Column >= t.Start && p.Column < t.Start + t.Length)
                return t.Kind is not (CodeTokenKind.Comment or CodeTokenKind.StringLiteral or CodeTokenKind.CharLiteral);
        return true;
    }

    // ---- Pruebas de impacto ----

    /// <summary>El desplazamiento del texto bajo un punto del panel (DIP), y la fila; fuera del texto se ajusta al borde.</summary>
    internal int OffsetAt(Windows.Foundation.Point point, out TextPosition position)
    {
        position = default;
        if (_file is not { } f || _renderer is null) return 0;
        int row = Math.Clamp((int)((point.Y + f.ScrollY) / LineHeight), 0, RowCount - 1);
        int line = f.Folding.LineOfRow(row);
        float x = (float)(point.X - TextLeft + f.ScrollX);
        int column = x <= 0 ? 0 : CodeRenderer.ColumnAt(LineLayout(_renderer, f, line), x);
        column = Math.Clamp(column, 0, f.Document.LineLength(line));
        position = new TextPosition(line, column);
        return f.Document.OffsetOf(position);
    }

    /// <summary>El rectángulo (DIP del control) del carácter en <paramref name="offset"/>, para el IME y para Narrador.</summary>
    internal Windows.Foundation.Rect CharRect(int offset)
    {
        if (_file is not { } f) return default;
        var p = f.Document.PositionOf(Math.Clamp(offset, 0, f.Document.Length));
        float x = TextLeft + CaretX(p.Line, p.Column) - (float)f.ScrollX;
        float x1 = TextLeft + CaretX(p.Line, Math.Min(p.Column + 1, f.Document.LineLength(p.Line))) - (float)f.ScrollX;
        float y = (float)(f.Folding.RowOfLine(p.Line) * LineHeight - f.ScrollY);
        return new Windows.Foundation.Rect(x, y, Math.Max(1, x1 - x), LineHeight);
    }

    /// <summary>Las líneas que se ven ahora (para <c>GetVisibleRanges</c> de UI Automation).</summary>
    internal (int FirstLine, int LastLine) VisibleLines()
    {
        if (_file is not { } f) return (0, 0);
        int first = (int)(f.ScrollY / LineHeight);
        int last = Math.Min(RowCount - 1, first + VisibleRows);
        return (f.Folding.LineOfRow(first), f.Folding.LineOfRow(last));
    }

    /// <summary>Lleva la vista para que se vea esa línea (ScrollIntoView de UI Automation).</summary>
    internal void ScrollToLine(int line)
    {
        if (_file is not { } f) return;
        f.Folding.Reveal(line);
        double y = f.Folding.RowOfLine(line) * LineHeight;
        if (y < f.ScrollY || y + LineHeight > f.ScrollY + ViewHeight) f.ScrollY = y - ViewHeight / 3;
        UpdateBars();
        Invalidate();
    }

    /// <summary>Desplaza la vista una cantidad de filas (la autoprueba mide así los cuadros al desplazar).</summary>
    public void ScrollRows(double rows)
    {
        if (_file is not { } f) return;
        f.ScrollY += rows * LineHeight;
        UpdateBars();
        _dirty = true;
    }
}
