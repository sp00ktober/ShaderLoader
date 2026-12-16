Shader "ShaderLoader/Study/InputsBase"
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

            #include "StudyInputs.cginc"
            ENDCG
        }
    }
}
