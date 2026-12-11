// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.Core.Code.Lsp;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Dónde están Python y el paquete del lenguaje de MicroPython (diseno-micros-fisica.md §3.4, ronda F7): <c>jedi-language-server</c>
/// con los <i>stubs</i> de MicroPython, instalados con <c>pip install --target</c> en una carpeta propia (nada en el Python del
/// sistema). Python se busca en <c>UNICOMP_PYTHON</c>, en <c>.entorno\python</c> / el de la cadena y en el PATH (sin el
/// alias de la Tienda); la carpeta del paquete, en <c>UNICOMP_PYTHON_LSP</c>, en <c>%LOCALAPPDATA%\Unicomp\python-lsp</c> y en
/// <c>.entorno\python-lsp</c>.
/// </summary>
public sealed record PythonToolchain(string Python, string PackageFolder)
{
    public static PythonToolchain? Detect(string? entorno = null, string? startFolder = null)
    {
        entorno ??= Environment.GetEnvironmentVariable("UNICOMP_ENTORNO");
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(entorno)) roots.Add(entorno.Trim());
        for (var dir = new DirectoryInfo(startFolder ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent) roots.Add(Path.Combine(dir.FullName, ".entorno"));
        var folders = new List<string>();
        if (Environment.GetEnvironmentVariable("UNICOMP_PYTHON_LSP") is { Length: > 0 } set) folders.Add(set);
        folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Unicomp", "python-lsp"));
        folders.AddRange(roots.Select(r => Path.Combine(r, "python-lsp")));
        string? package = folders.FirstOrDefault(f => Directory.Exists(Path.Combine(f, "jedi_language_server")));
        string? python = FindPython(roots);
        return python is null || package is null ? null : new PythonToolchain(python, package);
    }

    public static string? FindPython(IEnumerable<string> entornos)
    {
        string exe = OperatingSystem.IsWindows() ? "python.exe" : "python3";
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable("UNICOMP_PYTHON") is { Length: > 0 } set) candidates.Add(set);
        candidates.AddRange(entornos.Select(r => Path.Combine(r, "python", exe)));
        candidates.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(d => !d.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)).Select(d => Path.Combine(d, exe)));
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Lo que se ve en Preferencias.</summary>
    public string Describe() => $"Python {Python}; jedi-language-server y stubs en {PackageFolder}";
}

/// <summary>
/// Un <c>jedi-language-server</c> (MIT) para una carpeta de programas de MicroPython, hablado por stdio con <see cref="LspClient"/>.
/// Los <i>stubs</i> de <c>micropython-esp32-stubs</c> van en <c>PYTHONPATH</c> (son <c>.pyi</c> sueltos: <c>machine</c>,
/// <c>network</c>, <c>onewire</c>, <c>ds18x20</c>…), así que <c>machine.Pin(</c> se completa y se firma como en la placa.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class JediLanguageServer : IAsyncDisposable
{
    private static readonly McuJobObject Job = new();
    private readonly Process _process;
    private readonly StringBuilder _stderr = new();

    private JediLanguageServer(Process process, LspClient client, string folder)
    {
        _process = process;
        Client = client;
        Folder = folder;
    }

    public static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Los stubs del puerto rp2 de MicroPython que van junto al programa (<c>stubs\rp2\rp2.pyi</c>).</summary>
    public static string Rp2StubsFolder => Path.Combine(AppContext.BaseDirectory, "stubs", "rp2");

    public LspClient Client { get; }

    public string Folder { get; }

    public TimeSpan StartupTime { get; private set; }

    public string ErrorTail
    {
        get
        {
            lock (_stderr) return _stderr.ToString();
        }
    }

    public static async Task<JediLanguageServer> StartAsync(PythonToolchain toolchain, string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(toolchain);
        var start = new ProcessStartInfo(toolchain.Python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = folder,
        };
        foreach (string a in new[] { "-X", "utf8", "-c", "from jedi_language_server.cli import cli; cli()" }) start.ArgumentList.Add(a);
        // Detrás de los del paquete, los del puerto rp2 (rp2.PIO, StateMachine, asm_pio), que micropython-esp32-stubs no trae.
        start.Environment["PYTHONPATH"] = string.Join(Path.PathSeparator, toolchain.PackageFolder, Rp2StubsFolder);
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        var process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar jedi-language-server.");
        Job.TryAssign(process);
        var client = new LspClient(new JsonRpcConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream), folder);
        var server = new JediLanguageServer(process, client, Path.GetFullPath(folder));
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (server._stderr)
            {
                server._stderr.AppendLine(e.Data);
                if (server._stderr.Length > 16_000) server._stderr.Remove(0, server._stderr.Length - 8_000);
            }
        };
        process.BeginErrorReadLine();
        var clock = Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(InitializeTimeout);
            await client.InitializeAsync(timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        server.StartupTime = clock.Elapsed;
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await Client.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (!_process.HasExited && !_process.WaitForExit(1500)) _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }

            _process.Dispose();
        }
    }
}
