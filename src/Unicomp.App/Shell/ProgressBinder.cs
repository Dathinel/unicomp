// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Unicomp.Core.Progress;

namespace Unicomp.App.Shell;

/// <summary>
/// Lleva una <see cref="OperationProgress"/> a una barra y una línea de texto que viven dentro de un diálogo (el gestor de placas y
/// bibliotecas, subir a la placa): el InfoBar de la ventana queda tapado por un ContentDialog, así que ahí la barra es la del propio
/// diálogo. Repinta cada 400 ms (como <see cref="ProgressPresenter"/>), da el nombre accesible con título, porcentaje y paso y,
/// si hay botón, lo enseña mientras se puede cancelar.
/// </summary>
internal sealed partial class ProgressBinder : IDisposable
{
    private readonly OperationProgress _progress;
    private readonly ProgressBar _bar;
    private readonly TextBlock _line;
    private readonly Button? _cancel;
    private readonly DispatcherQueueTimer? _timer;

    public ProgressBinder(OperationProgress progress, ProgressBar bar, TextBlock line, Button? cancel = null)
    {
        _progress = progress;
        _bar = bar;
        _line = line;
        _cancel = cancel;
        bar.Visibility = line.Visibility = Visibility.Visible;
        if (cancel is not null) cancel.Click += OnCancel;
        _timer = (DispatcherQueue.GetForCurrentThread() is { } uiQueue ? UiTimers.Create(uiQueue) : null);
        if (_timer is not null)
        {
            _timer.Interval = TimeSpan.FromMilliseconds(400);
            _timer.Tick += UiTimers.Guarded(() => Update());
            _timer.Start();
        }

        Update();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _progress.Cancel();

    /// <summary>Pinta la foto de ahora (también se llama sola cada 400 ms).</summary>
    public void Update()
    {
        var snapshot = _progress.Snapshot();
        _bar.IsIndeterminate = snapshot.Fraction is null;
        _bar.Value = snapshot.Fraction ?? 0;
        _line.Text = $"{snapshot.Title}: {snapshot.Line}";
        AutomationProperties.SetName(_bar, snapshot.Spoken);
        if (_cancel is not null) _cancel.Visibility = snapshot.CanCancel ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Dispose()
    {
        _timer?.Stop();
        if (_cancel is not null)
        {
            _cancel.Click -= OnCancel;
            _cancel.Visibility = Visibility.Collapsed;
        }

        _bar.Visibility = Visibility.Collapsed;
    }
}
