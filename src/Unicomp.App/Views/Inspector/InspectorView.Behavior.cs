// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Unicomp.App.Theme;
using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Devices;

namespace Unicomp.App.Views.Inspector;

/// <summary>La sección Comportamiento (diseno-micros-fisica.md §4.4): modelos de la pieza, magnitudes, registros y transacciones.</summary>
internal sealed partial class InspectorView
{
    private IReadOnlyList<DeviceInspection> _devices = [];
    private string? _behaviorReference;
    private string? _behaviorDevice;
    private long _behaviorCount = -1;
    private string _behaviorRegisters = "";

    /// <summary>Pide la ruta de un CSV (la pone la ventana, como en Mecánica).</summary>
    public Func<string, Task<string?>>? PickSave { get; set; }

    /// <summary>Lo que enseña ahora el registro de transacciones (autoprueba).</summary>
    public string BehaviorLog => BehaviorLogText.Text;

    /// <summary>Lo que enseña ahora el mapa de registros (autoprueba).</summary>
    public string BehaviorRegisters => _behaviorRegisters;

    /// <summary>Elige el modelo de la lista (autoprueba: 1 es el BMP280 del módulo).</summary>
    public void SelectBehaviorDevice(int index)
    {
        if (index >= 0 && index < BehaviorDeviceBox.Items.Count) BehaviorDeviceBox.SelectedIndex = index;
    }

    /// <summary>Al elegir una pieza: la sección aparece si su pieza del catálogo tiene modelos, simulando o no.</summary>
    private void FillBehavior(string? reference, string? definitionId)
    {
        _behaviorReference = reference;
        _behaviorCount = -1;
        var factories = reference is null || _services?.Session.Definition(reference) is not { } definition ? [] : DeviceRegistry.For(definition);
        Show(BehaviorSection, factories.Count > 0);
        if (factories.Count == 0)
        {
            _devices = [];
            return;
        }

        BehaviorQuantitiesPanel.Children.Clear();
        RefreshBehavior();
        if (_devices.Count == 0)
        {
            // Sin simular no hay modelos vivos: lo que llevará y cómo verlo.
            BehaviorDeviceBox.Visibility = Visibility.Collapsed;
            BehaviorHeaderText.Text = string.Join(Environment.NewLine, factories.Select(f => $"{f.Id} · {BehaviorText.Level(f.Level)}"))
                + Environment.NewLine + "Simula (F5) para ver sus registros y su bus en vivo.";
            BehaviorFaultText.Text = "";
            Show(BehaviorFaultText, false);
            foreach (var e in new UIElement[] { BehaviorRegistersLabel, BehaviorRegistersScroll }) Show(e, false);
            BehaviorLogText.Text = "";
            BehaviorLogCount.Text = "";
        }
    }

    /// <summary>Copia el estado de los modelos de la pieza (bajo el cerrojo de la simulación) y repinta lo que cambió.</summary>
    private void RefreshBehavior()
    {
        if (_services is null || _behaviorReference is not { } reference || BehaviorSection.Visibility != Visibility.Visible)
        {
            return;
        }

        var devices = Session.Live.Inspect(reference);
        if (devices.Count == 0)
        {
            _devices = devices;
            return;
        }

        bool rebuilt = devices.Count != _devices.Count || !devices.Select(d => d.Info.Id).SequenceEqual(_devices.Select(d => d.Info.Id));
        _devices = devices;
        if (rebuilt)
        {
            _filling = true;
            BehaviorDeviceBox.Items.Clear();
            foreach (var d in devices) BehaviorDeviceBox.Items.Add(d.Info.Name);
            int keep = devices.ToList().FindIndex(d => d.Info.Id == _behaviorDevice);
            BehaviorDeviceBox.SelectedIndex = Math.Max(0, keep);
            _filling = false;
            BehaviorQuantitiesPanel.Children.Clear();
            _behaviorCount = -1;
        }

        BehaviorDeviceBox.Visibility = devices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var device = devices[Math.Clamp(BehaviorDeviceBox.SelectedIndex, 0, devices.Count - 1)];
        _behaviorDevice = device.Info.Id;
        BehaviorHeaderText.Text = BehaviorText.Header(device);
        BehaviorFaultText.Text = device.Fault ?? "";
        Show(BehaviorFaultText, device.Fault is not null);
        if (BehaviorQuantitiesPanel.Children.Count == 0) FillQuantities(reference, device);

        var rows = BehaviorText.Registers(device.Registers);
        Show(BehaviorRegistersLabel, rows.Count > 0);
        Show(BehaviorRegistersScroll, rows.Count > 0);
        string registers = string.Join("\n", rows.Select(r => (r.Highlight ? "▶ " : "  ") + r.Text));
        if (registers != _behaviorRegisters)
        {
            _behaviorRegisters = registers;
            BehaviorRegistersText.Inlines.Clear();
            foreach (var (text, highlight) in rows)
            {
                if (BehaviorRegistersText.Inlines.Count > 0) BehaviorRegistersText.Inlines.Add(new LineBreak());
                var run = new Run { Text = (highlight ? "▶ " : "  ") + text };
                if (highlight)
                {
                    run.FontWeight = FontWeights.SemiBold;
                    run.Foreground = ThemeResources.Brush("AccentBrush");
                }

                BehaviorRegistersText.Inlines.Add(run);
            }
        }

        if (device.TransactionCount != _behaviorCount)
        {
            _behaviorCount = device.TransactionCount;
            ShowTransactions(device);
        }
    }

    private void ShowTransactions(DeviceInspection device)
    {
        var lines = BehaviorText.Transactions(device.Transactions, BehaviorFilterBox.Text);
        BehaviorLogText.Text = string.Join("\n", lines);
        BehaviorLogCount.Text = device.TransactionCount == 0
            ? "Sin transacciones todavía."
            : $"{lines.Count} de {device.Transactions.Count} guardadas ({device.TransactionCount} desde el principio)";
        BehaviorLogScroll.ChangeView(null, BehaviorLogScroll.ScrollableHeight + 1000, null, true);
    }

    /// <summary>Un deslizador por magnitud (temperatura, presión…), como el Estímulo de un sensor; el valor va a la simulación en caliente.</summary>
    private void FillQuantities(string reference, DeviceInspection device)
    {
        foreach (var (q, value) in device.Quantities)
        {
            var label = new TextBlock { Text = BehaviorText.Quantity(q, value), Style = ThemeResources.Style("BodyTextStyle") };
            var slider = new Slider { Minimum = q.Min, Maximum = q.Max, Value = value, StepFrequency = (q.Max - q.Min) / 1000, IsThumbToolTipEnabled = false };
            AutomationProperties.SetName(slider, q.Label);
            slider.ValueChanged += (_, e) =>
            {
                if (_filling || _services is null) return;
                Session.Live.SetQuantity(reference, q.Name, e.NewValue);
                label.Text = BehaviorText.Quantity(q, e.NewValue);
            };
            BehaviorQuantitiesPanel.Children.Add(label);
            BehaviorQuantitiesPanel.Children.Add(slider);
        }
    }

    private void OnBehaviorDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        BehaviorQuantitiesPanel.Children.Clear();
        _behaviorCount = -1;
        _behaviorRegisters = "";
        if (BehaviorDeviceBox.SelectedIndex >= 0 && BehaviorDeviceBox.SelectedIndex < _devices.Count) _behaviorDevice = _devices[BehaviorDeviceBox.SelectedIndex].Info.Id;
        RefreshBehavior();
    }

    private void OnBehaviorFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (_devices.Count == 0) return;
        ShowTransactions(_devices[Math.Clamp(BehaviorDeviceBox.SelectedIndex, 0, _devices.Count - 1)]);
    }

    private async void OnBehaviorExportClick(object sender, RoutedEventArgs e)
    {
        if (_devices.Count == 0 || PickSave is null || _behaviorReference is not { } reference) return;
        var device = _devices[Math.Clamp(BehaviorDeviceBox.SelectedIndex, 0, _devices.Count - 1)];
        string? path = await PickSave($"{reference}-{device.Info.Id}-transacciones");
        if (path is null) return;
        try
        {
            File.WriteAllText(path, BehaviorText.Csv(reference, device.Info, device.Transactions, BehaviorFilterBox.Text), System.Text.Encoding.UTF8);
            _services?.Shell.Refresh($"Transacciones de {device.Info.Name} ({reference}) guardadas en {Path.GetFileName(path)}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services?.Shell.Refresh($"No se pudieron guardar las transacciones: {ex.Message}");
        }
    }
}
