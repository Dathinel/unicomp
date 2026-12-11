// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace Unicomp.App.Gpu;

/// <summary><c>ISwapChainPanelNative</c> de WinUI 3, llamado por su tabla virtual: sin <c>ComImport</c> ni reflexión, apto para Native AOT.</summary>
internal static unsafe class SwapChainPanelNative
{
    // {63AAD0B8-7C24-40FF-85A8-640D944CC325}
    private static readonly Guid Iid = new(0x63aad0b8, 0x7c24, 0x40ff, 0x85, 0xa8, 0x64, 0x0d, 0x94, 0x4c, 0xc3, 0x25);

    /// <summary>Muestra <paramref name="swapChain"/> (un <c>IDXGISwapChain1*</c> de composición) en el panel. Solo desde el hilo de la interfaz.</summary>
    public static void SetSwapChain(SwapChainPanel panel, nint swapChain)
    {
        nint inspectable = ((IWinRTObject)panel).NativeObject.ThisPtr;
        Guid iid = Iid;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(inspectable, in iid, out nint native));
        try
        {
            // Tabla: QueryInterface, AddRef, Release y luego SetSwapChain(IDXGISwapChain*).
            var setSwapChain = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)native)[3];
            Marshal.ThrowExceptionForHR(setSwapChain(native, swapChain));
        }
        finally
        {
            Marshal.Release(native);
        }
    }
}
