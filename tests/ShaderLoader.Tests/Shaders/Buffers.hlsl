// Our own test shader: a structured buffer, whose loads never ask the hooks.
StructuredBuffer<float4> _Items : register(t0);

float4 main(float4 uv : TEXCOORD0) : SV_Target
{
    return _Items[(uint)uv.x];
}
