// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.App.Services.Micros;

/// <summary>De dónde salió la cadena de Arduino (F2.6).</summary>
public enum ToolchainSource
{
    /// <summary>La ruta que el usuario puso en Preferencias › Micros y física.</summary>
    Preferences,

    /// <summary>El Arduino IDE 2 instalado (para todos o para el usuario): se reutilizan sus núcleos y bibliotecas.</summary>
    ArduinoIde,

    /// <summary>El paquete descargable <c>unicomp-cadena-arduino</c> (o su copia en <c>.entorno\cadena-arduino</c>).</summary>
    Package,

    /// <summary>Un <c>arduino-cli</c> suelto en el PATH.</summary>
    Path,
}

/// <summary>
/// La cadena de Arduino del equipo (diseno-micros-fisica.md §3.3 y ronda F2.6): <c>arduino-cli</c> y, si están a su lado,
/// <c>arduino-language-server</c>, <c>clangd</c> y <c>clang-format</c>, con el archivo de configuración que hay que pasarles
/// (el del Arduino IDE 2, para usar sus mismos núcleos y bibliotecas; el propio de Unicomp con el paquete; ninguno con un
/// <c>arduino-cli</c> suelto, que usa el suyo de serie).
/// </summary>
public sealed record ArduinoToolchain(string Cli, string? LanguageServer, string? Clangd, string? ClangFormat, string? ConfigFile, ToolchainSource Source)
{
    public const string CliExe = "arduino-cli.exe";

    /// <summary>El nombre del paquete de la cadena (lo prepara la sesión de Rodaje; contenido en diseno-micros-fisica.md, «Paquete»).</summary>
    public const string PackageId = "unicomp-cadena-arduino";

    /// <summary>Dónde deja el Arduino IDE 2 sus herramientas dentro de su carpeta de instalación.</summary>
    public static readonly string IdeResources = System.IO.Path.Combine("resources", "app", "lib", "backend", "resources");

    /// <summary>Si hay autocompletado y errores al escribir (el servidor de lenguaje y clangd).</summary>
    public bool HasLanguageServer => LanguageServer is not null && Clangd is not null;

    /// <summary>«Arduino IDE 2 (C:\Program Files\Arduino IDE)» y parecidos, para Preferencias y la salida.</summary>
    public string Describe()
    {
        string folder = System.IO.Path.GetDirectoryName(Cli) ?? Cli;
        return Source switch
        {
            ToolchainSource.ArduinoIde => $"Arduino IDE 2 ({IdeRoot(folder)})",
            ToolchainSource.Package => $"paquete {PackageId} ({folder})",
            ToolchainSource.Preferences => $"Preferencias ({Cli})",
            _ => $"arduino-cli del PATH ({Cli})",
        };
    }

    private static string IdeRoot(string resources)
    {
        var dir = new DirectoryInfo(resources);
        for (int i = 0; i < 5 && dir.Parent is not null; i++) dir = dir.Parent;
        return dir.FullName;
    }

    /// <summary>
    /// Busca la cadena en este orden: Preferencias (el exe o su carpeta), el Arduino IDE 2 para todos y para el usuario, el paquete
    /// de Unicomp (<paramref name="packageFolders"/>) y el PATH. Null si no hay <c>arduino-cli</c> en ningún sitio.
    /// </summary>
    public static ArduinoToolchain? Detect(string? preferred = null, string? programFiles = null, string? localAppData = null, string? path = null,
        string? userProfile = null, IEnumerable<string>? packageFolders = null)
    {
        programFiles ??= Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        localAppData ??= Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        userProfile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        path ??= Environment.GetEnvironmentVariable("PATH") ?? "";
        packageFolders ??= DefaultPackageFolders();
        string? ideConfig = userProfile.Length > 0 ? System.IO.Path.Combine(userProfile, ".arduinoIDE", "arduino-cli.yaml") : null;
        ideConfig = ideConfig is not null && File.Exists(ideConfig) ? ideConfig : null;

        var candidates = new List<(string Exe, ToolchainSource Source)>();
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            string p = preferred.Trim().Trim('"');
            candidates.Add((Directory.Exists(p) ? System.IO.Path.Combine(p, CliExe) : p, ToolchainSource.Preferences));
        }

        if (programFiles.Length > 0) candidates.Add((System.IO.Path.Combine(programFiles, "Arduino IDE", IdeResources, CliExe), ToolchainSource.ArduinoIde));
        if (localAppData.Length > 0) candidates.Add((System.IO.Path.Combine(localAppData, "Programs", "Arduino IDE", IdeResources, CliExe), ToolchainSource.ArduinoIde));
        candidates.AddRange(packageFolders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => (System.IO.Path.Combine(f, CliExe), ToolchainSource.Package)));
        candidates.AddRange(path.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => (System.IO.Path.Combine(d.Trim('"'), CliExe), ToolchainSource.Path)));

        foreach (var (exe, source) in candidates)
        {
            if (!File.Exists(exe)) continue;
            string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(exe))!;
            string? Near(string name) => File.Exists(System.IO.Path.Combine(dir, name)) ? System.IO.Path.Combine(dir, name) : null;
            // Una ruta de Preferencias dentro del IDE es el IDE (y usa su configuración).
            var kind = source == ToolchainSource.Preferences && dir.EndsWith(IdeResources, StringComparison.OrdinalIgnoreCase) ? ToolchainSource.ArduinoIde : source;
            string? config = kind switch
            {
                ToolchainSource.ArduinoIde => ideConfig,
                // Sin su configuración, arduino-cli instalaría en el Arduino15 del usuario: se escribe la primera vez que se usa.
                ToolchainSource.Package => Near("arduino-cli.yaml") ?? TryWritePackageConfig(dir),
                _ => null,
            };
            return new ArduinoToolchain(System.IO.Path.GetFullPath(exe), Near("arduino-language-server.exe"), Near("clangd.exe"), Near("clang-format.exe"), config, kind);
        }

        return null;
    }

    /// <summary>Las carpetas donde puede estar el paquete: la de módulos de Unicomp y <c>cadena-arduino</c> de los <c>.entorno</c>.</summary>
    public static IEnumerable<string> DefaultPackageFolders(string? entorno = null, string? startFolder = null)
    {
        yield return System.IO.Path.Combine(AppDataPaths.Root, "modulos", PackageId);
        entorno ??= Environment.GetEnvironmentVariable("UNICOMP_ENTORNO");
        if (!string.IsNullOrWhiteSpace(entorno)) yield return System.IO.Path.Combine(entorno.Trim(), "cadena-arduino");
        for (var dir = new DirectoryInfo(startFolder ?? AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            yield return System.IO.Path.Combine(dir.FullName, ".entorno", "cadena-arduino");
    }

    /// <summary>
    /// El <c>arduino-cli.yaml</c> que el paquete lleva junto al exe: datos (núcleos) y bloc (bibliotecas) en la carpeta de Unicomp,
    /// con la URL de placas del ESP32. Se escribe al instalar el paquete o la primera vez que se usa; devuelve su ruta.
    /// </summary>
    public static string WritePackageConfig(string packageFolder, string dataRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(packageFolder);
        ArgumentException.ThrowIfNullOrEmpty(dataRoot);
        string data = System.IO.Path.Combine(dataRoot, "arduino", "datos"), user = System.IO.Path.Combine(dataRoot, "arduino", "bloc");
        var b = new StringBuilder();
        b.Append("board_manager:\n    additional_urls:\n        - https://espressif.github.io/arduino-esp32/package_esp32_index.json\n");
        b.Append("directories:\n");
        b.Append("    data: ").Append(Yaml(data)).Append("\n    downloads: ").Append(Yaml(System.IO.Path.Combine(data, "staging"))).Append("\n    user: ").Append(Yaml(user)).Append('\n');
        b.Append("library:\n    enable_unsafe_install: false\nlocale: es\n");
        string file = System.IO.Path.Combine(packageFolder, "arduino-cli.yaml");
        File.WriteAllText(file, b.ToString());
        return file;
    }

    private static string? TryWritePackageConfig(string packageFolder)
    {
        try
        {
            return WritePackageConfig(packageFolder, AppDataPaths.Root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Yaml(string path) => "'" + path.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>Los argumentos de configuración que van delante de cada orden de <c>arduino-cli</c>.</summary>
    public IReadOnlyList<string> ConfigArguments => ConfigFile is null ? [] : ["--config-file", ConfigFile];
}
