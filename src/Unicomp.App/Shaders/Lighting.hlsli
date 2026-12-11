// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
    float4 SH[9];
    float4 Ibl;
};

Texture2D ColorMap : register(t0);
Texture2D NormalMap : register(t1);
Texture2D MetallicRoughnessMap : register(t2);
Texture2D EmissionMap : register(t3);
Texture2D<float> ShadowMap : register(t4);
Texture2D EnvironmentMap : register(t5);
SamplerComparisonState ShadowSampler : register(s1);
SamplerState Linear : register(s0);
SamplerState MaterialLinear : register(s3);
Texture2D<float2> Brdf : register(t6);
SamplerState ClampLinear : register(s2);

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
    float3x3 m = (float3x3)World;
    float3x3 normalMatrix = float3x3(cross(m[1],m[2]),cross(m[2],m[0]),cross(m[0],m[1]));
    output.Normal = mul(input.Normal, Environment.x > 0 ? normalMatrix : m);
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

float3 Rotate(float3 n) {
    float c = cos(Ibl.y), s = sin(Ibl.y);
    return float3(c*n.x-s*n.z, n.y, s*n.x+c*n.z);
}
float2 EnvironmentUv(float3 n) { return float2(frac(atan2(n.z,n.x)/(2*3.14159265)+.5), acos(clamp(n.y,-1,1))/3.14159265); }
float3 Radiance(float3 n, float lod) { return EnvironmentMap.SampleLevel(Linear, EnvironmentUv(Rotate(n)), lod).rgb * Ibl.x; }
float3 Irradiance(float3 n) {
    n = Rotate(n);
    return max(0, SH[0].rgb*.282095 + SH[1].rgb*(.488603*n.y) + SH[2].rgb*(.488603*n.z) + SH[3].rgb*(.488603*n.x)
        + SH[4].rgb*(1.092548*n.x*n.y) + SH[5].rgb*(1.092548*n.y*n.z) + SH[6].rgb*(.315392*(3*n.z*n.z-1))
        + SH[7].rgb*(1.092548*n.x*n.z) + SH[8].rgb*(.546274*(n.x*n.x-n.y*n.y))) * Ibl.x;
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
    float3 result = color * (1 - metal) * Irradiance(n) * Environment.w;
    float nv = max(saturate(dot(n, v)), 0.001);
    float a = rough * rough, a2 = a * a;
    float k = (rough + 1) * (rough + 1) / 8;
    float3 f0 = lerp(0.04.xxx, color, metal);
    float2 brdf = Brdf.SampleLevel(ClampLinear, float2(nv, rough), 0);
    result += Radiance(reflect(-v, n), rough * Ibl.z) * (f0 * brdf.x + brdf.y) * Environment.w;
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

float3 SurfaceFromInput(PsInput input, out float alpha)
{
    float4 color = Material.w > 0 ? BaseColor * Tint : input.Color * Tint;
    if (Material.w > 0 && TextureFlags.x > 0) color *= ColorMap.Sample(MaterialLinear, input.Uv);
    alpha = color.a;
    float metal = Material.w > 0 ? Material.x : 0;
    float rough = Material.w > 0 ? Material.y : .32;
    if (TextureFlags.z > 0) { float4 mr = MetallicRoughnessMap.Sample(MaterialLinear, input.Uv); metal *= mr.b; rough *= mr.g; }
    rough = max(rough, .04);
    float3 n = normalize(input.Normal);
    if (TextureFlags.y > 0)
    {
        float3 dp1 = ddx(input.WorldPosition), dp2 = ddy(input.WorldPosition);
        float2 duv1 = ddx(input.Uv), duv2 = ddy(input.Uv);
        float3 t = dp1 * duv2.y - dp2 * duv1.y;
        if (dot(t, t) > 1e-15)
        {
            t = normalize(t - n * dot(n, t));
            float3 map = NormalMap.Sample(MaterialLinear, input.Uv).xyz * 2 - 1;
            n = normalize(t * map.x + cross(n, t) * map.y + n * map.z);
        }
    }
    float3 v = normalize(Eye.xyz - input.WorldPosition);
    if (dot(n, v) < 0) n = -n;
    float3 emission = Emission.rgb;
    if (TextureFlags.w > 0) emission *= EmissionMap.Sample(MaterialLinear, input.Uv).rgb;
    return ScenePbr(input.WorldPosition, n, v, pow(max(color.rgb, 0), 2.2), metal, rough) + emission;
}
