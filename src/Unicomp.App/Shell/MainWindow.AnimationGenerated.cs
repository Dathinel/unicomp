// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Rodaje.Core.Timing;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Animation;
using Unicomp.Core.Editor;

namespace Unicomp.App.Shell;

/// <summary>
/// Las animaciones generadas de la ronda A2 (diseno-equipo-animacion-plataformas.md §4) desde el panel, el menú Ver › Generar animación y la
/// paleta: el montaje desde la guía, el explosionado y el ensamblado del CAD, el giro alrededor y grabar la toma de la simulación (Mayús+R con
/// el panel enfocado). La lógica es de <see cref="AnimationGenerator"/>; aquí se elige la fuente, se graba y se pinta la toma del cabezal.
/// </summary>
internal sealed partial class MainWindow
{
    private SimulationTake? _recording;
    private long _recordingAt;
    private long _recordingStarted;
    private EditorSession? _recordingSession;
    private object? _recordingViews;
    private (object? Views, int Electrical, Core.Sync.CircuitNodes Nodes)? _takeNodes;
    private string? _takeProblem;
    private DispatcherQueueTimer? _recordingTimer;
    private (string File, byte[] Data, SimulationTake? Take)? _takeCache;
    private bool _takeFrames;
    private (EditorSession? Session, object? Views, int Electrical, long Ticks, int Version, bool Active, bool Shown) _takeKey;

    /// <summary>Lo más que graba una toma (s de simulación y bytes): una olvidada no se come la memoria.</summary>
    private const double MaxTakeSeconds = 600;
    private const long MaxTakeBytes = 256L << 20;

    /// <summary>Los ids de generar y grabar; los demás <c>anim.*</c> son del panel.</summary>
    private bool ExecuteGenerated(string id)
    {
        if (Session is not { } session)
        {
            return false;
        }

        switch (id)
        {
            case "anim.generateGuide":
                if (session.Guide is not { } guide)
                {
                    Refresh("Abre la guía del montaje (Guía › Abrir guía…) para generar su montaje paso a paso.");
                    return true;
                }

                Generated(AnimationGenerator.FromGuide(session, guide));
                return true;
            case "anim.generateExplode":
            case "anim.generateAssemble":
                var mechanics = session.Views.Assembly.Mechanics;
                var steps = mechanics.Explode.Count > 0 ? mechanics.Explode : Canvas.Mechanics.AutoExplodeSteps() ?? [];
                Generated(AnimationGenerator.Explode(session, steps, assemble: id == "anim.generateAssemble"));
                return true;
            case "anim.generateTurntable":
                var bounds = Canvas.View == CanvasView.Mechanics && Canvas.Mechanics.PartsBounds() is { } parts ? parts : session.SceneBounds();
                var turn = AnimationGenerator.Turntable(session, bounds);
                session.Animation.GoToStart();
                if (!session.Animation.LookThrough)
                {
                    ToggleAnimLookThrough();
                }

                Generated(turn);
                return true;
            case "anim.recordTake":
                ToggleRecording(session);
                return true;
            default:
                return false;
        }
    }

    private void Generated(GenerationResult result)
    {
        Timeline.FitAll();
        Canvas.Assembly.Invalidate();
        Refresh(result.Message);
    }

    /// <summary>Mayús+R o «● Grabar toma»: empieza a guardar los estados de la simulación (que tiene que estar corriendo) o para y deja la pista en el cabezal donde empezó.</summary>
    private void ToggleRecording(EditorSession session)
    {
        if (_recording is not null)
        {
            FinishRecording();
            return;
        }

        if (!session.Live.Running)
        {
            Refresh("Arranca la simulación (F5) y pulsa «● Grabar toma»: graba en tiempo de simulación lo que pasa, con la física si está activada.");
            return;
        }

        session.Live.Replay = null;
        _recording = new SimulationTake();
        _recordingSession = session;
        _recordingViews = session.Views;
        _recordingAt = session.Animation.Transport.FrameStartTicks;
        _recordingStarted = Stopwatch.GetTimestamp();
        _recordingTimer ??= UiTimers.Create(DispatcherQueue);
        _recordingTimer.Interval = TimeSpan.FromMilliseconds(16);
        _recordingTimer.IsRepeating = true;
        _recordingTimer.Tick -= OnRecordingTick;
        _recordingTimer.Tick += OnRecordingTick;
        _recordingTimer.Start();
        Timeline.Recording = true;
        Timeline.Tick(force: true);
        Refresh("Grabando la toma: pulsa otra vez «● Grabar toma» (Mayús+R) para pararla; parar la simulación también la termina.");
    }

    private void OnRecordingTick(DispatcherQueueTimer sender, object args)
    {
        if (_recording is not { } take || _recordingSession is not { } session)
        {
            sender.Stop();
            return;
        }

        if (!ReferenceEquals(Session, session) || !ReferenceEquals(session.Views, _recordingViews) || !session.Live.Running)
        {
            FinishRecording();
            return;
        }

        if (session.Live.Snapshot is not { } snapshot)
        {
            return;
        }

        // Reiniciar la simulación (el tiempo vuelve atrás) o cambiar el circuito (otros nodos) acaba la toma: lo de después ya no encaja.
        if (snapshot.Time < (take.LastTime ?? double.NegativeInfinity) || take.NodeCount >= 0 && snapshot.Nodes.Count != take.NodeCount || take.Duration >= MaxTakeSeconds || take.ApproxBytes >= MaxTakeBytes)
        {
            FinishRecording();
            return;
        }

        take.Add(snapshot, Canvas.Mechanics.Physics?.Frames(), session.Live.DeviceVisuals());
    }

    private void FinishRecording()
    {
        _recordingTimer?.Stop();
        var (take, session, views) = (_recording, _recordingSession, _recordingViews);
        _recording = null;
        _recordingSession = null;
        _recordingViews = null;
        Timeline.Recording = false;
        Timeline.Tick(force: true);
        if (take is null || session is null || !ReferenceEquals(Session, session))
        {
            return;
        }

        // Se abrió o se empezó otro montaje mientras grababa: la toma era del anterior y no se mete en este.
        if (!ReferenceEquals(session.Views, views))
        {
            Refresh("La toma se descartó: se abrió otro montaje mientras grababa.");
            return;
        }

        if (take.Count < 2)
        {
            Refresh("La toma quedó vacía: la simulación no avanzó mientras grababa.");
            return;
        }

        double wall = Stopwatch.GetElapsedTime(_recordingStarted).TotalSeconds;
        take.Speed = wall > 0 ? take.Duration / wall : 1;
        if (AnimationGenerator.AddTake(session, take, _recordingAt) is not { } id)
        {
            Refresh("La toma se descartó: el circuito cambió mientras grababa y ya no se podría reproducir.");
            return;
        }

        Timeline.FitAll();
        Refresh($"Toma «{id}»: {take.Duration.ToString("0.0", CultureInfo.CurrentCulture)} s de simulación ({take.Count} estados, ×{take.Speed.ToString("0.00", CultureInfo.CurrentCulture)} del tiempo real) desde los {(_recordingAt / (double)Time.TicksPerSecond).ToString("0.0", CultureInfo.CurrentCulture)} s; para la simulación y reproduce el panel para verla sin volver a simular.");
    }

    /// <summary>Cada tic del panel: con la simulación parada, el 3D, el esquema y el inspector enseñan la toma que cubre el cabezal (y sus piezas de la física).</summary>
    private void SyncTake()
    {
        if (Session is not { } session)
        {
            return;
        }

        var live = session.Live;
        SimulationTake? Load(string file)
        {
            if (!session.Views.Assembly.Mechanics.Files.TryGetValue(file, out var data))
            {
                return null;
            }

            if (_takeCache is not { } cached || cached.File != file || !ReferenceEquals(cached.Data, data))
            {
                _takeCache = cached = (file, data, AnimationGenerator.LoadTake(session, file));
            }

            return cached.Take;
        }

        bool active = _recording is null && !live.Running && session.Animation.Open;
        // Solo se rehace si cambió el cabezal, la animación, el circuito o el estado (o la simulación soltó la toma): parado en un cuadro, la escena quieta no gasta.
        var key = (session, (object?)session.Views, session.Views.ElectricalVersion, session.Animation.EvaluatedTicks, session.Animation.Version, active, live.Replay is not null);
        if (key == _takeKey)
        {
            return;
        }

        _takeKey = key;
        var hit = active ? AnimationGenerator.TakeAt(session, session.Animation.EvaluatedTicks, Load) : null;
        // Una pista que no se puede enseñar (falta su archivo, dañada, el circuito cambió) lo dice una vez en la barra de estado.
        string? problem = active && hit is null ? AnimationGenerator.TakeProblemAt(session, session.Animation.EvaluatedTicks, Load) : null;
        if (problem is not null && problem != _takeProblem)
        {
            Refresh(problem);
        }

        _takeProblem = problem;
        SimulationSnapshot? shown = null;
        IReadOnlyList<(string Component, string Device, Core.Devices.DeviceVisual Visual)>? visuals = null;
        IReadOnlyDictionary<string, Core.Mechanics.Rigid>? frames = null;
        if (hit is { } h)
        {
            try
            {
                // Los nodos del circuito se hacen una vez por edición, no en cada cuadro.
                if (_takeNodes is not { } cached || !ReferenceEquals(cached.Views, session.Views) || cached.Electrical != session.Views.ElectricalVersion)
                {
                    _takeNodes = cached = (session.Views, session.Views.ElectricalVersion, SimulationTake.NodesOf(session.Views.Circuit, session.Views.Catalog));
                }

                shown = h.Take.SnapshotAt(h.Seconds, cached.Nodes);
                frames = h.Take.FramesAt(h.Seconds);
                visuals = shown is null ? null : h.Take.VisualsAt(h.Seconds);
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or IndexOutOfRangeException)
            {
                // Una toma que no encaja con el montaje de ahora (otra biblioteca) no se pinta: el montaje se ve tal cual.
                App.WriteError(ex.ToString());
            }
        }
        if (shown is null && live.Replay is null && !_takeFrames)
        {
            return;
        }

        live.Replay = shown;
        live.ReplayVisuals = visuals;
        // Si la simulación suelta la toma (Live.Set al reiniciar), la clave cambia y se vuelve a poner.
        _takeKey = _takeKey with { Item7 = shown is not null };
        if (frames is not null || _takeFrames)
        {
            Canvas.Mechanics.ShowTakeFrames(frames);
            _takeFrames = frames is not null;
        }

        Canvas.Assembly.Invalidate();
    }
}
