// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Microsoft.UI.Xaml.Media;
using Unicomp.Core.Code;
using Windows.UI.Text.Core;

namespace Unicomp.App.Views.Code;

/// <summary>
/// El IME por Text Services Framework (diseno-micros-fisica.md §3.2): un <c>CoreTextEditContext</c> ve el documento entero
/// (TSF pide trozos con TextRequested), recibe la composición del IME (japonés, chino, coreano y las teclas muertas) y le dice dónde
/// dibujar la lista de candidatos (LayoutRequested, en píxeles de pantalla). Lo que compone se escribe en el documento como texto
/// subrayado y la composición entera es un paso de deshacer. Lo que el editor cambia por su cuenta se le notifica.
/// <para>
/// Según el equipo, TSF entrega las letras normales también por TextUpdating además de CharacterReceived: la primera letra que
/// llegue por los dos caminos se escribe una vez y, desde ahí, el editor escribe solo lo que dé TSF.
/// </para>
/// </summary>
internal sealed partial class CodeEditor
{
    private CoreTextEditContext? _ime;
    private bool _imeFocused;
    private bool _imeEditing;
    private bool _composing;
    private bool _tsfDeliversText;
    private (string Text, int Offset, long Stamp)? _echo;

    /// <summary>La ventana para pasar del control a la pantalla (la pone la pestaña Código; sin ella el IME usa el origen).</summary>
    public Func<nint>? WindowHandle { get; set; }

    /// <summary>Si el contexto de TSF se creó (en la autoprueba: el IME está enchufado).</summary>
    public bool ImeAvailable
    {
        get
        {
            EnsureIme();
            return _ime is not null;
        }
    }

    private void EnsureIme()
    {
        if (_ime is not null) return;
        try
        {
            var ime = CoreTextServicesManager.GetForCurrentView().CreateEditContext();
            ime.InputScope = CoreTextInputScope.Text;
            ime.Name = "Unicomp: editor de código";
            ime.TextRequested += OnImeTextRequested;
            ime.SelectionRequested += OnImeSelectionRequested;
            ime.LayoutRequested += OnImeLayoutRequested;
            ime.TextUpdating += OnImeTextUpdating;
            ime.SelectionUpdating += OnImeSelectionUpdating;
            ime.FormatUpdating += (_, a) => a.Result = CoreTextFormatUpdatingResult.Succeeded;
            ime.CompositionStarted += (_, _) => { _composing = true; };
            ime.CompositionCompleted += (_, _) => EndComposition();
            ime.FocusRemoved += (_, _) => _imeFocused = false;
            _ime = ime;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // Sin TSF el teclado sigue funcionando por CharacterReceived; solo se pierde la composición del IME.
            Trace.WriteLine("Editor de código sin IME: " + e.Message);
        }
    }

    private void ImeFocus(bool focus)
    {
        EnsureIme();
        if (_ime is null || focus == _imeFocused) return;
        _imeFocused = focus;
        if (focus) _ime.NotifyFocusEnter();
        else
        {
            EndComposition();
            _ime.NotifyFocusLeave();
        }
    }

    private void ResetIme()
    {
        EndComposition();
        if (_ime is not null && _imeFocused)
        {
            _ime.NotifyFocusLeave();
            _ime.NotifyFocusEnter();
        }
    }

    private void EndComposition()
    {
        if (_composing && _file is { } f && f.Document is { } d)
        {
            // La composición se escribió como varios cambios: se cierra el grupo para que sea un paso.
            d.BreakGroup();
        }

        _composing = false;
        _composition = null;
        Invalidate();
    }

    private void OnImeTextRequested(CoreTextEditContext sender, CoreTextTextRequestedEventArgs args)
    {
        if (_file is not { } f) return;
        var r = args.Request.Range;
        int start = Math.Clamp(r.StartCaretPosition, 0, f.Document.Length);
        int end = Math.Clamp(r.EndCaretPosition, start, f.Document.Length);
        // TSF pide trozos; nunca hace falta darle más de unos miles de caracteres.
        end = Math.Min(end, start + 4096);
        args.Request.Text = f.Document.GetText(start, end - start);
    }

    private void OnImeSelectionRequested(CoreTextEditContext sender, CoreTextSelectionRequestedEventArgs args)
    {
        if (_file is not { } f) return;
        var s = f.Editing.Primary;
        args.Request.Selection = new CoreTextRange { StartCaretPosition = s.Start, EndCaretPosition = s.End };
    }

    private void OnImeLayoutRequested(CoreTextEditContext sender, CoreTextLayoutRequestedEventArgs args)
    {
        if (_file is not { } f) return;
        var r = args.Request.Range;
        var first = CharRect(Math.Clamp(r.StartCaretPosition, 0, f.Document.Length));
        var last = CharRect(Math.Clamp(Math.Max(r.StartCaretPosition, r.EndCaretPosition - 1), 0, f.Document.Length));
        var text = new Windows.Foundation.Rect(first.X, first.Y, Math.Max(1, last.Right - first.X), Math.Max(first.Height, last.Bottom - first.Y));
        args.Request.LayoutBounds.TextBounds = ScreenRect(text);
        args.Request.LayoutBounds.ControlBounds = ScreenRect(new Windows.Foundation.Rect(0, 0, ActualWidth, ActualHeight));
    }

    /// <summary>De DIP del control a píxeles de pantalla (lo que espera TSF para colocar los candidatos).</summary>
    internal Windows.Foundation.Rect ScreenRect(Windows.Foundation.Rect rect)
    {
        if (XamlRoot is not { } root) return rect;
        var origin = TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(rect.X, rect.Y));
        double scale = root.RasterizationScale;
        var client = new TerraFX.Interop.Windows.POINT { x = (int)Math.Round(origin.X * scale), y = (int)Math.Round(origin.Y * scale) };
        if (WindowHandle?.Invoke() is { } hwnd and not 0)
        {
            unsafe
            {
                TerraFX.Interop.Windows.Windows.ClientToScreen((TerraFX.Interop.Windows.HWND)hwnd, &client);
            }
        }

        return new Windows.Foundation.Rect(client.x, client.y, rect.Width * scale, rect.Height * scale);
    }

    /// <summary>De píxeles de pantalla a DIP del panel (RangeFromPoint de UI Automation).</summary>
    internal Windows.Foundation.Point FromScreen(Windows.Foundation.Point screen)
    {
        var client = new TerraFX.Interop.Windows.POINT { x = (int)screen.X, y = (int)screen.Y };
        if (WindowHandle?.Invoke() is { } hwnd and not 0)
        {
            unsafe
            {
                TerraFX.Interop.Windows.Windows.ScreenToClient((TerraFX.Interop.Windows.HWND)hwnd, &client);
            }
        }

        double scale = XamlRoot?.RasterizationScale ?? 1;
        var origin = TransformToVisual(null).TransformPoint(default);
        return new Windows.Foundation.Point(client.x / scale - origin.X, client.y / scale - origin.Y);
    }

    private void OnImeTextUpdating(CoreTextEditContext sender, CoreTextTextUpdatingEventArgs args)
    {
        if (_file is not { } f)
        {
            args.Result = CoreTextTextUpdatingResult.Failed;
            return;
        }

        var doc = f.Document;
        int start = Math.Clamp(args.Range.StartCaretPosition, 0, doc.Length);
        int end = Math.Clamp(args.Range.EndCaretPosition, start, doc.Length);
        string text = args.Text;
        // La misma letra que acaba de escribir CharacterReceived: ya está en el documento.
        if (!_composing && _echo is { } echo && echo.Text == text && start == echo.Offset && Stopwatch.GetElapsedTime(echo.Stamp).TotalMilliseconds < 500
            && echo.Offset + text.Length <= doc.Length && doc.GetText(echo.Offset, text.Length) == text)
        {
            _tsfDeliversText = true;
            _echo = null;
            args.Result = CoreTextTextUpdatingResult.Succeeded;
            return;
        }

        _imeEditing = true;
        try
        {
            if (!_composing && start == end && f.Editing.Selections.Count >= 1 && start == f.Editing.Primary.Start && text.Length > 0 && !text.Contains('\n', StringComparison.Ordinal))
            {
                // Letras sueltas por TSF: pasan por la edición normal (pares, varios cursores, deshacer por palabras).
                _echo = (text, start, Stopwatch.GetTimestamp());
                _keyStamp = Stopwatch.GetTimestamp();
                TypeText(f, text);
            }
            else
            {
                // La composición del IME: se escribe tal cual en su tramo, en un solo paso de deshacer mientras dure.
                doc.BeginGroup(f.Editing.Selections.ToArray(), CodeDocument.EditKind.Typing, merge: _composing);
                doc.Replace(start, end - start, text);
                var sel = args.NewSelection;
                f.Editing.SetCompositionSelection(Math.Clamp(sel.StartCaretPosition, 0, doc.Length), Math.Clamp(sel.EndCaretPosition, 0, doc.Length));
                doc.EndGroup(f.Editing.Selections.ToArray());
                _composition = _composing ? (start, text.Length) : null;
                AfterEdit(true);
            }
        }
        finally
        {
            _imeEditing = false;
        }

        args.Result = CoreTextTextUpdatingResult.Succeeded;
    }

    /// <summary>CharacterReceived pregunta si esa letra ya la escribió TSF (para no escribirla dos veces).</summary>
    private bool ImeAlreadyTyped(string text)
    {
        if (_composing) return true;
        if (_echo is { } echo && echo.Text == text && Stopwatch.GetElapsedTime(echo.Stamp).TotalMilliseconds < 500)
        {
            _tsfDeliversText = true;
            _echo = null;
            return true;
        }

        if (_tsfDeliversText && _ime is not null && _imeFocused) return true;
        if (_file is { } f) _echo = (text, f.Editing.Primary.Start, Stopwatch.GetTimestamp());
        return false;
    }

    private void OnImeSelectionUpdating(CoreTextEditContext sender, CoreTextSelectionUpdatingEventArgs args)
    {
        if (_file is not { } f) return;
        var s = args.Selection;
        _imeEditing = true;
        try
        {
            f.Editing.SetSelection(Math.Clamp(s.StartCaretPosition, 0, f.Document.Length), Math.Clamp(s.EndCaretPosition, 0, f.Document.Length));
        }
        finally
        {
            _imeEditing = false;
        }

        args.Result = CoreTextSelectionUpdatingResult.Succeeded;
    }

    private void NotifyImeOfChange(TextChange change)
    {
        if (_ime is null || _imeEditing || !_imeFocused || _file is not { } f) return;
        var s = f.Editing.Primary;
        _ime.NotifyTextChanged(new CoreTextRange { StartCaretPosition = change.Offset, EndCaretPosition = change.Offset + change.RemovedLength },
            change.Inserted.Length, new CoreTextRange { StartCaretPosition = s.Start, EndCaretPosition = s.End });
    }

    private void NotifyImeOfSelection()
    {
        if (_ime is null || _imeEditing || !_imeFocused || _file is not { } f) return;
        var s = f.Editing.Primary;
        _ime.NotifySelectionChanged(new CoreTextRange { StartCaretPosition = s.Start, EndCaretPosition = s.End });
    }

    /// <summary>Al desplazarse cambia dónde están los candidatos del IME.</summary>
    private void NotifyImeOfLayout()
    {
        if (_ime is not null && _imeFocused) _ime.NotifyLayoutChanged();
    }
}
