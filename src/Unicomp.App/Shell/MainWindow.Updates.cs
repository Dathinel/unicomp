// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.ComponentModel;
using System.Diagnostics;
using Rodaje.App.Services;
using Rodaje.App.Services.Crashes;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Updates;

namespace Unicomp.App.Shell;

/// <summary>
/// Aviso de versión nueva: al arrancar (como mucho una vez al día) y en Ayuda › Buscar actualizaciones, con la barra
/// de avisos de la ventana. «Ver novedades» abre la página de la release y «Más tarde» calla esa versión. Mientras
/// Unicomp no tiene repositorio público la fuente es <see cref="UnavailableReleaseSource"/>: al publicar se cambia por
/// la de GitHub y esto funciona igual.
/// </summary>
internal sealed partial class MainWindow
{
    private bool _checkingUpdates;

    /// <summary>Cuando la ventana ya se ve (FinishStartup; no en la autoprueba ni en las mediciones, que no tocan la red).</summary>
    private void StartUpdateCheck()
    {
        if (!_automated)
        {
            UiTask.Run(CheckForUpdatesAsync(manual: false));
        }
    }

    /// <summary>
    /// Consulta fuera del hilo de la interfaz y avisa aquí. Al arrancar, un fallo o una versión descartada no dicen nada;
    /// a mano se responde siempre, también «tienes la última» y «no se pudo comprobar».
    /// </summary>
    private async Task CheckForUpdatesAsync(bool manual)
    {
        if (_checkingUpdates)
        {
            return;
        }

        _checkingUpdates = true;
        try
        {
            AppSettings settings = _settings.Current;
            var current = new Version(1, 0, 0);
            if (typeof(MainWindow).Assembly.GetName().Version is { } v)
            {
                current = new Version(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));
            }

            var checker = new UpdateChecker(new UnavailableReleaseSource(), current);
            UpdateCheckResult result = await checker.CheckAsync(settings, manual).ConfigureAwait(true);
            if (_closed)
            {
                return;
            }

            switch (result.Status)
            {
                case UpdateCheckStatus.Available when result.Release is { } release:
                    Notify(NotificationSeverity.Informational, $"Unicomp {release.Version} disponible",
                        $"Tienes la {checker.Current}. La versión nueva se descarga desde la página de la release en GitHub.",
                        new NotificationAction("Ver novedades", () => OpenReleasePage(release)),
                        new NotificationAction("Más tarde", () => UpdateChecker.Dismiss(settings, release)));
                    break;
                case UpdateCheckStatus.UpToDate when manual:
                    Notify(NotificationSeverity.Success, $"Tienes la última versión, {checker.Current}", "No hay ninguna versión más nueva publicada.");
                    break;
                case UpdateCheckStatus.Unavailable when manual:
                    Notify(NotificationSeverity.Warning, "No se pudo comprobar", "Todavía no hay repositorio público donde mirar las versiones (llega al publicar).");
                    break;
                default:
                    break;
            }
        }
        finally
        {
            _checkingUpdates = false;
        }
    }

    private void OpenReleasePage(PublishedRelease release)
    {
        try
        {
            SystemAccess.Open(release.Url.AbsoluteUri);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Notify(NotificationSeverity.Warning, "No se pudo abrir el navegador", $"La página es {release.Url.AbsoluteUri} ({Services.Notifications.ErrorText.Of(ex)}).");
        }
    }
}
