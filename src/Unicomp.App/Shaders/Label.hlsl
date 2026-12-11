// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

// Rótulos: quad ya orientado en el mundo con su recorte del atlas (alfa premultiplicada), teñido con Tint y con un fondo
// oscuro de alfa Backdrop bajo el texto (0,55 en los pines; 0 en los rótulos de la protoboard y en los iconos de aviso).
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

Texture2D Atlas : register(t0);
SamplerState Linear : register(s0);

struct VsInput
{
    float3 Position : POSITION;
    float2 Uv : TEXCOORD;
};

struct PsInput
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD;
};

PsInput VsMain(VsInput input)
{
    PsInput output;
    output.Position = mul(float4(input.Position, 1), ViewProjection);
    output.Uv = input.Uv;
    return output;
}

float4 PsMain(PsInput input) : SV_Target
{
    float4 texel = Atlas.Sample(Linear, input.Uv);
    return float4(texel.rgb * Tint.rgb, texel.a) + float4(0, 0, 0, Backdrop) * (1 - texel.a);
}
