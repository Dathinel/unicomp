// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.App.Services;
using Unicomp.App.Services.Agent;
using Unicomp.App.Shell;
using Unicomp.Core.Agent;

namespace Unicomp.App;

/// <summary>
/// Modos sin ventana para agentes (docs\api-agentes.md): <c>--cli</c> responde JSON y sale; <c>--mcp</c> es un servidor MCP por
/// stdio. No cargan WinUI ni leen los ajustes. Salida: 0 bien, 1 argumentos, 2 una orden falló, 3 excepción.
/// </summary>
internal static class AgentMain
{
    public static bool Handles(string[] args) => Has(args, "--cli") || Has(args, "--mcp");

    private static bool Has(string[] args, string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);

    private static string? ValueOf(string[] args, string flag)
    {
        int i = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    public static int Run(string[] args)
    {
        // El exe es WinExe: stdout solo existe si viene redirigido; --salida lo cambia por un archivo.
        Stream stream;
        try
        {
            stream = ValueOf(args, "--salida") is { } file ? File.Create(file) : Console.OpenStandardOutput();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 1;
        }

        using var output = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" };
        // Lo que una DLL nativa o un descuido escriba por la consola no puede mezclarse con las respuestas.
        Console.SetOut(TextWriter.Null);
        try
        {
            return RunAsync(args, output).GetAwaiter().GetResult();
        }
        catch (AgentException ex)
        {
            output.WriteLine(Failure(ex.Code, ex.Message));
            return 1;
        }
#pragma warning disable CA1031 // Último recurso de un proceso sin ventana: el motivo sale como respuesta y en el código de salida.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            output.WriteLine(Failure("internal", ex.Message));
            return 3;
        }
    }

    private static string Failure(string code, string message) =>
        $"{{\"v\":1,\"ok\":false,\"error\":{{\"code\":\"{code}\",\"message\":{System.Text.Json.JsonSerializer.Serialize(message, AgentTextContext.Default.String)}}}}}";

    internal static async Task<int> RunAsync(string[] args, StreamWriter output)
    {
        if (Has(args, "--token")) throw new AgentException("bad_args", "El token no va como argumento (se vería en la lista de procesos): usa la variable UNICOMP_AGENTE_TOKEN.");
        var folders = new List<string>();
        for (int i = 0; i + 1 < args.Length; i++)
        {
            if (!args[i].Equals("--carpeta", StringComparison.OrdinalIgnoreCase)) continue;
            if (!Path.IsPathFullyQualified(args[i + 1])) throw new AgentException("bad_args", $"--carpeta pide una ruta completa: {args[i + 1]}");
            folders.Add(args[i + 1]);
        }

        if (Has(args, "--conectar"))
        {
            // La app abierta ya tiene su sesión, sus carpetas y sus permisos: aquí solo se llevan las peticiones.
            string name = AgentPipe.NameFor(AppDataPaths.Root);
            string? token = Environment.GetEnvironmentVariable(AgentPipe.TokenVariable);
            if (Has(args, "--escenario") && !Has(args, "--mcp"))
            {
                string scenario = ValueOf(args, "--escenario") ?? throw new AgentException("bad_args", "Falta la carpeta del escenario.");
                if (folders.Count != 1) throw new AgentException("bad_args", "El escenario requiere una única --carpeta de salida.");
                foreach (string ignored in new[] { "--proyecto", "--lote", "--simular", "--confirmar" })
                    if (Has(args, ignored)) throw new AgentException("bad_args", $"{ignored} no vale con --conectar --escenario.");
                return await AgentPipe.ConnectScenarioAsync(name, token, scenario, folders[0], output).ConfigureAwait(true);
            }
            // Lo que aquí no tiene efecto se rechaza: quien pide un ensayo no puede acabar editando de verdad.
            foreach (string ignored in new[] { "--carpeta", "--proyecto", "--escenario" })
            {
                if (Has(args, ignored)) throw new AgentException("bad_args", $"{ignored} no vale con --conectar: la app abierta usa su montaje y las carpetas de Preferencias.");
            }

            if (Has(args, "--mcp"))
            {
                foreach (string ignored in new[] { "--lote", "--simular", "--confirmar", "--args" })
                    if (Has(args, ignored)) throw new AgentException("bad_args", $"{ignored} no vale con --mcp --conectar: las opciones van en cada herramienta.");
                using var input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
                return await AgentPipe.ConnectMcpAsync(name, token, input, output,
                    typeof(AgentMain).Assembly.GetName().Version?.ToString(3) ?? "0").ConfigureAwait(true);
            }
            if (Has(args, "--lote") && (Has(args, "--simular") || Has(args, "--confirmar")))
                throw new AgentException("bad_args", "Con --conectar --lote, «dryRun» y «confirm» van en cada petición del archivo.");
            using TextReader requests = ValueOf(args, "--lote") switch
            {
                "-" => new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)),
                { } file => new StreamReader(file, Encoding.UTF8),
                null => new StringReader(AgentStdio.Request(AgentStdio.OrderOf(args), ValueOf(args, "--args"), Has(args, "--confirmar"), dryRun: Has(args, "--simular"))),
            };
            return await AgentPipe.ConnectAsync(name, token, requests, output).ConfigureAwait(true);
        }

        var options = new AgentHeadlessOptions(folders, Has(args, "--confirmar"), Has(args, "--simular"), ValueOf(args, "--proyecto"));
        using var host = new AgentHeadless(EditorServices.LoadLibrary().Catalog, options, AppDataPaths.Root);
        if (Has(args, "--mcp"))
        {
            using var stdin = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            await AgentStdio.RunMcpAsync(host.Dispatcher, stdin, output, typeof(AgentMain).Assembly.GetName().Version?.ToString(3) ?? "0").ConfigureAwait(true);
            return 0;
        }

        if (Has(args, "--escenario"))
        {
            string scenario = ValueOf(args, "--escenario") ?? throw new AgentException("bad_args", "Falta la carpeta del escenario.");
            if (folders.Count != 1) throw new AgentException("bad_args", "El escenario requiere una única --carpeta de salida.");
            ScenarioResult result = await AgentScenario.RunAsync(host.Dispatcher, scenario, folders[0]).ConfigureAwait(true);
            await output.WriteLineAsync(result.ToJson()).ConfigureAwait(true);
            return result.Ok ? 0 : 1;
        }
        if (ValueOf(args, "--lote") is { } batch)
        {
            using TextReader lines = batch == "-" ? new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)) : new StreamReader(batch, Encoding.UTF8);
            return await AgentStdio.RunLinesAsync(host.Dispatcher, lines, output).ConfigureAwait(true);
        }

        string order = AgentStdio.OrderOf(args);
        string response = await host.Dispatcher.ExecuteAsync(AgentStdio.Request(order, ValueOf(args, "--args"), options.Confirm), "cli").ConfigureAwait(true);
        await output.WriteLineAsync(response).ConfigureAwait(true);
        return AgentStdio.Succeeded(response) ? 0 : 2;
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class AgentTextContext : System.Text.Json.Serialization.JsonSerializerContext;
