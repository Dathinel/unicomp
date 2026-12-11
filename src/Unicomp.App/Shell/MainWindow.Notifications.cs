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
using Rodaje.App.Services;
using Unicomp.App.Services.Crashes;
using Unicomp.App.Services.Notifications;
using Unicomp.App.Services.Settings;
using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Editor;

namespace Unicomp.App.Shell;

/// <summary>
/// El InfoBar único (diseno.md §2): avisos de la app con un botón opcional y el avance de las acciones largas, en el orden
/// que decide <see cref="PendingNotifications"/> (un error o un aviso con botón no se pisa). Las pistas del momento van a la
/// barra de estado (<see cref="Hint"/>).
/// </summary>
internal sealed partial class MainWindow
{
    private readonly PendingNotifications _notifications = new();
    private DispatcherQueueTimer? _notificationTimer;
    private NotificationAction? _notificationAction;
    private NotificationAction? _notificationSecondaryAction;
    private bool _showingProgress;
    private string? _unplacedNotified;

    /// <summary>Con el montaje a la vista y piezas sin sitio (B10): «3 piezas sin sitio: colócalas a mano» con un botón que lleva la primera como fantasma hasta el clic; se repite solo cuando cambia la lista o se vuelve del esquema.</summary>
    private void NotifyUnplaced(EditorSession session)
    {
        var notice = Canvas.View == CanvasView.Schematic ? null : session.UnplacedNotice;
        if (notice == _unplacedNotified)
        {
            return;
        }

        _unplacedNotified = notice;
        if (notice is null)
        {
            if (Notification.IsOpen && Notification.Title == "Piezas sin colocar") CloseNotification();
            return;
        }

        var first = session.Unplaced[0];
        Notify(NotificationSeverity.Warning, "Piezas sin colocar", notice, new NotificationAction($"Colocar {first}", () =>
        {
            if (session.BeginMove(first))
            {
                Refresh(InspectorFields.PlacingHint(first));
            }
        }));
    }

    private void SetUpNotifications()
    {
        _notificationTimer = UiTimers.Create(DispatcherQueue);
        _notificationTimer.IsRepeating = false;
        _notificationTimer.Interval = NotificationPolicy.AutoClose;
        _notificationTimer.Tick += UiTimers.Guarded(() => CloseNotification());
    }

    public void Hint(string text) => HintText.Text = text;

    public void ShowHole(string text) => HoleText.Text = text;

    public void ExpectMeasurement(string? expected, string? note, Core.Editor.MeterFunction? function) => Bench.Expect(expected, note, function);

    public void Notify(NotificationSeverity severity, string title, string message, NotificationAction? action = null, NotificationAction? secondary = null) =>
        ShowNotification(new EditorNotification(severity, title, message, action, secondary));

    /// <summary>Un error que nadie esperaba, ya con su informe escrito: el texto fijo de <see cref="UnexpectedErrorNotice"/>.</summary>
    internal void ReportUnexpectedError(string? reportPath) =>
        Notify(NotificationSeverity.Error, UnexpectedErrorNotice.Title, UnexpectedErrorNotice.Describe(reportPath));

    private void ShowNotification(EditorNotification notification)
    {
        _chaos?.Noticed(notification);
        if (!_closed && ReferenceEquals(_notifications.Post(notification), notification))
        {
            Display(notification);
        }
    }

    /// <summary>Se cerró el aviso a la vista (solo, con la X o con su botón): sigue el que esperaba, si hay.</summary>
    private void CloseNotification() => Show(_notifications.Close());

    private void OnNotificationClosed(InfoBar sender, InfoBarClosedEventArgs args)
    {
        if (args.Reason == InfoBarCloseReason.CloseButton && !_showingProgress) CloseNotification();
    }

    private void Show(EditorNotification? notification)
    {
        _notificationTimer!.Stop();
        if (notification is null) Notification.IsOpen = false; else Display(notification);
    }

    private void Display(EditorNotification notification)
    {
        _showingProgress = false;
        NotificationProgress.Visibility = Visibility.Collapsed;
        Notification.Severity = notification.Severity switch
        {
            NotificationSeverity.Success => InfoBarSeverity.Success,
            NotificationSeverity.Warning => InfoBarSeverity.Warning,
            NotificationSeverity.Error => InfoBarSeverity.Error,
            _ => InfoBarSeverity.Informational,
        };
        Notification.Title = notification.Title;
        Notification.Message = notification.Message;
        _notificationAction = notification.Action;
        NotificationButton.Content = notification.Action?.Text;
        NotificationButton.Visibility = notification.Action is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(NotificationButton, notification.Action?.Text ?? "");
        _notificationSecondaryAction = notification.SecondaryAction;
        NotificationSecondaryButton.Content = notification.SecondaryAction?.Text;
        NotificationSecondaryButton.Visibility = notification.SecondaryAction is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(NotificationSecondaryButton, notification.SecondaryAction?.Text ?? "");
        Notification.IsOpen = true;
        _notificationTimer!.Stop();
        if (NotificationPolicy.ClosesAlone(notification))
        {
            _notificationTimer.Start();
        }
    }

    /// <summary>El avance de una acción larga en el InfoBar; <c>null</c> cuando termina. Tapa el aviso que hubiera; al terminar vuelve si no se pisa (error o botón) y si no sigue la cola.</summary>
    // shortcut: cerrar el InfoBar a mano no silencia la acción larga (el siguiente avance lo reabre); se repasa cuando B2 lo use.
    public void ShowProgress(LongActionStatus? status)
    {
        if (_closed)
        {
            return;
        }

        if (status is null)
        {
            if (_showingProgress)
            {
                _showingProgress = false;
                NotificationProgress.Visibility = Visibility.Collapsed;
                Show(_notifications.Resume());
            }

            return;
        }

        _showingProgress = true;
        _notificationAction = null;
        _notificationSecondaryAction = null;
        _notificationTimer!.Stop();
        NotificationButton.Visibility = Visibility.Collapsed;
        NotificationSecondaryButton.Visibility = Visibility.Collapsed;
        Notification.Severity = InfoBarSeverity.Informational;
        Notification.Title = status.Title;
        Notification.Message = status.Message;
        NotificationProgressBar.IsIndeterminate = status.Progress is null;
        NotificationProgressBar.Value = status.Progress ?? 0;
        NotificationProgressText.Text = status.ProgressText;
        // El Narrador lee el título, el porcentaje y el paso (no solo «Avance»), y el botón Cancelar, si la operación se puede cancelar.
        AutomationProperties.SetName(NotificationProgressBar, status.Spoken ?? "Avance");
        AutomationProperties.SetName(NotificationProgressText, status.Spoken ?? "Avance");
        if (status.Cancel is { } cancel)
        {
            _notificationSecondaryAction = new NotificationAction("Cancelar", cancel);
            NotificationSecondaryButton.Content = "Cancelar";
            NotificationSecondaryButton.Visibility = Visibility.Visible;
            AutomationProperties.SetName(NotificationSecondaryButton, $"Cancelar: {status.Title}");
        }

        NotificationProgress.Visibility = Visibility.Visible;
        Notification.IsOpen = true;
    }

    /// <summary>El aviso se cierra antes de ejecutar su acción (que puede abrir otro).</summary>
    private void OnNotificationButtonClick(object sender, RoutedEventArgs e) => RunNotificationAction(_notificationAction);

    private void OnNotificationSecondaryButtonClick(object sender, RoutedEventArgs e) => RunNotificationAction(_notificationSecondaryAction);

    private void RunNotificationAction(NotificationAction? action)
    {
        _notificationAction = null;
        _notificationSecondaryAction = null;
        CloseNotification();
        action?.Run();
    }
}
