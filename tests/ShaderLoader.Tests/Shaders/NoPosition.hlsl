// Our own test shader: a pixel program that declares SV_Position and never reads it.
float4 _Tint;

float4 main(float4 pos : SV_Position, float3 n : TEXCOORD0) : SV_Target
{
    return float4(n * _Tint.xyz, 1);
}
