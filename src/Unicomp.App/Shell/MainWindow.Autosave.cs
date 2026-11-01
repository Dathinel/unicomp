using Microsoft.UI.Dispatching;
using Rodaje.App.Services;
using Unicomp.App.Services.Autosave;

namespace Unicomp.App.Shell;

/// <summary>
/// Autoguardado (diseno.md §3.8): cada <c>AutosaveMinutes</c> se copia el montaje a <c>autoguardado\</c> si cambió desde
/// la última copia; al abrir un archivo (o al arrancar sin él) con una copia más nueva, el InfoBar ofrece Recuperar o
/// Descartar; Guardar y «No guardar» la borran. Prioridad real por los apagones.
/// </summary>
internal sealed partial class MainWindow
{
    private readonly AutosaveStore _autosave = new(AutosaveStore.DefaultFolder);
    private (int Electrical, int Visual) _autosavedVersion;
    private DispatcherQueueTimer? _autosaveTimer;

    private void SetUpAutosave()
    {
        _autosaveTimer = DispatcherQueue.CreateTimer();
        _autosaveTimer.Tick += (_, _) => Autosave();
        ApplyAutosaveInterval();
    }

    /// <summary>Lleva <c>AutosaveMinutes</c> al temporizador (al arrancar y al guardar Preferencias); la cuenta empieza de cero.</summary>
    private void ApplyAutosaveInterval()
    {
        if (_autosaveTimer is not { } timer)
        {
            return;
        }

        timer.Stop();
        timer.Interval = AutosaveStore.Interval(_settings.Current.AutosaveMinutes);
        timer.Start();
    }

    /// <summary>Copia el montaje si hay cambios sin guardar y distintos de la última copia; <c>true</c> si escribió.</summary>
    private bool Autosave()
    {
        if (Session is not { } session || !HasChanges)
        {
            return false;
        }

        var version = (session.Views.ElectricalVersion, session.Views.VisualVersion);
        if (version == _autosavedVersion)
        {
            return false;
        }

        try
        {
            _autosave.Write(_filePath, stream => session.Save(stream, null));
            _autosavedVersion = version;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Warning, "No se pudo autoguardar", ex.Message);
            return false;
        }
    }

    /// <summary>Si hay una copia más nueva que el documento abierto, «Recuperable» con Recuperar / Descartar; la copia se aparta hasta decidir para que el temporizador no la pise.</summary>
    private void OfferRecovery()
    {
        if (_autosave.NewerCopy(_filePath) is not { } when)
        {
            return;
        }

        string? path = _filePath;
        _autosave.Hold(path);
        Notify(NotificationSeverity.Warning, "Recuperable", $"Hay una copia de «{DocumentName}» de las {when:HH:mm} con cambios que no se guardaron.",
            new NotificationAction("Recuperar", () => Recover(path)),
            new NotificationAction("Descartar", () => _autosave.DiscardHeld(path)));
    }

    /// <summary>Carga la copia sobre el documento (que conserva su ruta) y lo deja con cambios: Guardar lo escribe donde estaba.</summary>
    private void Recover(string? path)
    {
        if (Session is not { } session || path != _filePath)
        {
            return;
        }

        try
        {
            using (var stream = File.OpenRead(_autosave.Restore(path)))
            {
                session.Load(stream);
            }

            _savedVersion = (-1, -1);
            _autosavedVersion = (session.Views.ElectricalVersion, session.Views.VisualVersion);
            Refresh("Copia recuperada: guarda para conservarla.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            App.WriteError(ex.ToString());
            Notify(NotificationSeverity.Error, "No se pudo recuperar la copia", ex.Message);
        }
    }
}
