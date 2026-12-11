using System.Numerics;

namespace Unicomp.Core.Animation;

/// <summary>Vista AgX, display sRGB de Blender 5.1; entrada lineal Rec.709.</summary>
public static class Agx
{
    public const int LutSize = 57;
    public static string LutPath => Path.Combine(AppContext.BaseDirectory, "agx", "agx-lut.bin");
    public static bool IsAvailable => File.Exists(LutPath);
    private static readonly Lazy<Vector3[]> Data = new(Load);
    public static ReadOnlySpan<Vector3> Lut => Data.Value;

    private static Vector3[] Load()
    {
        if (!IsAvailable) throw new FileNotFoundException(@"Falta la LUT de AgX: corre build\obtener-agx.ps1", LutPath);
        using var stream = File.OpenRead(LutPath);
        using var reader = new BinaryReader(stream);
        if (stream.Length != 4 + LutSize * LutSize * LutSize * 12 || reader.ReadInt32() != LutSize)
            throw new InvalidDataException(@"LUT de AgX inválida: corre build\obtener-agx.ps1");
        var values = new Vector3[LutSize * LutSize * LutSize];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            if (!float.IsFinite(values[i].X) || !float.IsFinite(values[i].Y) || !float.IsFinite(values[i].Z))
                throw new InvalidDataException("La LUT de AgX contiene un valor no finito.");
        }
        return values;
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
