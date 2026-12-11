// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;

namespace Unicomp.Core.Tests.Camera;

/// <summary>
/// Python con OpenCV para las pruebas de la cámara (diseno-micros-fisica.md §6.2): el <c>python</c> del PATH y OpenCV de
/// <c>UNICOMP_OPENCV</c> o de <c>.entorno\python-opencv</c> (<c>pip install --target</c>, sin administrador). Si falta cualquiera de los
/// dos, las pruebas con OpenCV salen omitidas (la de proyección de esquinas, sin OpenCV, corre siempre).
/// </summary>
internal static class PythonBench
{
    private static readonly Lazy<(string? Python, string? OpenCv, string? Missing)> s_probe = new(Probe);

    public static string? Missing => s_probe.Value.Missing;

    public static string RepositoryRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Unicomp.slnx"))) dir = Path.GetDirectoryName(dir) ?? throw new DirectoryNotFoundException("No está Unicomp.slnx.");
        return dir;
    }

    private static (string?, string?, string?) Probe()
    {
        string? python = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(d => !d.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            .Select(d => Path.Combine(d, OperatingSystem.IsWindows() ? "python.exe" : "python3")).FirstOrDefault(File.Exists);
        if (python is null) return (null, null, "no hay python en el PATH");
        string entorno = Environment.GetEnvironmentVariable("UNICOMP_ENTORNO") ?? Path.Combine(RepositoryRoot(), ".entorno");
        string opencv = Environment.GetEnvironmentVariable("UNICOMP_OPENCV") ?? Path.Combine(entorno, "python-opencv");
        var (code, output, _) = Execute(python, opencv, ["-c", "import cv2; print(cv2.__version__, hasattr(cv2, 'aruco'))"], TimeSpan.FromSeconds(60));
        return code == 0 && output.EndsWith("True", StringComparison.Ordinal) ? (python, opencv, null)
            : (python, opencv, $"falta OpenCV con aruco en {opencv} (pip install --target \"{opencv}\" opencv-contrib-python-headless)");
    }

    public static (int Code, string Output, string Error) Run(string script, params string[] args)
    {
        var (python, opencv, missing) = s_probe.Value;
        if (missing is not null) throw new InvalidOperationException(missing);
        return Execute(python!, opencv!, [script, .. args], TimeSpan.FromSeconds(90));
    }

    private static (int, string, string) Execute(string python, string opencv, IEnumerable<string> args, TimeSpan timeout)
    {
        var info = new ProcessStartInfo(python) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in args) info.ArgumentList.Add(a);
        info.Environment["UNICOMP_OPENCV"] = opencv;
        info.Environment["PYTHONPATH"] = opencv;
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(timeout))
        {
            process.Kill(true);
            return (-1, "", "tiempo agotado");
        }

        return (process.ExitCode, output.GetAwaiter().GetResult().Trim(), error.GetAwaiter().GetResult().Trim());
    }
}

/// <summary>Prueba que necesita Python con OpenCV: omitida (no superada) si no están.</summary>
public sealed class PythonFactAttribute : FactAttribute
{
    public PythonFactAttribute() => Skip = PythonBench.Missing;
}
