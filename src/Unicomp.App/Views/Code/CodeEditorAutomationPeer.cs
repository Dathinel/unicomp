// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Automation.Text;
using Unicomp.App.Views.Code.Logic;
using Unicomp.Core.Code;

namespace Unicomp.App.Views.Code;

/// <summary>
/// UI Automation del editor (diseno-micros-fisica.md §3.2): un control de edición con el patrón de texto (<c>ITextProvider</c>), así
/// Narrador lee la línea al subir y bajar, la palabra con Ctrl+flechas, la selección y lo que se escribe. Cada cambio de cursor
/// avisa con <c>TextPatternOnTextSelectionChanged</c> y cada cambio de texto con <c>TextPatternOnTextChanged</c>.
/// </summary>
internal sealed partial class CodeEditorAutomationPeer(CodeEditor owner) : FrameworkElementAutomationPeer(owner), ITextProvider
{
    private CodeEditor Editor => (CodeEditor)Owner;

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;

    protected override string GetClassNameCore() => "CodeEditor";

    protected override string GetNameCore()
    {
        string name = base.GetNameCore();
        return name.Length > 0 ? name : Editor.File is { } f ? $"Editor de código, {f.Name}" : "Editor de código";
    }

    protected override bool IsKeyboardFocusableCore() => true;

    protected override object GetPatternCore(PatternInterface patternInterface) =>
        patternInterface == PatternInterface.Text ? this : base.GetPatternCore(patternInterface);

    internal IRawElementProviderSimple Provider => ProviderFromPeer(this);

    public void RaiseSelectionChanged()
    {
        if (ListenerExists(AutomationEvents.TextPatternOnTextSelectionChanged)) RaiseAutomationEvent(AutomationEvents.TextPatternOnTextSelectionChanged);
    }

    public void RaiseTextChanged()
    {
        if (ListenerExists(AutomationEvents.TextPatternOnTextChanged)) RaiseAutomationEvent(AutomationEvents.TextPatternOnTextChanged);
    }

    // ---- ITextProvider ----

    public ITextRangeProvider DocumentRange => new CodeTextRange(this, 0, Editor.File?.Document.Length ?? 0);

    public SupportedTextSelection SupportedTextSelection => SupportedTextSelection.Multiple;

    public ITextRangeProvider[] GetSelection() =>
        Editor.File is { } f ? [.. f.Editing.Selections.Select(s => (ITextRangeProvider)new CodeTextRange(this, s.Start, s.End))] : [new CodeTextRange(this, 0, 0)];

    public ITextRangeProvider[] GetVisibleRanges()
    {
        if (Editor.File is not { } f) return [];
        var (first, last) = Editor.VisibleLines();
        int end = last + 1 < f.Document.LineCount ? f.Document.LineStart(last + 1) : f.Document.Length;
        return [new CodeTextRange(this, f.Document.LineStart(first), end)];
    }

    public ITextRangeProvider RangeFromChild(IRawElementProviderSimple childElement) => DocumentRange;

    public ITextRangeProvider RangeFromPoint(Windows.Foundation.Point screenLocation)
    {
        var local = Editor.FromScreen(screenLocation);
        int offset = Editor.OffsetAt(local, out _);
        return new CodeTextRange(this, offset, offset);
    }

    internal CodeDocument? Document => Editor.File?.Document;

    internal CodeEditor EditorControl => Editor;
}

/// <summary>Un tramo del documento para UI Automation: dos desplazamientos que se mueven por las unidades de <see cref="TextUnits"/>.</summary>
internal sealed partial class CodeTextRange(CodeEditorAutomationPeer peer, int start, int end) : ITextRangeProvider
{
    private int _start = Math.Min(start, end);
    private int _end = Math.Max(start, end);

    private CodeDocument? Doc => peer.Document;

    private int Length => Doc?.Length ?? 0;

    public ITextRangeProvider Clone() => new CodeTextRange(peer, _start, _end);

    public bool Compare(ITextRangeProvider textRangeProvider) => textRangeProvider is CodeTextRange r && r._start == _start && r._end == _end;

    public int CompareEndpoints(TextPatternRangeEndpoint endpoint, ITextRangeProvider textRangeProvider, TextPatternRangeEndpoint targetEndpoint)
    {
        if (textRangeProvider is not CodeTextRange r) return 0;
        int a = endpoint == TextPatternRangeEndpoint.Start ? _start : _end;
        int b = targetEndpoint == TextPatternRangeEndpoint.Start ? r._start : r._end;
        return a.CompareTo(b);
    }

    public void ExpandToEnclosingUnit(TextUnit unit)
    {
        if (Doc is not { } d) return;
        (_start, _end) = TextUnits.Enclosing(d, Math.Min(_start, d.Length), (TextUnitKind)unit);
    }

    public ITextRangeProvider? FindAttribute(int attributeId, object value, bool backward) => null;

    public ITextRangeProvider? FindText(string text, bool backward, bool ignoreCase)
    {
        if (Doc is not { } d || string.IsNullOrEmpty(text)) return null;
        string slice = d.GetText(_start, _end - _start);
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int at = backward ? slice.LastIndexOf(text, comparison) : slice.IndexOf(text, comparison);
        return at < 0 ? null : new CodeTextRange(peer, _start + at, _start + at + text.Length);
    }

    public object GetAttributeValue(int attributeId) => DependencyProperty.UnsetValue;

    public void GetBoundingRectangles(out double[] returnValue)
    {
        returnValue = [];
        if (Doc is not { } d) return;
        var (first, last) = peer.EditorControl.VisibleLines();
        var rects = new List<double>();
        int a = Math.Clamp(_start, 0, d.Length), b = Math.Clamp(_end, 0, d.Length);
        for (int line = Math.Max(d.LineOf(a), first); line <= Math.Min(d.LineOf(b), last); line++)
        {
            int ls = Math.Max(a, d.LineStart(line)), le = Math.Min(b, d.LineEnd(line));
            var r0 = peer.EditorControl.CharRect(ls);
            var r1 = peer.EditorControl.CharRect(le);
            var screen = peer.EditorControl.ScreenRect(new Windows.Foundation.Rect(r0.X, r0.Y, Math.Max(1, r1.X - r0.X), r0.Height));
            rects.AddRange([screen.X, screen.Y, screen.Width, screen.Height]);
        }

        returnValue = [.. rects];
    }

    public IRawElementProviderSimple GetEnclosingElement() => peer.Provider;

    public string GetText(int maxLength)
    {
        if (Doc is not { } d) return "";
        int a = Math.Clamp(_start, 0, d.Length), b = Math.Clamp(_end, a, d.Length);
        int n = maxLength < 0 ? b - a : Math.Min(maxLength, b - a);
        return d.GetText(a, n);
    }

    public int Move(TextUnit unit, int count)
    {
        if (Doc is not { } d || count == 0) return 0;
        bool degenerate = _start == _end;
        // Como en UIA: el rango se reduce a su principio, se mueve y, si no era vacío, vuelve a abarcar una unidad.
        int point = _start;
        if (count > 0 && !degenerate) (point, _) = TextUnits.Enclosing(d, _start, (TextUnitKind)unit);
        int moved = TextUnits.Move(d, ref point, (TextUnitKind)unit, count);
        if (degenerate) _start = _end = point;
        else (_start, _end) = point >= d.Length ? (d.Length, d.Length) : TextUnits.Enclosing(d, point, (TextUnitKind)unit);
        return moved;
    }

    public void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, ITextRangeProvider textRangeProvider, TextPatternRangeEndpoint targetEndpoint)
    {
        if (textRangeProvider is not CodeTextRange r) return;
        int value = targetEndpoint == TextPatternRangeEndpoint.Start ? r._start : r._end;
        Set(endpoint, value);
    }

    public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count)
    {
        if (Doc is not { } d) return 0;
        int point = endpoint == TextPatternRangeEndpoint.Start ? _start : _end;
        int moved = TextUnits.Move(d, ref point, (TextUnitKind)unit, count);
        Set(endpoint, point);
        return moved;
    }

    private void Set(TextPatternRangeEndpoint endpoint, int value)
    {
        value = Math.Clamp(value, 0, Length);
        if (endpoint == TextPatternRangeEndpoint.Start)
        {
            _start = value;
            if (_end < _start) _end = _start;
        }
        else
        {
            _end = value;
            if (_start > _end) _start = _end;
        }
    }

    public void Select() => peer.EditorControl.File?.Editing.SetSelection(_start, _end);

    public void AddToSelection()
    {
        if (peer.EditorControl.File is { } f) f.Editing.SetSelections([.. f.Editing.Selections, new Selection(_start, _end)]);
    }

    public void RemoveFromSelection()
    {
        if (peer.EditorControl.File is { } f) f.Editing.SetSelections(f.Editing.Selections.Where(s => s.Start != _start || s.End != _end));
    }

    public void ScrollIntoView(bool alignToTop)
    {
        if (Doc is { } d) peer.EditorControl.ScrollToLine(d.LineOf(Math.Clamp(alignToTop ? _start : _end, 0, d.Length)));
    }

    public IRawElementProviderSimple[] GetChildren() => [];
}
