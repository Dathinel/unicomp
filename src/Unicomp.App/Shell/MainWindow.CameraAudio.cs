// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Rodaje.App.Services;
using Unicomp.App.Services.Audio;
using Unicomp.App.Services.Notifications;
using Unicomp.Core.Audio;
using Unicomp.App.Services.Settings;
using Unicomp.Core.Camera;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Physics;
using Unicomp.Core.Radio;

namespace Unicomp.App.Shell;

/// <summary>
/// Cámara y audio virtuales (diseno-micros-fisica.md §6, F6): las cámaras del montaje por MJPEG local en <c>127.0.0.1</c>, «mirar por la cámara»,
/// la salida de sonido por WASAPI (zumbadores) y la fuente de audio de los micrófonos del montaje (generador, aplauso o el micrófono del PC).
/// </summary>
internal sealed partial class MainWindow
{
    /// <summary>Las fuentes de audio de un micrófono que ofrece el inspector (ids estables).</summary>
    public static readonly (string Id, string Label)[] AudioSources =
    [
        ("tone", "Tono de 1 kHz con el nivel del estímulo"),
        ("pc", "Micrófono del PC"),
        ("clap", "Aplauso cada 3 s"),
        ("pink", "Ruido rosa de 70 dB SPL"),
        ("white", "Ruido blanco de 70 dB SPL"),
        ("sweep", "Barrido de 100 Hz a 5 kHz (80 dB SPL)"),
        ("wav", "Archivo WAV…"),
    ];

    private CameraService? _cameras;
    private CameraSceneBuilder? _cameraBuilder;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _cameraTimer;
    private int _cameraRevision = -1;
    private LiveSimulation? _radioLive;
    private int _radioRevision = -1;
    private WasapiSink? _audioSink;
    private bool _audioFailed;
    private WasapiCapture? _microphone;
    private readonly Dictionary<string, string> _audioChoice = new(StringComparer.Ordinal);

    private void SetUpCameraAudio()
    {
        _cameraTimer = UiTimers.Create(DispatcherQueue);
        _cameraTimer.Interval = TimeSpan.FromMilliseconds(100);
        _cameraTimer.Tick += UiTimers.Guarded(() => OnCameraTick());
        _cameraTimer.Start();
    }

    private void DisposeCameraAudio()
    {
        _cameraTimer?.Stop();
        _cameras?.Dispose();
        _microphone?.Dispose();
        if (Session is { } session) session.Live.Audio = null;
        _audioSink?.Dispose();
    }

    /// <summary>La escena y las cámaras del montaje ahora (null si el montaje no tiene ninguna pieza con cámara).</summary>
    private CameraScene? BuildCameraScene(EditorSession session)
    {
        _cameraBuilder ??= new CameraSceneBuilder(session.Views.Catalog, CameraSceneBuilder.FromLibrary(EditorServices.LibraryDirectory));
        var pieces = session.Instances().Where(i => !i.Ghost).Select(i => new PlacedPiece(i.Reference, i.DefinitionId, i.Position, i.RotationDegrees, i.Orientation)).ToList();
        if (!_cameraBuilder.HasCamera(pieces)) return null;
        var boards = session.Board.Boards.Select(b =>
        {
            string id = b.Kind == Core.Nets.BreadboardKind.Points400 && session.Views.Catalog.Find("Protoboard_400") is { } small ? small.Id : "Protoboard_830";
            var origin = b.Origin.ToNumerics();
            return (id, Matrix4x4.CreateRotationY(b.RotationDegrees * MathF.PI / 180f) * Matrix4x4.CreateTranslation(origin.X, -Core.Nets.Breadboard.SurfaceHeight, origin.Z));
        });
        return _cameraBuilder.Build(pieces, boards);
    }

    /// <summary>
    /// Dónde está la antena de cada pieza para el concentrador de radio (§2.5): el sitio de la pieza en el 3D y, si la mecánica la sujeta a un
    /// cuerpo, donde esté ese cuerpo (con la física en marcha se repite en cada tic: el carro se aleja del receptor).
    /// </summary>
    private void SyncRadioPositions(EditorSession session)
    {
        var scene = session.Live.Physics?.Stepper as PhysicsScene;
        if (scene is null && ReferenceEquals(_radioLive, session.Live) && _radioRevision == session.Revision) return;
        foreach (var piece in session.Instances().Where(i => !i.Ghost)) session.Live.SetRadioPosition(piece.Reference, piece.Position);
        foreach (var (reference, position) in RadioPositions.FromMechanics(session.Views.Assembly.Mechanics, scene)) session.Live.SetRadioPosition(reference, position);
        (_radioLive, _radioRevision) = (session.Live, session.Revision);
    }

    private int _cameraPort;
    private string? _cameraErrorShown;

    /// <summary>Cada 100 ms, desde el hilo de la interfaz: no lanza jamás (un fallo de las cámaras no puede tumbar la ventana).</summary>
    private void OnCameraTick()
    {
        if (_closed || Session is not { } session) return;
        SyncRadioPositions(session);
        try
        {
            if (!_settings.Current.CameraServer || (_cameras is not null && _cameraPort != _settings.Current.CameraPort))
            {
                // Apagado en Preferencias, o puerto nuevo: se cierra el servidor y, si sigue activo, se abre de nuevo con el ajuste.
                if (Canvas.Assembly.LookingThrough is not null) Canvas.Assembly.ExitLookThrough();
                _cameras?.Dispose();
                _cameras = null;
                _cameraRevision = -1;
                if (!_settings.Current.CameraServer) return;
            }

            bool watching = _cameras?.Watching == true || Canvas.Assembly.LookingThrough is not null;
            if (_cameras is not null && !watching && _cameraRevision == session.Revision) return;
            var scene = BuildCameraScene(session);
            _cameraRevision = session.Revision;
            if (scene is null)
            {
                if (Canvas.Assembly.LookingThrough is not null) Canvas.Assembly.ExitLookThrough();
                _cameras?.Update(new CameraScene([], []));
                return;
            }

            if (_cameras is null)
            {
                _cameraPort = _settings.Current.CameraPort;
                _cameras = new CameraService(_cameraPort) { VirtualClock = () => Session is { Live.Running: true } s ? s.Live.Snapshot?.Time : null };
            }

            _cameras.Update(scene);
            if (_cameras.LastError is { } error && error != _cameraErrorShown)
            {
                _cameraErrorShown = error;
                Notify(NotificationSeverity.Warning, "Cámaras virtuales", error);
            }

            if (Canvas.Assembly.LookingThrough is { } looking)
            {
                if (scene.Cameras.FirstOrDefault(c => c.Reference == looking) is { } source) Canvas.Assembly.LookThrough(source);
                else Canvas.Assembly.ExitLookThrough();
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException or System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            if (e.Message != _cameraErrorShown)
            {
                _cameraErrorShown = e.Message;
                Notify(NotificationSeverity.Warning, "Cámaras virtuales", Services.Notifications.ErrorText.Of(e));
            }
        }
    }

    /// <summary>La dirección MJPEG de una cámara del montaje (para el inspector); null si no hay servidor o esa pieza no es una cámara.</summary>
    public string? CameraUrl(string reference)
    {
        if (!_settings.Current.CameraServer || Session is not { } session) return null;
        OnCameraTick();
        return _cameras?.Url(reference);
    }

    /// <summary>Ctrl+Num0: mirar por la cámara de la pieza elegida o, si no es una cámara, por la primera del montaje; otra vez, volver.</summary>
    private void ToggleLookThrough(EditorSession session)
    {
        if (Canvas.Assembly.LookingThrough is not null)
        {
            Canvas.Assembly.ExitLookThrough();
            Refresh("Vista libre otra vez.");
            return;
        }

        if (Canvas.View == CanvasView.Schematic) SetView(CanvasView.Assembly);
        var scene = BuildCameraScene(session);
        string? selected = session.Selection.Count > 0 ? session.Selection[0] : null;
        var camera = scene?.Cameras.FirstOrDefault(c => c.Reference == selected) ?? (scene is { Cameras.Count: > 0 } ? scene.Cameras[0] : null);
        if (camera is null)
        {
            Hint("No hay ninguna cámara en el montaje: pon una Webcam del catálogo (sensores) y vuelve a pulsar Ctrl+Num0.");
            return;
        }

        Canvas.Assembly.LookThrough(camera);
        Refresh($"Mirando por la cámara {camera.Reference}. Mover la vista (arrastrar, rueda, F) vuelve a la libre; Ctrl+Num0 también.");
    }

    // ---- audio ----

    /// <summary>Preferencias › Sonido: con él encendido el motor de audio de la simulación sintetiza los zumbadores y los entrega por WASAPI.</summary>
    private void ApplyAudioSettings()
    {
        if (Session is not { } session) return;
        if (!_settings.Current.Sound)
        {
            session.Live.Audio = null;
            return;
        }

        if (_audioSink is null && !_audioFailed)
        {
            _audioSink = WasapiSink.TryOpen(out string? error);
            if (_audioSink is null)
            {
                _audioFailed = true;
                Notify(NotificationSeverity.Warning, "No se pudo abrir la salida de sonido", error ?? "WASAPI no dio un dispositivo de reproducción.");
            }
        }

        if (_audioSink is not null && session.Live.Audio is null) session.Live.Audio = new AudioEngine(_audioSink);
    }

    /// <summary>La fuente de audio que oye un micrófono (ids de <see cref="AudioSources"/>); «tone» es la de siempre: el estímulo del inspector.</summary>
    public string AudioSourceOf(string reference) => _audioChoice.GetValueOrDefault(reference, "tone");

    public void SetAudioSource(string reference, string kind)
    {
        if (Session is not { } session) return;
        if (kind == "pc" && AudioInputPolicy.RealMicrophoneBlockedBecause(session.Live.Speed, session.Live.CosimSpeed is not null) is { } why)
        {
            Notify(NotificationSeverity.Warning, "El micrófono del PC no se ofrece", why + ". Usa un archivo WAV, el aplauso o un generador: siguen al tiempo virtual.");
            Refresh();
            return;
        }

        IAudioSource? source = kind switch
        {
            "pc" => OpenMicrophone(),
            "clap" => new LoopedClaps(3),
            "pink" => new SignalSource(AudioWave.PinkNoise, 0, 70),
            "white" => new SignalSource(AudioWave.WhiteNoise, 0, 70),
            "sweep" => new SignalSource(AudioWave.Sweep, 100, 80, 5000, 5),
            "wav" => OpenWav(),
            _ => null,
        };
        if (kind is not "tone" && source is null)
        {
            // La fuente no abrió (sin micrófono o sin archivo): se queda la que había.
            return;
        }

        _audioChoice[reference] = kind;
        session.Live.SetAudioSource(reference, source);
        Refresh(kind == "tone" ? $"{reference} oye el tono de su estímulo." : $"{reference} oye: {AudioSources.First(a => a.Id == kind).Label.ToLowerInvariant()}.");
    }

    private WasapiCapture? OpenMicrophone()
    {
        if (_microphone is not null) return _microphone;
        if (SystemAccess.Sandbox is { } note)
        {
            note("el micrófono del PC no se abre en el modo caos");
            return null;
        }

        _microphone = WasapiCapture.TryOpen(out string? error);
        if (_microphone is null) Notify(NotificationSeverity.Warning, "No se pudo abrir el micrófono del PC", error ?? "Windows no dio un micrófono (¿acceso denegado en Configuración › Privacidad?).");
        return _microphone;
    }

    private SampleSource? OpenWav()
    {
        if (FileDialogs.Open(_hwnd, "Sonido (WAV, PCM)", ".wav", _settings.Current.LastExportFolder) is not { } path) return null;
        try
        {
            // El WAV se normaliza a −1..1: como el micrófono del PC, ±1 son 10 Pa de pico.
            var samples = WavFile.Read(File.ReadAllBytes(path));
            for (int i = 0; i < samples.Length; i++) samples[i] *= (float)WasapiCapture.FullScalePascals;
            return new SampleSource(samples, loop: true);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Notify(NotificationSeverity.Warning, "No se pudo cargar el WAV", Services.Notifications.ErrorText.Of(e));
            return null;
        }
    }

    /// <summary>Un aplauso cada <c>period</c> segundos, sin fin (el ClapSource solo suena una vez).</summary>
    private sealed class LoopedClaps(double period) : IAudioSource
    {
        private readonly float[] _cycle = BuildCycle(period);
        private int _at;

        private static float[] BuildCycle(double period)
        {
            var cycle = new float[(int)(period * AudioFormat.SampleRate)];
            new ClapSource(0.5).Read(cycle);
            return cycle;
        }

        public int Read(Span<float> destination)
        {
            for (int i = 0; i < destination.Length; i++)
            {
                destination[i] = _cycle[_at];
                _at = (_at + 1) % _cycle.Length;
            }

            return destination.Length;
        }
    }
}
