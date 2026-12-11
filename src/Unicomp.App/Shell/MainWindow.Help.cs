// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Rodaje.App.Services;
using Unicomp.App.Services;
using Unicomp.App.Services.Crashes;
using Unicomp.App.Services.Shortcuts;

namespace Unicomp.App.Shell;

/// <summary>Ayuda: guía de usuario en el navegador, hoja de atajos imprimible y la carpeta de informes de fallos.</summary>
internal sealed partial class MainWindow
{
    /// <summary>Ayuda › Guía de usuario: la copia de <c>dist\guia-de-usuario</c> o <c>docs/guia/README.md</c> del repositorio, abierta con el visor por defecto.</summary>
    private void OpenUserGuide()
    {
        if (UserGuide.Find(AppContext.BaseDirectory) is not { } path)
        {
            Notify(NotificationSeverity.Warning, "Guía de usuario", $"No está la guía de usuario: se buscó «{UserGuide.BundledReadme(AppContext.BaseDirectory)}».");
            return;
        }

        OpenWithShell(path, "la guía de usuario");
    }

    /// <summary>Ayuda › Hoja de atajos: HTML imprimible con las teclas vigentes (atajos.json incluido), en la carpeta de datos junto a atajos.json: en TEMP se quedaba para siempre (modo caos, semilla 102).</summary>
    private void OpenShortcutSheet()
    {
        string path = Path.Combine(AppDataPaths.Root, "hoja-de-atajos.html");
        try
        {
            Directory.CreateDirectory(AppDataPaths.Root);
            File.WriteAllText(path, ShortcutGuide.ToHtml(Shortcuts, $"Con tus cambios · {DateTime.Now:d}"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Error, "Hoja de atajos", $"No se pudo escribir «{path}»: {Services.Notifications.ErrorText.Of(ex)}");
            return;
        }

        OpenWithShell(path, "la hoja de atajos");
    }

    /// <summary>Ayuda › Informar de un fallo: abre %LOCALAPPDATA%\Unicomp\fallos, donde van los informes de CrashReporter.</summary>
    private void OpenCrashFolder()
    {
        string folder = CrashReporter.DefaultFolder;
        try
        {
            Directory.CreateDirectory(folder);
            SystemAccess.OpenFolder(folder);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Warning, "Informes de fallos", $"No se pudo abrir «{folder}»: {Services.Notifications.ErrorText.Of(ex)}");
        }
    }

    private void OpenWithShell(string path, string what)
    {
        try
        {
            SystemAccess.Open(path);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            Notify(NotificationSeverity.Warning, "No se pudo abrir " + what, $"«{path}»: {Services.Notifications.ErrorText.Of(ex)}");
        }
    }
}
