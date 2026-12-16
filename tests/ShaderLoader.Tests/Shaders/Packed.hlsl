// Our own test shader: unrelated scalars that share one constant buffer row.
float _Gain;
float _Offset;
float _Power;

float4 main(float4 uv : TEXCOORD0) : SV_Target
{
    return float4(uv.x * _Gain, uv.y + _Offset, pow(abs(uv.z), _Power), 1);
}
