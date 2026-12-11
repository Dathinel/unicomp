// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Rodaje.App.Services;

namespace Unicomp.App.Services.Notifications;

/// <summary>Una acción larga en marcha (miniaturas, informe) tal como la muestra el InfoBar; sin WinUI.</summary>
/// <param name="Progress">De 0 a 1, o nulo si no se sabe cuánto falta (barra indeterminada).</param>
public sealed record LongActionStatus(string Title, string Message, double? Progress)
{
    /// <summary>La línea completa de la barra («37 % · enlazando · quedan ~6 s»); si no hay, solo el porcentaje.</summary>
    public string? Line { get; init; }

    /// <summary>Lo que lee el Narrador (título, porcentaje y paso); si no hay, el nombre de siempre de la barra.</summary>
    public string? Spoken { get; init; }

    /// <summary>Lo que hace el botón «Cancelar»; nulo si la operación no se puede cancelar.</summary>
    public Action? Cancel { get; init; }

    /// <summary>«42 %», o vacío si el avance no se conoce; con <see cref="Line"/>, esa línea.</summary>
    public string ProgressText => Line ?? (Progress is { } p ? string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(p * 100):0} %") : "");

    /// <summary>De una foto del avance (<see cref="Unicomp.Core.Progress.OperationProgress"/>) a lo que pinta el InfoBar.</summary>
    public static LongActionStatus From(Unicomp.Core.Progress.ProgressSnapshot snapshot, Action? cancel)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return new LongActionStatus(snapshot.Title, snapshot.Step, snapshot.Fraction) { Line = snapshot.Line, Spoken = snapshot.Spoken, Cancel = snapshot.CanCancel ? cancel : null };
    }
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

    /// <summary>No se pisa con el siguiente aviso: un error (aunque se cierre solo) o uno que pide decidir.</summary>
    public static bool Sticky(EditorNotification notification) => notification.Severity == NotificationSeverity.Error || !ClosesAlone(notification);
}

/// <summary>
/// Qué conserva el InfoBar cuando llegan varios avisos (política provisional; pregunta para Daniel en pendientes.md): el
/// que está a la vista se pisa solo si es una pista que se cierra sola o si el nuevo trae el mismo título (el aviso se
/// actualiza a sí mismo); un error o un aviso con botón se queda hasta cerrarse y los demás esperan por prioridad:
/// errores, luego avisos con botón, luego pistas (y de las pistas solo la última).
/// </summary>
public sealed class PendingNotifications
{
    private readonly List<EditorNotification> _waiting = [];

    public EditorNotification? Current { get; private set; }

    public int Waiting => _waiting.Count;

    /// <summary>Llega un aviso: devuelve el que debe verse ahora.</summary>
    public EditorNotification Post(EditorNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (Current is null || !NotificationPolicy.Sticky(Current) || Current.Title == notification.Title)
        {
            Current = notification;
            return notification;
        }

        if (!NotificationPolicy.Sticky(notification)) _waiting.RemoveAll(n => !NotificationPolicy.Sticky(n));
        int rank = Rank(notification);
        int at = _waiting.FindIndex(n => Rank(n) > rank);
        _waiting.Insert(at < 0 ? _waiting.Count : at, notification);
        return Current;
    }

    /// <summary>El de la vista se cerró (solo, con la X o con su botón): el siguiente, o null si no espera ninguno.</summary>
    public EditorNotification? Close()
    {
        Current = _waiting.Count == 0 ? null : _waiting[0];
        if (_waiting.Count > 0) _waiting.RemoveAt(0);
        return Current;
    }

    /// <summary>El avance de una acción larga tapó el InfoBar y terminó: vuelve el aviso tapado si era de los que no se pisan; si no, el siguiente.</summary>
    public EditorNotification? Resume() => Current is { } current && NotificationPolicy.Sticky(current) ? current : Close();

    private static int Rank(EditorNotification n) => n.Severity == NotificationSeverity.Error ? 0 : NotificationPolicy.Sticky(n) ? 1 : 2;
}
