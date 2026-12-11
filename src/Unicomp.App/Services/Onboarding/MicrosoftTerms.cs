using Unicomp.App.Services.Settings;

namespace Unicomp.App.Services.Onboarding;

public static class MicrosoftTerms
{
    public const string CurrentVersion = "windowsappsdk-2.5.1";

    public static bool ShouldAsk(AppSettings settings, bool automated)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return !automated && settings.AcceptedMicrosoftTermsVersion != CurrentVersion;
    }

    public static string? Accept(SettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings.Current.AcceptedMicrosoftTermsVersion = CurrentVersion;
        try
        {
            settings.Save();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "La aceptación vale para esta sesión. No se pudo guardar; se volverá a preguntar al iniciar Unicomp. "
                + Notifications.ErrorText.Of(ex);
        }
    }
}
