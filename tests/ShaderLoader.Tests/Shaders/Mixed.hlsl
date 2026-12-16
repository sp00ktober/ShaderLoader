// Our own test shader: one stage input that is multiplied by an input in one place and added to it in another.
float4 _K;

float4 main(float a : TEXCOORD0) : SV_Target
{
    return float4(a * _K.x, a + _K.y, 0, 1);
}
