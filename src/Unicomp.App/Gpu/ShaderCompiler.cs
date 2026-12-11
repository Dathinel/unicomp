// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.DirectX;

namespace Unicomp.App.Gpu;

/// <summary>Compila HLSL en ejecución con <c>d3dcompiler_47.dll</c>, que viene con Windows.</summary>
internal static unsafe class ShaderCompiler
{
    private const uint D3DCOMPILE_OPTIMIZATION_LEVEL3 = 1 << 15;
    private const uint D3DCOMPILE_WARNINGS_ARE_ERRORS = 1 << 18;

    /// <summary>El código fuente de un <c>.hlsl</c> incrustado de <c>Shaders\</c>.</summary>
    public static string Load(string fileName)
    {
        using Stream stream = typeof(ShaderCompiler).Assembly.GetManifestResourceStream("Unicomp.App.Shaders." + fileName)
            ?? throw new InvalidOperationException($"No está incrustado el shader {fileName}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Bytecode de <paramref name="entryPoint"/> para el perfil <paramref name="target"/> (por ejemplo <c>ps_5_0</c>).</summary>
    public static byte[] Compile(string source, string entryPoint, string target, string sourceName)
    {
        byte[] text = Encoding.ASCII.GetBytes(source);
        byte[] entry = Encoding.ASCII.GetBytes(entryPoint + "\0");
        byte[] profile = Encoding.ASCII.GetBytes(target + "\0");
        byte[] name = Encoding.ASCII.GetBytes(sourceName + "\0");
        ID3DBlob* code = null;
        ID3DBlob* errors = null;
        HRESULT hr;
        fixed (byte* s = text, e = entry, p = profile, n = name)
        {
            hr = D3DCompile(s, (nuint)text.Length, (sbyte*)n, null, null, (sbyte*)e, (sbyte*)p,
                D3DCOMPILE_OPTIMIZATION_LEVEL3 | D3DCOMPILE_WARNINGS_ARE_ERRORS, 0, &code, &errors);
        }

        try
        {
            if (hr.FAILED)
            {
                string detail = errors != null
                    ? Encoding.ASCII.GetString((byte*)errors->GetBufferPointer(), (int)errors->GetBufferSize()).TrimEnd('\0', '\n')
                    : $"HRESULT 0x{hr.Value:X8}";
                throw new InvalidOperationException($"No se pudo compilar el shader {entryPoint}: {detail}");
            }

            return new ReadOnlySpan<byte>(code->GetBufferPointer(), (int)code->GetBufferSize()).ToArray();
        }
        finally
        {
            GpuDevice.Release(ref code);
            GpuDevice.Release(ref errors);
        }
    }
}
