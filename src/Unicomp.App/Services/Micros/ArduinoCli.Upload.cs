// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Unicomp.Core.Code;

namespace Unicomp.App.Services.Micros;

/// <summary>Cómo va una subida a la placa real: la fracción (si se sabe) y la última línea de esptool.</summary>
public readonly record struct UploadProgress(double? Fraction, string Line, bool NeedsBoot);

// Subir a la placa real por USB (diseno-micros-fisica.md §3.3, ronda F2.8): board list para el puerto y upload con barra de avance.
public sealed partial class ArduinoCli
{
    /// <summary>Lo que se espera en «Connecting...» antes de decir que hay que mantener pulsado BOOT (FIRMWARE.md de la estación).</summary>
    public static readonly TimeSpan BootHintAfter = TimeSpan.FromSeconds(4);

    /// <summary>Los puertos con placa (<c>board list</c>), los serie primero.</summary>
    public async Task<IReadOnlyList<BoardPort>> PortsAsync(CancellationToken cancellationToken = default)
    {
        var (json, _, exit) = await RunAsync(["board", "list", "--format", "json"], cancellationToken).ConfigureAwait(false);
        return exit == 0 ? ArduinoPackages.ParsePorts(json) : [];
    }

    /// <summary>
    /// Sube lo compilado de ese sketch y placa (la carpeta de compilación de arduino-cli: hay que compilar antes) al puerto, con la
    /// salida de esptool línea a línea: el porcentaje de «Writing at 0x… (37 %)» y el aviso de BOOT si se queda en «Connecting...».
    /// </summary>
    public async Task<CliOutcome> UploadAsync(string sketch, string fqbn, string port, IProgress<UploadProgress>? progress, CancellationToken cancellationToken = default)
    {
        string folder = SketchFolder(sketch);
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (ConfigFile is not null)
        {
            start.ArgumentList.Add("--config-file");
            start.ArgumentList.Add(ConfigFile);
        }

        foreach (string a in new[] { "upload", "-p", port, "--fqbn", fqbn, "--verbose", folder }) start.ArgumentList.Add(a);
        using var temp = ProcessTemp.Give(start, "cli");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar arduino-cli.");
        temp.Process = process;
        if (OperatingSystem.IsWindows()) Job.TryAssign(process);
        var log = new StringBuilder();
        var connectingSince = (DateTime?)null;
        string last = "";
        bool bootShown = false;
        // esptool escribe «Connecting....» punto a punto sin saltar de línea hasta que conecta o se rinde: se mira lo que va
        // llegando de la línea a medias y un reloj aparte avisa de BOOT aunque no llegue nada más.
        void Seen(string text, bool complete)
        {
            UploadProgress? report = null;
            lock (log)
            {
                if (complete) log.AppendLine(text);
                if (text.Contains("Chip is", StringComparison.Ordinal) || text.Contains("Chip type", StringComparison.Ordinal)) connectingSince = null;
                else if (text.Contains("Connecting", StringComparison.Ordinal)) connectingSince ??= DateTime.UtcNow;
                if (complete || text != last) report = new UploadProgress(Percent(text), text, Boot());
                last = text;
            }

            if (report is { } r) progress?.Report(r);
        }

        bool Boot() => bootShown = connectingSince is { } since && DateTime.UtcNow - since > BootHintAfter;

        async Task Pump(StreamReader reader)
        {
            var buffer = new char[512];
            var current = new StringBuilder();
            int n;
            // Sin token: la lectura acaba sola cuando el proceso sale o se mata.
            while ((n = await reader.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    if (buffer[i] is not ('\n' or '\r'))
                    {
                        current.Append(buffer[i]);
                        continue;
                    }

                    if (current.Length > 0) Seen(current.ToString(), complete: true);
                    current.Clear();
                }

                if (current.Length > 0) Seen(current.ToString(), complete: false);
            }

            if (current.Length > 0) Seen(current.ToString(), complete: true);
        }

        var pumps = Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            var exited = process.WaitForExitAsync(timeout.Token);
            while (await Task.WhenAny(exited, Task.Delay(500, timeout.Token)).ConfigureAwait(false) != exited)
            {
                UploadProgress? report = null;
                lock (log)
                    if (!bootShown && Boot()) report = new UploadProgress(null, last, true);
                if (report is { } r) progress?.Report(r);
            }

            await exited.ConfigureAwait(false);
            try { await pumps.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(false); }
            catch (TimeoutException) { } // un nieto que heredó la salida la deja abierta: lo leído basta
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (cancellationToken.IsCancellationRequested) throw;
            return new CliOutcome(false, "La subida no terminó en 3 minutos", log.ToString());
        }

        string text;
        lock (log) text = log.ToString();
        if (process.ExitCode == 0) return new CliOutcome(true, $"Subido a {port}", text);
        return new CliOutcome(false, UploadError(text, port), text);
    }

    /// <summary>El porcentaje de una línea de esptool («Writing at 0x00010000... (37 %)»), en fracción; null si no lo trae.</summary>
    public static double? Percent(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        var m = PercentRegex().Match(line);
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double p) ? Math.Clamp(p / 100, 0, 1) : null;
    }

    /// <summary>Lo que se le dice al alumno cuando falla: el puerto ocupado, sin placa, o que no entró en modo de carga.</summary>
    public static string UploadError(string log, string port)
    {
        ArgumentNullException.ThrowIfNull(log);
        if (log.Contains("Failed to connect", StringComparison.OrdinalIgnoreCase) || log.Contains("No serial data received", StringComparison.OrdinalIgnoreCase))
            return "El ESP32 no entró en modo de carga: mantén pulsado BOOT, vuelve a subir y suéltalo cuando salga «Connecting…»";
        if (log.Contains("Access is denied", StringComparison.OrdinalIgnoreCase) || log.Contains("PermissionError", StringComparison.OrdinalIgnoreCase) || log.Contains("busy", StringComparison.OrdinalIgnoreCase))
            return $"{port} está ocupado: cierra el monitor serie del Arduino IDE (o de otro programa) que lo tenga abierto";
        if (log.Contains("could not open port", StringComparison.OrdinalIgnoreCase) || log.Contains("FileNotFoundError", StringComparison.OrdinalIgnoreCase))
            return $"No hay nada en {port}: revisa el cable USB (que sea de datos) y el controlador del puente (CP210x o CH340)";
        return CompileReport.FirstErrorLine(log) ?? "La subida falló";
    }

    [GeneratedRegex(@"\((\d{1,3}(?:\.\d+)?)\s*%\)")]
    private static partial Regex PercentRegex();
}
