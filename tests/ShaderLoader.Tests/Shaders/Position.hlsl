// Our own test shader: a pixel program that reads one component of SV_Position and one stage input.
float4 _Tint;

float4 main(float4 pos : SV_Position, float3 n : TEXCOORD0) : SV_Target
{
    return float4(n * _Tint.xyz * pos.x, 1);
}
