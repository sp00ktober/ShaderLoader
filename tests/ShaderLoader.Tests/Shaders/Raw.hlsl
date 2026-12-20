// Our own test shader: a raw buffer, whose loads never ask the hooks.
ByteAddressBuffer _Bytes : register(t1);

float4 main(float4 uv : TEXCOORD0) : SV_Target
{
    return asfloat(_Bytes.Load4((uint)uv.x * 16));
}
