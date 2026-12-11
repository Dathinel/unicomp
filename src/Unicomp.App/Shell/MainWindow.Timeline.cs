// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Microsoft.UI.Xaml;
using Unicomp.App.Services.Settings;
using Unicomp.App.Services.Shortcuts;

namespace Unicomp.App.Shell;

/// <summary>El panel de animación (ronda A1) bajo el lienzo: abrirlo y cerrarlo, su alto, el contexto de teclado <c>anim</c> y mirar por la cámara.</summary>
internal sealed partial class MainWindow
{
    private bool _timelineOpen;

    /// <summary>El panel se ve en Montaje, Dividido y Mecánica (no en Esquema, Código ni dentro de un boceto, una pieza o un plano).</summary>
    private bool TimelineAllowed => Canvas.View is CanvasView.Assembly or CanvasView.Split or CanvasView.Mechanics && !Canvas.SketchOpen && !Canvas.PartOpen && !Canvas.DrawingOpen;

    /// <summary>Una vez, tras crear las vistas: el separador, el foco que cambia las teclas y el repintado del 3D.</summary>
    private void SetUpTimeline()
    {
        Timeline.Repaint = () => Canvas.Assembly.Invalidate();
        Timeline.Ticked = SyncTake;
        TimelineSplitter.Resized += (_, height) =>
        {
            _settings.Current.TimelineHeight = Math.Clamp(height, 140, 900);
            ApplyTimeline();
        };
        TimelineSplitter.DoubleClicked += (_, _) => ToggleTimeline();
        // Con el foco en el panel mandan las teclas de animación (I, Espacio, flechas, M…) sobre las globales.
        Timeline.GotFocus += (_, _) => _router.Context = ShortcutGroups.Anim;
        Timeline.LostFocus += (_, _) => UpdateRouterContext();
    }

    /// <summary>El contexto de teclas de la vista de ahora: el boceto, la pieza, el ensamblaje, el depurador o ninguno.</summary>
    private void UpdateRouterContext() =>
        _router.Context = Canvas.SketchOpen ? ShortcutGroups.Sketch : Canvas.PartOpen ? ShortcutGroups.Part : Canvas.View == CanvasView.Mechanics ? ShortcutGroups.Assembly : Canvas.View == CanvasView.Code ? ShortcutGroups.Debug : null;

    /// <summary>Muestra u oculta el panel según esté abierto y la vista lo permita, con su alto de las preferencias.</summary>
    private void ApplyTimeline()
    {
        bool show = _timelineOpen && TimelineAllowed && Session is not null;
        Timeline.SetOpen(show);
        SyncTake();

        TimelineSplitter.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        double room = Math.Max(140, CenterArea.ActualHeight > 0 ? CenterArea.ActualHeight - 200 : 900);
        TimelineRow.Height = new GridLength(show ? Math.Clamp(_settings.Current.TimelineHeight, 140, room) : 0);
        SyncAutoKeyFrame();
        if (!show && Timeline.Visibility != Visibility.Visible)
        {
            UpdateRouterContext();
        }
    }

    /// <summary>El marco rojo del lienzo mientras el autoclave está encendido (para que se note que mover una pieza pone claves).</summary>
    private void SyncAutoKeyFrame() =>
        AutoKeyFrame.Visibility = Session?.Animation is { Open: true, AutoKey: true } ? Visibility.Visible : Visibility.Collapsed;

    private void ToggleTimeline()
    {
        if (Session is null)
        {
            return;
        }

        _timelineOpen = !_timelineOpen;
        ApplyTimeline();
        if (_timelineOpen && !TimelineAllowed)
        {
            Refresh("El panel de animación se abre en Montaje, Dividido y Mecánica: cambia de vista (Ctrl+1 o Ctrl+4) para verlo.");
            return;
        }

        if (!_timelineOpen)
        {
            Canvas.Focus(FocusState.Programmatic);
        }

        Refresh(_timelineOpen ? "Panel de animación: I inserta clave, Espacio reproduce, ←/→ cuadro a cuadro, M marcador; el autoclave (●) pone claves al mover una pieza." : "Panel de animación cerrado.");
    }

    /// <summary>Num 0: mira por la cámara que manda en el cabezal (la del último marcador ligado); otra vez, vuelve a la vista del lienzo.</summary>
    private void ToggleAnimLookThrough()
    {
        if (Session is not { } session)
        {
            return;
        }

        var anim = session.Animation;
        if (anim.LookThrough)
        {
            anim.LookThrough = false;
            Canvas.Assembly.EndAnimLookThrough();
            Refresh("Vista del lienzo.");
            return;
        }

        if (!_timelineOpen)
        {
            _timelineOpen = true;
            ApplyTimeline();
        }

        if (anim.CameraAtCursor is null)
        {
            Refresh("No hay cámara que mande aquí: añade una (Cámaras › Añadir desde la vista) y lígala a un marcador con Ctrl+B.");
            return;
        }

        Canvas.Assembly.BeginAnimLookThrough();
        anim.LookThrough = true;
        Refresh($"Mirando por «{anim.CameraAtCursor.Name}»: arrastrar el lienzo vuelve a la vista libre; Num 0 la devuelve donde estaba.");
    }

    /// <summary>Los ids <c>anim.*</c>: abren el panel si hacía falta y los ejecuta. Devuelve si el id era de animación.</summary>
    private bool ExecuteAnimation(string id)
    {
        if (!id.StartsWith("anim.", StringComparison.Ordinal))
        {
            return false;
        }

        if (!_timelineOpen)
        {
            _timelineOpen = true;
            ApplyTimeline();
        }

        if (!TimelineAllowed)
        {
            Refresh("El panel de animación se abre en Montaje, Dividido y Mecánica.");
            return true;
        }

        if (ExecuteRender(id) || ExecuteGenerated(id))
        {
            SyncAutoKeyFrame();
            return true;
        }

        if (!Timeline.Execute(id))
        {
            Hint("Esta acción de animación no existe.");
        }

        SyncAutoKeyFrame();
        return true;
    }
}
