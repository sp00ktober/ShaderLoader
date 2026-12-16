// target: vs_4_0
// Our own test shader: ShaderLoader/Study/AddBase DIRECTIONAL vertex program, decompiled.
uint msk(bool b) { return b ? 0xffffffffu : 0u; }
uint2 msk(bool2 b) { return b ? uint2(0xffffffffu, 0xffffffffu) : uint2(0u, 0u); }
uint3 msk(bool3 b) { return b ? uint3(0xffffffffu, 0xffffffffu, 0xffffffffu) : uint3(0u, 0u, 0u); }
uint4 msk(bool4 b) { return b ? uint4(0xffffffffu, 0xffffffffu, 0xffffffffu, 0xffffffffu) : uint4(0u, 0u, 0u, 0u); }

cbuffer UnityPerDraw_ : register(b0)
{
    float4x4 unity_ObjectToWorld : packoffset(c0);
    float4x4 unity_WorldToObject : packoffset(c4);
};
cbuffer UnityPerFrame_ : register(b1)
{
    float4x4 unity_MatrixVP : packoffset(c17);
};

static float4 v0;
static float4 v1;
static float4 v2;
static uint4 o0;
static uint4 o1;
static uint4 o2;

void run()
{
    uint4 r0 = 0;
    uint4 r1 = 0;
    r0.xyzw = asuint(v0.yyyy * unity_ObjectToWorld._m01_m11_m21_m31);
    r0.xyzw = asuint(unity_ObjectToWorld._m00_m10_m20_m30 * v0.xxxx + (asfloat(r0.xyzw)));
    r0.xyzw = asuint(unity_ObjectToWorld._m02_m12_m22_m32 * v0.zzzz + (asfloat(r0.xyzw)));
    r1.xyzw = asuint((asfloat(r0.xyzw)) + unity_ObjectToWorld._m03_m13_m23_m33);
    o1.xyz = asuint(unity_ObjectToWorld._m03_m13_m23 * v0.www + (asfloat(r0.xyz)));
    r0.xyzw = asuint((asfloat(r1.yyyy)) * unity_MatrixVP._m01_m11_m21_m31);
    r0.xyzw = asuint(unity_MatrixVP._m00_m10_m20_m30 * (asfloat(r1.xxxx)) + (asfloat(r0.xyzw)));
    r0.xyzw = asuint(unity_MatrixVP._m02_m12_m22_m32 * (asfloat(r1.zzzz)) + (asfloat(r0.xyzw)));
    o0.xyzw = asuint(unity_MatrixVP._m03_m13_m23_m33 * (asfloat(r1.wwww)) + (asfloat(r0.xyzw)));
    r0.x = asuint(dot(v1.xyz, unity_WorldToObject._m00_m10_m20));
    r0.y = asuint(dot(v1.xyz, unity_WorldToObject._m01_m11_m21));
    r0.z = asuint(dot(v1.xyz, unity_WorldToObject._m02_m12_m22));
    r0.w = asuint(dot(asfloat(r0.xyz), asfloat(r0.xyz)));
    r0.w = asuint(rsqrt(asfloat(r0.w)));
    o2.xyz = asuint((asfloat(r0.www)) * (asfloat(r0.xyz)));
    return;
}

void main(
    float4 in_POSITION0 : POSITION0,
    float3 in_NORMAL0 : NORMAL0,
    float4 in_TEXCOORD0 : TEXCOORD0,
    out float4 out_SV_POSITION : SV_POSITION,
    out float3 out_TEXCOORD0 : TEXCOORD0,
    out float3 out_TEXCOORD1 : TEXCOORD1)
{
    v0 = 0;
    v1 = 0;
    v2 = 0;
    v0.xyzw = in_POSITION0;
    v1.xyz = in_NORMAL0;
    v2.xyzw = in_TEXCOORD0;
    o0 = 0;
    o1 = 0;
    o2 = 0;
    run();
    out_SV_POSITION = asfloat(o0.xyzw);
    out_TEXCOORD0 = asfloat(o1.xyz);
    out_TEXCOORD1 = asfloat(o2.xyz);
}
