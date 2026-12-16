// Our own test shader: ShaderLoader/Study/InputsBase pixel program, decompiled, with Scalars added.
uint msk(bool b) { return b ? 0xffffffffu : 0u; }
uint2 msk(bool2 b) { return b ? uint2(0xffffffffu, 0xffffffffu) : uint2(0u, 0u); }
uint3 msk(bool3 b) { return b ? uint3(0xffffffffu, 0xffffffffu, 0xffffffffu) : uint3(0u, 0u, 0u); }
uint4 msk(bool4 b) { return b ? uint4(0xffffffffu, 0xffffffffu, 0xffffffffu, 0xffffffffu) : uint4(0u, 0u, 0u, 0u); }

cbuffer Globals_ : register(b0)
{
    float4 _Tint : packoffset(c2);
    float _ModF : packoffset(c3.x);
    int _ModI : packoffset(c3.y);
    uint _ModU : packoffset(c3.z);
};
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
    o0.xyzw = asuint(asfloat(o0.xyzw) + (_ModF + _ModI + _ModU));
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
