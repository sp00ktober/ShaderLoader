Shader "ShaderLoader/Study/InputsBuf"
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
            #define STUDY_BUF
            #include "StudyInputs.cginc"
            ENDCG
        }
    }
}
