// Cubo con una luz direccional (Lambert más ambiente). Las matrices llegan como System.Numerics: por filas.
cbuffer Frame : register(b0)
{
    row_major float4x4 ViewProjection;
    float3 LightDirection;
    float Padding;
};

struct VsInput
{
    float3 Position : POSITION;
    float3 Normal : NORMAL;
};

struct PsInput
{
    float4 Position : SV_Position;
    float3 Normal : NORMAL;
};

PsInput VsMain(VsInput input)
{
    PsInput output;
    output.Position = mul(float4(input.Position, 1), ViewProjection);
    output.Normal = input.Normal;
    return output;
}

float4 PsMain(PsInput input) : SV_Target
{
    float diffuse = saturate(dot(normalize(input.Normal), -LightDirection));
    float3 color = float3(0.86, 0.47, 0.2) * (0.25 + 0.75 * diffuse);
    return float4(color, 1);
}
