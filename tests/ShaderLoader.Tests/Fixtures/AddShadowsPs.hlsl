// target: ps_4_0
// Our own test shader: ShaderLoader/Study/AddBase DIRECTIONAL pixel program, decompiled, shaded by a shadow map read at its pixel.
uint msk(bool b) { return b ? 0xffffffffu : 0u; }
uint2 msk(bool2 b) { return b ? uint2(0xffffffffu, 0xffffffffu) : uint2(0u, 0u); }
uint3 msk(bool3 b) { return b ? uint3(0xffffffffu, 0xffffffffu, 0xffffffffu) : uint3(0u, 0u, 0u); }
uint4 msk(bool4 b) { return b ? uint4(0xffffffffu, 0xffffffffu, 0xffffffffu, 0xffffffffu) : uint4(0u, 0u, 0u, 0u); }

cbuffer Globals_ : register(b0)
{
    float4 _LightColor0 : packoffset(c2);
};
cbuffer UnityLighting_ : register(b1)
{
    float4 _WorldSpaceLightPos0 : packoffset(c0);
    float4 unity_OcclusionMaskSelector : packoffset(c46);
};
cbuffer UnityProbeVolume_ : register(b2)
{
    float4 unity_ProbeVolumeParams : packoffset(c0);
    float4x4 unity_ProbeVolumeWorldToObject : packoffset(c1);
    float3 unity_ProbeVolumeSizeInv : packoffset(c5);
    float3 unity_ProbeVolumeMin : packoffset(c6);
};
Texture2D<float4> _ShadowMapTexture : register(t1);
Texture3D<float4> unity_ProbeVolumeSH : register(t0);
SamplerState samplerunity_ProbeVolumeSH : register(s0);

static float4 v0;
static float4 v1;
static float4 v2;
static uint4 o0;

void run()
{
    uint4 r0 = 0;
    uint4 r1 = 0;
    uint4 r2 = 0;
    r0.x = msk(unity_ProbeVolumeParams.x == 1.0);
    if (r0.x != 0u)
    {
        r0.x = msk(unity_ProbeVolumeParams.y == 1.0);
        r0.yzw = asuint(v1.yyy * unity_ProbeVolumeWorldToObject._m01_m11_m21);
        r0.yzw = asuint(unity_ProbeVolumeWorldToObject._m00_m10_m20 * v1.xxx + (asfloat(r0.yzw)));
        r0.yzw = asuint(unity_ProbeVolumeWorldToObject._m02_m12_m22 * v1.zzz + (asfloat(r0.yzw)));
        r0.yzw = asuint((asfloat(r0.yzw)) + unity_ProbeVolumeWorldToObject._m03_m13_m23);
        r0.xyz = r0.xxx != 0u ? r0.yzw : asuint(v1.xyz);
        r0.xyz = asuint((asfloat(r0.xyz)) + (-unity_ProbeVolumeMin.xyz));
        r0.yzw = asuint((asfloat(r0.xyz)) * unity_ProbeVolumeSizeInv.xyz);
        r0.y = asuint((asfloat(r0.y)) * 0.25 + 0.75);
        r1.x = asuint(unity_ProbeVolumeParams.z * 0.5 + 0.75);
        r0.x = asuint(max(asfloat(r0.y), asfloat(r1.x)));
        r0.xyzw = asuint(unity_ProbeVolumeSH.Sample(samplerunity_ProbeVolumeSH, asfloat(r0.xzw)).xyzw);
    }
    else
    {
        r0.xyzw = uint4(0x3f800000u, 0x3f800000u, 0x3f800000u, 0x3f800000u);
    }
    r0.x = asuint(saturate(dot(asfloat(r0.xyzw), unity_OcclusionMaskSelector.xyzw)));
    r0.y = asuint(dot(_WorldSpaceLightPos0.xyz, _WorldSpaceLightPos0.xyz));
    r0.y = asuint(rsqrt(asfloat(r0.y)));
    r0.yzw = asuint((asfloat(r0.yyy)) * _WorldSpaceLightPos0.xyz);
    r1.xyzw = asuint((asfloat(r0.xxxx)) * _LightColor0.xyzw);
    r0.x = asuint(dot(v2.xyz, v2.xyz));
    r0.x = asuint(rsqrt(asfloat(r0.x)));
    r2.xyz = asuint((asfloat(r0.xxx)) * v2.xyz);
    r0.x = asuint(saturate(dot(asfloat(r2.xyz), asfloat(r0.yzw))));
    o0.xyzw = asuint((asfloat(r0.xxxx)) * (asfloat(r1.xyzw)));
    o0.xyzw = asuint(asfloat(o0.xyzw) * _ShadowMapTexture.Load(int3(int2(v0.xy), 0)).x);
    return;
}

void main(
    float4 in_SV_POSITION : SV_POSITION,
    float3 in_TEXCOORD0 : TEXCOORD0,
    float3 in_TEXCOORD1 : TEXCOORD1,
    out float4 out_SV_Target0 : SV_Target0)
{
    v0 = 0;
    v1 = 0;
    v2 = 0;
    v0.xyzw = in_SV_POSITION;
    v1.xyz = in_TEXCOORD0;
    v2.xyz = in_TEXCOORD1;
    o0 = 0;
    run();
    out_SV_Target0 = asfloat(o0.xyzw);
}
