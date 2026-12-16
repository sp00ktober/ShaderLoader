Shader "ShaderLoader/Study/InputsKw"
{
    Properties { _MainTex("Tex", 2D) = "white" {} _Tint("Tint", Color) = (1,1,1,1) }
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma multi_compile _ STUDY_KW
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _Tint;
            float4 _ModVec;
            float4 _ModArr[4];
            sampler2D _ModTex;
            cbuffer ModBuf { float4 _ModA; float _ModB; };
            float4x4 _ModMat;
            float _ModF; int _ModI; uint _ModU;
            Texture2D _ModT; SamplerState sampler_ModT;
            StructuredBuffer<float4> _ModSB;
            float3 _ModV3; float2 _ModV2;
            float4 _ModVs;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
#ifdef STUDY_KW
                o.pos += _ModVs;
#endif
                o.uv = v.texcoord;
                return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv) * _Tint;
#ifdef STUDY_KW
                c += _ModVec + _ModArr[(int)i.uv.x & 3] + tex2D(_ModTex, i.uv) + _ModA * _ModB;
                c = mul(_ModMat, c);
                c += _ModF + _ModI + _ModU + _ModT.Sample(sampler_ModT, i.uv) + _ModSB[(uint)i.pos.x & 3];
                c.xyz += _ModV3; c.xy += _ModV2;
#endif
                return c;
            }
            ENDCG
        }
    }
}
