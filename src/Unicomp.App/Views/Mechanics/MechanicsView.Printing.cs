// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Unicomp.App.Theme;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Printing;

namespace Unicomp.App.Views.Mechanics;

/// <summary>
/// La sección Impresión 3D de la pestaña Mecánica (diseno-cad.md §9, ronda C7): las tres mejores orientaciones con su porqué y
/// «Usar esta», el veredicto sobre la de la pieza, el mapa de voladizos, la imprimibilidad, la probeta y la calibración de la impresora.
/// </summary>
internal sealed partial class MechanicsView
{
    /// <summary>¿Se pinta el mapa de voladizos de la pieza elegida en el 3D?</summary>
    public bool ShowOverhangs { get; private set; }

    /// <summary>Lo que dice la sección de la orientación de la pieza elegida (la autoprueba lo lee).</summary>
    public string PrintVerdictText => PrintVerdict.Text;

    /// <summary>Enciende o apaga el mapa de voladizos, como la casilla.</summary>
    public void SetOverhangs(bool on)
    {
        if (OverhangToggle.IsChecked == on) return;
        OverhangToggle.IsChecked = on;
    }

    private void FillPrinting(MechanicsModel model)
    {
        Orientations.Children.Clear();
        PrintIssues.Children.Clear();
        var printer = model.Printer;
        CalibrationState.Text = printer.Calibrated is { } date
            ? $"Calibrada el {date} con la probeta ({printer.Name})."
            : $"Sin calibrar: valores de partida. Imprima la probeta y apunte aquí lo que lea (docs/guia/calibracion-impresora.md).";
        CalOverhang.Text = printer.OverhangAngle.ToString("0.#", Es);
        CalBridge.Text = printer.MaxBridge.ToString("0.#", Es);
        CalNozzle.Text = printer.Nozzle.ToString("0.##", Es);
        CalSliding.Text = printer.SlidingFit.ToString("0.###", Es);
        CalPress.Text = printer.PressFit.ToString("0.###", Es);
        CalThread.Text = printer.ThreadClearance.ToString("0.###", Es);

        if (SelectedPart is not { } id || _panel?.Printing(id) is not { } info)
        {
            PrintVerdict.Text = SelectedPart is null ? "Elija una pieza impresa." : "Esta pieza no se imprime en 3D (o aún no tiene malla).";
            return;
        }

        var o = info.Orientation;
        PrintVerdict.Text = o.Verdict + string.Create(Es, $" Ahora: {string.Join("; ", o.Current.Reasons)}.")
            + (info.SupportGrams > 0 ? string.Create(Es, $" Soporte ≈ {info.SupportGrams:0.#} g y {info.SupportMinutes:0} min (±50 %).") : "");
        for (int i = 0; i < o.Best.Count; i++)
        {
            var option = o.Best[i];
            bool current = AutoOrient.Equivalent(_panel.Model.MeshOf(_panel.Model.Parts.First(p => p.Id == id))!, option, o.Current);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = $"{i + 1}. {option.Title}{(current ? " (la de ahora)" : "")}", Style = ThemeResources.Style("BodyTextStyle"), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            text.Children.Add(new TextBlock { Text = string.Join("; ", option.Reasons), Style = ThemeResources.Style("CaptionTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(text);
            if (!current)
            {
                var use = new Button { Content = "Usar esta", VerticalAlignment = VerticalAlignment.Top };
                AutomationProperties.SetName(use, $"Imprimir con {option.Title}");
                var up = option.Up;
                use.Click += (_, _) => UseOrientation(id, up, option.Title);
                row.Children.Add(use);
            }
            Orientations.Children.Add(row);
        }

        foreach (var issue in info.Report.Issues)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(StatusIcon(issue.Level switch { PrintIssueLevel.Blocker => CheckStatus.Fail, PrintIssueLevel.Warning => CheckStatus.Warning, _ => CheckStatus.Pass }));
            row.Children.Add(new TextBlock { Text = issue.Text, Style = ThemeResources.Style("BodyTextStyle"), TextWrapping = TextWrapping.Wrap, MaxWidth = 300 });
            PrintIssues.Children.Add(row);
        }
    }

    /// <summary>Cambia la dirección de construcción de la pieza (un paso de deshacer).</summary>
    public void UseOrientation(string partId, System.Numerics.Vector3 up, string title)
    {
        if (_services is null) return;
        _services.Session.Views.EditMechanics($"orientación {title}", model =>
        {
            int i = model.Parts.FindIndex(p => p.Id == partId);
            if (i < 0) return;
            var print = model.Parts[i].Print ?? PrintSettings.Default;
            model.Parts[i] = model.Parts[i] with { Print = print with { BuildDirection = new Core.Geometry.Vector3(up.X, up.Y, up.Z) } };
        });
        Refresh();
        _services.Shell.Refresh($"Se imprime con {title}.");
    }

    private void OnOverhangToggle(object sender, RoutedEventArgs e)
    {
        ShowOverhangs = OverhangToggle.IsChecked == true;
        SceneChanged?.Invoke(_panel, SelectedPart);
    }

    private void OnCoupon(object sender, RoutedEventArgs e) => AddCoupon();

    /// <summary>Añade la probeta de calibración al montaje, la elige y dice cómo seguir.</summary>
    public string? AddCoupon()
    {
        if (_services is null) return null;
        string? id = null;
        _services.Session.Views.EditMechanics("probeta de calibración", model => id = CalibrationCoupon.AddTo(model));
        var instance = _services.Session.Views.Assembly.Mechanics.Parts.FirstOrDefault(p => p.DefinitionId == id);
        SelectedPart = instance?.Id;
        Refresh();
        _services.Shell.Refresh("Probeta de calibración añadida: expórtela con Fabricar, imprímala sin soportes y lea cada zona con docs/guia/calibracion-impresora.md.");
        return instance?.Id;
    }

    private void OnCalibrate(object sender, RoutedEventArgs e)
    {
        if (_services is null) return;
        static double? Read(TextBox box) => double.TryParse(box.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : null;
        if (Read(CalOverhang) is not { } angle || Read(CalBridge) is not { } bridge || Read(CalNozzle) is not { } nozzle
            || Read(CalSliding) is not { } sliding || Read(CalPress) is not { } press || Read(CalThread) is not { } thread)
        {
            _services.Shell.Hint("Escriba un número en cada casilla de la calibración.");
            return;
        }
        string date = DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        try
        {
            var printer = CalibrationCoupon.Apply(_services.Session.Views.Assembly.Mechanics.Printer, angle, bridge, sliding, press, thread, nozzle, date);
            _services.Session.Views.EditMechanics("calibración de la impresora", model => model.Printer = printer);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            _services.Shell.Hint(ex.Message.Split(" (Parameter", StringSplitOptions.None)[0]);
            return;
        }
        Refresh();
        _services.Shell.Refresh("Calibración guardada: las piezas que usan holgura_ajuste, holgura_apriete y holgura_rosca se regeneran.");
    }
}
