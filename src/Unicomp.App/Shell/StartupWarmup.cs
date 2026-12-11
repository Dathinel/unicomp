// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using TerraFX.Interop.Windows;
using Unicomp.App.Gpu;
using Unicomp.App.Views.Canvas;
using Unicomp.Core.Catalog;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Shell;

/// <summary>
/// Lo que el primer cuadro necesita y no depende de WinUI se adelanta en otros hilos mientras carga la ventana
/// (experimentos.md §9): el catálogo, el dispositivo Direct3D, los shaders compilados y la malla de la protoboard. Cada
/// resultado se recoge una vez; si su tarea falló llega <c>null</c> y quien lo pide sigue por el camino de siempre,
/// que es el que informa del error.
/// </summary>
internal static unsafe class StartupWarmup
{
    private const uint LoadLibraryAsImageResource = 0x20;

    // Los DLL de más de 1 MB que el arranque carga de su carpeta (un nombre que ya no exista se ignora).
    private static readonly string[] HeavyLibraries =
    [
        "Microsoft.ui.xaml.dll", "Microsoft.UI.Xaml.Controls.dll", "dcompi.dll", "dwmcorei.dll", "WinUIEdit.dll",
        "Microsoft.UI.Input.dll", "CoreMessagingXP.dll", "Microsoft.Internal.FrameworkUdk.dll",
    ];

    private static Task<ComponentCatalog>? _catalog;
    private static Task<GpuDevice>? _device;
    private static Task<LoadedMesh>? _board;

    public static void Start()
    {
        // Mapeados como imagen (sin ejecutar nada) y soltados: en el primer arranque tras instalar o actualizar, la lectura y
        // el antivirus de cada DLL corren a la vez que el armazón en vez de en fila en el hilo de la interfaz.
        foreach (string name in HeavyLibraries)
        {
            ThreadPool.QueueUserWorkItem(static name =>
            {
                fixed (char* path = Path.Combine(AppContext.BaseDirectory, name))
                {
                    HMODULE module = LoadLibraryExW(path, HANDLE.NULL, LoadLibraryAsImageResource);
                    if (module != HMODULE.NULL)
                    {
                        _ = FreeLibrary(module);
                    }
                }
            }, name, preferLocal: false);
        }

        Task<ComponentCatalog> catalog = Task.Run(() => Marked("catalogo_leido", EditorServices.LoadLibrary().Catalog));
        _catalog = catalog;
        _board = Task.Run(() => Marked("protoboard_leida", Assembly3DView.ReadMesh(catalog.GetAwaiter().GetResult().Get(Assembly3DView.BoardId))));
        _device = Task.Run(() => Marked("d3d_creado", GpuDevice.Create()));
        // Si la compilación falla, SceneRenderer repite el mismo error en el hilo de la interfaz.
        _ = Task.Run(() =>
        {
            SceneRenderer.CompileShaders();
            Program.Metrics.Milestone("shaders_compilados");
        });
    }

    public static ComponentCatalog? TakeCatalog() => Take(ref _catalog);

    public static GpuDevice? TakeDevice() => Take(ref _device);

    public static LoadedMesh? TakeBoard() => Take(ref _board);

    private static T Marked<T>(string milestone, T value)
    {
        Program.Metrics.Milestone(milestone);
        return value;
    }

    private static T? Take<T>(ref Task<T>? task)
        where T : class
    {
        Task<T>? taken = task;
        task = null;
        try
        {
            return taken?.GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }
}
