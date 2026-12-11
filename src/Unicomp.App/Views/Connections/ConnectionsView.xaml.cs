// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Unicomp.App.Services;
using Unicomp.App.Shell;
using Unicomp.App.Theme;
using Unicomp.Core.Report;
using Windows.ApplicationModel.DataTransfer;

namespace Unicomp.App.Views.Connections;

internal sealed partial class ConnectionsView : UserControl, IEditorView
{
    private readonly ConnectionsPanel _model = new();
    private EditorServices? _services;
    private bool _refreshing;
    private static readonly double[] Widths = [90, 160, 180, 130, 100, 150];

    public ConnectionsView()
    {
        InitializeComponent();
        FillCells(Header, ConnectionTable.Header, true);
        // Filas de datos y su celda armada al hacerse visibles: la lista virtualiza. Con un ListViewItem armado por fila, 1500 piezas
        // eran miles de celdas creadas (y borradas) de una vez en el hilo de la interfaz (modo caos, semillas 31 y 32).
        Rows.ContainerContentChanging += OnContainerContentChanging;
    }

    public void Attach(EditorServices services) => _services = services;

    public void Refresh()
    {
        if (_services is not { } services) return;
        // La tabla se rehace una vez, en baja prioridad, con lo último: una ráfaga de deshacer la rehacía entera en cada paso y la
        // interfaz se quedaba más de 10 s sin atender (modo caos, semilla 101).
        if (_model.Refresh(services.Session) && !_rebuildPending)
        {
            _rebuildPending = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Unicomp.App.Shell.UiTimers.Guard(Rebuild));
            if (_rebuildPending) return;
        }

        if (!_rebuildPending) Sync(services, rebuild: false);
    }

    private bool _rebuildPending;

    private void Rebuild()
    {
        _rebuildPending = false;
        if (_services is { } services) Sync(services, rebuild: true);
    }

    private void Sync(EditorServices services, bool rebuild)
    {
        _refreshing = true;
        try
        {
            if (rebuild)
            {
                Rows.ItemsSource = _model.Rows.ToList();
            }
            if (services.Session.SelectedConnection is null) Rows.SelectedItem = null;
            Empty.Visibility = _model.Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            TableScroller.Visibility = _model.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally { _refreshing = false; }
    }

    private static void FillCells(Grid grid, IReadOnlyList<string> cells, bool header)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Widths[i]) });
            var text = new TextBlock { Text = cells[i], TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 8, 4),
                Style = ThemeResources.Style(header ? "CaptionTextStyle" : "BodyTextStyle") };
            Grid.SetColumn(text, i);
            grid.Children.Add(text);
        }
    }

    private static void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs e)
    {
        if (e.InRecycleQueue || e.Item is not ConnectionRow row) return;
        var cells = new Grid();
        FillCells(cells, row.Cells, false);
        e.ItemContainer.Content = cells;
        e.ItemContainer.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(e.ItemContainer, string.Join(" · ", row.Cells));
        e.Handled = true;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _services is not { } services || Rows.SelectedItem is not ConnectionRow row) return;
        services.Session.SelectConnection(row.Target);
        services.Shell.Refresh($"Red {row.Net}: {row.From} → {row.To}.");
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_services is not { } services) return;
        Refresh();
        try
        {
            var package = new DataPackage();
            package.SetText(ConnectionTable.Csv(_model.Rows));
            Shell.SystemAccess.SetClipboard(package);
            services.Shell.Hint($"Tabla de conexiones copiada como CSV ({_model.Rows.Count} filas).");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            services.Shell.Notify(NotificationSeverity.Error, "No se pudo copiar la tabla de conexiones", Services.Notifications.ErrorText.Of(ex));
        }
    }
}
