// Shared body of the Inputs study shaders: each shader defines what it adds before including this.
#include "UnityCG.cginc"
sampler2D _MainTex;
float4 _Tint;
#ifdef STUDY_VEC
float4 _ModVec;
#endif
#ifdef STUDY_ARR
float4 _ModArr[4];
#endif
#ifdef STUDY_TEX
sampler2D _ModTex;
#endif
#ifdef STUDY_CB
cbuffer ModBuf { float4 _ModA; float _ModB; };
#endif
#ifdef STUDY_MAT
float4x4 _ModMat;
#endif
#ifdef STUDY_SCALARS
float _ModF; int _ModI; uint _ModU;
#endif
#ifdef STUDY_SPLIT
Texture2D _ModT; SamplerState sampler_ModT;
#endif
#ifdef STUDY_BUF
StructuredBuffer<float4> _ModSB;
#endif
#ifdef STUDY_VSVEC
float4 _ModVs;
#endif

struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

v2f vert(appdata_base v)
{
    v2f o;
    o.pos = UnityObjectToClipPos(v.vertex);
#ifdef STUDY_VSVEC
    o.pos += _ModVs;
#endif
    o.uv = v.texcoord;
    return o;
}

fixed4 frag(v2f i) : SV_Target
{
    float4 c = tex2D(_MainTex, i.uv) * _Tint;
#ifdef STUDY_VEC
    c += _ModVec;
#endif
#ifdef STUDY_ARR
    c += _ModArr[(int)i.uv.x & 3];
#endif
#ifdef STUDY_TEX
    c += tex2D(_ModTex, i.uv);
#endif
#ifdef STUDY_CB
    c += _ModA * _ModB;
#endif
#ifdef STUDY_MAT
    c = mul(_ModMat, c);
#endif
#ifdef STUDY_SCALARS
    c += _ModF + _ModI + _ModU;
#endif
#ifdef STUDY_SPLIT
    c += _ModT.Sample(sampler_ModT, i.uv);
#endif
#ifdef STUDY_BUF
    c += _ModSB[(uint)i.pos.x & 3];
#endif
    return c;
}
