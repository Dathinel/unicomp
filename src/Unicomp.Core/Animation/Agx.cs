using System.Numerics;

namespace Unicomp.Core.Animation;

/// <summary>AgX, contraste base, salida sRGB. Entrada lineal Rec.709.</summary>
public static class Agx
{
    public static Vector3 Transform(Vector3 linear, float exposure = 0)
    {
        linear = Vector3.Max(linear, Vector3.Zero) * MathF.Pow(2, exposure);
        var inset = new Vector3(
            Vector3.Dot(linear, new(0.84247906f, 0.14075566f, 0.01676527f)),
            Vector3.Dot(linear, new(0.04232824f, 0.87846864f, 0.07916613f)),
            Vector3.Dot(linear, new(0.04237565f, 0.14075566f, 0.8168687f)));
        var c = new Vector3(Contrast(Log(inset.X)), Contrast(Log(inset.Y)), Contrast(Log(inset.Z)));
        return new Vector3(
            Encode(Vector3.Dot(c, new(1.196879f, -0.171203f, -0.025676f))),
            Encode(Vector3.Dot(c, new(-0.052896f, 1.151903f, -0.098996f))),
            Encode(Vector3.Dot(c, new(-0.052972f, -0.171203f, 1.224175f))));
    }

    private static float Log(float value) => Math.Clamp((MathF.Log2(MathF.Max(value, 1e-10f)) + 12.47393f) / 16.5f, 0, 1);
    private static float Contrast(float x) => (((((15.5f * x - 40.14f) * x + 31.96f) * x - 6.868f) * x + 0.4298f) * x + 0.1191f) * x - 0.00232f;
    private static float Encode(float value)
    {
        float linear = MathF.Pow(Math.Clamp(value, 0, 1), 2.2f);
        return linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
    }

    // Fuente portable compartida por cualquier backend que compile HLSL; sin llamadas ni tipos de GPU.
    public const string Shader = """
        float3 Agx(float3 c, float exposure) {
            c = max(c, 0) * exp2(exposure);
            c = mul(float3x3(.84247906,.14075566,.01676527, .04232824,.87846864,.07916613, .04237565,.14075566,.8168687), c);
            c = saturate((log2(max(c, 1e-10)) + 12.47393) / 16.5);
            c = (((((15.5*c-40.14)*c+31.96)*c-6.868)*c+.4298)*c+.1191)*c-.00232;
            c = saturate(mul(float3x3(1.196879,-.171203,-.025676, -.052896,1.151903,-.098996, -.052972,-.171203,1.224175), c));
            c = pow(c, 2.2);
            return float3(c.x <= .0031308 ? 12.92*c.x : 1.055*pow(c.x,1/2.4)-.055,
                          c.y <= .0031308 ? 12.92*c.y : 1.055*pow(c.y,1/2.4)-.055,
                          c.z <= .0031308 ? 12.92*c.z : 1.055*pow(c.z,1/2.4)-.055);
        }
        """;
}
