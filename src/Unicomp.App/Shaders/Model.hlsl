// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

float4 PsMain(PsInput input) : SV_Target
{
    if (Environment.x > 0)
    {
        float alpha;
        float3 color = SurfaceFromInput(input, alpha);
        if (Material.w == 0) alpha = 1;
        return float4(Agx(color, 0) * alpha, alpha);
    }
    float diffuse = abs(dot(normalize(input.Normal), LightDirection));
    if (Material.w > 0)
    {
        float4 color = BaseColor * Tint;
        if (TextureFlags.x > 0) color *= ColorMap.Sample(MaterialLinear, input.Uv);
        float metal = Material.x, rough = max(Material.y, 0.04);
        if (TextureFlags.z > 0) { float4 mr = MetallicRoughnessMap.Sample(MaterialLinear, input.Uv); metal *= mr.b; rough *= mr.g; }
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
        if (TextureFlags.w > 0) emission *= EmissionMap.Sample(MaterialLinear, input.Uv).rgb;
        float3 lit = ((1 - f) * (1 - metal) * color.rgb / 3.14159265 + specular) * nl * 2 + color.rgb * 0.2 + emission;
        return float4(saturate(lit) * color.a, color.a);
    }
    return float4(input.Color.rgb * Tint.rgb * (0.3 + 0.7 * diffuse), 1);
}

// Búfer de identificadores (C4): el color del vértice lleva la cara (r, g) y el tinte la pieza (b, a); sin luz ni mezcla.
float4 PsId(PsInput input) : SV_Target
{
    return float4(input.Color.rg, Tint.ba);
}
