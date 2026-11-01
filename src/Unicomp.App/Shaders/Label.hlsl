// Billboards de rótulos: quad ya orientado en el mundo con su recorte del atlas (alfa premultiplicada).
cbuffer Frame : register(b0)
{
    row_major float4x4 World;
    row_major float4x4 ViewProjection;
    float3 LightDirection;
    float Padding;
    float4 Tint;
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
    // Fondo oscuro semitransparente bajo el texto para que se lea sobre cualquier pieza.
    return texel + float4(0, 0, 0, 0.55) * (1 - texel.a);
}
