// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Cad;

/// <summary>
/// La regeneración de piezas de la sesión (diseno-cad.md §2.3 y §8.5): el kernel (cargado al primer uso), la caché por huella y la
/// regeneración en segundo plano. Una pieza se regenera en una sola tarea a la vez; pedir otra cancela la que iba. La interfaz
/// sigue dibujando el resultado anterior mientras tanto.
/// </summary>
public sealed class PartService
{
    private readonly Lazy<(ISolidKernel? Kernel, string? Reason)> _kernel;
    private readonly object _gate = new();
    private readonly Dictionary<string, CancellationTokenSource> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public PartService(ISolidKernel? kernel = null, PartCache? cache = null)
    {
        Cache = cache ?? new PartCache();
        _kernel = new(() => kernel is not null ? (kernel, null) : (OcctKernel.TryCreate(out string? reason), reason));
    }

    /// <summary>Con la carga del kernel dada (las pruebas: un DLL que falta).</summary>
    internal PartService(Func<(ISolidKernel? Kernel, string? Reason)> load, PartCache? cache = null)
    {
        Cache = cache ?? new PartCache();
        _kernel = new(load);
    }

    public PartCache Cache { get; }

    /// <summary>El kernel, o null si no está (unicomp_occt.dll sin compilar): entonces las piezas modeladas quedan en rojo con <see cref="KernelMissing"/>.</summary>
    public ISolidKernel? Kernel => _kernel.Value.Kernel;

    public string? KernelMissing => _kernel.Value.Reason;

    /// <summary>Regenera ya, en este hilo (con el candado de la pieza).</summary>
    public PartResult Regenerate(PartDefinition part, PartContext context, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(part);
        var kernel = Kernel ?? throw new KernelException(KernelStatus.NotAvailable, KernelMissing ?? "El kernel no está disponible.", "");
        var gate = Lock(part.Id);
        gate.Wait(cancel);
        try
        {
            return new PartRegenerator(kernel, Cache).Regenerate(part, context, cancel);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// Regenera en segundo plano una copia de la pieza (la de la sesión puede cambiar mientras tanto). Cancela la regeneración
    /// anterior del mismo <paramref name="slot"/> (por defecto, la pieza; una instancia con otra variante o espesor lleva el suyo);
    /// si a esta la cancelan, termina con <see cref="OperationCanceledException"/>.
    /// </summary>
    public Task<PartResult> RegenerateAsync(PartDefinition part, PartContext context, string? slot = null)
    {
        ArgumentNullException.ThrowIfNull(part);
        var copy = part.Clone();
        string key = slot ?? part.Id;
        var cts = new CancellationTokenSource();
        lock (_gate)
        {
            if (_running.TryGetValue(key, out var old)) old.Cancel();
            _running[key] = cts;
        }
        // Sin el token en Task.Run: si se cancelara antes de empezar, el finally no correría y la entrada se quedaría en _running.
        return Task.Run(() =>
        {
            try
            {
                return Regenerate(copy, context, cts.Token);
            }
            finally
            {
                lock (_gate)
                    if (_running.TryGetValue(key, out var current) && current == cts) _running.Remove(key);
                cts.Dispose();
            }
        });
    }

    /// <summary>La malla de la pieza para el visor (teselación en borrador al editar, §8.5).</summary>
    /// <remarks>Con el candado de la pieza: la forma es de la caché y no se usa desde dos hilos a la vez.</remarks>
    public SolidMesh Mesh(string partId, NamedShape body, bool fine = false)
    {
        ArgumentNullException.ThrowIfNull(body);
        var kernel = Kernel ?? throw new KernelException(KernelStatus.NotAvailable, KernelMissing ?? "", "");
        var gate = Lock(partId);
        gate.Wait();
        try
        {
            return fine ? kernel.Mesh(body.Shape, 0.01, 0.2) : kernel.Mesh(body.Shape, 0.05, 0.35);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Consulta formas de la caché de una pieza (medir, sección, caras para elegir) con su candado: nunca a la vez que su regeneración.</summary>
    public T Use<T>(string partId, Func<ISolidKernel, T> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var kernel = Kernel ?? throw new KernelException(KernelStatus.NotAvailable, KernelMissing ?? "", "");
        var gate = Lock(partId);
        gate.Wait();
        try
        {
            return query(kernel);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Como <see cref="Use{T}"/>, pero si la pieza se está regenerando no espera: devuelve false (la interfaz no se bloquea).</summary>
    public bool TryUse<T>(string partId, Func<ISolidKernel, T> query, out T result)
    {
        ArgumentNullException.ThrowIfNull(query);
        result = default!;
        if (Kernel is not { } kernel) return false;
        var gate = Lock(partId);
        if (!gate.Wait(0)) return false;
        try
        {
            result = query(kernel);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    private SemaphoreSlim Lock(string id)
    {
        lock (_gate)
        {
            if (!_locks.TryGetValue(id, out var gate)) _locks[id] = gate = new SemaphoreSlim(1, 1);
            return gate;
        }
    }
}
