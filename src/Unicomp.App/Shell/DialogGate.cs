using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;

namespace Unicomp.App.Shell;

/// <summary>
/// Un solo <see cref="ContentDialog"/> a la vez en toda la ventana: WinUI lanza una excepción si se abre un segundo
/// (Ctrl+N mientras pregunta si guardar) y eso tumba la app. Mismo patrón que el <c>DialogGate</c> de Rodaje.
/// </summary>
internal static class DialogGate
{
    public static bool IsOpen => Current is not null;

    /// <summary>El diálogo abierto, o <c>null</c>.</summary>
    public static ContentDialog? Current { get; private set; }

    /// <summary>Muestra el diálogo; <c>null</c> si ya había otro abierto o WinUI no pudo mostrarlo.</summary>
    public static async Task<ContentDialogResult?> ShowAsync(ContentDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        if (IsOpen || dialog.XamlRoot is null)
        {
            return null;
        }

        ApplyTheme(dialog);
        Current = dialog;
        try
        {
            return await dialog.ShowAsync();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            Current = null;
        }
    }

    /// <summary>Un diálogo no hereda el tema de la raíz: toma el de WinUI que va con el tema aplicado (también si cambia con él abierto: Preferencias lo previsualiza).</summary>
    public static void ApplyTheme(ContentDialog? dialog = null)
    {
        if ((dialog ?? Current) is { } open)
        {
            open.RequestedTheme = Theme.ThemeResources.RequestedTheme;
        }
    }
}
