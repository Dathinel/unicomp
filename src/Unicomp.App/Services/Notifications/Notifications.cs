using System.Globalization;
using Rodaje.App.Services;

namespace Unicomp.App.Services.Notifications;

/// <summary>Una acción larga en marcha (miniaturas, informe) tal como la muestra el InfoBar; sin WinUI.</summary>
/// <param name="Progress">De 0 a 1, o nulo si no se sabe cuánto falta (barra indeterminada).</param>
public sealed record LongActionStatus(string Title, string Message, double? Progress)
{
    /// <summary>«42 %», o vacío si el avance no se conoce.</summary>
    public string ProgressText => Progress is { } p ? string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(p * 100):0} %") : "";
}

/// <summary>Cuánto dura un aviso en el InfoBar: si no pide decidir nada se cierra solo; con botón espera a la persona.</summary>
public static class NotificationPolicy
{
    public static readonly TimeSpan AutoClose = TimeSpan.FromSeconds(6);

    public static bool ClosesAlone(EditorNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        return notification.Action is null && notification.SecondaryAction is null;
    }
}
