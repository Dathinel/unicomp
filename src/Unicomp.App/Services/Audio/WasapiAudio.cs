// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using TerraFX.Interop.Windows;
using Unicomp.Core.Audio;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Services.Audio;

/// <summary>
/// Salida de sonido por WASAPI en modo compartido (§6.4, F6): el punto de salida de plataforma del motor de audio, que solo ve
/// <see cref="IAudioSink"/>. Abre el dispositivo de reproducción predeterminado a 48 kHz mono <c>float</c> (Windows convierte al formato del
/// dispositivo) con un búfer de 100 ms y un hilo que lo llena cada 10 ms. El motor produce a ritmo <b>virtual</b>: con la simulación a ×0,5
/// llegan la mitad de las muestras por segundo de pared, así que el hilo consume la cola a la velocidad con que se llena (remuestreo lineal
/// con la razón filtrada de «lo que hay en cola entre lo previsto»): a ×0,5 suena a la mitad de tono, que es lo honesto. Sin muestras, silencio.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WasapiSink : IAudioSink, IDisposable
{
    /// <summary>CLSCTX_INPROC_SERVER | CLSCTX_INPROC_HANDLER | CLSCTX_LOCAL_SERVER | CLSCTX_REMOTE_SERVER (CLSCTX_ALL de la cabecera de COM).</summary>
    private const uint ClsctxAll = 0x17;
    private const double TargetSeconds = 0.1;

    /// <summary>Por debajo de esta razón (la simulación a menos de ×0,25: más de dos octavas más grave) el audio se calla: sería ruido, no un tono.</summary>
    public const double MinRate = 0.25;
    private readonly Lock _gate = new();
    private readonly Queue<float> _queue = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private volatile bool _stop;
    private string? _error;
    private double _rate = 1;

    private WasapiSink()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "WASAPI" };
        _thread.Start();
    }

    /// <summary>Abre el dispositivo predeterminado; null y el motivo si no hay (equipo sin salida de sonido, otro programa con el dispositivo en exclusiva).</summary>
    public static WasapiSink? TryOpen(out string? error)
    {
        var sink = new WasapiSink();
        sink._ready.Wait(TimeSpan.FromSeconds(5));
        error = sink._error;
        if (error is null) return sink;
        sink.Dispose();
        return null;
    }

    /// <summary>Muestras que esperan en la cola (pruebas).</summary>
    public int Queued
    {
        get { lock (_gate) return _queue.Count; }
    }

    /// <summary>Cuántas veces la cola se quedó sin muestras (silencio entregado al dispositivo).</summary>
    public long Underruns { get; private set; }

    /// <summary>Razón de consumo actual: 1 = ritmo real; 0,5 = la simulación va a la mitad (el tono sale una octava más grave).</summary>
    public double Rate
    {
        get { lock (_gate) return _rate; }
    }

    /// <summary>La razón está por debajo de <see cref="MinRate"/>: se consume la cola pero se entrega silencio.</summary>
    public bool Muted
    {
        get { lock (_gate) return _rate < MinRate; }
    }

    public void Write(ReadOnlySpan<float> samples)
    {
        lock (_gate)
        {
            foreach (float s in samples) _queue.Enqueue(s);
            // Más de medio segundo en cola es un atraso que no se va a recuperar (simulación más rápida que el tiempo real): se descarta lo viejo.
            while (_queue.Count > AudioFormat.SampleRate / 2) _queue.Dequeue();
        }
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(2000);
        _ready.Dispose();
    }

    private void Run()
    {
        bool initialized = CoInitializeEx(null, (uint)COINIT.COINIT_MULTITHREADED).SUCCEEDED;
        IMMDeviceEnumerator* enumerator = null;
        IMMDevice* device = null;
        IAudioClient* client = null;
        IAudioRenderClient* render = null;
        try
        {
            var clsid = CLSID.CLSID_MMDeviceEnumerator;
            Check(CoCreateInstance(&clsid, null, ClsctxAll, __uuidof<IMMDeviceEnumerator>(), (void**)&enumerator), "el enumerador de dispositivos");
            Check(enumerator->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, &device), "el dispositivo de reproducción predeterminado");
            Check(device->Activate(__uuidof<IAudioClient>(), ClsctxAll, null, (void**)&client), "el cliente de audio");
            var format = new WAVEFORMATEX
            {
                wFormatTag = 3, // WAVE_FORMAT_IEEE_FLOAT
                nChannels = 1,
                nSamplesPerSec = AudioFormat.SampleRate,
                wBitsPerSample = 32,
                nBlockAlign = 4,
                nAvgBytesPerSec = AudioFormat.SampleRate * 4,
            };
            Check(client->Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, AUDCLNT.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 1_000_000, 0, &format, null), "el formato de 48 kHz");
            uint frames;
            Check(client->GetBufferSize(&frames), "el tamaño del búfer");
            Check(client->GetService(__uuidof<IAudioRenderClient>(), (void**)&render), "el cliente de reproducción");
            Check(client->Start(), "el arranque del flujo");
            _ready.Set();
            double smooth = TargetSeconds * AudioFormat.SampleRate;
            double position = 0;
            float previous = 0;
            while (!_stop)
            {
                Thread.Sleep(10);
                uint padding;
                if (client->GetCurrentPadding(&padding).FAILED) break;
                uint free = frames - padding;
                if (free == 0) continue;
                byte* data;
                if (render->GetBuffer(free, &data).FAILED) break;
                var output = new Span<float>(data, (int)free);
                lock (_gate)
                {
                    // La razón sigue a la cola filtrada (≈0,5 s): en régimen la cola se queda en «razón × 100 ms», y la razón es la velocidad de la simulación.
                    smooth += (_queue.Count - smooth) * 0.02;
                    _rate = Math.Clamp(smooth / (TargetSeconds * AudioFormat.SampleRate), 0.05, 1.5);
                    for (int i = 0; i < output.Length; i++)
                    {
                        // Interpolación lineal entre la muestra anterior y la siguiente de la cola.
                        position += _rate;
                        while (position >= 1 && _queue.Count > 0)
                        {
                            previous = _queue.Dequeue();
                            position -= 1;
                        }

                        if (_queue.Count == 0 && position >= 1)
                        {
                            output[i] = 0;
                            previous = 0;
                            position = 0;
                            Underruns++;
                            continue;
                        }

                        float next = _queue.Count > 0 ? _queue.Peek() : previous;
                        output[i] = _rate < MinRate ? 0 : previous + (next - previous) * (float)position;
                    }
                }

                render->ReleaseBuffer(free, 0);
            }

            client->Stop();
        }
        catch (InvalidOperationException e)
        {
            _error = e.Message;
        }
        finally
        {
            _ready.Set();
            ComRelease.Release(ref render);
            ComRelease.Release(ref client);
            ComRelease.Release(ref device);
            ComRelease.Release(ref enumerator);
            if (initialized) CoUninitialize();
        }
    }

    private static void Check(HRESULT hr, string what)
    {
        if (hr.FAILED) throw new InvalidOperationException($"WASAPI: no se pudo abrir {what} (0x{hr.Value:X8}).");
    }
}

/// <summary>
/// Captura del micrófono del PC por WASAPI (modo compartido, 48 kHz mono) como <see cref="IAudioSource"/>: lo que llega del dispositivo se
/// escala a pascales con <see cref="FullScalePascals"/> (±1,0 de fondo de escala = esa presión de pico) y espera en una cola de 1 s. Solo se abre
/// cuando el usuario lo pide y solo a ×1 (<see cref="AudioInputPolicy"/>: va en tiempo de pared; a otra velocidad la cola se descarta o se rellena con silencio): Windows respeta su ajuste de privacidad (si el acceso está denegado, <see cref="TryOpen"/> da el motivo).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe partial class WasapiCapture : IAudioSource, IDisposable
{
    /// <summary>CLSCTX_INPROC_SERVER | CLSCTX_INPROC_HANDLER | CLSCTX_LOCAL_SERVER | CLSCTX_REMOTE_SERVER (CLSCTX_ALL de la cabecera de COM).</summary>
    private const uint ClsctxAll = 0x17;
    /// <summary>Presión de pico (Pa) de una muestra de ±1,0: 10 Pa son 111 dB SPL eficaces de una senoidal a fondo de escala.</summary>
    public const double FullScalePascals = 10;

    private readonly Lock _gate = new();
    private readonly Queue<float> _queue = new();
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private volatile bool _stop;
    private string? _error;

    private WasapiCapture()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "WASAPI captura" };
        _thread.Start();
    }

    /// <summary>Abre el micrófono predeterminado; null y el motivo si no hay o Windows no deja.</summary>
    public static WasapiCapture? TryOpen(out string? error)
    {
        var capture = new WasapiCapture();
        capture._ready.Wait(TimeSpan.FromSeconds(5));
        error = capture._error;
        if (error is null) return capture;
        capture.Dispose();
        return null;
    }

    public int Read(Span<float> destination)
    {
        int given = 0;
        lock (_gate)
        {
            while (given < destination.Length && _queue.Count > 0) destination[given++] = _queue.Dequeue();
        }

        return given;
    }

    public void Dispose()
    {
        _stop = true;
        _thread.Join(2000);
        _ready.Dispose();
    }

    private void Run()
    {
        bool initialized = CoInitializeEx(null, (uint)COINIT.COINIT_MULTITHREADED).SUCCEEDED;
        IMMDeviceEnumerator* enumerator = null;
        IMMDevice* device = null;
        IAudioClient* client = null;
        IAudioCaptureClient* capture = null;
        try
        {
            var clsid = CLSID.CLSID_MMDeviceEnumerator;
            Check(CoCreateInstance(&clsid, null, ClsctxAll, __uuidof<IMMDeviceEnumerator>(), (void**)&enumerator), "el enumerador de dispositivos");
            Check(enumerator->GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, &device), "el micrófono predeterminado");
            Check(device->Activate(__uuidof<IAudioClient>(), ClsctxAll, null, (void**)&client), "el cliente de audio (¿acceso al micrófono denegado en Privacidad?)");
            var format = new WAVEFORMATEX
            {
                wFormatTag = 3,
                nChannels = 1,
                nSamplesPerSec = AudioFormat.SampleRate,
                wBitsPerSample = 32,
                nBlockAlign = 4,
                nAvgBytesPerSec = AudioFormat.SampleRate * 4,
            };
            Check(client->Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, AUDCLNT.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY, 1_000_000, 0, &format, null), "el formato de 48 kHz");
            Check(client->GetService(__uuidof<IAudioCaptureClient>(), (void**)&capture), "el cliente de captura");
            Check(client->Start(), "el arranque de la captura");
            _ready.Set();
            while (!_stop)
            {
                Thread.Sleep(10);
                uint packet;
                while (capture->GetNextPacketSize(&packet).SUCCEEDED && packet > 0)
                {
                    byte* data;
                    uint frames, flags;
                    ulong devicePosition, counter;
                    if (capture->GetBuffer(&data, &frames, &flags, &devicePosition, &counter).FAILED) break;
                    bool silent = (flags & 0x2) != 0; // AUDCLNT_BUFFERFLAGS_SILENT
                    lock (_gate)
                    {
                        var input = new ReadOnlySpan<float>(data, (int)frames);
                        for (int i = 0; i < input.Length; i++) _queue.Enqueue(silent ? 0 : (float)(input[i] * FullScalePascals));
                        while (_queue.Count > AudioFormat.SampleRate) _queue.Dequeue();
                    }

                    capture->ReleaseBuffer(frames);
                }
            }

            client->Stop();
        }
        catch (InvalidOperationException e)
        {
            _error = e.Message;
        }
        finally
        {
            _ready.Set();
            ComRelease.Release(ref capture);
            ComRelease.Release(ref client);
            ComRelease.Release(ref device);
            ComRelease.Release(ref enumerator);
            if (initialized) CoUninitialize();
        }
    }

    private static void Check(HRESULT hr, string what)
    {
        if (hr.FAILED) throw new InvalidOperationException($"WASAPI: no se pudo abrir {what} (0x{hr.Value:X8}).");
    }
}

[SupportedOSPlatform("windows")]
internal static unsafe class ComRelease
{
    public static void Release<T>(ref T* pointer)
        where T : unmanaged, IUnknown.Interface
    {
        if (pointer != null)
        {
            pointer->Release();
            pointer = null;
        }
    }
}
