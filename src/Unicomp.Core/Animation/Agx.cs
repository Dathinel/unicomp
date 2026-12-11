// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace Unicomp.Core.Animation;

/// <summary>Vista AgX, display sRGB de Blender 5.1; entrada lineal Rec.709.</summary>
public static class Agx
{
    public const int LutSize = 57;
    public static string LutPath => Path.Combine(AppContext.BaseDirectory, "agx", "AgX_Base_sRGB.cube");
    public static bool IsAvailable => File.Exists(LutPath);
    private static readonly Lazy<Vector3[]> Data = new(Load);
    public static ReadOnlySpan<Vector3> Lut => Data.Value;

    private static Vector3[] Load()
    {
        if (!IsAvailable) throw new FileNotFoundException(@"Falta la LUT de AgX: corre build\obtener-agx.ps1", LutPath);
        return LoadCube(File.ReadAllBytes(LutPath));
    }

    internal static Vector3[] LoadCube(ReadOnlySpan<byte> bytes)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (hash is not ("e707a36f3e90ee79bc342332febf91334c02ce3974cac700ece00ca9d4507491"
            or "02f4d185608daa67fda01a1a48529bbc1533c8afdc826cde5c78f2eb5bb1b839"))
            throw new InvalidDataException($@"SHA-256 de AgX no reconocido: {hash}. Se requiere la LUT original de Blender 5.1.0 (LF o CRLF); corre build\obtener-agx.ps1.");
        return ParseCube(Encoding.UTF8.GetString(bytes));
    }

    internal static Vector3[] ParseCube(ReadOnlySpan<char> text)
    {
        var values = new Vector3[LutSize * LutSize * LutSize];
        int count = 0;
        bool sizeFound = false;
        foreach (var sourceLine in text.EnumerateLines())
        {
            int comment = sourceLine.IndexOf('#');
            var line = (comment < 0 ? sourceLine : sourceLine[..comment]).Trim();
            if (line.IsEmpty) continue;
            var first = TakeToken(ref line);
            if (first.SequenceEqual("TITLE"))
            {
                if (count != 0 || line.Length < 2 || line[0] != '"' || line[^1] != '"')
                    throw new InvalidDataException("Cabecera TITLE de AgX inválida.");
            }
            else if (first.SequenceEqual("LUT_3D_SIZE"))
            {
                if (sizeFound || count != 0 || !line.SequenceEqual("57"))
                    throw new InvalidDataException("La LUT de AgX debe tener 57 puntos por eje.");
                sizeFound = true;
            }
            else if (first.SequenceEqual("DOMAIN_MIN") || first.SequenceEqual("DOMAIN_MAX"))
            {
                var domain = ReadTriple(TakeToken(ref line), line);
                if (count != 0 || domain != (first.SequenceEqual("DOMAIN_MIN") ? Vector3.Zero : Vector3.One))
                    throw new InvalidDataException("El dominio de la LUT de AgX debe ser [0, 1].");
            }
            else
            {
                if (!sizeFound || count >= values.Length)
                    throw new InvalidDataException("Número de filas o cabecera de la LUT de AgX inválidos.");
                values[count++] = ReadTriple(first, line);
            }
        }
        if (!sizeFound || count != values.Length)
            throw new InvalidDataException($"LUT de AgX incompleta: {count} filas; se requieren {values.Length}.");
        return values;
    }

    private static ReadOnlySpan<char> TakeToken(ref ReadOnlySpan<char> line)
    {
        int end = 0;
        while (end < line.Length && !char.IsWhiteSpace(line[end])) end++;
        var token = line[..end];
        line = line[end..].TrimStart();
        return token;
    }

    private static Vector3 ReadTriple(ReadOnlySpan<char> first, ReadOnlySpan<char> rest)
    {
        var value = new Vector3(ReadNumber(first), ReadNumber(TakeToken(ref rest)), ReadNumber(TakeToken(ref rest)));
        if (!rest.IsEmpty) throw new InvalidDataException("Cada fila de AgX debe contener tres números.");
        return value;
    }

    private static float ReadNumber(ReadOnlySpan<char> token)
    {
        if (!float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value))
            throw new InvalidDataException("La LUT de AgX contiene un número inválido o no finito.");
        return value;
    }

    public static Vector3 Transform(Vector3 linear, float exposure = 0)
    {
        linear = Vector3.Max(linear, Vector3.Zero) * MathF.Pow(2, exposure);
        var gamut = new Vector3(
            Vector3.Dot(linear, new(.5593711138f, .3047833443f, .1358455569f)),
            Vector3.Dot(linear, new(.0762207061f, .7879717946f, .1358074695f)),
            Vector3.Dot(linear, new(.0655267090f, .1645467579f, .7699264884f)));
        Vector3 p = new Vector3(Log(gamut.X), Log(gamut.Y), Log(gamut.Z)) * (LutSize - 1);
        int x = Math.Min((int)p.X, LutSize - 2), y = Math.Min((int)p.Y, LutSize - 2), z = Math.Min((int)p.Z, LutSize - 2);
        float a = p.X - x, b = p.Y - y, c = p.Z - z;
        int da = 1, db = LutSize, dc = LutSize * LutSize;
        if (a < b) { (a, b) = (b, a); (da, db) = (db, da); }
        if (b < c) { (b, c) = (c, b); (db, dc) = (dc, db); }
        if (a < b) { (a, b) = (b, a); (da, db) = (db, da); }
        int index = x + LutSize * (y + LutSize * z);
        var lut = Lut;
        Vector3 value = lut[index] * (1 - a) + lut[index + da] * (a - b)
            + lut[index + da + db] * (b - c) + lut[index + da + db + dc] * c;
        return new(Encode(value.X), Encode(value.Y), Encode(value.Z));
    }

    private static float Log(float value) => Math.Clamp((MathF.Log2(MathF.Max(value, MathF.Pow(2, -12.47393f))) + 12.47393f) / 25, 0, 1);
    private static float Encode(float value)
    {
        float linear = MathF.Pow(Math.Clamp(value, 0, 1), 2.4f);
        return linear <= .0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1 / 2.4f) - .055f;
    }

    public const string Shader = """
        Texture3D<float4> AgxLut : register(t10);
        float3 Agx(float3 c, float exposure) {
            c = max(c, 0) * exp2(exposure);
            c = mul(float3x3(.5593711138,.3047833443,.1358455569, .0762207061,.7879717946,.1358074695, .0655267090,.1645467579,.7699264884), c);
            float3 p = saturate((log2(max(c, exp2(-12.47393))) + 12.47393) / 25) * 56;
            int3 base = min((int3)p, 55);
            float3 f = p - base;
            int3 a = int3(1,0,0), b = int3(0,1,0), d = int3(0,0,1), t;
            float s;
            if (f.x < f.y) { s=f.x; f.x=f.y; f.y=s; t=a; a=b; b=t; }
            if (f.y < f.z) { s=f.y; f.y=f.z; f.z=s; t=b; b=d; d=t; }
            if (f.x < f.y) { s=f.x; f.x=f.y; f.y=s; t=a; a=b; b=t; }
            c = AgxLut.Load(int4(base,0)).rgb*(1-f.x) + AgxLut.Load(int4(base+a,0)).rgb*(f.x-f.y)
              + AgxLut.Load(int4(base+a+b,0)).rgb*(f.y-f.z) + AgxLut.Load(int4(base+a+b+d,0)).rgb*f.z;
            c = pow(saturate(c), 2.4);
            return float3(c.x <= .0031308 ? 12.92*c.x : 1.055*pow(c.x,1/2.4)-.055,
                          c.y <= .0031308 ? 12.92*c.y : 1.055*pow(c.y,1/2.4)-.055,
                          c.z <= .0031308 ? 12.92*c.z : 1.055*pow(c.z,1/2.4)-.055);
        }
        """;
}
