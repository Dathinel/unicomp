// Modelo con color por vértice y una luz direccional a dos caras (Lambert más ambiente). Matrices de System.Numerics: por filas.
cbuffer Frame : register(b0)
{
    row_major float4x4 World;
    row_major float4x4 ViewProjection;
    float3 LightDirection;
    float Backdrop;
    float4 Tint;
};

struct VsInput
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
    float4 Color : COLOR;
};

struct PsInput
{
    float4 Position : SV_Position;
    float3 Normal : NORMAL;
    float4 Color : COLOR;
};

PsInput VsMain(VsInput input)
{
    PsInput output;
    output.Position = mul(mul(float4(input.Position, 1), World), ViewProjection);
    output.Normal = mul(input.Normal, (float3x3)World);
    output.Color = input.Color;
    return output;
}

float4 PsMain(PsInput input) : SV_Target
{
    float diffuse = abs(dot(normalize(input.Normal), LightDirection));
    return float4(input.Color.rgb * Tint.rgb * (0.3 + 0.7 * diffuse), 1);
}

// Búfer de identificadores (C4): el color del vértice lleva la cara (r, g) y el tinte la pieza (b, a); sin luz ni mezcla.
float4 PsId(PsInput input) : SV_Target
{
    return float4(input.Color.rg, Tint.ba);
}
