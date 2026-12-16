Shader "ShaderLoader/Study/InputsKw2"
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
            Texture3D _M3; SamplerState sampler_M3;
            TextureCube _MC; SamplerState sampler_MC;
            Texture2DArray _MA; SamplerState sampler_MA;
            Texture2D _ML;
            Texture2DMS<float4> _MMS;
            Texture2D _MS; SamplerState sampler_MS;
            ByteAddressBuffer _MB;
            Buffer<float4> _MT;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }
            fixed4 frag(v2f i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv) * _Tint;
#ifdef STUDY_KW
                c += _M3.Sample(sampler_M3, float3(i.uv, 0)) + _MC.Sample(sampler_MC, float3(i.uv, 1)) + _MA.Sample(sampler_MA, float3(i.uv, 0));
                c += _ML.Load(int3(i.pos.xy, 0)) + _MMS.Load(int2(i.pos.xy), 0);
                c += _MS.Sample(sampler_MS, i.uv);
                c += asfloat(_MB.Load((uint)i.pos.x * 4)) + _MT[(uint)i.pos.y];
#endif
                return c;
            }
            ENDCG
        }
    }
}
