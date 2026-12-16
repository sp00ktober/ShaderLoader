// Shared body of the Variants study shaders (a ForwardBase and a ForwardAdd pass): the pragma line is the shader's.
#include "UnityCG.cginc"
#include "Lighting.cginc"
#include "AutoLight.cginc"

struct v2f
{
    float4 pos : SV_POSITION;
    float3 worldPos : TEXCOORD0;
    float3 nrm : TEXCOORD1;
    LIGHTING_COORDS(2, 3)
};

v2f vert(appdata_base v)
{
    v2f o;
    o.pos = UnityObjectToClipPos(v.vertex);
    o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
    o.nrm = UnityObjectToWorldNormal(v.normal);
    TRANSFER_VERTEX_TO_FRAGMENT(o);
    return o;
}

fixed4 frag(v2f i) : SV_Target
{
    UNITY_LIGHT_ATTENUATION(atten, i, i.worldPos);
    float3 l = normalize(UnityWorldSpaceLightDir(i.worldPos));
    return _LightColor0 * atten * saturate(dot(normalize(i.nrm), l));
}
