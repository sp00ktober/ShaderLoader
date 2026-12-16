// Our own test shader: ShaderLoader/Study/InputsKw plain pixel program, decompiled, with all kinds of inputs added.
uint msk(bool b) { return b ? 0xffffffffu : 0u; }
uint2 msk(bool2 b) { return b ? uint2(0xffffffffu, 0xffffffffu) : uint2(0u, 0u); }
uint3 msk(bool3 b) { return b ? uint3(0xffffffffu, 0xffffffffu, 0xffffffffu) : uint3(0u, 0u, 0u); }
uint4 msk(bool4 b) { return b ? uint4(0xffffffffu, 0xffffffffu, 0xffffffffu, 0xffffffffu) : uint4(0u, 0u, 0u, 0u); }

cbuffer Globals_ : register(b0)
{
    float4 _Tint : packoffset(c2);
    float4 _ModVec : packoffset(c3);
    float4 _ModArr[4] : packoffset(c4);
    float4x4 _ModMat : packoffset(c8);
    float _ModF : packoffset(c12.x);
    int _ModI : packoffset(c12.y);
    uint _ModU : packoffset(c12.z);
    float3 _ModV3 : packoffset(c13);
    float2 _ModV2 : packoffset(c14);
};
cbuffer ModBuf : register(b1)
{
    float4 _ModA : packoffset(c0);
    float _ModB : packoffset(c1);
};
Texture2D<float4> _ModTex : register(t1);
SamplerState sampler_ModTex : register(s1);
Texture2D<float4> _ModT : register(t2);
SamplerState sampler_ModT : register(s2);
StructuredBuffer<float4> _ModSB : register(t3);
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
    float4 c = asfloat(o0.xyzw) + _ModVec + _ModArr[(int)v1.x & 3] + _ModTex.Sample(sampler_ModTex, v1.xy) + _ModA * _ModB;
    c = mul(_ModMat, c);
    c += _ModF + _ModI + _ModU + _ModT.Sample(sampler_ModT, v1.xy) + _ModSB[(uint)v0.x & 3];
    c.xyz += _ModV3;
    c.xy += _ModV2;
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
