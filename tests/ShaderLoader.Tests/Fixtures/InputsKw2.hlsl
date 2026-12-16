// Our own test shader: ShaderLoader/Study/InputsKw2 plain pixel program, decompiled, with textures of every kind and buffers added.
uint msk(bool b) { return b ? 0xffffffffu : 0u; }
uint2 msk(bool2 b) { return b ? uint2(0xffffffffu, 0xffffffffu) : uint2(0u, 0u); }
uint3 msk(bool3 b) { return b ? uint3(0xffffffffu, 0xffffffffu, 0xffffffffu) : uint3(0u, 0u, 0u); }
uint4 msk(bool4 b) { return b ? uint4(0xffffffffu, 0xffffffffu, 0xffffffffu, 0xffffffffu) : uint4(0u, 0u, 0u, 0u); }

cbuffer Globals_ : register(b0)
{
    float4 _Tint : packoffset(c2);
};
Texture3D<float4> _M3 : register(t1);
SamplerState sampler_M3 : register(s1);
TextureCube<float4> _MC : register(t2);
SamplerState sampler_MC : register(s2);
Texture2DArray<float4> _MA : register(t3);
SamplerState sampler_MA : register(s3);
Texture2D<float4> _ML : register(t4);
Texture2DMS<float4> _MMS : register(t5);
Texture2D<float4> _MS : register(t6);
SamplerState sampler_MS : register(s4);
ByteAddressBuffer _MB : register(t7);
Buffer<float4> _MT : register(t8);
Texture2D<float4> _MainTex : register(t0);
SamplerState sampler_MainTex : register(s0);

static float4 v0;
static float4 v1;
static uint4 o0;

void run()
{
    uint4 r0 = 0;
    r0.xyzw = asuint(_MainTex.Sample(sampler_MainTex, v1.xy).xyzw);
    o0.xyzw = asuint((asfloat(r0.xyzw)) * _Tint.xyzw);
    float4 c = asfloat(o0.xyzw);
    c += _M3.Sample(sampler_M3, float3(v1.xy, 0)) + _MC.Sample(sampler_MC, float3(v1.xy, 1)) + _MA.Sample(sampler_MA, float3(v1.xy, 0));
    c += _ML.Load(int3(v0.xy, 0)) + _MMS.Load(int2(v0.xy), 0);
    c += _MS.Sample(sampler_MS, v1.xy);
    c += asfloat(_MB.Load((uint)v0.x * 4)) + _MT[(uint)v0.y];
    o0.xyzw = asuint(c);
    return;
}

void main(
    float4 in_SV_POSITION : SV_POSITION,
    float2 in_TEXCOORD0 : TEXCOORD0,
    out float4 out_SV_Target0 : SV_Target0)
{
    v0 = 0;
    v1 = 0;
    v0.xyzw = in_SV_POSITION;
    v1.xy = in_TEXCOORD0;
    o0 = 0;
    run();
    out_SV_Target0 = asfloat(o0.xyzw);
}
