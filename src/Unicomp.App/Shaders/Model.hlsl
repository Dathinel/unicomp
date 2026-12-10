// Modelo con color por vértice y una luz direccional a dos caras (Lambert más ambiente). Matrices de System.Numerics: por filas.
cbuffer Frame : register(b0)
{
    row_major float4x4 World;
    row_major float4x4 ViewProjection;
    float3 LightDirection;
    float Backdrop;
    float4 Tint;
    float4 BaseColor;
    float4 Material;
    float4 Emission;
    float4 Eye;
    float4 TextureFlags;
    row_major float4x4 ShadowMatrix;
    float4 Environment;
    float4 LightPositions[4];
    float4 LightDirections[4];
    float4 LightColors[4];
};

Texture2D ColorMap : register(t0);
Texture2D NormalMap : register(t1);
Texture2D MetallicRoughnessMap : register(t2);
Texture2D EmissionMap : register(t3);
Texture2D<float> ShadowMap : register(t4);
Texture2D EnvironmentMap : register(t5);
SamplerComparisonState ShadowSampler : register(s1);
SamplerState Linear : register(s0);

struct VsInput
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float4 Color : COLOR;
    float2 Uv : TEXCOORD;
};

struct PsInput
{
    float4 Position : SV_Position;
    float3 Normal : NORMAL;
    float4 Color : COLOR;
    float3 WorldPosition : TEXCOORD0;
    float2 Uv : TEXCOORD1;
};

PsInput VsMain(VsInput input)
{
    PsInput output;
    output.Position = mul(mul(float4(input.Position, 1), World), ViewProjection);
    output.Normal = mul(input.Normal, (float3x3)World);
    output.Color = input.Color;
    output.WorldPosition = mul(float4(input.Position, 1), World).xyz;
    output.Uv = input.Uv;
    return output;
}

float Shadow(float3 position)
{
    if (Environment.y == 0) return 1;
    float4 clip = mul(float4(position, 1), ShadowMatrix);
    if (clip.w <= 0) return 1;
    float3 projected = clip.xyz / clip.w;
    float2 uv = projected.xy * float2(0.5, -0.5) + 0.5;
    if (any(uv < 0) || any(uv > 1) || projected.z < 0 || projected.z > 1) return 1;
    return ShadowMap.SampleCmpLevelZero(ShadowSampler, uv, projected.z - 0.0015);
}

float3 Ambient(float3 n)
{
    float3 value = Environment.w.xxx;
    if (Environment.z > 0)
    {
        float2 uv = float2(frac(atan2(n.z, n.x) / 6.2831853 + 0.5), acos(clamp(n.y, -1, 1)) / 3.14159265);
        value *= EnvironmentMap.SampleLevel(Linear, uv, 0).rgb;
    }
    return value;
}

float3 SceneLightColor(int i, float3 position, out float3 l)
{
    int kind = (int)LightPositions[i].w;
    float3 delta = LightPositions[i].xyz - position;
    float distance2 = max(dot(delta, delta), 1e-10);
    l = kind == 3 ? -LightDirections[i].xyz : delta * rsqrt(distance2);
    float attenuation = kind == 3 ? 1 : 1 / (1 + distance2);
    if (kind == 2) attenuation = 1 / (1 + distance2 + LightColors[i].w * LightColors[i].w);
    if (kind == 1) attenuation *= smoothstep(LightDirections[i].w, min(1, LightDirections[i].w + 0.05), dot(-l, LightDirections[i].xyz));
    if (i == 0) attenuation *= Shadow(position);
    return LightColors[i].rgb * attenuation;
}

float3 ScenePbr(float3 position, float3 n, float3 v, float3 color, float metal, float rough)
{
    float3 result = color * Ambient(n);
    float nv = max(saturate(dot(n, v)), 0.001);
    float a = rough * rough, a2 = a * a;
    float k = (rough + 1) * (rough + 1) / 8;
    float3 f0 = lerp(0.04.xxx, color, metal);
    [loop] for (int i = 0; i < min(4, (int)Environment.x - 1); i++)
    {
        float3 l;
        float3 radiance = SceneLightColor(i, position, l);
        float3 h = normalize(v + l);
        float nl = saturate(dot(n, l)), nh = saturate(dot(n, h));
        float d = a2 / max(3.14159265 * pow(nh * nh * (a2 - 1) + 1, 2), 0.0001);
        float g = nv / (nv * (1 - k) + k) * nl / max(nl * (1 - k) + k, 0.001);
        float3 f = f0 + (1 - f0) * pow(1 - saturate(dot(h, v)), 5);
        result += ((1 - f) * (1 - metal) * color / 3.14159265 + d * g * f / max(4 * nv * nl, 0.001)) * nl * 2 * radiance;
    }
    return result;
}

float4 PsMain(PsInput input) : SV_Target
{
    float diffuse = abs(dot(normalize(input.Normal), LightDirection));
    if (Material.w > 0)
    {
        float4 color = BaseColor * Tint;
        if (TextureFlags.x > 0) color *= ColorMap.Sample(Linear, input.Uv);
        float metal = Material.x, rough = max(Material.y, 0.04);
        if (TextureFlags.z > 0) { float4 mr = MetallicRoughnessMap.Sample(Linear, input.Uv); metal *= mr.b; rough *= mr.g; }
        float3 n = normalize(input.Normal);
        if (TextureFlags.y > 0)
        {
            float3 dp1 = ddx(input.WorldPosition), dp2 = ddy(input.WorldPosition);
            float2 duv1 = ddx(input.Uv), duv2 = ddy(input.Uv);
            float3 t = dp1 * duv2.y - dp2 * duv1.y;
            if (dot(t, t) > 1e-15)
            {
                t = normalize(t - n * dot(n, t));
                float3 map = NormalMap.Sample(Linear, input.Uv).xyz * 2 - 1;
                n = normalize(t * map.x + cross(n, t) * map.y + n * map.z);
            }
        }
        if (Environment.x > 0)
        {
            float3 view = normalize(Eye.xyz - input.WorldPosition);
            if (dot(n, view) < 0) n = -n;
            float3 emission = Emission.rgb;
            if (TextureFlags.w > 0) emission *= EmissionMap.Sample(Linear, input.Uv).rgb;
            return float4(saturate(ScenePbr(input.WorldPosition, n, view, color.rgb, metal, rough) + emission) * color.a, color.a);
        }
        float3 v = normalize(Eye.xyz - input.WorldPosition), l = -LightDirection, h = normalize(v + l);
        if (dot(n, v) < 0) n = -n;
        float nl = saturate(dot(n, l)), nv = max(saturate(dot(n, v)), 0.001), nh = saturate(dot(n, h));
        float a = rough * rough, a2 = a * a;
        float d = a2 / max(3.14159265 * pow(nh * nh * (a2 - 1) + 1, 2), 0.0001);
        float k = (rough + 1) * (rough + 1) / 8;
        float g = nv / (nv * (1 - k) + k) * nl / max(nl * (1 - k) + k, 0.001);
        float3 f0 = lerp(0.04.xxx, color.rgb, metal);
        float3 f = f0 + (1 - f0) * pow(1 - saturate(dot(h, v)), 5);
        float3 specular = d * g * f / max(4 * nv * nl, 0.001);
        float3 emission = Emission.rgb;
        if (TextureFlags.w > 0) emission *= EmissionMap.Sample(Linear, input.Uv).rgb;
        float3 lit = ((1 - f) * (1 - metal) * color.rgb / 3.14159265 + specular) * nl * 2 + color.rgb * 0.2 + emission;
        return float4(saturate(lit) * color.a, color.a);
    }
    if (Environment.x > 0)
    {
        float3 n = normalize(input.Normal);
        float3 lit = Ambient(n);
        [loop] for (int i = 0; i < min(4, (int)Environment.x - 1); i++)
        {
            float3 l;
            float3 radiance = SceneLightColor(i, input.WorldPosition, l);
            lit += abs(dot(n, l)) * radiance;
        }
        return float4(saturate(input.Color.rgb * Tint.rgb * lit), 1);
    }
    return float4(input.Color.rgb * Tint.rgb * (0.3 + 0.7 * diffuse), 1);
}

// Búfer de identificadores (C4): el color del vértice lleva la cara (r, g) y el tinte la pieza (b, a); sin luz ni mezcla.
float4 PsId(PsInput input) : SV_Target
{
    return float4(input.Color.rg, Tint.ba);
}
