// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

cbuffer Final : register(b1) {
    row_major float4x4 InverseViewProjection;
    float4 Options; // exposición, fuerza HDRI, rotación, sombras
    float4 Resolve; // peso, AO, transparente, plano
    float4 Size; // ancho, alto, muestra, nivel especular máximo
};
Texture2D<float4> Color : register(t7);
Texture2D<float> Depth : register(t8);
Texture2D<float4> Previous : register(t9);

PsInput FinalVs(VsInput input) { return VsMain(input); }
float4 FinalPs(PsInput input) : SV_Target {
    if (Resolve.w > 0) return float4(0, 0, 0, (1 - Shadow(input.WorldPosition)) * .65);
    float alpha;
    return float4(SurfaceFromInput(input, alpha), 1);
}
struct Quad { float4 Position : SV_Position; float2 Uv : TEXCOORD0; };
Quad QuadVs(uint id : SV_VertexID) {
    Quad o; o.Uv=float2((id<<1)&2,id&2); o.Position=float4(o.Uv*float2(2,-2)+float2(-1,1),0,1); return o;
}
float3 WorldAt(float2 uv, float d) {
    float4 p = mul(float4(uv*float2(2,-2)+float2(-1,1),d,1),InverseViewProjection);
    return p.xyz/p.w;
}
float4 AccumulatePs(Quad input) : SV_Target {
    int2 pixel = int2(input.Position.xy);
    float4 c = Color.Load(int3(pixel,0));
    float d = Depth.Load(int3(pixel,0));
    float3 p = WorldAt(input.Uv,d);
    float3 dx = ddx(p), dy = ddy(p);
    float3 n = normalize(cross(dy,dx));
    n *= dot(n,Eye.xyz-p) < 0 ? -1 : 1;
    if (Resolve.y > 0 && d < 1 && c.a > .99) {
        float occlusion = 0;
        float angle = Size.z*2.399963;
        [unroll] for(int s=0;s<8;s++) {
            float a = angle+s*2.399963;
            float2 uv = input.Uv + float2(cos(a),sin(a))*(4+s*2)/Size.xy;
            int2 q = clamp(int2(uv*Size.xy),0,int2(Size.xy)-1);
            float zd = Depth.Load(int3(q,0));
            float3 delta = WorldAt((q+.5)/Size.xy,zd)-p;
            float distance = length(delta);
            occlusion += zd < 1 && distance > .0002 ? saturate(dot(n,delta/max(distance,.00001))-.08)*saturate(1-distance/.015) : 0;
        }
        c.rgb *= 1-saturate(occlusion/8*2);
    }
    if (Resolve.z == 0) {
        float3 ray = normalize(WorldAt(input.Uv,1)-Eye.xyz);
        c.rgb += Radiance(ray,0)*Environment.w*(1-c.a); c.a=1;
    }
    return AccumulateLinear(Previous.Load(int3(pixel,0)),c,Resolve.x);
}
float4 ResolvePs(Quad input) : SV_Target {
    float4 c = Previous.Load(int3(int2(input.Position.xy),0));
    if (c.a <= 0) return 0;
    // A3 consume BGRA premultiplicado; PNG convierte a alfa directa al codificar.
    return float4(Agx(c.rgb/c.a, Options.x)*c.a,saturate(c.a));
}
