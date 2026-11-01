using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Rodaje.App.Services;
using Unicomp.App.Services.Crashes;
using Unicomp.App.Services.Notifications;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Editor;

namespace Unicomp.App.Shell;

/// <summary>
/// El InfoBar único (diseno.md §2): avisos de la app con un botón opcional y el avance de las acciones largas. Las pistas
/// del momento van a la barra de estado (<see cref="Hint"/>).
/// </summary>
internal sealed partial class MainWindow
{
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
            return;
        }

        var first = session.Unplaced[0];
        Notify(NotificationSeverity.Warning, "Protoboard llena", notice, new NotificationAction($"Colocar {first}", () =>
        {
            if (session.BeginMove(first))
            {
                Refresh($"Colocando {first}: mueve el ratón sobre la protoboard, R gira, clic clava, Esc cancela.");
            }
        }));
    }

    private void SetUpNotifications()
    {
        _notificationTimer = DispatcherQueue.CreateTimer();
        _notificationTimer.IsRepeating = false;
        _notificationTimer.Interval = NotificationPolicy.AutoClose;
        _notificationTimer.Tick += (_, _) => Notification.IsOpen = false;
    }

    public void Hint(string text) => HintText.Text = text;

    public void ShowHole(string text) => HoleText.Text = text;

    public void Notify(NotificationSeverity severity, string title, string message, NotificationAction? action = null, NotificationAction? secondary = null) =>
        ShowNotification(new EditorNotification(severity, title, message, action, secondary));

    /// <summary>Un error que nadie esperaba, ya con su informe escrito: el texto fijo de <see cref="UnexpectedErrorNotice"/>.</summary>
    internal void ReportUnexpectedError(string? reportPath) =>
        Notify(NotificationSeverity.Error, UnexpectedErrorNotice.Title, UnexpectedErrorNotice.Describe(reportPath));

    private void ShowNotification(EditorNotification notification)
    {
        if (_closed)
        {
            return;
        }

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

    /// <summary>El avance de una acción larga en el InfoBar; <c>null</c> cuando termina. Tapa el aviso que hubiera.</summary>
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
                Notification.IsOpen = false;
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
        _notificationTimer!.Stop();
        Notification.IsOpen = false;
        action?.Run();
    }
}
