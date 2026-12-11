// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Progress;

namespace Unicomp.App.Services.Micros;

/// <summary>
/// Las fases de compilar (diseno-progreso.md): <c>preparar</c> (la huella, el cerrojo, la receta) y, según la vía que toque, las de la
/// rápida (prototipos, sketch, enlace, imagen) o las de la completa de arduino-cli (bibliotecas y prototipos, compilar, enlazar,
/// imagen). Los valores por omisión son los medidos con la estación (experimentos.md); desde la segunda vez mandan los de las últimas
/// ejecuciones. Compilar y cargar añade «cargar» y «arrancar» al final.
/// </summary>
public static class CompilePlans
{
    /// <summary>El grupo de fases que cambia de la completa a la rápida y al revés (<see cref="IOperationReporter.Replan"/>).</summary>
    public const string Group = "compilar";

    public static readonly ProgressPhase Prepare = new("compilar.preparar", "preparando la compilación", 1);

    public static readonly ProgressPhase Load = new("compilar.cargar", "cargando la imagen en el micro emulado", 1);

    public static readonly ProgressPhase Start = new("compilar.arrancar", "arrancando el micro emulado", 2);

    public static readonly IReadOnlyList<ProgressPhase> Quick =
    [
        new("rapida.prototipos", "generando los prototipos", 0.3, Group),
        new("rapida.compilar", "compilando el sketch", 4, Group),
        new("rapida.enlazar", "enlazando", 4.5, Group),
        new("rapida.imagen", "generando la imagen y el tamaño", 2, Group),
    ];

    public static readonly IReadOnlyList<ProgressPhase> Full =
    [
        new("completa.bibliotecas", "buscando las bibliotecas y generando los prototipos", 12, Group),
        new("completa.compilar", "compilando el sketch, las bibliotecas y el núcleo", 8, Group),
        new("completa.enlazar", "enlazando", 5, Group),
        new("completa.imagen", "generando la imagen y el tamaño", 2.5, Group),
    ];

    /// <summary>Verificar: el plan de la completa (la rápida lo cambia en cuanto ve la receta).</summary>
    public static IReadOnlyList<ProgressPhase> Verify { get; } = [Prepare, .. Full];

    /// <summary>Compilar y cargar: lo mismo, más cargar la imagen en el micro y arrancarlo.</summary>
    public static IReadOnlyList<ProgressPhase> CompileAndLoad { get; } = [Prepare, .. Full, Load, Start];

    /// <summary>
    /// Depurar: compilar con -Og, cargar y arrancar el micro, abrir gdb, leer los símbolos (la espera larga: minutos con el equipo
    /// cargado) y conectar con el gdbstub. Los 25 s de los símbolos son una estimación de la primera vez; luego mandan los medidos.
    /// </summary>
    public static IReadOnlyList<ProgressPhase> Debug { get; } =
    [
        Prepare, .. Full, Load, Start,
        new("depurar.gdb", "abriendo gdb", 2),
        new("depurar.simbolos", "gdb lee los símbolos del programa", 25),
        new("depurar.conectar", "conectando con el micro", 2),
    ];
}

/// <summary>Las fases de instalar, quitar y actualizar del gestor de placas y bibliotecas (diseno-progreso.md); la descarga cuenta por su porcentaje.</summary>
public static class ManagerPlans
{
    public static readonly IReadOnlyList<ProgressPhase> Install =
    [
        new("gestor.preparar", "preparando la instalación", 1),
        new("gestor.descargar", "descargando", 30),
        new("gestor.instalar", "instalando y configurando", 10),
    ];

    public static readonly IReadOnlyList<ProgressPhase> Uninstall = [new("gestor.quitar", "quitando", 3)];

    public static readonly IReadOnlyList<ProgressPhase> Update = [new("gestor.indices", "bajando los índices de placas y bibliotecas", 8)];
}

/// <summary>Las fases de subir a la placa real: compilar (las de la completa o la rápida), conectar con la placa, escribir y reiniciar.</summary>
public static class UploadPlans
{
    public static readonly ProgressPhase Connect = new("subir.conectar", "conectando con la placa", 3);

    public static readonly ProgressPhase Write = new("subir.escribir", "escribiendo en la memoria flash", 15);

    public static readonly ProgressPhase Restart = new("subir.reiniciar", "reiniciando la placa", 1);

    public static IReadOnlyList<ProgressPhase> Plan { get; } = [CompilePlans.Prepare, .. CompilePlans.Full, Connect, Write, Restart];
}

/// <summary>
/// Las fases de una compilación completa, que arduino-cli no cuenta: se leen de lo que va dejando en la carpeta de compilación
/// (los prototipos del .ino.cpp y los primeros .o dicen que ya compila; el .map, que enlaza; el .elf, que hace la imagen) cada 400 ms
/// mientras corre, y cada archivo nuevo cuenta como actividad (así «Sigue trabajando» solo sale si de verdad no pasa nada).
/// </summary>
public sealed partial class BuildWatcher : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public BuildWatcher(string build, string name, IOperationReporter progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var since = DateTime.UtcNow;
        _loop = Task.Run(async () =>
        {
            string? last = null;
            int objects = 0;
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(400, _stop.Token).ConfigureAwait(false);
                    if (PhaseOf(build, name, since) is { } phase && phase != last)
                    {
                        progress.Phase(phase);
                        last = phase;
                    }

                    if (Objects(build, since) is var count && count != objects)
                    {
                        objects = count;
                        progress.Activity();
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // La carpeta que arduino-cli limpia y rehace: se vuelve a mirar en el siguiente turno.
                }
            }
        });
    }

    /// <summary>
    /// La fase de la completa por lo que hay en la carpeta de compilación y es más nuevo que <paramref name="since"/>; null si todavía
    /// no hay nada (sigue la de buscar bibliotecas). Cada fase solo avanza: el .elf manda sobre el .map, y este sobre los .o.
    /// </summary>
    public static string? PhaseOf(string build, string name, DateTime since)
    {
        bool Newer(string path) => File.Exists(path) && File.GetLastWriteTimeUtc(path) >= since;
        if (Newer(Path.Combine(build, name + ".ino.elf"))) return "completa.imagen";
        if (Newer(Path.Combine(build, name + ".ino.map"))) return "completa.enlazar";
        if (Newer(Path.Combine(build, "sketch", name + ".ino.cpp")) || Objects(build, since) > 0) return "completa.compilar";
        return null;
    }

    private static int Objects(string build, DateTime since) =>
        Directory.Exists(build) ? Directory.EnumerateFiles(build, "*.o", SearchOption.AllDirectories).Count(f => File.GetLastWriteTimeUtc(f) >= since) : 0;

    public void Dispose()
    {
        _stop.Cancel();
        try { _loop.Wait(2000); } catch (AggregateException) { }
        _stop.Dispose();
    }
}
