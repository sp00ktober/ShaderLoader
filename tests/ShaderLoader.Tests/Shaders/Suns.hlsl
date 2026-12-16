// Our own test shader for the sun loop: a lit term and a lerp toward the sun's colour (both per sun) and a night term
// (state) of one sun direction, with a second dot product that only reaches the night.
float4 _SunDir;
float4 _SunColor;
float4 _Sky;
float _Use;

float4 main(float3 n : TEXCOORD0, float3 up : TEXCOORD1) : SV_Target
{
    float lit = saturate(dot(n, _SunDir.xyz));
    float night = saturate(0.1 - dot(up, _SunDir.xyz));
    float3 c = lerp(_Sky.rgb, _SunColor.rgb, lit * lit * _Use);
    return float4(c * lit + night, lit + night);
}
