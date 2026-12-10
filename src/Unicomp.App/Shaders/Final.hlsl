cbuffer Frame : register(b0) {
    row_major float4x4 World;
    row_major float4x4 ViewProjection;
    float3 LightDirection; float Backdrop;
    float4 Tint;
};
cbuffer Final : register(b1) {
    row_major float4x4 LightMatrix;
    row_major float4x4 InverseViewProjection;
    float4 Eye;
    float4 Options; // exposición, fuerza HDRI, rotación, sombras
    float4 Resolve; // peso, AO, transparente, plano
    float4 Size; // ancho, alto, muestra, nivel especular máximo
    float4 SH[9];
};
Texture2D<float> Shadow : register(t1);
Texture2D<float4> Environment : register(t2);
Texture2D<float2> Brdf : register(t3);
Texture2D<float4> Color : register(t4);
Texture2D<float> Depth : register(t5);
Texture2D<float4> Previous : register(t6);
SamplerState Linear : register(s0);
SamplerState ClampLinear : register(s1);

float3 Rotate(float3 n) {
    float c = cos(Options.z), s = sin(Options.z);
    return float3(c*n.x-s*n.z, n.y, s*n.x+c*n.z);
}
float2 EnvironmentUv(float3 n) { return float2(atan2(n.z,n.x)/(2*3.14159265)+.5, acos(clamp(n.y,-1,1))/3.14159265); }
float3 Radiance(float3 n, float lod) { return Environment.SampleLevel(Linear, EnvironmentUv(Rotate(n)), lod).rgb * Options.y; }
float3 Irradiance(float3 n) {
    n = Rotate(n);
    return max(0, SH[0].rgb*.282095 + SH[1].rgb*(.488603*n.y) + SH[2].rgb*(.488603*n.z) + SH[3].rgb*(.488603*n.x)
        + SH[4].rgb*(1.092548*n.x*n.y) + SH[5].rgb*(1.092548*n.y*n.z) + SH[6].rgb*(.315392*(3*n.z*n.z-1))
        + SH[7].rgb*(1.092548*n.x*n.z) + SH[8].rgb*(.546274*(n.x*n.x-n.y*n.y))) * Options.y;
}
struct Input { float3 Position : POSITION; float3 Normal : NORMAL; float4 Color : COLOR; };
struct Surface { float4 Position : SV_Position; float3 Normal : NORMAL; float4 Color : COLOR; float3 World : TEXCOORD0; };
Surface FinalVs(Input input) {
    Surface o;
    float4 p = mul(float4(input.Position,1), World);
    o.World = p.xyz; o.Position = mul(p, ViewProjection);
    // Cofactores: soporta escalas no uniformes sin invertir en el shader.
    float3x3 m = (float3x3)World;
    float3x3 normalMatrix = float3x3(cross(m[1],m[2]),cross(m[2],m[0]),cross(m[0],m[1]));
    o.Normal = mul(input.Normal, normalMatrix);
    o.Color = input.Color; return o;
}
float Visibility(float3 p, float3 n) {
    if (Options.w == 0) return 1;
    float4 q = mul(float4(p + n*.00015,1), LightMatrix);
    q.xyz /= q.w;
    float2 uv = float2(q.x*.5+.5, .5-q.y*.5);
    if (any(uv < 0) || any(uv > 1) || q.z < 0 || q.z > 1) return 1;
    float lit = 0;
    [unroll] for (int y=-1;y<=1;y++) [unroll] for(int x=-1;x<=1;x++) {
        int2 pixel = clamp(int2(uv*1024)+int2(x,y),0,1023);
        lit += q.z-.0006 <= Shadow.Load(int3(pixel,0));
    }
    return lit/9;
}
float4 FinalPs(Surface input, bool front : SV_IsFrontFace) : SV_Target {
    float3 n = normalize(input.Normal) * (front ? 1 : -1);
    float visibility = Visibility(input.World,n);
    if (Resolve.w > 0) return float4(0,0,0, (1-visibility)*.65);
    float3 albedo = pow(max(input.Color.rgb * Tint.rgb, 0), 2.2);
    float3 v = normalize(Eye.xyz-input.World);
    float ndv = saturate(abs(dot(n,v)));
    const float roughness = .32;
    float2 brdf = Brdf.SampleLevel(ClampLinear,float2(ndv,roughness),0);
    float3 specular = Radiance(reflect(-v,n),roughness*Size.w) * (.04*brdf.x+brdf.y);
    float direct = saturate(dot(n,-LightDirection));
    return float4(albedo*(Irradiance(n)*.8 + direct*visibility*1.8) + specular, 1);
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
        c.rgb += Radiance(ray,0)*(1-c.a); c.a=1;
    }
    return AccumulateLinear(Previous.Load(int3(pixel,0)),c,Resolve.x);
}
float4 ResolvePs(Quad input) : SV_Target {
    float4 c = Previous.Load(int3(int2(input.Position.xy),0));
    if (c.a <= 0) return 0;
    // A3 consume BGRA premultiplicado; PNG convierte a alfa directa al codificar.
    return float4(Agx(c.rgb/c.a, Options.x)*c.a,saturate(c.a));
}
