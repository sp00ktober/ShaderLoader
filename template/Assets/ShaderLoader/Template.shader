// ShaderLoader's template: a bundle with one shader gives the loader the Shader type tree and a bundle to fill.
Shader "ShaderLoader/Template"
{
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 vert(float4 v : POSITION) : SV_POSITION { return v; }
            float4 frag() : SV_Target { return 0; }
            ENDCG
        }
    }
}
