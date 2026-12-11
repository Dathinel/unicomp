// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Unicomp.App.Views.Code;

/// <summary>Teclado, ratón y portapapeles del editor: cada tecla es una orden de <see cref="CodeEditing"/> (sin WinUI, con pruebas).</summary>
internal sealed partial class CodeEditor
{
    private bool _chordK;
    private char _highSurrogate;
    private string? _wholeLineClip;
    private bool _dragging;
    private bool _columnDrag;
    private bool _minimapDrag;
    private int _dragAnchor;
    private TextPosition _columnAnchor;
    private int _clicks;
    private long _lastClick;
    private Windows.Foundation.Point _lastClickPoint;
    private int _gutterLineAnchor = -1;

    private void InitializeInput()
    {
        CharacterReceived += OnCharacterReceived;
        GotFocus += (_, _) =>
        {
            _hasFocus = true;
            _caretOn = true;
            _blink.Start();
            ImeFocus(true);
            Invalidate();
        };
        LostFocus += (_, _) =>
        {
            _hasFocus = false;
            _blink.Stop();
            ImeFocus(false);
            Invalidate();
        };
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += (_, _) => { _dragging = false; _minimapDrag = false; };
        PointerWheelChanged += OnWheel;
        PointerExited += (_, _) => HideHoverSoon();
        ContextRequested += OnContextRequested;
    }

    private static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private static bool Ctrl => Down(VirtualKey.Control);

    private static bool Shift => Down(VirtualKey.Shift);

    private static bool Alt => Down(VirtualKey.Menu);

    protected override void OnKeyDown(KeyRoutedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (_file is not { } f) return;
        _keyStamp = Stopwatch.GetTimestamp();
        if (HandleCompletionKey(e.Key))
        {
            e.Handled = true;
            return;
        }

        bool ctrl = Ctrl, shift = Shift, alt = Alt;
        var ed = f.Editing;
        bool handled = true;
        bool reveal = true;
        if (_chordK)
        {
            _chordK = false;
            switch (e.Key)
            {
                case VirtualKey.Number0: f.Folding.SetAll(true); break;
                case VirtualKey.J: f.Folding.SetAll(false); break;
                case VirtualKey.L: f.Folding.Toggle(FoldStartAt(f, f.Document.LineOf(ed.Primary.Active))); break;
                case VirtualKey.C: ed.ToggleLineComment(); break;
                default: handled = false; break;
            }

            e.Handled = handled;
            if (handled) AfterEdit(reveal);
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Left when alt && !ctrl: handled = false; break;
            case VirtualKey.Left: ed.Move(ctrl ? CaretMove.WordLeft : CaretMove.Left, shift); break;
            case VirtualKey.Right: ed.Move(ctrl ? CaretMove.WordRight : CaretMove.Right, shift); break;
            case VirtualKey.Up when alt && shift: ed.DuplicateLines(down: false); break;
            case VirtualKey.Down when alt && shift: ed.DuplicateLines(down: true); break;
            case VirtualKey.Up when ctrl && alt: ed.AddCaretVertical(-1); break;
            case VirtualKey.Down when ctrl && alt: ed.AddCaretVertical(1); break;
            case VirtualKey.Up when alt: ed.MoveLines(-1); break;
            case VirtualKey.Down when alt: ed.MoveLines(1); break;
            case VirtualKey.Up when ctrl: ScrollRows(-1); UpdateBars(); reveal = false; break;
            case VirtualKey.Down when ctrl: ScrollRows(1); UpdateBars(); reveal = false; break;
            case VirtualKey.Up: ed.Move(CaretMove.Up, shift); break;
            case VirtualKey.Down: ed.Move(CaretMove.Down, shift); break;
            case VirtualKey.PageUp: ed.Move(CaretMove.PageUp, shift, VisibleRows - 1); ScrollRows(-(VisibleRows - 1)); break;
            case VirtualKey.PageDown: ed.Move(CaretMove.PageDown, shift, VisibleRows - 1); ScrollRows(VisibleRows - 1); break;
            case VirtualKey.Home: ed.Move(ctrl ? CaretMove.DocumentStart : CaretMove.LineStart, shift); break;
            case VirtualKey.End: ed.Move(ctrl ? CaretMove.DocumentEnd : CaretMove.LineEnd, shift); break;
            case VirtualKey.Back when ctrl: ed.DeleteWord(-1); break;
            case VirtualKey.Back: ed.Backspace(); MaybeComplete(f, null); break;
            case VirtualKey.Delete when ctrl: ed.DeleteWord(1); break;
            case VirtualKey.Delete when shift: Clipboard(ed.Cut(), wholeLines: true); break;
            case VirtualKey.Delete: ed.DeleteForward(); break;
            case VirtualKey.Enter when !ctrl && !alt: ed.NewLine(); break;
            case VirtualKey.Tab when !ctrl && !alt: if (shift) ed.Outdent(); else ed.Indent(); break;
            case VirtualKey.Escape:
                if (CloseCompletion() | HideSignature() | HideHover()) break;
                if (!ed.CollapseToPrimary()) handled = false;
                break;
            case VirtualKey.Insert when shift: _ = PasteAsync(); break;
            case VirtualKey.Insert when ctrl: Copy(); reveal = false; break;
            case VirtualKey.F3: FindNextRequested?.Invoke(shift); reveal = false; break;
            case VirtualKey.F8: GoToProblem(f, shift); reveal = false; break;
            case VirtualKey.F12: _ = GoToDefinitionAsync(); reveal = false; break;
            case VirtualKey.F2: StartRename(); reveal = false; break;
            case VirtualKey.F when shift && alt: _ = FormatAsync(); break;
            case VirtualKey.Space when ctrl && shift: _ = SignatureAsync(); reveal = false; break;
            case VirtualKey.Space when ctrl: _ = CompleteAsync(f, explicitly: true); reveal = false; break;
            default:
                if (!ctrl || alt) { handled = false; break; }
                handled = CtrlKey(f, e.Key, shift, ref reveal);
                break;
        }

        e.Handled = handled;
        if (handled) AfterEdit(reveal);
        else _keyStamp = 0;
    }

    /// <summary>Las de Ctrl+letra (y Ctrl+signo): lo que no es del editor sigue hacia los atajos de la ventana.</summary>
    private bool CtrlKey(CodeFile f, VirtualKey key, bool shift, ref bool reveal)
    {
        var ed = f.Editing;
        switch (key)
        {
            case VirtualKey.A: ed.SelectAll(); reveal = false; return true;
            case VirtualKey.C: Copy(); reveal = false; return true;
            case VirtualKey.X: Clipboard(ed.Cut(), wholeLines: ed.Selections.All(s => s.IsEmpty)); return true;
            case VirtualKey.V: _ = PasteAsync(); return true;
            case VirtualKey.Z when shift: ed.Redo(); return true;
            case VirtualKey.Z: ed.Undo(); return true;
            case VirtualKey.Y: ed.Redo(); return true;
            case VirtualKey.D: ed.AddNextOccurrence(); return true;
            case VirtualKey.L: ed.SelectLine(f.Document.LineOf(ed.Primary.Active)); return true;
            case VirtualKey.K when shift: ed.DeleteLines(); return true;
            case VirtualKey.K: _chordK = true; reveal = false; return true;
            case VirtualKey.F: FindRequested?.Invoke(false, SelectedWordForFind(f)); reveal = false; return true;
            case VirtualKey.H: FindRequested?.Invoke(true, SelectedWordForFind(f)); reveal = false; return true;
            case VirtualKey.Number7 when shift: ed.ToggleLineComment(); return true; // «/» en el teclado español
            case (VirtualKey)191 or VirtualKey.Divide: ed.ToggleLineComment(); return true; // «/» en el de EE. UU. y en el numérico
            case (VirtualKey)219 when shift: f.Folding.Toggle(FoldStartAt(f, f.Document.LineOf(ed.Primary.Active))); return true;
            case (VirtualKey)221 when shift: f.Folding.Reveal(f.Document.LineOf(ed.Primary.Active) + 1); return true;
            case (VirtualKey)187 or VirtualKey.Add: Zoom(1); reveal = false; return true;
            case (VirtualKey)189 or VirtualKey.Subtract: Zoom(-1); reveal = false; return true;
            case VirtualKey.Number0 or VirtualKey.NumberPad0: Zoom(0); reveal = false; return true;
            default: return false;
        }
    }

    private static string? SelectedWordForFind(CodeFile f)
    {
        var s = f.Editing.Primary;
        if (!s.IsEmpty) return s.Length < 200 && f.Document.LineOf(s.Start) == f.Document.LineOf(s.End) ? f.Document.GetText(s.Start, s.Length) : null;
        var (ws, we) = f.Editing.WordAt(s.Active);
        string w = f.Document.GetText(ws, we - ws);
        return w.Any(char.IsLetterOrDigit) ? w : null;
    }

    private static int FoldStartAt(CodeFile f, int line)
    {
        // El tramo más interior que contiene la línea (o que empieza en ella).
        var range = f.Folding.Ranges.Where(r => r.StartLine <= line && line <= r.EndLine).OrderByDescending(r => r.StartLine).FirstOrDefault();
        return range.EndLine > range.StartLine ? range.StartLine : line;
    }

    private void AfterEdit(bool reveal)
    {
        _caretOn = true;
        if (reveal) EnsureVisible();
        Invalidate();
    }

    private void OnCharacterReceived(UIElement sender, CharacterReceivedRoutedEventArgs e)
    {
        if (_file is not { } f) return;
        char c = e.Character;
        // Ctrl sin Alt no escribe; Ctrl+Alt es AltGr («@», «#», «[» en el teclado español) y sí.
        if (c < ' ' || c == '\x7F' || (Ctrl && !Alt)) return;
        e.Handled = true;
        if (char.IsHighSurrogate(c))
        {
            _highSurrogate = c;
            return;
        }

        string text = char.IsLowSurrogate(c) && _highSurrogate != '\0' ? string.Concat(_highSurrogate, c) : c.ToString();
        _highSurrogate = '\0';
        if (ImeAlreadyTyped(text)) return;
        _keyStamp = Stopwatch.GetTimestamp();
        TypeText(f, text);
    }

    /// <summary>Modo caos: escribe <paramref name="text"/> como el teclado, en el archivo abierto; <c>false</c> si no hay ninguno.</summary>
    internal bool ChaosType(string text)
    {
        if (_file is not { } f) return false;
        TypeText(f, text);
        return true;
    }

    /// <summary>Lo escrito por el teclado o por el IME fuera de una composición: en cada cursor, y lo que dispara el autocompletado.</summary>
    private void TypeText(CodeFile f, string text)
    {
        f.Editing.Type(text);
        AfterEdit(true);
        MaybeComplete(f, text);
        if (text is "(" or ",") _ = SignatureAsync();
        else if (text == ")") HideSignature();
    }

    // ---- Portapapeles ----

    private void Copy()
    {
        if (_file is not { } f) return;
        string text = f.Editing.Copy(out bool whole);
        Clipboard(text, whole);
    }

    private void Clipboard(string text, bool wholeLines)
    {
        if (text.Length == 0) return;
        var data = new DataPackage();
        // Al portapapeles con los finales del archivo, para que el Bloc de notas o el Arduino IDE lo peguen igual.
        string eol = _file?.Document.LineEnding ?? "\r\n";
        data.SetText(eol == "\n" ? text : text.Replace("\n", eol, StringComparison.Ordinal));
        Shell.SystemAccess.SetClipboard(data);
        _wholeLineClip = wholeLines ? text : null;
    }

    private async Task PasteAsync()
    {
        if (_file is not { } f) return;
        var content = Shell.SystemAccess.ClipboardContent();
        if (!content.Contains(StandardDataFormats.Text)) return;
        string text = (await content.GetTextAsync()).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!ReferenceEquals(_file, f)) return;
        f.Editing.Paste(text, wholeLines: _wholeLineClip is not null && _wholeLineClip == text);
        AfterEdit(true);
    }

    // ---- Ratón ----

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_file is not { } f) return;
        var point = e.GetCurrentPoint(_panel);
        var p = point.Position;
        Focus(FocusState.Pointer);
        HideHover();
        CloseCompletion();
        if (point.Properties.IsRightButtonPressed)
        {
            if (p.X < BreakpointColumn && BreakpointMenuRequested is { } menu)
            {
                // En el margen de los puntos de parada: su menú (condición, contador, quitar), como VS Code.
                int bpRow = Math.Clamp((int)((p.Y + f.ScrollY) / LineHeight), 0, RowCount - 1);
                e.Handled = true;
                menu(f.Folding.LineOfRow(bpRow), p);
                return;
            }
            // El botón derecho en una selección la deja; fuera, mueve el cursor allí (para el menú).
            int at = OffsetAt(p, out _);
            if (!f.Editing.Selections.Any(s => s.Start <= at && at <= s.End)) f.Editing.SetCaret(at);
            return;
        }

        if (!point.Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        CapturePointer(e.Pointer);
        if (p.X >= ViewWidth - MinimapWidth)
        {
            _minimapDrag = true;
            ScrollFromMinimap(f, p.Y);
            return;
        }

        int row = Math.Clamp((int)((p.Y + f.ScrollY) / LineHeight), 0, RowCount - 1);
        int line = f.Folding.LineOfRow(row);
        if (p.X < TextLeft)
        {
            if (p.X < BreakpointColumn)
            {
                if (!f.Breakpoints.Remove(line)) f.Breakpoints.Add(line);
                BreakpointToggled?.Invoke(line);
            }
            else if (p.X >= BreakpointColumn + NumberWidth)
            {
                f.Folding.Toggle(line);
                UpdateBars();
            }
            else
            {
                // En los números: la línea entera, y arrastrar elige varias.
                _gutterLineAnchor = line;
                _dragging = true;
                SelectLines(f, line, line);
            }

            Invalidate();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        bool near = Math.Abs(p.X - _lastClickPoint.X) < 4 && Math.Abs(p.Y - _lastClickPoint.Y) < 4;
        _clicks = near && Stopwatch.GetElapsedTime(_lastClick, now).TotalMilliseconds < 500 ? _clicks % 3 + 1 : 1;
        _lastClick = now;
        _lastClickPoint = p;
        int offset = OffsetAt(p, out var pos);
        bool ctrl = Ctrl, shift = Shift, alt = Alt;
        if (ctrl && _clicks == 1 && !alt)
        {
            f.Editing.SetCaret(offset);
            _ = GoToDefinitionAsync();
            return;
        }

        _dragging = true;
        _columnDrag = false;
        if (alt && shift)
        {
            _columnDrag = true;
            _columnAnchor = f.Document.PositionOf(f.Editing.Primary.Anchor);
            f.Editing.ColumnSelect(_columnAnchor, pos);
        }
        else if (alt)
        {
            f.Editing.AddCaret(offset);
            _dragging = false;
        }
        else if (_clicks == 2) f.Editing.SelectWord(offset);
        else if (_clicks == 3) f.Editing.SelectLine(pos.Line);
        else if (shift) f.Editing.SetSelection(f.Editing.Primary.Anchor, offset);
        else f.Editing.SetCaret(offset);
        _dragAnchor = f.Editing.Primary.Anchor;
        if (!alt && !shift && _clicks == 1) _columnAnchor = pos;
        Invalidate();
    }

    private static void SelectLines(CodeFile f, int from, int to)
    {
        int first = Math.Min(from, to), last = Math.Max(from, to);
        int end = last + 1 < f.Document.LineCount ? f.Document.LineStart(last + 1) : f.Document.Length;
        if (to >= from) f.Editing.SetSelection(f.Document.LineStart(first), end);
        else f.Editing.SetSelection(end, f.Document.LineStart(first));
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_file is not { } f) return;
        var p = e.GetCurrentPoint(_panel).Position;
        if (_minimapDrag)
        {
            ScrollFromMinimap(f, p.Y);
            return;
        }

        if (!_dragging)
        {
            ProtectedCursor = InputSystemCursor.Create(p.X >= TextLeft && p.X < ViewWidth - MinimapWidth ? InputSystemCursorShape.IBeam : InputSystemCursorShape.Arrow);
            PlanHover(p);
            return;
        }

        // Arrastrar fuera de la vista la desplaza (una fila por evento, como el resto de editores).
        if (p.Y < 0) ScrollRows(-1);
        else if (p.Y > ViewHeight) ScrollRows(1);
        UpdateBars();
        int offset = OffsetAt(new Windows.Foundation.Point(p.X, Math.Clamp(p.Y, 0, ViewHeight - 1)), out var pos);
        if (_gutterLineAnchor >= 0) SelectLines(f, _gutterLineAnchor, pos.Line);
        else if (_columnDrag) f.Editing.ColumnSelect(_columnAnchor, pos);
        else if (_clicks == 2)
        {
            var (ws, we) = f.Editing.WordAt(offset);
            var (aws, awe) = f.Editing.WordAt(_dragAnchor);
            f.Editing.SetSelection(offset < _dragAnchor ? awe : aws, offset < _dragAnchor ? ws : we);
        }
        else if (_clicks == 3) SelectLines(f, f.Document.LineOf(_dragAnchor), pos.Line);
        else f.Editing.SetSelection(_dragAnchor, offset);
        Invalidate();
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        _minimapDrag = false;
        _gutterLineAnchor = -1;
        ReleasePointerCapture(e.Pointer);
    }

    private void ScrollFromMinimap(CodeFile f, double y)
    {
        int capacity = (int)(ViewHeight / MinimapLine);
        int top = MinimapTop(f, capacity);
        int row = top + (int)(y / MinimapLine) - VisibleRows / 2;
        f.ScrollY = Math.Max(0, row) * LineHeight;
        UpdateBars();
        Invalidate();
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_file is not { } f) return;
        var props = e.GetCurrentPoint(_panel).Properties;
        int delta = props.MouseWheelDelta;
        e.Handled = true;
        if (Ctrl)
        {
            Zoom(delta > 0 ? 1 : -1);
            return;
        }

        if (props.IsHorizontalMouseWheel || Shift) f.ScrollX = Math.Max(0, f.ScrollX + (props.IsHorizontalMouseWheel ? delta : -delta) / 120.0 * CharWidth * 6);
        else f.ScrollY -= delta / 120.0 * 3 * LineHeight;
        UpdateBars();
        Invalidate();
    }

    /// <summary>Ctrl+rueda o Ctrl+más/menos: un punto arriba o abajo; 0 vuelve a 14.</summary>
    private void Zoom(int direction)
    {
        FontSizeDip = direction == 0 ? 14 : Math.Clamp(FontSizeDip + direction, 8, 32);
        _renderer?.SetFont(FontSizeDip, _file?.Editing.TabSize ?? 2);
        if (_file is { } f) _maxWidth = MeasureWidest(f);
        UpdateBars();
        Invalidate();
    }

    private void GoToProblem(CodeFile f, bool backward)
    {
        if (f.NextDiagnostic(f.Document.PositionOf(f.Editing.Primary.Active), backward) is not { } d) return;
        var (line, s, e) = f.Span(d);
        Reveal(new TextPosition(line, s), new TextPosition(line, e));
        ShowHoverText(d.Message + (d.Context is { } c ? $"\n{c}" : ""), CharRect(f.Document.OffsetOf(new TextPosition(line, s))));
    }

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs e)
    {
        if (_file is not { } f) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        void Item(string text, string keys, Action action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = text, IsEnabled = enabled, KeyboardAcceleratorTextOverride = keys };
            item.Click += (_, _) => { action(); AfterEdit(true); };
            menu.Items.Add(item);
        }

        bool selection = f.Editing.Selections.Any(s => !s.IsEmpty);
        Item("Ir a la definición", "F12", () => _ = GoToDefinitionAsync());
        Item("Cambiar el nombre", "F2", StartRename);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Cortar", "Ctrl+X", () => Clipboard(f.Editing.Cut(), !selection));
        Item("Copiar", "Ctrl+C", Copy);
        Item("Pegar", "Ctrl+V", () => _ = PasteAsync());
        Item("Seleccionar todo", "Ctrl+A", f.Editing.SelectAll);
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Comentar o descomentar", "Ctrl+/", f.Editing.ToggleLineComment);
        Item("Dar formato al documento", "Mayús+Alt+F", () => _ = FormatAsync());
        Item("Plegar todo", "Ctrl+K Ctrl+0", () => f.Folding.SetAll(true));
        Item("Desplegar todo", "Ctrl+K Ctrl+J", () => f.Folding.SetAll(false));
        if (e.TryGetPosition(this, out var at)) menu.ShowAt(this, at);
        else menu.ShowAt(this, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = CharRect(f.Editing.Primary.Active) is var r ? new Windows.Foundation.Point(r.X, r.Bottom) : default });
    }
}
