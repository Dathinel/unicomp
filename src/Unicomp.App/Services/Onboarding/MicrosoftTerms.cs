// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
