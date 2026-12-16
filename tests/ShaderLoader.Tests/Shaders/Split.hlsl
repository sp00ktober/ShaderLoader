// Our own test shader: a multiply-add of vectors, saturated, and a value used by two operands of one product.
float4 _Scale;
float4 _Offset;

float4 main(float4 a : TEXCOORD0, float4 b : TEXCOORD1) : SV_Target
{
    float4 m = saturate(a * _Scale + b);
    float x = a.x * _Offset.x;
    return float4(m.xyz, x * x + b.w);
}
