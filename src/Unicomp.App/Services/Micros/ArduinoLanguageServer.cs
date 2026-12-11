// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using Unicomp.Core.Code;
using Unicomp.Core.Code.Lsp;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Un <c>arduino-language-server</c> (con su <c>clangd</c>) para un sketch y una placa (diseno-micros-fisica.md §3.3, ronda F2.3),
/// hablado por stdio con <see cref="LspClient"/>. El servidor compila la base de datos de compilación con <c>arduino-cli</c> al
/// arrancar (≈ 10–30 s la primera vez con el ESP32) y luego responde en milisegundos. Cerrarlo mata el proceso y sus hijos.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ArduinoLanguageServer : IAsyncDisposable
{
    // Si Unicomp termina de golpe, Windows mata el servidor y su clangd (como los emuladores de los micros).
    private static readonly McuJobObject Job = new();

    // Los servidores vivos (también los que aún arrancan): al cerrar la ventana se cierran todos sin esperar a su DisposeAsync.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<ArduinoLanguageServer, byte> s_live = new();

    private readonly Process _process;
    private readonly StringBuilder _stderr = new();

    private ArduinoLanguageServer(Process process, LspClient client, string sketchFolder, string fqbn, string tempFolder)
    {
        TempFolder = tempFolder;
        _process = process;
        Client = client;
        SketchFolder = sketchFolder;
        Fqbn = fqbn;
        s_live[this] = 0;
    }

    /// <summary>
    /// Al cerrar Unicomp: mata los servidores que queden (con su clangd) y borra sus carpetas temporales. Su <see cref="DisposeAsync"/>
    /// va en segundo plano y el proceso terminaba antes: quedaba la carpeta «unicomp-lsp-…» en TEMP (modo caos, semillas 11, 21 y 22).
    /// </summary>
    public static void ShutdownAll()
    {
        foreach (var server in s_live.Keys)
        {
            try
            {
                if (!server._process.HasExited) server._process.Kill(entireProcessTree: true);
                server._process.WaitForExit(2000);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }

            server.DeleteTemp();
            s_live.TryRemove(server, out _);
        }
    }

    /// <summary>
    /// Lo que se espera a <c>initialize</c>: el servidor no contesta hasta tener la primera base de datos de compilación (en frío,
    /// con el ESP32 y sus bibliotecas, más de un minuto en el equipo de Daniel). Mientras, el editor usa las palabras de Arduino.
    /// </summary>
    /// <summary>La carpeta temporal propia del servidor (su TEMP): se borra al cerrarlo.</summary>
    public string TempFolder { get; }

    public static readonly TimeSpan InitializeTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Cuánto tardó en estar listo (de lanzar el proceso a contestar <c>initialize</c>).</summary>
    public TimeSpan StartupTime { get; private set; }

    public LspClient Client { get; }

    public string SketchFolder { get; }

    public string Fqbn { get; }

    public bool HasExited
    {
        get
        {
            try { return _process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }

    /// <summary>Lo último que escribió el servidor por su salida de errores (para la salida de la pestaña si se cae).</summary>
    public string ErrorTail
    {
        get
        {
            lock (_stderr) return _stderr.ToString();
        }
    }

    /// <summary>Los argumentos del servidor: la cadena detectada (con su configuración) y la placa.</summary>
    public static IReadOnlyList<string> Arguments(ArduinoToolchain toolchain, string fqbn)
    {
        ArgumentNullException.ThrowIfNull(toolchain);
        var args = new List<string> { "-clangd", toolchain.Clangd!, "-cli", toolchain.Cli, "-fqbn", fqbn, "-jobs", "0", "-skip-libraries-discovery-on-rebuild" };
        if (toolchain.ConfigFile is { } config) args.AddRange(["-cli-config", config]);
        // Para depurar el servidor: UNICOMP_LSP_LOG=<carpeta> deja allí sus registros (inols*.log).
        if (Environment.GetEnvironmentVariable("UNICOMP_LSP_LOG") is { Length: > 0 } log) args.AddRange(["-log", "-logpath", log]);
        return args;
    }

    /// <summary>Arranca el servidor en la carpeta del sketch y hace <c>initialize</c>. Falla si la cadena no trae servidor o clangd.</summary>
    public static async Task<ArduinoLanguageServer> StartAsync(ArduinoToolchain toolchain, string sketchFolder, string fqbn, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(toolchain);
        if (!toolchain.HasLanguageServer) throw new InvalidOperationException("La cadena de Arduino no trae arduino-language-server y clangd.");
        var start = new ProcessStartInfo(toolchain.LanguageServer!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = sketchFolder,
        };
        foreach (string a in Arguments(toolchain, fqbn)) start.ArgumentList.Add(a);
        // Su TEMP es una carpeta propia: el servidor deja ahí sus «arduino-language-serverNNN» y al cerrarlo se borra entera (si no,
        // cada servidor cerrado dejaba la suya en el TEMP de la persona; modo caos, semilla 101).
        string temp = Path.Combine(Path.GetTempPath(), "unicomp-lsp-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(temp);
        start.Environment["TEMP"] = temp;
        start.Environment["TMP"] = temp;
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("No se pudo lanzar arduino-language-server.");
        }
        catch
        {
            Directory.Delete(temp, recursive: true);
            throw;
        }

        Job.TryAssign(process);
        var rpc = new JsonRpcConnection(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
        var client = new LspClient(rpc, sketchFolder);
        var server = new ArduinoLanguageServer(process, client, Path.GetFullPath(sketchFolder), fqbn, temp);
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

    private void DeleteTemp()
    {
        // clangd puede tardar un momento en soltar sus archivos tras morir su padre.
        for (int i = 0; i < 10 && Directory.Exists(TempFolder); i++)
        {
            try
            {
                Directory.Delete(TempFolder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }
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

            DeleteTemp();
            s_live.TryRemove(this, out _);
            _process.Dispose();
        }
    }
}
