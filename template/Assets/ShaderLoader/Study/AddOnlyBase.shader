Shader "ShaderLoader/Study/AddOnlyBase"
{
    SubShader
    {
        Pass
        {
            Tags { "LightMode" = "ForwardAdd" }
            Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdadd
            #include "StudyLit.cginc"
            ENDCG
        }
    }
}
