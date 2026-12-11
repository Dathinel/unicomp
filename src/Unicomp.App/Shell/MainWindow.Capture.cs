// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services;
using Unicomp.App.Services.Capture;
using Unicomp.App.Services.Thumbnails;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;

namespace Unicomp.App.Shell;

/// <summary>
/// Captura (<c>--capturar entrada carpeta</c>, de fondo como la autoprueba): al arrancar la GPU abre el montaje o rejuega la
/// guía, deja asentar la simulación y escribe en la carpeta <c>perspectiva.png</c>, <c>cenital.png</c>, <c>esquema.svg</c>,
/// <c>avisos.txt</c>, <c>medidas.txt</c> y <c>resumen.txt</c>. Sale con 0 (todo bien), 2 (capturado, con problemas: al abrir,
/// la pieza de <c>--acercar</c> no está o la simulación no convergió) o 1 (no se pudo: el motivo queda en <c>resumen.txt</c>).
/// No pasa por el documento: ni recientes ni autoguardado.
/// </summary>
internal sealed partial class MainWindow
{
    private const int CaptureWidth = 1920;
    private const int CaptureHeight = 1080;
    private const int CaptureTimeoutMs = 60_000;

    // Fondo liso y neutro: no depende del tema y deja ver tanto los cables negros como los blancos.
    private static readonly (byte B, byte G, byte R) CaptureBackground = (0x80, 0x78, 0x70);

    private Timer? _captureWatchdog;

    private void SetUpCapture(CaptureOptions? options)
    {
        if (options is null)
        {
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Si el 3D no llega a arrancar (o algo se cuelga), el proceso no se queda vivo esperando a nadie.
        _captureWatchdog = new Timer(_ => FailCapture(options, $"La captura no terminó en {CaptureTimeoutMs / 1000} s."), null, CaptureTimeoutMs, Timeout.Infinite);
        Canvas.Assembly.Failed += ex => FailCapture(options, CaptureRun.Reason(ex));
        Canvas.Assembly.Started += () => Capture(options, clock);
    }

    private void Capture(CaptureOptions options, System.Diagnostics.Stopwatch clock)
    {
        var session = Session ?? throw new InvalidDataException($"No está la biblioteca: falta {EditorServices.CatalogPath}.");
        Directory.CreateDirectory(options.Output);
        string? openError = CaptureRun.Open(session, options);
        session.Live.Pause();
        var snapshot = session.Live.Advance(options.Seconds);

        IReadOnlyList<Aabb> box = session.SceneBoxes();
        string? zoomError = null;
        if (options.ZoomTo is { } reference)
        {
            if (CaptureRun.BoundsOf(session, reference) is { } piece) box = [piece];
            else zoomError = $"«{reference}» no está en el montaje: se capturó entero.";
        }

        // Sin los puntos de la animación de corriente: tapan el color de los cables, que es lo que se viene a comprobar.
        Canvas.Assembly.AnimateFlow = false;
        const float aspect = (float)CaptureWidth / CaptureHeight;
        WriteCapture(options, CaptureRun.PerspectiveFile, CaptureCamera.Perspective(box, aspect, options.Azimuth, options.Elevation));
        WriteCapture(options, CaptureRun.TopFile, CaptureCamera.Top(box, aspect));
        CaptureMechanics(options);
        var views = session.Views;
        File.WriteAllText(Path.Combine(options.Output, CaptureRun.SchematicFile), SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog));
        File.WriteAllText(Path.Combine(options.Output, CaptureRun.WarningsFile), CaptureRun.Warnings(session.Warnings));
        File.WriteAllText(Path.Combine(options.Output, CaptureRun.MeasurementsFile), CaptureRun.Measurements(views.Circuit, views.Catalog, snapshot));
        File.WriteAllText(Path.Combine(options.Output, CaptureRun.SummaryFile), CaptureRun.Summary(session, options, snapshot, openError, zoomError, clock.ElapsedMilliseconds));
        Environment.Exit(CaptureRun.Clean(snapshot, openError, zoomError) ? 0 : 2);
    }

    private void WriteCapture(CaptureOptions options, string name, OrbitCamera camera)
    {
        byte[] pixels = Canvas.Assembly.RenderScene(CaptureWidth, CaptureHeight, camera);
        FlattenAlpha(pixels, CaptureBackground);
        File.WriteAllBytes(Path.Combine(options.Output, name), PngWriter.Encode(pixels, CaptureWidth, CaptureHeight));
    }

    private static void FailCapture(CaptureOptions options, string reason)
    {
        try
        {
            CaptureRun.WriteFailure(options.Output, reason);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sin UNICOMP_DATOS, fallos\ es la de la persona (y cada informe nuevo poda los suyos): ahí basta el código 1.
            if (AppDataPaths.Overridden) App.WriteError($"{reason}\n{ex}");
        }

        Environment.Exit(1);
    }
}
