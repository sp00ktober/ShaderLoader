// Our own test shader: dot products with one input: with a stage input (scaled by another input, and negated) and with
// an input.
float4 _LightDir;
float4 _LightColor;
float4 _Other;
float _Gain;

float4 main(float3 n : TEXCOORD0, float3 t : TEXCOORD1) : SV_Target
{
    float lit = dot(n, _LightDir.xyz);
    float back = dot(-t, _LightDir.xyz);
    float fixedDot = dot(_Other.xyz, _LightDir.xyz);
    float3 c = saturate(lit) * _LightColor.rgb + back * _Gain + fixedDot;
    return float4(c, 1);
}
