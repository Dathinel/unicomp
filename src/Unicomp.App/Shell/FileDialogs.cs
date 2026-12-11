// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Shell;

/// <summary>
/// Diálogos de abrir y guardar de Windows (IFileOpenDialog e IFileSaveDialog) por su tabla virtual: funcionan sin
/// paquete, con Native AOT y recuerdan la carpeta inicial por diálogo (D4), cosa que los selectores de WinRT no aceptan.
/// Mismo patrón que Rodaje.App/Shell/FileDialogs.cs.
/// </summary>
internal static unsafe class FileDialogs
{
    private const uint FosOverwritePrompt = 0x2;
    private const uint FosNoChangeDir = 0x8;
    private const uint FosForceFileSystem = 0x40;
    private const uint FosPathMustExist = 0x800;
    private const uint FosFileMustExist = 0x1000;

    /// <summary>Modo caos: contesta en lugar del diálogo de abrir (título y extensiones «.a;*.b») con una ruta o null.</summary>
    public static Func<string, string, string?>? FakeOpen { get; set; }

    /// <summary>Modo caos: contesta en lugar del diálogo de guardar (título, nombre propuesto, extensión y filtros) con una ruta o null.</summary>
    public static Func<string, string, string, (string Name, string Spec)[], string?>? FakeSave { get; set; }

    /// <summary>Ruta elegida, o null si se canceló. Desde el hilo de la interfaz (STA).</summary>
    public static string? Open(nint owner, string title, string extension, string? folder)
    {
        if (FakeOpen is { } fake)
        {
            return fake(title, extension);
        }

        IFileOpenDialog* dialog = null;
        IShellItem* result = null;
        try
        {
            ThrowIfFailed(CoCreateInstance(__uuidof<FileOpenDialog>(), null, (uint)CLSCTX.CLSCTX_INPROC_SERVER,
                __uuidof<IFileOpenDialog>(), (void**)&dialog), "crear el diálogo de abrir");
            uint options;
            dialog->GetOptions(&options);
            dialog->SetOptions(options | FosForceFileSystem | FosFileMustExist | FosPathMustExist | FosNoChangeDir);
            Configure((IFileDialog*)dialog, title, folder, [("*" + extension, "*" + extension)]);
            if (dialog->Show((HWND)owner).FAILED || dialog->GetResult(&result).FAILED)
            {
                return null;
            }

            return PathOf(result);
        }
        finally
        {
            Release(result);
            Release(dialog);
        }
    }

    /// <summary>Ruta donde guardar, o null si se canceló.</summary>
    public static string? Save(nint owner, string title, string suggestedName, string defaultExtension, string? folder, params (string Name, string Spec)[] filters)
    {
        if (FakeSave is { } fake)
        {
            return fake(title, suggestedName, defaultExtension, filters);
        }

        IFileSaveDialog* dialog = null;
        IShellItem* result = null;
        try
        {
            ThrowIfFailed(CoCreateInstance(__uuidof<FileSaveDialog>(), null, (uint)CLSCTX.CLSCTX_INPROC_SERVER,
                __uuidof<IFileSaveDialog>(), (void**)&dialog), "crear el diálogo de guardar");
            uint options;
            dialog->GetOptions(&options);
            dialog->SetOptions(options | FosForceFileSystem | FosOverwritePrompt | FosPathMustExist | FosNoChangeDir);
            Configure((IFileDialog*)dialog, title, folder, filters);
            fixed (char* name = suggestedName)
            fixed (char* extension = defaultExtension.TrimStart('.'))
            {
                dialog->SetFileName(name);
                dialog->SetDefaultExtension(extension);
            }

            if (dialog->Show((HWND)owner).FAILED || dialog->GetResult(&result).FAILED)
            {
                return null;
            }

            return PathOf(result);
        }
        finally
        {
            Release(result);
            Release(dialog);
        }
    }

    private static void Configure(IFileDialog* dialog, string title, string? folder, (string Name, string Spec)[] filters)
    {
        fixed (char* titleText = title)
        {
            dialog->SetTitle(titleText);
        }

        if (filters.Length > 0)
        {
            var pins = new List<System.Runtime.InteropServices.GCHandle>();
            try
            {
                COMDLG_FILTERSPEC* specs = stackalloc COMDLG_FILTERSPEC[filters.Length];
                for (int i = 0; i < filters.Length; i++)
                {
                    var name = System.Runtime.InteropServices.GCHandle.Alloc(filters[i].Name, System.Runtime.InteropServices.GCHandleType.Pinned);
                    var spec = System.Runtime.InteropServices.GCHandle.Alloc(filters[i].Spec, System.Runtime.InteropServices.GCHandleType.Pinned);
                    pins.Add(name);
                    pins.Add(spec);
                    specs[i] = new COMDLG_FILTERSPEC { pszName = (char*)name.AddrOfPinnedObject(), pszSpec = (char*)spec.AddrOfPinnedObject() };
                }

                dialog->SetFileTypes((uint)filters.Length, specs);
            }
            finally
            {
                foreach (System.Runtime.InteropServices.GCHandle pin in pins)
                {
                    pin.Free();
                }
            }
        }

        // D4: cada diálogo arranca en la última carpeta que usó el usuario para ese tipo de archivo.
        if (folder is not null && Directory.Exists(folder))
        {
            IShellItem* item = null;
            fixed (char* path = folder)
            {
                if (SHCreateItemFromParsingName(path, null, __uuidof<IShellItem>(), (void**)&item).SUCCEEDED)
                {
                    dialog->SetFolder(item);
                    Release(item);
                }
            }
        }
    }

    private static string? PathOf(IShellItem* item)
    {
        char* path = null;
        try
        {
            return item->GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &path).SUCCEEDED ? new string(path) : null;
        }
        finally
        {
            if (path != null)
            {
                CoTaskMemFree(path);
            }
        }
    }

    private static void Release<T>(T* pointer)
        where T : unmanaged, IUnknown.Interface
    {
        if (pointer != null)
        {
            pointer->Release();
        }
    }

    private static void ThrowIfFailed(HRESULT hr, string what)
    {
        if (hr.FAILED)
        {
            throw new InvalidOperationException($"No se pudo {what} (HRESULT 0x{hr.Value:X8}).");
        }
    }
}
