// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Unicomp.App.Services.Settings;
using Unicomp.App.Theme;
using Unicomp.Core.Collab;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;
using XamlCanvas = Microsoft.UI.Xaml.Controls.Canvas;

namespace Unicomp.App.Views.Canvas;

/// <summary>Lo del equipo sobre el esquema (E1 y E2): las chinchetas de los comentarios y los colores de la comparación con una versión.</summary>
internal sealed partial class SchematicView
{
    /// <summary>La comparación con una versión que se está viendo (panel Equipo), o null.</summary>
    public Team.DiffOverlay? Diff { get; set; }

    /// <summary>Las chinchetas de los comentarios abiertos, o null.</summary>
    public Func<IReadOnlyList<CommentPin>>? CommentPins { get; set; }

    /// <summary>Clic en una chincheta: el hilo más reciente de ese objeto.</summary>
    public event Action<string>? CommentPinClicked;

    /// <summary>Símbolos marcados por la comparación en el último repintado (la autoprueba lo mira).</summary>
    public int DiffMarked { get; private set; }

    /// <summary>Chinchetas pintadas en el último repintado.</summary>
    public int CommentPinsPainted { get; private set; }

    private void DrawTeam(CircuitViews views, Schematic preview)
    {
        DiffMarked = 0;
        CommentPinsPainted = 0;
        var nets = new SchematicNets(views.Circuit, views.Catalog);
        (Windows.Foundation.Point A, Windows.Foundation.Point B)? Box(SchematicNets on, SymbolPlacement s)
        {
            try
            {
                var (min, max) = on.Shape(s).Bounds(s);
                return (ToPx(min), ToPx(max));
            }
            catch (KeyNotFoundException)
            {
                return null; // un modelo que el catálogo ya no tiene
            }
        }
        void Frame((Windows.Foundation.Point A, Windows.Foundation.Point B) box, string brush, bool dashed)
        {
            var frame = new Rectangle { Width = box.B.X - box.A.X + 12, Height = box.B.Y - box.A.Y + 12, Stroke = ThemeResources.Brush(brush), StrokeThickness = 2.5, RadiusX = 3, RadiusY = 3 };
            if (dashed) frame.StrokeDashArray = [4, 3];
            XamlCanvas.SetLeft(frame, box.A.X - 6);
            XamlCanvas.SetTop(frame, box.A.Y - 6);
            Surface.Children.Add(frame);
            DiffMarked++;
        }

        if (Diff is { } diff)
        {
            foreach (var s in preview.Symbols)
            {
                if (views.Circuit.Components.Find(c => c.Reference == s.Reference) is not { } piece || !diff.Marks.TryGetValue(piece.Uid, out var kind) || Box(nets, s) is not { } box) continue;
                Frame(box, kind == ChangeKind.Added ? "BandGreenBrush" : "WarningBrush", dashed: false);
            }
            // Lo quitado: su recuadro en rojo discontinuo donde estaba en la versión.
            var old = new SchematicNets(diff.Old.Circuit, views.Catalog);
            foreach (var s in diff.Old.Schematic.Symbols)
            {
                if (diff.Old.Circuit.Components.Find(c => c.Reference == s.Reference) is not { } gone || !diff.Marks.TryGetValue(gone.Uid, out var kind) || kind != ChangeKind.Removed || Box(old, s) is not { } box) continue;
                Frame(box, "WarningErrorBrush", dashed: true);
            }
        }

        if (_services?.Settings.Current.LayerVisible(AppSettings.LayerComments) == false || CommentPins?.Invoke() is not { Count: > 0 } pins) return;
        foreach (var pin in pins)
        {
            if (pin.Reference is not { } reference || preview.Symbols.FirstOrDefault(s => s.Reference == reference) is not { } symbol || Box(nets, symbol) is not { } box) continue;
            var dot = new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9, 9, 9, 0), Background = ThemeResources.TeamBrush(pin.Color),
                Child = new TextBlock { Text = pin.Threads.ToString(System.Globalization.CultureInfo.CurrentCulture), FontSize = ThemeResources.Size("MicroFontSize"),
                    Foreground = ThemeResources.Brush("AccentForegroundBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ToolTipService.SetToolTip(dot, pin.Threads == 1 ? "1 comentario abierto" : $"{pin.Threads} comentarios abiertos");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dot, $"Comentarios de {reference}");
            string thread = pin.ThreadId;
            dot.Tapped += (_, e) =>
            {
                e.Handled = true;
                CommentPinClicked?.Invoke(thread);
            };
            XamlCanvas.SetLeft(dot, box.B.X + 2);
            XamlCanvas.SetTop(dot, box.A.Y - 20);
            XamlCanvas.SetZIndex(dot, 2);
            Surface.Children.Add(dot);
            CommentPinsPainted++;
        }
    }
}
