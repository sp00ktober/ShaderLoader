Shader "ShaderLoader/Study/AddOnlyFull"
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
            #pragma multi_compile_fwdadd_fullshadows
            #include "StudyLit.cginc"
            ENDCG
        }
    }
}
